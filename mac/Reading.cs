using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace WRead {
    // The reading area: pages in the chosen layout, zoom, search and the eye-rest reminder.
    public partial class MainWindow {
        ScrollViewer viewer;
        Panel pageHost;
        ItemsControl pageList;
        Border toolbar;
        readonly DispatcherTimer renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        // Text blocks of the pages on screen, by page, for search marks.
        readonly Dictionary<int, SelectableTextBlock> headings = new Dictionary<int, SelectableTextBlock>();
        // A page's body text: one block, or one per paragraph, each with where its text starts in the page's text.
        // Formatted text (Spans set) can hold inline formulas, each one character in the block for its whole TeX source
        // in the page's text; Plain maps the block's positions to the text's (null when they are the same).
        sealed class TextPart {
            public SelectableTextBlock Block; public int Start; public string Text;
            public List<RichInline> Spans; public BlockKind Kind; public int[] Plain;
            public int ToPlain(int blockIndex) { return Plain == null ? blockIndex : Plain[Math.Max(0, Math.Min(Plain.Length - 1, blockIndex))]; }
            public int ToBlock(int plainIndex) {
                if (Plain == null) return plainIndex;
                int i = Array.BinarySearch(Plain, plainIndex);
                return i >= 0 ? i : Math.Min(Plain.Length - 1, ~i);
            }
        }
        readonly Dictionary<int, List<TextPart>> bodies = new Dictionary<int, List<TextPart>>();
        int suppressScroll, navigationVersion;
        double lastScale = 1;
        int Step { get { return pref.Layout == 2 ? 2 : 1; } }
        public const int MinZoom = 25, MaxZoom = 400;

        Control BuildReading() {
            var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            relabel.Add(() => grid.Background = B(pal.Desk));
            viewer = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            viewer.ScrollChanged += delegate { if (suppressScroll == 0) TrackScroll(); };
            viewer.AddHandler(PointerWheelChangedEvent, (s, e) => {
                if (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta) { ChangeZoom(e.Delta.Y > 0 ? 10 : -10); e.Handled = true; }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            pageHostScale.Child = viewer;
            grid.Children.Add(pageHostScale);
            grid.Children.Add(BuildSearchBar());
            grid.Children.Add(BuildExitFullScreen());
            WireSelection();

            toolbar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(4, 5) };
            relabel.Add(() => { toolbar.Background = B(pal.Surface); toolbar.BorderBrush = B(pal.Line); });
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 2 };
            backButton = Glyph(Icons.Prev, () => Go(page - Step), "PrevPageTip");
            pageEntry = new TextBox { Width = 46, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 3), MinHeight = 26, FontSize = 12 };
            Tip(pageEntry, "PageTip");
            pageEntry.KeyDown += (s, e) => {
                if (e.Key != Key.Enter) return;
                int v; if (int.TryParse(pageEntry.Text, out v)) JumpTo(Math.Max(1, Math.Min(book.Count, v)) - 1);
                pageEntry.Text = (page + 1).ToString(); viewer.Focus(); e.Handled = true;
            };
            pageTotal = Plain("", 12, true); pageTotal.Margin = new Thickness(6, 0);
            nextButton = Glyph(Icons.Next, () => Go(page + Step), "NextPageTip");
            bar.Children.Add(backButton); bar.Children.Add(pageEntry); bar.Children.Add(pageTotal); bar.Children.Add(nextButton);
            bar.Children.Add(Divider());
            bar.Children.Add(Glyph(Icons.Minus, () => ChangeZoom(-10), "ZoomOut"));
            bar.Children.Add(Glyph(Icons.Plus, () => ChangeZoom(10), "ZoomIn"));
            bar.Children.Add(Divider());
            markButton = Glyph(Icons.Star, ToggleMark, null);
            relabel.Add(() => ToolTip.SetTip(markButton, Text.L("书签 (Ctrl+D) · 右键编辑备注", "Bookmark (Ctrl+D) · Right-click to edit the note")));
            markButton.AddHandler(PointerReleasedEvent, (s, e) => { if (e.InitialPressMouseButton == MouseButton.Right) { EditNote(); e.Handled = true; } }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
            bar.Children.Add(markButton);
            bar.Children.Add(Divider());
            bar.Children.Add(Glyph(Icons.Full, ToggleFullScreen, "FullBarTip"));
            toolbar.Child = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = bar };
            Grid.SetRow(toolbar, 1);
            grid.Children.Add(toolbar);
            var rest = BuildRest(); Grid.SetRowSpan(rest, 2);
            grid.Children.Add(rest);
            renderTimer.Tick += delegate {
                renderTimer.Stop();
                if (book != null) Render(resizePlace ?? CurrentPlace());
            };
            return grid;
        }
        Border Divider() {
            var d = new Border { Width = 1, Height = 17, Margin = new Thickness(7, 0), VerticalAlignment = VerticalAlignment.Center };
            relabel.Add(() => d.Background = B(pal.Line));
            return d;
        }

        void QueueRender() { renderTimer.Stop(); renderTimer.Start(); }

        // Builds the pages for the current layout. Continuous reading uses a virtualising list, so long books stay quick.
        ReadingPlace resizePlace;
        void Render(ReadingPlace place = null) {
            ++navigationVersion;
            resizePlace = null;
            if (book == null || viewer == null) return;
            if (place != null) page = place.Page;
            bodies.Clear(); headings.Clear(); pdfLayers.Clear(); pdfCache.Clear();
            int keep = page;
            if (pref.Layout == 0) {
                pageList = new ItemsControl {
                    ItemsPanel = new FuncTemplate<Panel>(() => new VirtualizingStackPanel()),
                    ItemTemplate = new FuncDataTemplate<int>((n, _) => MakePage(n), false),
                    ItemsSource = Enumerable.Range(0, book.Count).ToList(),
                    Margin = new Thickness(16, 21, 16, 14), HorizontalAlignment = HorizontalAlignment.Center
                };
                pageHost = null;
                viewer.Content = pageList;
                Jump(keep, place?.Offset ?? 0);
            } else {
                pageList = null;
                var host = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 21, 16, 14), Spacing = 12 };
                for (int n = page; n < Math.Min(page + Step, book.Count); n++) host.Children.Add(MakePage(n));
                pageHost = host;
                viewer.Content = host;
                viewer.Offset = new Vector(0, 0);
                if (place != null && place.Offset > 0) Dispatcher.UIThread.Post(() => {
                    if (pageHost == host) viewer.Offset = new Vector(0, place.Offset * viewer.Extent.Height);
                }, DispatcherPriority.Loaded);
            }
            UpdateStatus();
        }

        double Column {
            get {
                double available = Math.Max(100, (viewer.Bounds.Width > 0 ? viewer.Bounds.Width : 800) - 52);
                return Math.Max(100, (available - (Step - 1) * 12) / Step);
            }
        }
        double ViewHeight { get { return viewer.Bounds.Height > 0 ? viewer.Bounds.Height : 600; } }
        double Scale(double w, double h) {
            double col = Column;
            if (pref.Zoom == -2) return Math.Max(.02, Math.Min(col / w, (ViewHeight - 42) / h));
            if (pref.Zoom == -1) return Math.Max(.02, col / w);
            if (pref.Zoom == 0) return book.IsPdf ? col / w : Math.Min(1.1, col / w);
            return pref.Zoom / 100.0;
        }

        Control MakePage(int n) {
            Control paper = book.IsPdf ? PdfPage(n) : TextPage(n);
            paper.Measure(Size.Infinity);
            double scale = Scale(paper.DesiredSize.Width, paper.DesiredSize.Height);
            if (n == page) lastScale = scale;
            if (book.IsPdf) ((Border)paper).Tag = scale;
            return new LayoutTransformControl {
                LayoutTransform = new ScaleTransform(scale, scale), Child = paper, Tag = n,
                Margin = new Thickness(0, 0, 0, pref.Layout == 0 ? 14 : 0), HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        Control TextPage(int n) {
            var part = book.Pages[n];
            string font = Fonts.Body(pref);
            var content = new StackPanel();
            var header = new DockPanel();
            var folio = new TextBlock { Text = (n + 1).ToString("00") + "  /  " + book.Count.ToString("00"), FontSize = 12, Foreground = B(pal.Muted), FontFamily = new FontFamily("Menlo, Consolas") };
            DockPanel.SetDock(folio, Dock.Right); header.Children.Add(folio);
            header.Children.Add(new TextBlock { Text = book.Title, FontSize = 12, Foreground = B(pal.Muted), FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(header);
            content.Children.Add(new Border { Height = 1, Background = B(pal.Line), Margin = new Thickness(0, 12, 0, 22) });
            if (book.IsSample) content.Children.Add(new TextBlock { Text = "第" + "一二三四"[Math.Min(3, n)] + "章", FontSize = 13, Foreground = B(pal.Accent), FontWeight = FontWeight.SemiBold });
            // A long chapter spans several pages; only its first page shows the chapter title.
            if (part.StartsChapter) {
                var title = Block(part.Heading, book.IsSample ? 36 : 29, font);
                title.FontWeight = FontWeight.Bold; title.Margin = new Thickness(0, 8, 0, 19);
                Track(headings, title, n, part.Heading, true);
                content.Children.Add(title);
            }
            // With paragraph spacing, each line of plain text is a paragraph of its own, as in the Windows app;
            // Avalonia has no spacing between paragraphs of one text block.
            var parts = new List<TextPart>();
            Control bodyHost;
            if (part.Blocks != null) {
                bodyHost = RichBody(part, font, parts);
                content.Children.Add(bodyHost);
            } else if (pref.ParagraphGap > 0) {
                var column = new StackPanel { Spacing = pref.ParagraphGap };
                int start = 0;
                foreach (var line in part.Body.Split('\n')) {
                    var block = Block(line, pref.FontSize, font);
                    block.LineHeight = pref.FontSize * pref.LineHeight;
                    parts.Add(new TextPart { Block = block, Start = start, Text = line });
                    column.Children.Add(block);
                    start += line.Length + 1;
                }
                content.Children.Add(column);
                bodyHost = column;
            } else {
                var body = Block(part.Body, pref.FontSize, font);
                body.LineHeight = pref.FontSize * pref.LineHeight;
                parts.Add(new TextPart { Block = body, Start = 0, Text = part.Body });
                content.Children.Add(body);
                bodyHost = body;
            }
            TrackBody(n, parts, bodyHost);
            var paper = new Border {
                Width = TextWidth, MinHeight = 560, Padding = new Thickness(42, 29, 42, 37), Child = content, VerticalAlignment = VerticalAlignment.Top,
                Background = B(pal.Paper), BorderBrush = B(pal.Line), BorderThickness = new Thickness(1)
            };
            // Greyscale smoothing for page text, as in the Windows app: thin strokes (KaiTi especially) get no ClearType colour fringes.
            RenderOptions.SetTextRenderingMode(paper, TextRenderingMode.Antialias);
            return paper;
        }
        // The font list is kept in Tag, so marks and formatting split the text by the same fonts.
        SelectableTextBlock Block(string text, double size, string fonts) {
            return new PageText {
                FontSize = size, FontFamily = FontRuns.Primary(fonts), Foreground = B(pal.PageInk), TextWrapping = TextWrapping.Wrap,
                HighlightBrush = Faded(pal.Accent, .3), Tag = fonts
            };
        }
        // Keeps a page's title in the lookup while it is on screen, with its search marks.
        void Track(Dictionary<int, SelectableTextBlock> map, SelectableTextBlock block, int n, string text, bool heading) {
            block.AttachedToVisualTree += delegate { map[n] = block; Mark(block, n, text, heading); PaintSelection(n); };
            block.DetachedFromVisualTree += delegate { SelectableTextBlock now; if (map.TryGetValue(n, out now) && now == block) map.Remove(n); };
            Mark(block, n, text, heading);
        }
        // The same for the body, which is one text block or one per paragraph.
        void TrackBody(int n, List<TextPart> parts, Control host) {
            host.AttachedToVisualTree += delegate { bodies[n] = parts; MarkBody(n, parts); PaintSelection(n); };
            host.DetachedFromVisualTree += delegate { List<TextPart> now; if (bodies.TryGetValue(n, out now) && now == parts) bodies.Remove(n); };
            MarkBody(n, parts);
        }
        int TextWidth { get { return Math.Max(480, Math.Min(920, pref.TextWidth)); } }

        // PDF pages are drawn by PDFium in the background at the size they are shown, and kept for quick scrolling back.
        readonly Dictionary<string, WriteableBitmap> pdfCache = new Dictionary<string, WriteableBitmap>();
        Control PdfPage(int n) {
            var size = book.PdfPageSize(n);
            var holder = new Border { Width = size.Width, Height = size.Height, Background = B(pal.Paper), VerticalAlignment = VerticalAlignment.Top };
            holder.AttachedToVisualTree += async delegate {
                if (holder.Child != null) return;
                double scale = holder.Tag is double ? (double)holder.Tag : 1;
                int pixels = (int)Math.Ceiling(Math.Min(4096, size.Width * scale * RenderScaling));
                string key = n + "/" + pixels + "/" + pref.Theme;
                WriteableBitmap bitmap;
                var current = book;
                if (!pdfCache.TryGetValue(key, out bitmap)) {
                    try { bitmap = await current.RenderPdf(n, pixels, pal.PageInk, pal.Paper, pal.Night); }
                    catch (Exception ex) { holder.Child = new TextBlock { Text = Text.L("此页无法显示。", "This page cannot be shown. ") + ex.Message, Foreground = B(pal.Ink), Margin = new Thickness(20), TextWrapping = TextWrapping.Wrap }; return; }
                    if (current != book) return;
                    if (pdfCache.Count > 24) pdfCache.Clear();
                    pdfCache[key] = bitmap;
                }
                var picture = new Grid();
                picture.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Fill });
                holder.Child = picture;
                // The page's text over the picture, for selecting, copying and search marks; read in the background.
                PdfPageLayout layout;
                try { layout = await current.PdfLayout(n); } catch (Exception) { return; }
                if (current != book || holder.Child != picture || layout.Text.Length == 0) return;
                var layer = new PdfTextLayer(layout) { Selection = Faded(pal.Accent, .3), Mark = Faded(pal.Accent, .22), Current = Faded(pal.Accent, .5) };
                layer.AttachedToVisualTree += delegate { pdfLayers[n] = layer; MarkPdf(n, layer); PaintSelection(n); };
                layer.DetachedFromVisualTree += delegate { PdfTextLayer now; if (pdfLayers.TryGetValue(n, out now) && now == layer) pdfLayers.Remove(n); };
                picture.Children.Add(layer);
            };
            return holder;
        }

        // Which page is at the top of the reading area while scrolling through continuous pages.
        void TrackScroll() {
            if (pageList == null || book == null) return;
            int best = -1; double bestY = double.MinValue;
            foreach (var c in pageList.GetRealizedContainers()) {
                var at = c.TranslatePoint(new Point(0, 0), viewer);
                if (at == null) continue;
                double y = at.Value.Y;
                int index = pageList.IndexFromContainer(c);
                if (index < 0) continue;
                if (y <= 60 && y > bestY) { bestY = y; best = index; }
            }
            if (best < 0) {
                var first = pageList.GetRealizedContainers().Select(c => pageList.IndexFromContainer(c)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
                best = first;
            }
            if (viewer.Offset.Y + viewer.Viewport.Height >= viewer.Extent.Height - 1 && book.Count > 0) best = Math.Max(best, LastVisible());
            if (best >= 0 && best != page) {
                page = best;
                if (pref.Remember) record.Page = page;
                SyncNav(); UpdateStatus(); SaveSoon();
            }
        }
        int LastVisible() {
            int last = -1;
            foreach (var c in pageList.GetRealizedContainers()) {
                var at = c.TranslatePoint(new Point(0, 0), viewer);
                if (at != null && at.Value.Y < viewer.Viewport.Height) last = Math.Max(last, pageList.IndexFromContainer(c));
            }
            return last;
        }

        public void Go(int dest) {
            ++navigationVersion;
            resizePlace = null;
            if (book == null) return;
            page = Math.Max(0, Math.Min(book.Count - 1, dest));
            if (pref.Remember) record.Page = page;
            SyncNav(); UpdateStatus(); SaveSoon();
            if (pref.Layout == 0 && pageList != null) Jump(page); else Render();
        }
        // Scrolls continuous pages so the page's top is at the top of the reading area.
        // A list that was just made (after a change of width, size or zoom) has no layout yet and ignores the first
        // ScrollIntoView, which left the reading area at the top of the book; so this tries again until the page is there.
        void Jump(int n, double offset = 0, int attempt = 0) {
            if (pageList == null) return;
            int version = navigationVersion;
            var list = pageList;
            suppressScroll++;
            list.ScrollIntoView(n);
            Dispatcher.UIThread.Post(() => {
                try {
                    if (list != pageList || version != navigationVersion) return;
                    var c = list.ContainerFromIndex(n);
                    var at = c == null ? null : c.TranslatePoint(new Point(0, 0), viewer);
                    if (at == null) { if (attempt < 5) Jump(n, offset, attempt + 1); return; }
                    double top = offset > 0 ? -offset * c.Bounds.Height : (n == 0 ? 21 : 8);
                    viewer.Offset = new Vector(viewer.Offset.X, Math.Max(0, viewer.Offset.Y + at.Value.Y - top));
                } finally { Dispatcher.UIThread.Post(() => suppressScroll--, DispatcherPriority.Background); }
            }, DispatcherPriority.Loaded);
        }

        // ---------- Zoom ----------
        string ZoomLabel { get { return pref.Zoom == 0 ? Text.L("自动", "Auto") : pref.Zoom == -1 ? Text.L("适合页宽", "Fit width") : pref.Zoom == -2 ? Text.L("适合整页", "Fit page") : pref.Zoom + "%"; } }
        public int ZoomPercent { get { return pref.Zoom > 0 ? pref.Zoom : (int)Math.Round(lastScale * 100); } }
        public void ChangeZoom(int delta) {
            int current = ZoomPercent, next = delta > 0 ? (current / 10 + delta / 10) * 10 : ((current + 9) / 10 + delta / 10) * 10;
            SetZoom(Math.Max(MinZoom, Math.Min(MaxZoom, next)));
        }
        public void SetZoom(int value) { pref.Zoom = value; Render(); SaveSoon(); }
        void ZoomMenu() {
            var menu = ReaderMenu();
            Action<string, int> add = (label, z) => { var i = new MenuItem { Header = label }; i.Click += delegate { SetZoom(z); }; menu.Items.Add(i); };
            add(Text.L("自动 (⌘0)", "Automatic (⌘0)"), 0); add(Text.L("适合页宽", "Fit width"), -1); add(Text.L("适合整页", "Fit page"), -2);
            menu.Items.Add(new Separator());
            foreach (int z in new[] { 50, 75, 100, 125, 150, 200, 300, 400 }) add(z + "%", z);
            menu.Open(zoomButton);
        }

        // ---------- Search (⌘F) ----------
        Border searchBar;
        TextBox searchBox;
        TextBlock searchCount;
        Button searchPrev, searchNext;
        // Matches for searchedQuery in searchedBook, and the one shown (-1 until one is chosen).
        // results lists the same matches under the search box; resultsOpen is whether that list is wanted.
        SearchIndex hits = new SearchIndex();
        List<SearchResult> results = new List<SearchResult>();
        ListBox resultsList;
        bool resultsOpen;
        int hitIndex = -1, searchVersion;
        string searchedQuery;
        Book searchedBook;
        public const int MaxHits = 9999;
        readonly DispatcherTimer searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        public bool SearchOpen { get { return searchBar != null && searchBar.IsVisible; } }
        public string SearchCountText { get { return searchCount.Text; } }
        public bool ResultsShown { get { return resultsList.IsVisible; } }
        bool ResultsFocused { get { return resultsList != null && resultsList.IsKeyboardFocusWithin; } }
        public IList<SearchResult> Results { get { return results; } }

        Control BuildSearchBar() {
            searchBar = new Border { IsVisible = false, Width = 380, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 24, 16), Padding = new Thickness(9, 5, 5, 5), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1) };
            var row = new DockPanel();
            searchBox = new TextBox { FontSize = 12, Padding = new Thickness(6, 4), VerticalAlignment = VerticalAlignment.Center };
            Tip(searchBox, "SearchTip");
            // Matches are listed once typing pauses. The page stays where it is until a result is chosen.
            searchBox.TextChanged += delegate { ShowResults(true); searchTimer.Stop(); searchTimer.Start(); };
            searchBox.AddHandler(KeyDownEvent, (s, e) => {
                if (e.Key == Key.Enter) {
                    if (searchTimer.IsEnabled || searchedQuery != (searchBox.Text ?? "") || searchedBook != book) RunSearch(false);
                    ShowResults(true); e.Handled = true;
                } else if (e.Key == Key.Down && results.Count > 0) { FocusResults(); e.Handled = true; }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            // Clicking back into the box shows the list again.
            searchBox.GotFocus += delegate { ShowResults(true); };
            searchBox.AddHandler(PointerPressedEvent, (s, e) => ShowResults(true), Avalonia.Interactivity.RoutingStrategies.Tunnel);
            // Avalonia raises TextChanged a moment after the text is set, so the timer can start after a search for
            // the same text has already run. Searching again would forget the match being shown, so only search
            // when the text or the book has changed since.
            searchTimer.Tick += delegate {
                searchTimer.Stop();
                if (searchedQuery != (searchBox.Text ?? "") || searchedBook != book) RunSearch(false);
            };
            searchCount = Plain("", 12, true); searchCount.MinWidth = 64; searchCount.TextAlignment = TextAlignment.Center; searchCount.Margin = new Thickness(8, 0, 4, 0); searchCount.TextWrapping = TextWrapping.NoWrap;
            searchPrev = Glyph(Icons.Up, () => FindNext(-1), "PrevMatchTip", 12);
            searchNext = Glyph(Icons.Down, () => FindNext(1), "NextMatchTip", 12);
            var close = Glyph(Icons.Close, CloseSearch, "CloseSearchTip", 11);
            foreach (var c in new Control[] { close, searchNext, searchPrev, searchCount }) { DockPanel.SetDock(c, Dock.Right); row.Children.Add(c); }
            row.Children.Add(searchBox);
            DockPanel.SetDock(row, Dock.Top);

            // One row per match, in reading order; the first match of each chapter has the chapter title above it.
            resultsList = new ListBox { IsVisible = false, Background = Brushes.Transparent, Margin = new Thickness(-4, 6, 0, 0), Padding = new Thickness(0, 4, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
            ScrollViewer.SetHorizontalScrollBarVisibility(resultsList, ScrollBarVisibility.Disabled);
            resultsList.ItemTemplate = new FuncDataTemplate<SearchResult>((r, _) => ResultRow(r), false);
            resultsList.AddHandler(PointerReleasedEvent, (s, e) => {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
                if (item != null) ShowResult(resultsList.IndexFromContainer(item));
            }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
            resultsList.AddHandler(KeyDownEvent, (s, e) => {
                if (e.Key == Key.Enter && resultsList.SelectedIndex >= 0) { ShowResult(resultsList.SelectedIndex); e.Handled = true; }
                else if (e.Key == Key.Up && resultsList.SelectedIndex <= 0) { searchBox.Focus(); e.Handled = true; }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            // Clicking the page puts the list away, like any drop-down list.
            viewer.AddHandler(PointerPressedEvent, (s, e) => ShowResults(false), Avalonia.Interactivity.RoutingStrategies.Tunnel);

            var panel = new DockPanel();
            panel.Children.Add(row); panel.Children.Add(resultsList);
            searchBar.Child = panel;
            return searchBar;
        }
        Control ResultRow(SearchResult r) {
            var stack = new StackPanel();
            if (r == null) return stack;
            if (r.Chapter != null) stack.Children.Add(new Border {
                Background = B(pal.Well), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 6), Margin = new Thickness(0, 4, 0, 2),
                Child = new TextBlock { Text = r.Chapter, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = B(pal.Ink), TextTrimming = TextTrimming.CharacterEllipsis }
            });
            var text = new TextBlock { FontSize = 13, LineHeight = 20, MaxLines = 3, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = B(pal.Ink) };
            text.Inlines = new InlineCollection { new Run(r.Before), new Run(r.Match) { FontWeight = FontWeight.Bold, Foreground = B(pal.Accent) }, new Run(r.After) };
            var line = new Border { Padding = new Thickness(8, 6), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Child = text };
            line.Classes.Add("hit");
            stack.Children.Add(line);
            return stack;
        }
        // Result rows are coloured by these instead of the window's list styles: hover and selection mark the match, not the chapter title.
        void ResultStyles() {
            resultsList.Styles.Clear();
            Action<Func<Selector, Selector>, AvaloniaProperty, object> add = (sel, prop, value) => {
                var style = new Avalonia.Styling.Style(sel);
                style.Setters.Add(new Avalonia.Styling.Setter(prop, value));
                resultsList.Styles.Add(style);
            };
            add(x => x.OfType<ListBoxItem>(), ListBoxItem.PaddingProperty, new Thickness(0));
            add(x => x.OfType<ListBoxItem>(), ListBoxItem.MarginProperty, new Thickness(0));
            add(x => x.OfType<ListBoxItem>(), ListBoxItem.MinHeightProperty, 0.0);
            foreach (var state in new[] { "", ":pointerover", ":selected", ":selected:pointerover", ":pressed", ":selected:pressed" }) {
                string s = state;
                add(x => {
                    var item = x.OfType<ListBoxItem>();
                    foreach (var c in s.Split(new[] { ':' }, StringSplitOptions.RemoveEmptyEntries)) item = item.Class(":" + c);
                    return item.Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Name("PART_ContentPresenter");
                }, Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, Brushes.Transparent);
            }
            add(x => x.OfType<ListBoxItem>().Class(":pointerover").Descendant().OfType<Border>().Class("hit"), Border.BackgroundProperty, B(pal.Well));
            add(x => x.OfType<ListBoxItem>().Class(":selected").Descendant().OfType<Border>().Class("hit"), Border.BackgroundProperty, B(pal.Tint));
            add(x => x.OfType<ListBoxItem>().Class(":focus-visible").Descendant().OfType<Border>().Class("hit"), Border.BorderBrushProperty, B(pal.Accent));
        }
        void SearchStyle() {
            if (searchBar == null) return;
            searchBar.Background = B(pal.Surface); searchBar.BorderBrush = B(pal.Line);
            resultsList.BorderBrush = B(pal.Line);
            ResultStyles();
            // Rows are drawn in the theme's colours when they are made, so make them again.
            if (results.Count > 0) { resultsList.ItemsSource = null; resultsList.ItemsSource = results; ShowResults(resultsOpen); }
        }
        public void OpenSearch() {
            searchBar.IsVisible = true;
            if (selActive && selAnchor.Page == selFocus.Page && Math.Abs(selAnchor.Index - selFocus.Index) <= 100) {
                string term = SelectedText;
                if (!string.IsNullOrWhiteSpace(term) && !term.Contains('\n') && !term.Contains('\r'))
                    searchBox.Text = term.Trim();
            }
            searchBox.Focus(); searchBox.SelectAll();
            if (searchedQuery != searchBox.Text || searchedBook != book) RunSearch(false);
            ShowResults(true);
        }
        public void CloseSearch() {
            searchTimer.Stop(); ++searchVersion; searching = false;
            ClearSearch(true);
            searchBar.IsVisible = false;
            viewer.Focus();
        }
        void ClearSearch(bool repaint) {
            hits = new SearchIndex(); hitIndex = -1; searchedQuery = null; searchedBook = null;
            SetResults(new List<SearchResult>());
            if (repaint) MarkAll();
        }
        public string SearchText { get { return searchBox.Text; } set { searchBox.Text = value; } }
        bool searching;
        int pendingDirection;
        async void RunSearch(bool jump) { await Search(jump); }
        // Finds the matches and lists them; jump also moves to the first one from the reading position (⌘G before the list was ready).
        public async Task Search(bool jump) {
            searching = true;
            pendingDirection = jump ? 1 : 0;
            searchTimer.Stop();
            string query = searchBox.Text ?? "";
            var current = book;
            int version = ++searchVersion;
            // The old list stays up while searching, so it does not flicker between keystrokes.
            hits = new SearchIndex(); hitIndex = -1; searchedQuery = query; searchedBook = current;
            MarkAll();
            var rows = new List<SearchResult>();
            if (query.Length > 0 && current.IsPdf && !current.PdfTextRead.IsCompleted) {
                // A PDF's text is read in the background after it opens; search waits for it.
                searchCount.Text = Text.L("读取文字…", "Reading text…");
                await current.PdfTextRead;
                if (version != searchVersion || query != (searchBox.Text ?? "")) return;
            }
            if (query.Length > 0) {
                searchCount.Text = Text.L("搜索中…", "Searching…");
                var done = await Task.Run(() => { var found = new SearchIndex(current, query); return Tuple.Create(found, current.Results(found.First(MaxHits), query.Length)); });
                if (version != searchVersion || query != (searchBox.Text ?? "")) return;
                hits = done.Item1; rows = done.Item2;
            }
            searching = false;
            SetResults(rows);
            SearchStatus();
            if (pendingDirection != 0) FindNext(pendingDirection); else MarkAll();
        }
        void SetResults(List<SearchResult> rows) {
            results = rows;
            if (resultsList == null) return;
            resultsList.ItemsSource = rows;
            ShowResults(resultsOpen);
            if (resultsList.IsVisible && resultsList.SelectedIndex < 0) resultsList.ScrollIntoView(0);
        }
        // The list shows while it is wanted and has results; reopening it selects the match last shown.
        void ShowResults(bool open) {
            resultsOpen = open;
            if (resultsList == null) return;
            bool show = open && SearchOpen && results.Count > 0;
            resultsList.IsVisible = show;
            if (!show) return;
            resultsList.SelectedIndex = hitIndex < results.Count ? hitIndex : -1;
            if (resultsList.SelectedIndex >= 0) resultsList.ScrollIntoView(resultsList.SelectedIndex);
        }
        // Moves the cursor from the search box into the list, at the match last shown or the first one.
        void FocusResults() {
            ShowResults(true);
            int i = Math.Max(0, resultsList.SelectedIndex);
            resultsList.SelectedIndex = i;
            resultsList.ScrollIntoView(i);
            Dispatcher.UIThread.Post(() => { var c = resultsList.ContainerFromIndex(i); if (c != null) c.Focus(NavigationMethod.Directional); }, DispatcherPriority.Loaded);
        }
        public void FindNext(int direction) {
            if (searchedQuery != (searchBox.Text ?? "") || searchedBook != book) RunSearch(false);
            if (searching) { pendingDirection = direction; return; }
            if (hits.Count == 0) return;
            int next;
            if (hitIndex >= 0) next = (hitIndex + direction + hits.Count) % hits.Count;
            else if (direction > 0) { next = hits.FirstOnPage(page); if(next==hits.Count) next = 0; }
            else { next = hits.FirstOnPage(page)-1; if (next < 0) next = hits.Count - 1; }
            ShowResult(next);
        }
        // Goes to match number index (a result clicked in the list, or the next one) and puts the list away.
        public void ShowResult(int index) {
            if (index < 0 || index >= hits.Count || searchedQuery != (searchBox.Text ?? "")) return;
            // The first result shown remembers where reading was, so Alt+← comes back to it.
            if (hitIndex < 0) RememberJump();
            hitIndex = index;
            bool inList = resultsList.IsKeyboardFocusWithin;
            ShowResults(false); SearchStatus();
            if (inList) viewer.Focus();
            var hit = hits[hitIndex];
            ++navigationVersion;
            // A distant ScrollIntoView reuses height estimates from the old viewport.
            // Start a fresh list at the target instead of laying out intervening pages.
            if (pageList != null && pageList.ContainerFromIndex(hit.Page) == null) {
                renderTimer.Stop();
                page = hit.Page;
                if (pref.Remember) record.Page = page;
                Render();
                SyncNav(); SaveSoon();
            } else if (renderTimer.IsEnabled) { renderTimer.Stop(); Render(); }
            if (pageList == null && (hit.Page < page || hit.Page >= page + Step)) Go(hit.Page);
            MarkAll();
            RevealHit(hit, navigationVersion, searchVersion);
        }

        // Virtualized pages can be attached before their text has been arranged. Check the
        // actual match after each scroll, and let a newer navigation supersede this one.
        async void RevealHit(SearchHit hit, int version, int search) {
            suppressScroll++;
            try {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                for (int attempt = 0; attempt < 60; attempt++) {
                    if (attempt > 0) await Task.Delay(25);
                    if (version != navigationVersion || search != searchVersion || !SearchOpen || searchedQuery != searchBox.Text) return;
                    var y = HitPosition(hit);
                    if (y == null) {
                        if (pageList != null && attempt % 4 == 0 && pageList.ContainerFromIndex(hit.Page) == null)
                            pageList.ScrollIntoView(hit.Page);
                        continue;
                    }
                    double height = viewer.Viewport.Height;
                    if (y < height * .15 || y > height * .85) {
                        double target = Math.Clamp(viewer.Offset.Y + y.Value - height * .35, 0, Math.Max(0, viewer.Extent.Height - height));
                        if (Math.Abs(target - viewer.Offset.Y) > .5) {
                            viewer.Offset = new Vector(viewer.Offset.X, target);
                            continue;
                        }
                    }
                    if (pageList != null && page != hit.Page) {
                        page = hit.Page;
                        if (pref.Remember) record.Page = page;
                        SyncNav(); UpdateStatus(); SaveSoon();
                    }
                    return;
                }
            } finally { suppressScroll--; }
        }

        double? HitPosition(SearchHit hit) {
            if (pageList != null) {
                var container = pageList.ContainerFromIndex(hit.Page);
                if (container == null || !container.IsArrangeValid || container.Bounds.Height <= 0) return null;
            }
            if (pdfLayers.TryGetValue(hit.Page, out var pdf))
                return pdf.IsArrangeValid ? pdf.TranslatePoint(pdf.CharacterRect(hit.Start).TopLeft, viewer)?.Y : null;
            SelectableTextBlock block = null;
            int at0 = hit.Start;
            List<TextPart> parts;
            if (hit.InHeading) headings.TryGetValue(hit.Page, out block);
            else if (bodies.TryGetValue(hit.Page, out parts)) {
                var part = parts.LastOrDefault(p => p.Start <= hit.Start) ?? parts.FirstOrDefault();
                if (part != null) { block = part.Block; at0 = part.ToBlock(hit.Start - part.Start); }
            }
            if (block == null || !block.IsArrangeValid || block.Bounds.Height <= 0 || block.TextLayout == null) return null;
            var rect = block.TextLayout.HitTestTextPosition(at0);
            return block.TranslatePoint(rect.TopLeft, viewer)?.Y;
        }
        internal bool CurrentMatchVisible {
            get {
                if (hitIndex < 0) return false;
                var y = HitPosition(hits[hitIndex]);
                return y >= 0 && y < viewer.Viewport.Height;
            }
        }
        public void SearchStatus() {
            if (searchCount == null || book == null) return;
            string query = searchBox.Text ?? "";
            searchCount.Text = query.Length == 0 ? "" : book.IsPdf && hits.Count == 0 && book.PdfTextRead.IsCompleted && !book.PdfHasText ? Text.L("PDF 无文字层", "No text in this PDF") : hits.Count == 0 ? Text.L("无结果", "No results")
                : (hitIndex < 0 ? "" : (hitIndex + 1) + " / ") + hits.Count  + (hitIndex < 0 ? Text.L(" 个结果", " results") : "");
            searchPrev.IsEnabled = searchNext.IsEnabled = hits.Count > 0;
        }
        void MarkAll() {
            foreach (var kv in bodies.ToList()) MarkBody(kv.Key, kv.Value);
            foreach (var kv in headings.ToList()) Mark(kv.Value, kv.Key, book.Pages[kv.Key].Heading, true);
            foreach (var kv in pdfLayers.ToList()) MarkPdf(kv.Key, kv.Value);
        }
        // The matches on page n, in its title or its body, by where they start in that text; the current one is true.
        List<KeyValuePair<int, bool>> MarksFor(int n, bool heading) {
            var mine = new List<KeyValuePair<int, bool>>();
            if (searchedQuery != null && searchedBook == book) {
                int first = hits.FirstOnPage(n);
                if (!heading && hits.Continuation(n) > 0)
                    mine.Add(new KeyValuePair<int, bool>(hits.Continuation(n) - searchedQuery.Length, first - 1 == hitIndex));
                for (int i = first; i < hits.FirstOnPage(n + 1); i++)
                    if (hits[i].InHeading == heading) mine.Add(new KeyValuePair<int, bool>(hits[i].Start, i == hitIndex));
            }
            return mine;
        }
        void Mark(SelectableTextBlock block, int n, string text, bool heading) { Paint(block, text, MarksFor(n, heading), heading); }
        // PDF pages on screen with their text layers, for marks and selection.
        readonly Dictionary<int, PdfTextLayer> pdfLayers = new Dictionary<int, PdfTextLayer>();
        void MarkPdf(int n, PdfTextLayer layer) { layer.SetMarks(MarksFor(n, false), searchedQuery == null ? 0 : searchedQuery.Length); }
        // Each paragraph block gets the matches that reach into it, counted from its own start.
        void MarkBody(int n, List<TextPart> parts) {
            var marks = MarksFor(n, false);
            int len = searchedQuery == null ? 0 : searchedQuery.Length;
            foreach (var part in parts) {
                var mine = marks.Where(m => m.Key < part.Start + part.Text.Length && m.Key + len > part.Start)
                    .Select(m => new KeyValuePair<int, bool>(m.Key - part.Start, m.Value)).ToList();
                if (part.Spans != null && Environment.GetEnvironmentVariable("WREAD_EXP_PLAIN") != "1") PaintRich(part, mine);
                else Paint(part.Block, part.Text, mine, false);
            }
        }
        // Marks the matches in one text block; the current match is darker.
        void Paint(SelectableTextBlock block, string text, List<KeyValuePair<int, bool>> mine, bool heading) {
            string fonts = block.Tag as string ?? Fonts.Body(pref);
            // One font for the whole text and nothing marked: plain text is quickest to lay out.
            if (mine.Count == 0 && FontRuns.Single(fonts) != null) {
                if (block.Inlines != null && block.Inlines.Count > 0) block.Inlines = null;
                if (block.Text != text) block.Text = text;
                return;
            }
            int len = searchedQuery == null ? 0 : searchedQuery.Length, pos = 0;
            var inlines = new InlineCollection();
            Action<int, int, IBrush> add = (from, count, mark) => FontRuns.Split(text, from, count, fonts, (s, l, family, weight) => {
                var run = new Run(text.Substring(s, l)) { FontFamily = family, Background = mark };
                // Headings keep the block's bold.
                if (weight != null && !heading) run.FontWeight = weight.Value;
                inlines.Add(run);
            });
            foreach (var m in mine.OrderBy(m => m.Key)) {
                if (m.Key > pos) add(pos, m.Key - pos, null);
                int start = Math.Max(pos, Math.Max(0, m.Key));
                int end = Math.Min(text.Length, m.Key + len);
                if (end > start) add(start, end - start, Faded(pal.Accent, m.Value ? .45 : .2));
                pos = Math.Max(pos, end);
            }
            if (pos < text.Length) add(pos, text.Length - pos, null);
            block.Text = null; block.Inlines = inlines;
        }
        // Text is also split into runs by font, so a block counts as marked only when a run has a highlight.
        public int MarkedBlocks { get { return bodies.Values.SelectMany(p => p.Select(x => x.Block)).Concat(headings.Values).Count(b => b.Inlines != null && b.Inlines.OfType<Run>().Any(r => r.Background != null)); } }

        // ---------- Eye-rest reminder ----------
        public static readonly TimeSpan RestEvery = TimeSpan.FromMinutes(30), RestSnooze = TimeSpan.FromMinutes(5);
        public static int RestSeconds = 20;
        bool restOpen;
        public bool RestOpen { get { return restOpen; } }
        public string RestStage { get; private set; }
        Grid restOverlay;
        Border restShade, restCard;
        StackPanel restIntro, restCountdown;
        TextBlock restMessage, restCount, restUnit, restTitle, restHint;
        Button restStart, restLater, restDone;
        Path restArc, restCheck;
        Ellipse restTrack;
        readonly DispatcherTimer restTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        readonly Stopwatch restWatch = new Stopwatch();

        Control BuildRest() {
            restOverlay = new Grid { IsVisible = false, Opacity = 0 };
            restOverlay.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = new CubicEaseOut() } };
            restShade = new Border { Opacity = .6 };
            restCard = new Border { Width = 380, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Padding = new Thickness(32, 30, 32, 26), BoxShadow = BoxShadows.Parse("0 8 34 0 #33000000") };
            var inner = new Grid();
            var close = Glyph(Icons.Close, () => CloseRest(true), "CloseEsc", 11);
            close.HorizontalAlignment = HorizontalAlignment.Right; close.VerticalAlignment = VerticalAlignment.Top; close.Margin = new Thickness(0, -16, -20, 0);
            inner.Children.Add(close);

            restIntro = new StackPanel();
            var badge = new Grid { Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Center };
            var disc = new Ellipse(); var ring = new Ellipse { Margin = new Thickness(10), StrokeThickness = 1, Opacity = .18 };
            var eye = new Canvas { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var lid = new Path { Data = Geometry.Parse("M7,19 Q22,33 37,19"), StrokeThickness = 3.2, StrokeLineCap = PenLineCap.Round };
            var lashes = new Path { Data = Geometry.Parse("M12.5,24.5 L9.5,29.5 M22,27.8 L22,33.6 M31.5,24.5 L34.5,29.5"), StrokeThickness = 2.4, StrokeLineCap = PenLineCap.Round };
            var spark = new Path { Data = Geometry.Parse("M30,6 l1.1,2.9 2.9,1.1 -2.9,1.1 -1.1,2.9 -1.1,-2.9 -2.9,-1.1 2.9,-1.1 Z"), Opacity = .55 };
            eye.Children.Add(lid); eye.Children.Add(lashes); eye.Children.Add(spark);
            badge.Children.Add(disc); badge.Children.Add(ring); badge.Children.Add(eye);
            relabel.Add(() => { disc.Fill = B(pal.Tint); ring.Stroke = B(pal.Accent); lid.Stroke = lashes.Stroke = B(pal.Accent); spark.Fill = B(pal.Accent); });
            restIntro.Children.Add(badge);
            var title = Label("RestTitle", 21); title.FontWeight = FontWeight.SemiBold; title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new Thickness(0, 20, 0, 8);
            restIntro.Children.Add(title);
            restMessage = Plain("", 13, true); restMessage.HorizontalAlignment = HorizontalAlignment.Center; restMessage.TextAlignment = TextAlignment.Center;
            restIntro.Children.Add(restMessage);
            var advice = Label("RestAdvice", 13, true); advice.HorizontalAlignment = HorizontalAlignment.Center; advice.TextAlignment = TextAlignment.Center; advice.TextWrapping = TextWrapping.Wrap; advice.Margin = new Thickness(0, 4, 0, 0);
            restIntro.Children.Add(advice);
            var buttons = new UniformGrid { Columns = 2, Margin = new Thickness(0, 24, 0, 0) };
            restLater = Flat(Label("RestLater"), SnoozeRest); restLater.Margin = new Thickness(0, 0, 5, 0); restLater.Padding = new Thickness(10, 9);
            restStart = Flat("", StartRest); restStart.Margin = new Thickness(5, 0, 0, 0); restStart.Padding = new Thickness(10, 9); restStart.FontWeight = FontWeight.SemiBold;
            restLater.HorizontalAlignment = restStart.HorizontalAlignment = HorizontalAlignment.Stretch;
            buttons.Children.Add(restLater); buttons.Children.Add(restStart);
            restIntro.Children.Add(buttons);
            inner.Children.Add(restIntro);

            restCountdown = new StackPanel { IsVisible = false };
            var dial = new Grid { Width = 132, Height = 132, HorizontalAlignment = HorizontalAlignment.Center };
            restTrack = new Ellipse { StrokeThickness = 5, Margin = new Thickness(3) };
            restArc = new Path { StrokeThickness = 5, StrokeLineCap = PenLineCap.Round };
            restCheck = new Path { Data = Geometry.Parse("M0,12 L9,21 L27,2"), StrokeThickness = 4.5, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
            var numbers = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            restCount = new TextBlock { FontSize = 42, FontWeight = FontWeight.Light, HorizontalAlignment = HorizontalAlignment.Center };
            restUnit = Label("Seconds", 12, true); restUnit.HorizontalAlignment = HorizontalAlignment.Center;
            numbers.Children.Add(restCount); numbers.Children.Add(restUnit);
            dial.Children.Add(restTrack); dial.Children.Add(restArc); dial.Children.Add(restCheck); dial.Children.Add(numbers);
            restCountdown.Children.Add(dial);
            restTitle = Plain("", 19); restTitle.FontWeight = FontWeight.SemiBold; restTitle.HorizontalAlignment = HorizontalAlignment.Center; restTitle.Margin = new Thickness(0, 20, 0, 6);
            restHint = Plain("", 13, true); restHint.HorizontalAlignment = HorizontalAlignment.Center; restHint.TextAlignment = TextAlignment.Center;
            restDone = Flat("", () => CloseRest(true)); restDone.Margin = new Thickness(0, 22, 0, 0); restDone.Padding = new Thickness(10, 9); restDone.HorizontalAlignment = HorizontalAlignment.Stretch;
            restCountdown.Children.Add(restTitle); restCountdown.Children.Add(restHint); restCountdown.Children.Add(restDone);
            inner.Children.Add(restCountdown);

            restCard.Child = inner;
            restOverlay.Children.Add(restShade); restOverlay.Children.Add(restCard);
            restTimer.Tick += delegate { TickRest(); };
            return restOverlay;
        }
        void RestStyle() {
            if (restCard == null) return;
            restShade.Background = B(pal.Desk);
            restCard.Background = B(pal.Surface); restCard.BorderBrush = B(pal.Line);
            restTrack.Stroke = B(pal.Line); restArc.Stroke = restCheck.Stroke = B(pal.Accent);
            restCount.Foreground = B(pal.Ink);
            restStart.Background = B(pal.Accent); restStart.Foreground = B(pal.Surface); restStart.Content = Text.L("开始休息 " + RestSeconds + " 秒", "Rest for " + RestSeconds + " s");
            restLater.BorderBrush = B(pal.Line);
            if (RestStage != null) SetRestStage(RestStage);
            if (restOpen) RestMessage();
        }
        void RestMessage() {
            int minutes = Math.Max(1, (int)Math.Round(Timer.SinceBreak.TotalMinutes));
            restMessage.Text = Text.L("你已经连续阅读了 " + minutes + " 分钟。", "You have been reading for " + minutes + " minutes.");
        }
        public void ShowRest() {
            if (restOpen) return;
            restOpen = true; UpdateTimer();
            RestMessage();
            SetRestStage("intro");
            RestStyle();
            restOverlay.IsVisible = true;
            viewer.Effect = new BlurEffect { Radius = 7 };
            Dispatcher.UIThread.Post(() => restOverlay.Opacity = 1, DispatcherPriority.Render);
            restStart.Focus();
        }
        void SetRestStage(string stage) {
            RestStage = stage;
            bool done = stage == "done";
            restIntro.IsVisible = stage == "intro";
            restCountdown.IsVisible = stage != "intro";
            restTitle.Text = done ? Text.L("休息好了", "All rested") : Text.L("看向远处", "Look into the distance");
            restHint.Text = done ? Text.L("眼睛放松了，继续阅读吧。", "Your eyes have had a break. Back to reading.") : Text.L("放松肩膀，慢慢眨眨眼。", "Relax your shoulders and blink slowly.");
            restDone.Content = done ? Text.L("继续阅读", "Keep reading") : Text.L("跳过", "Skip");
            restDone.Background = done ? B(pal.Accent) : Brushes.Transparent;
            restDone.Foreground = done ? B(pal.Surface) : B(pal.Ink);
            restDone.BorderBrush = B(pal.Line);
            restUnit.IsVisible = !done; restCount.IsVisible = !done; restCheck.IsVisible = done;
        }
        public void StartRest() { SetRestStage("countdown"); restWatch.Restart(); restTimer.Start(); TickRest(); restDone.Focus(); }
        void TickRest() {
            double left = RestSeconds - restWatch.Elapsed.TotalSeconds;
            if (left <= 0) { restTimer.Stop(); Timer.SinceBreak = TimeSpan.Zero; SetRestStage("done"); DrawArc(1); restDone.Focus(); return; }
            restCount.Text = ((int)Math.Ceiling(left)).ToString();
            DrawArc(left / RestSeconds);
        }
        // The ring empties clockwise from the top as the rest runs down.
        void DrawArc(double fraction) {
            const double c = 66, r = 60.5;
            if (fraction >= .9999) { restArc.Data = new EllipseGeometry(new Rect(c - r, c - r, 2 * r, 2 * r)); return; }
            double angle = 2 * Math.PI * fraction;
            var g = new StreamGeometry();
            using (var ctx = g.Open()) {
                ctx.BeginFigure(new Point(c, c - r), false);
                ctx.ArcTo(new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle)), new Size(r, r), 0, fraction > .5, SweepDirection.Clockwise);
                ctx.EndFigure(false);
            }
            restArc.Data = g;
        }
        public void SnoozeRest() { Timer.SinceBreak = RestEvery - RestSnooze; CloseRest(false); }
        // Off-screen captures (RenderTargetBitmap) apply the screen scale twice inside a card with a shadow,
        // and mishandle the blur, so screenshots turn both off for a moment. The window itself is unaffected.
        public void BlurBehindRest(bool on) {
            viewer.Effect = on && restOpen ? new BlurEffect { Radius = 7 } : null;
            restCard.BoxShadow = on ? BoxShadows.Parse("0 8 34 0 #33000000") : default(BoxShadows);
        }
        public void CloseRest(bool rested) {
            if (!restOpen) return;
            restTimer.Stop();
            if (rested) Timer.SinceBreak = TimeSpan.Zero;
            restOpen = false; UpdateTimer();
            restOverlay.Opacity = 0;
            viewer.Effect = null;
            DispatcherTimer.RunOnce(() => { if (!restOpen) restOverlay.IsVisible = false; }, TimeSpan.FromMilliseconds(240));
        }
    }
}
