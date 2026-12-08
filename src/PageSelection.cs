using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WRead {
    // A place in the book's text: a page, its chapter title (Part 0) or body (Part 1), and a character offset.
    public struct TextSpot : IComparable<TextSpot> {
        public int Page, Part, Index;
        public TextSpot(int page, int part, int index) { Page = page; Part = part; Index = index; }
        public int CompareTo(TextSpot o) {
            return Page != o.Page ? Page.CompareTo(o.Page) : Part != o.Part ? Part.CompareTo(o.Part) : Index.CompareTo(o.Index);
        }
        public bool SameBox(TextSpot o) { return Page == o.Page && Part == o.Part; }
    }

    // Lets a mouse selection run across pages. A page's text is a text box (plain text), a RichPage (formatted
    // text) or a PdfTextLayer over a drawn PDF page. A drag in a text box or formatted page starts as that
    // box's normal selection; once the pointer moves to another page this class takes over. PDF pages have
    // no selection of their own, so there it takes over at once. It paints the selected part of every page,
    // scrolls when the pointer is held above or below the reading area, and copies the text from the book
    // itself, so pages that have scrolled out of view are still included.
    public sealed class PageSelection {
        readonly FrameworkElement host;
        readonly ScrollViewer viewer;
        readonly Func<Book> book;
        readonly Func<IEnumerable<FrameworkElement>> boxes;
        readonly Func<Brush> accent;
        // Input priority: at the default Background priority the redrawing during a drag holds the timer back to a few ticks a second.
        readonly DispatcherTimer scroll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        TextSpot anchor, focus;
        FrameworkElement anchorBox;
        System.Windows.Documents.TextPointer anchorPointer;
        bool dragging;
        public bool Active { get; private set; }

        public PageSelection(FrameworkElement host, ScrollViewer viewer, Func<Book> book, Func<IEnumerable<FrameworkElement>> boxes, Func<Brush> accent) {
            this.host = host; this.viewer = viewer; this.book = book; this.boxes = boxes; this.accent = accent;
            // Runs after the text box has placed its caret, which is where the drag starts.
            host.AddHandler(UIElement.MouseLeftButtonDownEvent, new MouseButtonEventHandler(Down), true);
            host.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((s, e) => Release()), true);
            host.PreviewMouseMove += (s, e) => { if (dragging && Update()) e.Handled = true; };
            scroll.Tick += delegate { Tick(); };
        }

        // The page and part a page's text shows, from the tags set when the page is built: "heading" for a chapter
        // title, "body" or "rich" for the text. The page is the box's parent's parent, tagged with its number.
        public static bool SpotOf(FrameworkElement box, int index, out TextSpot spot) {
            spot = new TextSpot();
            var tag = box.Tag as string;
            var content = box.Parent as FrameworkElement;
            var paper = content == null ? null : content.Parent as FrameworkElement;
            if (tag == null || paper == null || !(paper.Tag is int)) return false;
            spot = new TextSpot((int)paper.Tag, tag == "heading" ? 0 : 1, index);
            return true;
        }
        static int Length(FrameworkElement box) {
            var pdf = box as PdfTextLayer; if (pdf != null) return pdf.Length;
            var rich = box as RichPage; if (rich != null) return RichView.Length(rich);
            return ((TextBox)box).Text.Length;
        }

        void Down(object sender, MouseButtonEventArgs e) {
            Clear();
            dragging = false;
            if (e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None) return;
            var d = e.OriginalSource as DependencyObject;
            while (d != null && !(d is TextBox || d is RichPage || d is PdfTextLayer)) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            var box = d as FrameworkElement;
            if (box == null) return;
            int index;
            var pdf = box as PdfTextLayer;
            var rich = box as RichPage;
            if (pdf != null) {
                index = pdf.IndexAt(e.GetPosition(pdf));
                pdf.Focus(); pdf.CaptureMouse();
            } else if (rich != null) {
                anchorPointer = rich.CaretPosition;
                index = RichView.Offset(rich, anchorPointer);
            } else index = ((TextBox)box).CaretIndex;
            if (!SpotOf(box, index, out anchor)) return;
            anchorBox = box; focus = anchor; dragging = true;
            scroll.Start();
        }
        void Release() {
            var pdf = anchorBox as PdfTextLayer;
            if (pdf != null && pdf.IsMouseCaptured) pdf.ReleaseMouseCapture();
        }

        void Tick() {
            if (Mouse.LeftButton != MouseButtonState.Pressed) { dragging = false; scroll.Stop(); Release(); return; }
            // Holding the pointer near the top or bottom of the reading area, or beyond it, scrolls it, faster the further out it is.
            // This works from the first page on, not only once the selection has reached a second page.
            double y = Mouse.GetPosition(viewer).Y, h = viewer.ViewportHeight;
            // The band just inside the top and bottom edges counts too, since a maximised window leaves little room below.
            double band = Math.Min(EdgeBand, h / 6);
            double over = y < band ? y - band : y > h - band ? y - (h - band) : 0;
            if (over == 0 || h <= 0) return;
            double before = viewer.VerticalOffset;
            viewer.ScrollToVerticalOffset(before + Math.Sign(over) * Math.Min(60, 6 + Math.Abs(over) * .6));
            viewer.UpdateLayout();
            if (viewer.VerticalOffset == before) return;
            // The text moved under a still pointer, which the text box does not notice, so the selection is taken over here.
            Update(true);
        }

        // Follows the pointer. Returns true once the selection has left its first page and is handled here.
        // How far in from the top and bottom of the reading area holding the pointer scrolls it, in pixels.
        public const double EdgeBand = 36;
        // force takes over a selection still inside its first page, as when the page scrolls under the pointer.
        bool Update(bool force = false) {
            FrameworkElement box; int index;
            if (!Locate(out box, out index)) return Active;
            TextSpot spot;
            if (!SpotOf(box, index, out spot)) return Active;
            if (!Active) {
                // Still inside the first page: a text box or formatted page handles it. A PDF page waits for a move.
                if (!force && spot.SameBox(anchor) && !(anchorBox is PdfTextLayer)) return false;
                if (spot.CompareTo(anchor) == 0) return false;
                Active = true;
                // The painted selection replaces the box's own one, so both ends look the same.
                if (anchorBox != null && anchorBox.IsVisible) {
                    var text = anchorBox as TextBox;
                    var rich = anchorBox as RichPage;
                    if (text != null) text.Select(anchor.Index, 0);
                    else if (rich != null && anchorPointer != null) rich.Selection.Select(anchorPointer, anchorPointer);
                }
            }
            if (spot.CompareTo(focus) != 0) { focus = spot; Paint(); }
            return true;
        }

        // The page text nearest the pointer, and the caret position there.
        bool Locate(out FrameworkElement nearest, out int index) {
            nearest = null; index = 0;
            double best = double.MaxValue;
            Point at = new Point();
            foreach (var b in boxes()) {
                if (!b.IsVisible || b.ActualHeight <= 0) continue;
                Point p = Mouse.GetPosition(b);
                double dy = p.Y < 0 ? -p.Y : Math.Max(0, p.Y - b.ActualHeight);
                double dx = p.X < 0 ? -p.X : Math.Max(0, p.X - b.ActualWidth);
                double d = dy + dx * .5;
                if (d < best) { best = d; nearest = b; at = p; }
            }
            if (nearest == null) return false;
            var pdf = nearest as PdfTextLayer;
            var rich = nearest as RichPage;
            if (at.Y < 0) index = 0;
            else if (at.Y > nearest.ActualHeight) index = Length(nearest);
            else if (pdf != null) index = pdf.IndexAt(at);
            else if (rich != null) index = RichView.OffsetAt(rich, at);
            else index = CaretAt((TextBox)nearest, at);
            return true;
        }

        static int CaretAt(TextBox box, Point p) {
            int i = box.GetCharacterIndexFromPoint(p, true);
            if (i < 0) return 0;
            Rect lead = box.GetRectFromCharacterIndex(i), trail = box.GetRectFromCharacterIndex(i, true);
            // Past the middle of a character, the caret goes after it.
            if (Math.Abs(trail.Top - lead.Top) < 1 && p.X > (lead.Left + trail.Left) / 2) i++;
            if (Math.Abs(trail.Top - lead.Top) >= 1 && p.X > lead.Left) i++;
            return Math.Min(i, box.Text.Length);
        }

        // Sets the selection directly, for example from tests.
        public void Select(TextSpot from, TextSpot to) {
            anchor = from; focus = to; Active = true; dragging = false; anchorBox = null; Paint();
        }
        public void Clear() {
            if (!Active) return;
            Active = false; Paint();
        }

        TextSpot Start { get { return anchor.CompareTo(focus) <= 0 ? anchor : focus; } }
        TextSpot End { get { return anchor.CompareTo(focus) <= 0 ? focus : anchor; } }

        public void Paint() { foreach (var b in boxes()) Mark(b); }
        // Paints this box's share of the selection, or clears it.
        public void Mark(FrameworkElement box) {
            TextSpot here;
            if (!SpotOf(box, 0, out here)) return;
            int from = 0, to = 0;
            if (Active) Range(here, Length(box), out from, out to);
            var pdf = box as PdfTextLayer;
            var rich = box as RichPage;
            if (pdf != null) pdf.Select(from, to, accent());
            else if (rich != null) RichSelectionMarks.Set(rich, from, to, accent());
            else SelectionMarks.Set((TextBox)box, from, to, accent());
        }
        void Range(TextSpot part, int length, out int from, out int to) {
            TextSpot s = Start, e = End;
            from = to = 0;
            var first = new TextSpot(part.Page, part.Part, 0);
            if (first.CompareTo(new TextSpot(e.Page, e.Part, 0)) > 0 || first.CompareTo(new TextSpot(s.Page, s.Part, 0)) < 0) return;
            from = part.SameBox(s) ? Math.Min(s.Index, length) : 0;
            to = part.SameBox(e) ? Math.Min(e.Index, length) : length;
        }

        // The selected text, taken from the book: each page title and page body on its own line.
        public string Text { get {
            var b = book();
            if (!Active || b == null) return "";
            TextSpot s = Start, e = End;
            var parts = new List<string>();
            for (int n = Math.Max(0, s.Page); n <= e.Page && n < b.Pages.Count; n++) {
                for (int part = 0; part < 2; part++) {
                    if (part == 0 && !b.Pages[n].StartsChapter) continue;
                    string text = part == 0 ? b.Pages[n].Heading : b.Pages[n].Body;
                    int from, to;
                    Range(new TextSpot(n, part, 0), text.Length, out from, out to);
                    var first = new TextSpot(n, part, 0);
                    if (first.CompareTo(new TextSpot(s.Page, s.Part, 0)) < 0 || first.CompareTo(new TextSpot(e.Page, e.Part, 0)) > 0) continue;
                    if (to > from) parts.Add(text.Substring(from, to - from));
                }
            }
            return string.Join("\n", parts);
        } }

    }
}
