using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace WRead {
    // A page's text block. The selection is drawn here as boxes under the text instead of with SelectableTextBlock's
    // own selection: changing that rebuilds the text layout, and in Avalonia 11.3 a block made of several runs
    // (fonts, marks, formatting) then drew no text at all once its selection was cleared. Drawing boxes only redraws.
    sealed class PageText : SelectableTextBlock {
        int from, to;
        public Avalonia.Media.IBrush HighlightBrush;
        protected override Type StyleKeyOverride { get { return typeof(SelectableTextBlock); } }
        public int HighlightFrom { get { return from; } }
        public int HighlightTo { get { return to; } }
        public void SetHighlight(int start, int end) {
            if (start == from && end == to) return;
            from = start; to = end;
            InvalidateVisual();
        }
        protected override void RenderTextLayout(Avalonia.Media.DrawingContext context, Point origin) {
            if (to > from && HighlightBrush != null && TextLayout != null)
                foreach (var r in TextLayout.HitTestTextRange(from, to - from)) context.FillRectangle(HighlightBrush, r.Translate(new Vector(origin.X, origin.Y)));
            base.RenderTextLayout(context, origin);
        }
    }

    // A place in a page's text: the chapter title (when the page starts a chapter) and the body, as one string
    // with a line break between them, the way it is copied.
    public struct TextSpot : IComparable<TextSpot> {
        public int Page, Index;
        public TextSpot(int page, int index) { Page = page; Index = index; }
        public int CompareTo(TextSpot o) { return Page != o.Page ? Page.CompareTo(o.Page) : Index.CompareTo(o.Index); }
    }

    // Selecting text with the mouse across paragraphs, titles and pages, as in the Windows app (src/PageSelection.cs).
    // Each text block on screen shows its share of the selection with its own highlight; a page that scrolls into
    // view picks up its share. Holding the pointer above or below the reading area scrolls it. Copying takes the text
    // from the book, so pages that have scrolled out of view are still included. A double click is left to the text
    // block, which selects a word.
    public partial class MainWindow {
        TextSpot selAnchor, selFocus;
        bool selDragging, selActive;
        Point selPointer;
        readonly DispatcherTimer selScroll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };

        public bool SelectionActive { get { return selActive; } }

        // The text a page shows, in the order it is selected and copied.
        string SelectionText(int n) {
            var leaf = book.Pages[n];
            return leaf.StartsChapter ? leaf.Heading + "\n" + leaf.Body : leaf.Body;
        }
        int BodyBase(int n) { var leaf = book.Pages[n]; return leaf.StartsChapter ? leaf.Heading.Length + 1 : 0; }

        // A piece of a page's text on screen: a text block (with its TextPart for body text) or a PDF page's text
        // layer, and where its text starts in SelectionText(n).
        sealed class Surface {
            public SelectableTextBlock Block; public PdfTextLayer Pdf; public TextPart Part; public int Start;
            public Control Visual { get { return (Control)Block ?? Pdf; } }
            public int Length { get { return Pdf != null ? Pdf.Length : Part != null ? Part.Text.Length : TextLength(Block); } }
            // Block positions to and from text positions (an inline formula is one character in a block).
            public int ToText(int index) { return Part != null ? Part.ToPlain(index) : index; }
            public int ToBlock(int index) { return Part != null ? Part.ToBlock(index) : index; }
        }
        IEnumerable<Surface> Surfaces(int n) {
            SelectableTextBlock title;
            if (headings.TryGetValue(n, out title)) yield return new Surface { Block = title, Start = 0 };
            List<TextPart> parts;
            if (bodies.TryGetValue(n, out parts))
                foreach (var part in parts) yield return new Surface { Block = part.Block, Part = part, Start = BodyBase(n) + part.Start };
            PdfTextLayer layer;
            if (pdfLayers.TryGetValue(n, out layer)) yield return new Surface { Pdf = layer, Start = 0 };
        }
        IEnumerable<int> PagesWithText { get { return bodies.Keys.Concat(headings.Keys).Concat(pdfLayers.Keys).Distinct().OrderBy(k => k); } }
        static int TextLength(SelectableTextBlock block) {
            return (block.Inlines != null && block.Inlines.Count > 0 ? block.Inlines.Text : block.Text)?.Length ?? 0;
        }

        // The place in the text under a point of the reading area. Between blocks it is the start of the next one,
        // and below everything on screen the end of the last.
        bool SpotAt(Point inViewer, out TextSpot spot) {
            spot = default(TextSpot);
            bool any = false;
            foreach (int n in PagesWithText) {
                foreach (var s in Surfaces(n)) {
                    var local = viewer.TranslatePoint(inViewer, s.Visual);
                    if (local == null || (s.Block != null && s.Block.TextLayout == null)) continue;
                    // Above this block (in the space before it): its start.
                    if (local.Value.Y < 0) { spot = new TextSpot(n, s.Start); return true; }
                    if (local.Value.Y <= s.Visual.Bounds.Height) {
                        int index;
                        if (s.Pdf != null) index = s.Pdf.IndexAt(local.Value);
                        else {
                            var hit = s.Block.TextLayout.HitTestPoint(new Point(Math.Max(0, local.Value.X), local.Value.Y));
                            index = s.ToText(Math.Min(TextLength(s.Block), hit.CharacterHit.FirstCharacterIndex + hit.CharacterHit.TrailingLength));
                        }
                        spot = new TextSpot(n, s.Start + Math.Min(s.Length, index));
                        return true;
                    }
                    // Below it: its end, unless a later block is under the point.
                    spot = new TextSpot(n, s.Start + s.Length);
                    any = true;
                }
            }
            return any;
        }
        void WireSelection() {
            // Tunnel, so the press reaches here before the text block starts a selection of its own.
            viewer.AddHandler(PointerPressedEvent, (s, e) => {
                var point = e.GetCurrentPoint(viewer);
                bool onPage = (e.Source as Visual)?.FindAncestorOfType<LayoutTransformControl>(true) != null;
                if (!point.Properties.IsLeftButtonPressed) return;
                if (!onPage || book == null) return;
                ClearSelection();
                TextSpot at;
                if (!SpotAt(point.Position, out at)) return;
                // A double click selects the word under the pointer (a run of letters and digits, or of Chinese
                // characters); a triple click the page.
                if (e.ClickCount == 2) { SelectWord(at); viewer.Focus(); e.Handled = true; return; }
                if (e.ClickCount > 2) { SelectPage(at.Page); viewer.Focus(); e.Handled = true; return; }
                selAnchor = selFocus = at; selDragging = true; selPointer = point.Position;
                e.Pointer.Capture(viewer);
                viewer.Focus();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            viewer.AddHandler(PointerMovedEvent, (s, e) => {
                if (!selDragging) return;
                selPointer = e.GetPosition(viewer);
                ExtendSelection();
                bool edge = selPointer.Y < 24 || selPointer.Y > viewer.Viewport.Height - 24;
                if (edge && !selScroll.IsEnabled) selScroll.Start(); else if (!edge) selScroll.Stop();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            // Losing the pointer (another window takes it, or the app is switched away from) ends the drag.
            viewer.AddHandler(PointerCaptureLostEvent, (s, e) => { if (selDragging) { selDragging = false; selScroll.Stop(); } }, RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
            viewer.AddHandler(PointerReleasedEvent, (s, e) => {
                if (!selDragging) return;
                selDragging = false; selScroll.Stop();
                e.Pointer.Capture(null);
            }, RoutingStrategies.Tunnel);
            // Scrolls faster the further the pointer is past the edge.
            selScroll.Tick += delegate {
                if (!selDragging) { selScroll.Stop(); return; }
                double over = selPointer.Y < 24 ? selPointer.Y - 24 : selPointer.Y - (viewer.Viewport.Height - 24);
                viewer.Offset = new Vector(viewer.Offset.X, Math.Max(0, viewer.Offset.Y + Math.Max(-60, Math.Min(60, over * .6))));
                ExtendSelection();
            };
            var menu = new ContextMenu();
            var copy = new MenuItem { InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
            var all = new MenuItem { InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
            relabel.Add(() => { copy.Header = Text.L("复制", "Copy"); all.Header = Text.L("全选本页", "Select this page"); });
            copy.Click += async delegate { await CopySelection(); };
            all.Click += delegate { SelectPage(page); };
            menu.Items.Add(copy); menu.Items.Add(all);
            menu.Opening += delegate { copy.IsEnabled = selActive; all.IsEnabled = book != null; };
            viewer.ContextMenu = menu;
        }

        void ExtendSelection() {
            TextSpot at;
            if (!SpotAt(selPointer, out at)) return;
            selFocus = at;
            selActive = selAnchor.CompareTo(selFocus) != 0;
            PaintSelection();
        }
        public void Select(TextSpot from, TextSpot to) {
            selAnchor = from; selFocus = to; selActive = from.CompareTo(to) != 0;
            PaintSelection();
        }
        public void SelectPage(int n) {
            if (book == null || n < 0 || n >= book.Count) return;
            Select(new TextSpot(n, 0), new TextSpot(n, SelectionText(n).Length));
        }
        public void ClearSelection() {
            bool was = selActive;
            selActive = false; selAnchor = selFocus = default(TextSpot);
            if (was) PaintSelection();
        }
        // Each text block on screen shows the part of the selection that falls in it.
        void PaintSelection() {
            foreach (int n in PagesWithText.ToList()) PaintSelection(n);
        }
        void PaintSelection(int n) {
            TextSpot a = selAnchor.CompareTo(selFocus) <= 0 ? selAnchor : selFocus, b = selAnchor.CompareTo(selFocus) <= 0 ? selFocus : selAnchor;
            foreach (var s in Surfaces(n).ToList()) {
                int length = s.Length, from = 0, to = 0;
                if (selActive && n >= a.Page && n <= b.Page) {
                    int start = n == a.Page ? a.Index : 0, end = n == b.Page ? b.Index : int.MaxValue;
                    from = Math.Max(0, Math.Min(length, start - s.Start));
                    to = Math.Max(0, Math.Min(length, end - s.Start));
                }
                if (s.Pdf != null) { s.Pdf.SetSelection(from, to); continue; }
                from = s.ToBlock(from); to = s.ToBlock(to);
                (s.Block as PageText)?.SetHighlight(from, to);
            }
        }

        // The selected text, page by page from the book, a line break between pages.
        public string SelectedText {
            get {
                if (!selActive || book == null) return "";
                TextSpot a = selAnchor.CompareTo(selFocus) <= 0 ? selAnchor : selFocus, b = selAnchor.CompareTo(selFocus) <= 0 ? selFocus : selAnchor;
                var text = new StringBuilder();
                for (int n = a.Page; n <= b.Page && n < book.Count; n++) {
                    string t = SelectionText(n);
                    int start = n == a.Page ? Math.Min(t.Length, a.Index) : 0, end = n == b.Page ? Math.Min(t.Length, b.Index) : t.Length;
                    if (n > a.Page) text.Append('\n');
                    if (end > start) text.Append(t, start, end - start);
                }
                return text.ToString();
            }
        }
        // The word around a place: letters and digits together, or Chinese characters together; otherwise the one character.
        public void SelectWord(TextSpot at) {
            string t = SelectionText(at.Page);
            if (t.Length == 0) return;
            int i = Math.Max(0, Math.Min(t.Length - 1, at.Index));
            Func<char, int> kind = c => char.IsLetterOrDigit(c) ? (c >= 0x2E80 ? 2 : 1) : 0;
            int k = kind(t[i]), start = i, end = i + 1;
            if (k != 0) {
                while (start > 0 && kind(t[start - 1]) == k) start--;
                while (end < t.Length && kind(t[end]) == k) end++;
            }
            Select(new TextSpot(at.Page, start), new TextSpot(at.Page, end));
        }
        public async Task CopySelection() {
            string text = selActive ? SelectedText : null;
            if (string.IsNullOrEmpty(text) || Clipboard == null) return;
            // Another program (clipboard history, a remote desktop) can hold the clipboard for a moment.
            for (int i = 0; ; i++) {
                try { await Clipboard.SetTextAsync(text); return; }
                catch (Exception) when (i < 4) { await Task.Delay(60); }
            }
        }
        // Positions on screen of the start of a page's body, for the self-test: a point inside its first line.
        // Null while the page is not on screen; a point above the reading area is fine (negative y).
        public Point? BodyPoint(int n, int line) {
            List<TextPart> parts;
            if (!bodies.TryGetValue(n, out parts)) return null;
            var block = parts[0].Block;
            double y = Math.Min(block.Bounds.Height - 2, (line + .5) * block.LineHeight);
            return block.TranslatePoint(new Point(2, y), viewer);
        }
        public void DragSelect(Point from, Point to) {
            TextSpot a, b;
            if (!SpotAt(from, out a)) return;
            if (!SpotAt(to, out b)) return;
            Select(a, b);
        }
        public PixelPoint ScreenPoint(Point inViewer) { return viewer.PointToScreen(inViewer); }
        // What page n is drawn with, for the self-test: text blocks, formulas, pictures, tables and PDF text.
        public string PageParts(int n) {
            List<TextPart> parts;
            var paper = bodies.TryGetValue(n, out parts) && parts.Count > 0 ? parts[0].Block.FindAncestorOfType<LayoutTransformControl>() : null;
            PdfTextLayer layer;
            if (paper == null && pdfLayers.TryGetValue(n, out layer)) return "pdf text " + layer.Length;
            if (paper == null) return "not on screen";
            var all = paper.GetVisualDescendants().ToList();
            return "blocks " + parts.Count + ", formulas " + all.OfType<MathControl>().Count() + ", pictures " + all.OfType<Image>().Count()
                + ", tables " + all.OfType<Grid>().Count(g => g.ColumnDefinitions.Count > 1 && g.Children.OfType<Border>().Any());
        }
        public bool PdfTextShown(int n) { return pdfLayers.ContainsKey(n); }
        public string SpotText(Point p) { TextSpot s; return SpotAt(p, out s) ? "p" + (s.Page + 1) + ":" + s.Index : "none"; }
        public int SelectedBlocks { get { return bodies.Values.SelectMany(p => p.Select(x => x.Block)).Concat(headings.Values).OfType<PageText>().Count(b => b.HighlightTo > b.HighlightFrom); } }
    }
}
