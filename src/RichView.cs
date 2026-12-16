using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WRead {
    // How formatted pages look: the reader's font and spacing, and the theme's colours.
    public sealed class RichStyle {
        public FontFamily Font, Mono;
        public double Size, LineHeight, Column, ParagraphGap;
        // Device pixels per layout unit (1 on a 100% display, 2 on a 200% one), so pictures are decoded no larger than shown.
        public double Pixels = 1;
        public Brush Ink, Muted, Accent, Well, Line;
        public bool Night;
    }

    // Where each paragraph of a page's plain text sits in its FlowDocument: the runs holding its text,
    // with their start within the paragraph. Formulas and line breaks take text positions but have no run.
    public sealed class RichPageMap {
        // Length of the page's plain text (RichText.Plain).
        public int Length;
        public readonly List<int> Starts = new List<int>();
        public readonly List<List<KeyValuePair<Run, int>>> Runs = new List<List<KeyValuePair<Run, int>>>();
        public readonly List<TextElement> Elements = new List<TextElement>();
    }

    // A formatted page body: selectable, copyable, with clickable web links.
    public sealed class RichPage : RichTextBox {
        public RichPageMap Map;
        public RichPage() {
            var template = new ControlTemplate(typeof(RichTextBox));
            var host = new FrameworkElementFactory(typeof(Border), "PART_ContentHost");
            template.VisualTree = host;
            Template = template;
        }
        // The part of the page that draws the text, which character rectangles are relative to.
        public Visual TextSurface {
            get {
                var host = GetTemplateChild("PART_ContentHost") as Border;
                return host != null && host.Child != null ? (Visual)host.Child : this;
            }
        }
    }

    public static class RichView {
        // Draws a formula; set by the math renderer (MathView.cs).
        public static Func<string, bool, RichStyle, FrameworkElement> Formula;

        static bool Cjk(IEnumerable<RichBlock> blocks) {
            int cjk = 0, letters = 0;
            foreach (var b in blocks) foreach (char c in b.Text) {
                if (BlockWriter.Wide(c)) cjk++; else if (char.IsLetter(c)) letters++;
                if (cjk + letters > 600) break;
            }
            return cjk > letters;
        }

        public static RichPage Build(IList<RichBlock> blocks, RichStyle st) {
            var page = new RichPage {
                IsReadOnly = true, IsReadOnlyCaretVisible = false, IsDocumentEnabled = true, IsUndoEnabled = false,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                FocusVisualStyle = null, Cursor = Cursors.IBeam, SelectionBrush = st.Accent, SelectionOpacity = .3,
                Foreground = st.Ink, AcceptsTab = false
            };
            bool cjk = Cjk(blocks);
            var doc = new FlowDocument {
                PagePadding = new Thickness(0), FontFamily = st.Font, FontSize = st.Size, Foreground = st.Ink,
                LineHeight = st.Size * st.LineHeight, LineStackingStrategy = LineStackingStrategy.MaxHeight,
                TextAlignment = cjk ? TextAlignment.Justify : TextAlignment.Left, IsOptimalParagraphEnabled = true,
                IsHyphenationEnabled = !cjk
            };
            doc.Language = System.Windows.Markup.XmlLanguage.GetLanguage(cjk ? "zh-cn" : "en-us");
            var map = new RichPageMap();
            var builder = new Builder(st, map, cjk, doc);
            foreach (var b in blocks) builder.Add(b);
            map.Length = Math.Max(0, builder.Offset - 1);
            page.Document = doc;
            page.Map = map;
            return page;
        }

        sealed class Builder {
            readonly RichStyle st;
            readonly RichPageMap map;
            readonly bool cjk;
            readonly FlowDocument doc;
            int offset;
            readonly List<KeyValuePair<int, List>> lists = new List<KeyValuePair<int, List>>();
            public Builder(RichStyle style, RichPageMap m, bool chinese, FlowDocument d) { st = style; map = m; cjk = chinese; doc = d; }
            // Plain-text position after the last paragraph, counting the line break that would follow it.
            public int Offset { get { return offset; } }

            void Blocks(Block b) { doc.Blocks.Add(b); }

            // Starts a paragraph of the page's plain text, which the search map follows.
            Paragraph Text(List<RichInline> inlines, Paragraph p) {
                map.Starts.Add(offset);
                var runs = new List<KeyValuePair<Run, int>>();
                map.Runs.Add(runs); map.Elements.Add(p);
                int local = 0;
                Fill(p.Inlines, inlines, runs, ref local);
                offset += local + 1;
                return p;
            }
            void Fill(InlineCollection target, List<RichInline> inlines, List<KeyValuePair<Run, int>> runs, ref int local) {
                foreach (var i in inlines) {
                    if ((i.Style & InlineStyle.Math) != 0) {
                        target.Add(InlineFormula(i.Text));
                        local += i.Text.Length;
                        continue;
                    }
                    InlineCollection into = target;
                    Hyperlink link = null;
                    if (!string.IsNullOrEmpty(i.Link)) {
                        link = new Hyperlink { Foreground = st.Accent, TextDecorations = null, Cursor = Cursors.Hand, ToolTip = i.Link };
                        Uri uri;
                        if (Uri.TryCreate(i.Link, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https" || uri.Scheme == "mailto")) {
                            link.NavigateUri = uri;
                            // Only web and mail links open, in the default browser or mail app.
                            link.RequestNavigate += (s, e) => { try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception) { } e.Handled = true; };
                        }
                        target.Add(link);
                        into = link.Inlines;
                    }
                    string[] lines = i.Text.Split('\n');
                    for (int k = 0; k < lines.Length; k++) {
                        if (k > 0) { into.Add(new LineBreak()); local++; }
                        if (lines[k].Length == 0) continue;
                        var run = new Run(lines[k]);
                        Style(run, i.Style);
                        into.Add(run);
                        runs.Add(new KeyValuePair<Run, int>(run, local));
                        local += lines[k].Length;
                    }
                }
            }
            void Style(Run r, InlineStyle s) {
                if ((s & InlineStyle.Bold) != 0) r.FontWeight = FontWeights.Bold;
                if ((s & InlineStyle.Italic) != 0) r.FontStyle = FontStyles.Italic;
                var deco = new TextDecorationCollection();
                if ((s & InlineStyle.Underline) != 0) deco.Add(TextDecorations.Underline);
                if ((s & InlineStyle.Strike) != 0) deco.Add(TextDecorations.Strikethrough);
                if (deco.Count > 0) r.TextDecorations = deco;
                if ((s & InlineStyle.Code) != 0) { r.FontFamily = st.Mono; r.FontSize = st.Size * .86; r.Background = st.Well; }
                if ((s & InlineStyle.Super) != 0) { r.BaselineAlignment = BaselineAlignment.Superscript; r.FontSize = st.Size * .7; }
                if ((s & InlineStyle.Sub) != 0) { r.BaselineAlignment = BaselineAlignment.Subscript; r.FontSize = st.Size * .7; }
                if ((s & InlineStyle.Small) != 0) r.FontSize = st.Size * .85;
            }
            Inline InlineFormula(string tex) {
                var view = Formula == null ? null : Formula(tex, false, st);
                if (view == null) {
                    var run = new Run(tex) { FontFamily = st.Mono, FontSize = st.Size * .86, Foreground = st.Muted };
                    return run;
                }
                return new InlineUIContainer(view) { BaselineAlignment = BaselineAlignment.Baseline };
            }
            // A block with no text of its own (picture, rule) still ends any list.
            void Plain(Block b) { lists.Clear(); Blocks(b); }

            public void Add(RichBlock b) {
                double s = st.Size;
                switch (b.Kind) {
                    case BlockKind.Paragraph: {
                        string text = b.Text;
                        bool indented = text.StartsWith("\u3000") || text.StartsWith("\u00A0");
                        var p = new Paragraph { Margin = new Thickness(0, 0, 0, st.ParagraphGap > 0 ? st.ParagraphGap : cjk ? s * .4 : s * .8) };
                        if (b.Centered) { p.TextAlignment = TextAlignment.Center; }
                        else if (cjk && !indented && !b.Continued) p.TextIndent = s * 2;
                        Plain(Text(b.Inlines, p));
                        return;
                    }
                    case BlockKind.Heading: {
                        double[] scale = { 1.32, 1.32, 1.16, 1.06, 1.0 };
                        double size = s * scale[Math.Max(0, Math.Min(4, b.Level))];
                        var p = new Paragraph { FontSize = size, FontWeight = FontWeights.Bold, Margin = new Thickness(0, s * 1.1, 0, s * .55), LineHeight = size * 1.4, TextAlignment = b.Centered ? TextAlignment.Center : TextAlignment.Left };
                        if (b.Level >= 4) p.Foreground = st.Muted;
                        Plain(Text(b.Inlines, p));
                        return;
                    }
                    case BlockKind.Quote: {
                        var p = new Paragraph {
                            Margin = new Thickness(s * .2 + b.Level * s * 1.2, 0, 0, s * .7), Padding = new Thickness(s * .9, s * .15, 0, s * .15),
                            BorderBrush = Faded(st.Accent, .45), BorderThickness = new Thickness(3, 0, 0, 0), Foreground = st.Muted, TextAlignment = TextAlignment.Left
                        };
                        Plain(Text(b.Inlines, p));
                        return;
                    }
                    case BlockKind.Code: {
                        var p = new Paragraph {
                            FontFamily = st.Mono, FontSize = s * .82, LineHeight = s * .82 * 1.55, Background = st.Well, Padding = new Thickness(s * .8, s * .6, s * .8, s * .6),
                            Margin = new Thickness(0, s * .2, 0, s * .8), TextAlignment = TextAlignment.Left, BorderBrush = st.Line, BorderThickness = new Thickness(1)
                        };
                        Plain(Text(b.Inlines, p));
                        return;
                    }
                    case BlockKind.Caption: case BlockKind.Note: {
                        bool note = b.Kind == BlockKind.Note;
                        var p = new Paragraph { FontSize = s * (note ? .8 : .86), Foreground = st.Muted, TextAlignment = note ? TextAlignment.Left : TextAlignment.Center, LineHeight = s * .86 * 1.6,
                            Margin = new Thickness(0, note ? s * .2 : 0, 0, s * (note ? .3 : .9)) };
                        Plain(Text(b.Inlines, p));
                        return;
                    }
                    case BlockKind.Item: Item(b); return;
                    case BlockKind.Rule: {
                        var line = new Border { Height = 1, Width = Math.Max(40, st.Column * .3), Background = st.Line, HorizontalAlignment = HorizontalAlignment.Center };
                        Plain(new BlockUIContainer(line) { Margin = new Thickness(0, s * .9, 0, s * 1.1) });
                        return;
                    }
                    case BlockKind.Image: Plain(Picture(b.Image)); return;
                    case BlockKind.Math: Plain(DisplayFormula(b)); return;
                    case BlockKind.Table: Plain(Table(b)); return;
                }
            }

            void Item(RichBlock b) {
                // Lists nest by level; a list continues while items follow one another.
                while (lists.Count > 0 && lists[lists.Count - 1].Key > b.Level) lists.RemoveAt(lists.Count - 1);
                List list = lists.Count > 0 && lists[lists.Count - 1].Key == b.Level ? lists[lists.Count - 1].Value : null;
                TextMarkerStyle marker = b.Ordered ? TextMarkerStyle.Decimal : b.Level == 0 ? TextMarkerStyle.Disc : b.Level == 1 ? TextMarkerStyle.Circle : TextMarkerStyle.Square;
                if (list != null && !b.Continued && list.MarkerStyle != marker) { lists.RemoveAt(lists.Count - 1); list = null; }
                double s = st.Size;
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, s * .3), TextAlignment = TextAlignment.Left };
                if (list == null) {
                    list = new List { MarkerStyle = marker, Margin = new Thickness(0, 0, 0, s * .6), Padding = new Thickness(s * 1.6, 0, 0, 0), MarkerOffset = s * .5 };
                    if (b.Ordered && b.Number > 1) list.StartIndex = b.Number;
                    var parent = lists.Count > 0 ? lists[lists.Count - 1].Value : null;
                    if (parent != null && parent.ListItems.Count > 0) { list.Margin = new Thickness(0, 0, 0, s * .3); parent.ListItems.LastListItem.Blocks.Add(list); }
                    else { lists.Clear(); Blocks(list); }
                    lists.Add(new KeyValuePair<int, List>(b.Level, list));
                }
                Text(b.Inlines, p);
                if (b.Continued && list.ListItems.Count > 0) list.ListItems.LastListItem.Blocks.Add(p);
                else list.ListItems.Add(new ListItem(p));
            }

            Block Picture(RichImage image) {
                double s = st.Size;
                int decode = (int)Math.Min(1600, st.Column * Math.Max(1, st.Pixels) * 1.25);
                BitmapSource bitmap = image == null ? null : Decoded(image, decode);
                if (bitmap == null) {
                    string alt = image == null || string.IsNullOrEmpty(image.Alt) ? Lang.L("图片", "Picture") : image.Alt;
                    var p = new Paragraph(new Run("[" + alt + "]")) { Foreground = st.Muted, FontStyle = FontStyles.Italic, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, s * .8) };
                    return p;
                }
                // Pictures are decoded at no more than twice the column width; one that was cut down fills the column.
                double natural = bitmap.PixelWidth >= decode - 1 ? st.Column : bitmap.PixelWidth * 96.0 / Math.Max(1, bitmap.DpiX > 1 ? bitmap.DpiX : 96);
                double width = image.Width > 0 ? image.Width : natural;
                if (image.Fraction > 0) width = st.Column * Math.Min(1, image.Fraction);
                var view = new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Width = Math.Min(st.Column, Math.Max(16, width)),
                    HorizontalAlignment = HorizontalAlignment.Center, SnapsToDevicePixels = true };
                RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
                if (st.Night) view.Opacity = .86;
                if (!string.IsNullOrEmpty(image.Alt)) view.ToolTip = image.Alt;
                return new BlockUIContainer(view) { Margin = new Thickness(0, s * .4, 0, s * .8) };
            }

            Block DisplayFormula(RichBlock b) {
                double s = st.Size;
                map.Starts.Add(offset);
                map.Runs.Add(new List<KeyValuePair<Run, int>>());
                offset += b.Text.Length + 1;
                var view = Formula == null ? null : Formula(b.Text, true, st);
                Block block;
                if (view == null) {
                    var p = new Paragraph(new Run(b.Text)) { FontFamily = st.Mono, FontSize = s * .86, Foreground = st.Muted, TextAlignment = TextAlignment.Center };
                    block = p;
                } else {
                    var grid = new Grid();
                    var fit = new Viewbox { Child = view, StretchDirection = StretchDirection.DownOnly, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = st.Column - (b.Tag != null ? s * 3 : 0) };
                    grid.Children.Add(fit);
                    if (b.Tag != null) {
                        // One number per row of an aligned block, spread over its height; rows without a number keep their place.
                        var tags = b.Tag.Split('\n');
                        var column = new System.Windows.Controls.Primitives.UniformGrid { Rows = tags.Length, Columns = 1, HorizontalAlignment = HorizontalAlignment.Right };
                        foreach (string t in tags) column.Children.Add(new TextBlock { Text = t, FontFamily = st.Font, FontSize = s, Foreground = st.Ink, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
                        grid.Children.Add(column);
                    }
                    block = new BlockUIContainer(grid);
                }
                block.Margin = new Thickness(0, s * .5, 0, s * .9);
                map.Elements.Add(block);
                return block;
            }

            Block Table(RichBlock b) {
                double s = st.Size;
                int columns = b.Rows.Max(r => r.Count);
                var table = new Table { CellSpacing = 0, FontSize = s * .9, LineHeight = s * .9 * 1.5, Margin = new Thickness(0, s * .3, 0, s * .9), BorderBrush = st.Line, BorderThickness = new Thickness(0, 1, 0, 1) };
                for (int c = 0; c < columns; c++) table.Columns.Add(new TableColumn());
                var group = new TableRowGroup();
                table.RowGroups.Add(group);
                for (int r = 0; r < b.Rows.Count; r++) {
                    bool header = r == 0 && b.HeaderRow;
                    var row = new TableRow();
                    if (header) row.Background = st.Well;
                    foreach (var cell in b.Rows[r]) {
                        var p = new Paragraph { TextAlignment = TextAlignment.Left, Margin = new Thickness(0) };
                        if (header) p.FontWeight = FontWeights.SemiBold;
                        Text(cell, p);
                        row.Cells.Add(new TableCell(p) { Padding = new Thickness(s * .5, s * .3, s * .5, s * .3), BorderBrush = st.Line, BorderThickness = new Thickness(0, 0, 0, r + 1 < b.Rows.Count ? 1 : 0) });
                    }
                    for (int c = b.Rows[r].Count; c < columns; c++) row.Cells.Add(new TableCell(new Paragraph()));
                    group.Rows.Add(row);
                }
                return table;
            }
        }

        static Brush Faded(Brush b, double opacity) { var c = b.CloneCurrentValue(); c.Opacity = opacity; c.Freeze(); return c; }

        // The last pictures decoded, so scrolling back and forth does not decode them again.
        // Kept small: a decoded picture at reading size takes a few megabytes, and WPF keeps a second copy for drawing.
        const int CachedPictures = 6;
        static readonly LinkedList<KeyValuePair<RichImage, BitmapSource>> decoded = new LinkedList<KeyValuePair<RichImage, BitmapSource>>();
        static BitmapSource Decoded(RichImage image, int maxWidth) {
            for (var node = decoded.First; node != null; node = node.Next)
                if (node.Value.Key == image && node.Value.Value.PixelWidth <= maxWidth + 1) { decoded.Remove(node); decoded.AddFirst(node); return node.Value.Value; }
            byte[] bytes = image.Bytes;
            if (bytes == null) return null;
            BitmapSource result;
            try {
                // Read the size first, so small pictures are not enlarged and large ones are decoded small.
                var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (frame.PixelWidth > maxWidth) bitmap.DecodePixelWidth = maxWidth;
                bitmap.StreamSource = new MemoryStream(bytes);
                bitmap.EndInit();
                bitmap.Freeze();
                result = bitmap;
            } catch (Exception) { return null; }
            decoded.AddFirst(new KeyValuePair<RichImage, BitmapSource>(image, result));
            while (decoded.Count > CachedPictures) decoded.RemoveLast();
            return result;
        }
        // Forgets decoded pictures, for example when the book is closed.
        public static void ForgetPictures() { decoded.Clear(); }

        // ---------- Positions in the page's plain text, for selecting across pages ----------
        public static int Length(RichPage page) { return page.Map == null ? 0 : page.Map.Length; }
        // The plain-text offset of a position in the page. Runs are in reading order, so the first run after the
        // position ends the search; a position between runs (in a formula or between paragraphs) takes the end of the one before.
        public static int Offset(RichPage page, TextPointer at) {
            var map = page.Map;
            if (map == null || at == null) return 0;
            int before = 0;
            for (int p = 0; p < map.Runs.Count; p++)
                foreach (var pair in map.Runs[p]) {
                    var run = pair.Key;
                    if (run.ContentStart.CompareTo(at) > 0) return before;
                    int start = map.Starts[p] + pair.Value;
                    if (run.ContentEnd.CompareTo(at) >= 0) return start + Math.Max(0, Math.Min(run.Text.Length, run.ContentStart.GetOffsetToPosition(at)));
                    before = start + run.Text.Length;
                }
            return before;
        }
        // The plain-text offset nearest a point in the page's coordinates.
        public static int OffsetAt(RichPage page, Point p) { return Offset(page, page.GetPositionFromPoint(p, true)); }
        // Rectangles of characters from to to, which may cover several paragraphs, relative to the page box.
        public static List<Rect> RangeRects(RichPage page, int from, int to) {
            var rects = new List<Rect>();
            var map = page.Map;
            if (map == null) return rects;
            for (int p = 0; p < map.Starts.Count; p++) {
                int start = map.Starts[p], end = p + 1 < map.Starts.Count ? map.Starts[p + 1] - 1 : map.Length;
                int s = Math.Max(from, start), e = Math.Min(to, end);
                if (e > s) rects.AddRange(Rects(page, s, e - s));
                if (start >= to) break;
            }
            return rects;
        }

        // ---------- Search marks ----------
        // Rectangles of characters start to end of the page's plain text, relative to the page box.
        public static List<Rect> Rects(RichPage page, int start, int length) {
            var rects = new List<Rect>();
            var map = page.Map;
            if (map == null || map.Starts.Count == 0) return rects;
            int p = map.Starts.BinarySearch(start);
            if (p < 0) p = ~p - 1;
            if (p < 0) return rects;
            int local = start - map.Starts[p];
            GeneralTransform toPage = null;
            try { toPage = page.TextSurface.TransformToAncestor(page); } catch (InvalidOperationException) { }
            foreach (var pair in map.Runs[p]) {
                var run = pair.Key;
                int from = Math.Max(local, pair.Value), to = Math.Min(local + length, pair.Value + run.Text.Length);
                if (to <= from) continue;
                for (int k = from; k < to; k++) {
                    var at = run.ContentStart.GetPositionAtOffset(k - pair.Value);
                    var next = at == null ? null : at.GetPositionAtOffset(1);
                    if (at == null || next == null) continue;
                    Rect lead = at.GetCharacterRect(LogicalDirection.Forward), trail = next.GetCharacterRect(LogicalDirection.Backward);
                    if (lead.IsEmpty) continue;
                    double right = Math.Abs(trail.Top - lead.Top) < 1 ? trail.Left : lead.Left + run.FontSize * .6;
                    var r = new Rect(lead.Left, lead.Top, Math.Max(1, right - lead.Left), lead.Height);
                    if (toPage != null) r = toPage.TransformBounds(r);
                    // Characters on one line join into one mark.
                    if (rects.Count > 0 && Math.Abs(rects[rects.Count - 1].Top - r.Top) < 1 && Math.Abs(rects[rects.Count - 1].Right - r.Left) < 2)
                        rects[rects.Count - 1] = Rect.Union(rects[rects.Count - 1], r);
                    else rects.Add(r);
                }
            }
            // A match inside a formula has no characters on the page: point at the formula instead.
            if (rects.Count == 0 && p < map.Elements.Count) {
                var element = map.Elements[p];
                var r = element.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                if (!r.IsEmpty) { if (toPage != null) r = toPage.TransformBounds(r); rects.Add(new Rect(r.Left, r.Top, Math.Max(4, page.ActualWidth * .1), Math.Max(r.Height, 8))); }
            }
            return rects;
        }
    }

    // Paints search matches over a formatted page, as MatchMarks does over plain text.
    public sealed class RectMarks : System.Windows.Documents.Adorner {
        readonly Brush others, current;
        readonly Pen outline;
        public List<Rect> All = new List<Rect>(), Current = new List<Rect>();
        RectMarks(UIElement adorned, Brush accent) : base(adorned) {
            IsHitTestVisible = false;
            var o = accent.CloneCurrentValue(); o.Opacity = .2; o.Freeze(); others = o;
            var c = accent.CloneCurrentValue(); c.Opacity = .45; c.Freeze(); current = c;
            outline = new Pen(accent, 1.2); outline.Freeze();
        }
        public static RectMarks Of(UIElement element) {
            var layer = AdornerLayer.GetAdornerLayer(element);
            var existing = layer == null ? null : layer.GetAdorners(element);
            return existing == null ? null : existing.OfType<RectMarks>().FirstOrDefault();
        }
        public static void Set(UIElement element, List<Rect> all, List<Rect> now, Brush accent) {
            var layer = AdornerLayer.GetAdornerLayer(element);
            if (layer == null) return;
            var marks = Of(element);
            if (all.Count == 0 && now.Count == 0) { if (marks != null) layer.Remove(marks); return; }
            if (marks == null) { marks = new RectMarks(element, accent); layer.Add(marks); }
            marks.All = all; marks.Current = now; marks.InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc) {
            foreach (var r in All) { var g = r; g.Inflate(1.5, 0); dc.DrawRoundedRectangle(others, null, g, 2, 2); }
            foreach (var r in Current) { var g = r; g.Inflate(1.5, 0); dc.DrawRoundedRectangle(current, outline, g, 2, 2); }
        }
    }

    // Paints a formatted page's part of a selection that runs across pages (PageSelection).
    public sealed class RichSelectionMarks : System.Windows.Documents.Adorner {
        readonly Brush fill;
        List<Rect> rects = new List<Rect>();
        public int Start { get; private set; }
        public int End { get; private set; }
        RichSelectionMarks(UIElement adorned, Brush accent) : base(adorned) {
            IsHitTestVisible = false;
            var b = accent.CloneCurrentValue(); b.Opacity = .3; b.Freeze(); fill = b;
        }
        public static RichSelectionMarks Of(UIElement element) {
            var layer = AdornerLayer.GetAdornerLayer(element);
            var existing = layer == null ? null : layer.GetAdorners(element);
            return existing == null ? null : existing.OfType<RichSelectionMarks>().FirstOrDefault();
        }
        // Shows characters start to end of the page's plain text as selected, or removes the marks when the range is empty.
        public static void Set(RichPage page, int start, int end, Brush accent) {
            var layer = AdornerLayer.GetAdornerLayer(page);
            if (layer == null) return;
            var marks = Of(page);
            if (end <= start) { if (marks != null) layer.Remove(marks); return; }
            if (marks == null) { marks = new RichSelectionMarks(page, accent); layer.Add(marks); }
            else if (marks.Start == start && marks.End == end) return;
            marks.Start = start; marks.End = end;
            marks.rects = RichView.RangeRects(page, start, end);
            marks.InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc) {
            foreach (var r in rects) dc.DrawRectangle(fill, null, r);
        }
    }
}
