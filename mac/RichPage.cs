using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace WRead {
    // Formatted pages (Markdown, Word, EPUB, LaTeX…) laid out as in the Windows app (src/RichView.cs): headings,
    // quotes, code, lists, rules, pictures, tables and formulas. Every paragraph and table cell is a text block of its
    // own, placed in the page's text as RichText.Plain gives it, so search, selection and copying work as for TXT.
    public partial class MainWindow {
        static readonly double[] HeadingScale = { 1.55, 1.32, 1.16, 1.06, 1.0 };

        Control RichBody(LeafPage leaf, string fonts, List<TextPart> parts) {
            double s = pref.FontSize;
            var column = new StackPanel();
            int offset = 0;
            TextPart Text(List<RichInline> spans, BlockKind kind, int level, bool centered) {
                var block = Block("", kind == BlockKind.Heading ? s * HeadingScale[Math.Max(0, Math.Min(4, level))] : kind == BlockKind.Caption || kind == BlockKind.Note ? s * .86 : s,
                    kind == BlockKind.Code ? Fonts.Mono : fonts);
                block.LineHeight = (kind == BlockKind.Heading ? block.FontSize * 1.35 : block.FontSize * pref.LineHeight);
                if (kind == BlockKind.Heading) block.FontWeight = FontWeight.Bold;
                if (kind == BlockKind.Quote || kind == BlockKind.Caption || kind == BlockKind.Note || (kind == BlockKind.Heading && level >= 4)) block.Foreground = B(pal.Muted);
                if (centered || kind == BlockKind.Caption) block.TextAlignment = TextAlignment.Center;
                if (kind == BlockKind.Code) block.TextWrapping = TextWrapping.Wrap;
                var part = new TextPart { Block = block, Start = offset, Text = RichBlock.Join(spans), Spans = spans, Kind = kind };
                offset += part.Text.Length + 1;
                parts.Add(part);
                return part;
            }
            double gap = s * .55 + pref.ParagraphGap;
            foreach (var b in leaf.Blocks) {
                switch (b.Kind) {
                    case BlockKind.Heading: {
                        var t = Text(b.Inlines, b.Kind, b.Level, b.Centered).Block;
                        t.Margin = new Thickness(0, s * .5, 0, s * .45);
                        column.Children.Add(t);
                        break;
                    }
                    case BlockKind.Quote: {
                        var t = Text(b.Inlines, b.Kind, b.Level, false).Block;
                        column.Children.Add(new Border {
                            Child = t, BorderBrush = B(pal.Line), BorderThickness = new Thickness(3, 0, 0, 0),
                            Padding = new Thickness(s * .9, s * .15, 0, s * .15), Margin = new Thickness(s * .2 + b.Level * s * 1.2, 0, 0, gap)
                        });
                        break;
                    }
                    case BlockKind.Code: {
                        var t = Text(b.Inlines, b.Kind, 0, false).Block;
                        column.Children.Add(new Border { Child = t, Background = B(pal.Well), CornerRadius = new CornerRadius(4), Padding = new Thickness(s * .7, s * .45), Margin = new Thickness(0, 0, 0, gap) });
                        break;
                    }
                    case BlockKind.Item: {
                        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(b.Level * s * 1.4, 0, 0, s * .3) };
                        string marker = b.Ordered ? b.Number + "." : b.Level == 0 ? "•" : b.Level == 1 ? "◦" : "▪";
                        row.Children.Add(new TextBlock { Text = marker, FontSize = s, Foreground = B(pal.PageInk), MinWidth = s * 1.3, Margin = new Thickness(0, 0, s * .3, 0), LineHeight = s * pref.LineHeight, FontFamily = FontRuns.Primary(fonts) });
                        var t = Text(b.Inlines, b.Kind, 0, false).Block;
                        Grid.SetColumn(t, 1); row.Children.Add(t);
                        column.Children.Add(row);
                        break;
                    }
                    case BlockKind.Rule:
                        column.Children.Add(new Border { Height = 1, Background = B(pal.Line), Margin = new Thickness(s * 2, s * .6, s * 2, s * 1.2) });
                        break;
                    case BlockKind.Image: {
                        var picture = Picture(b.Image);
                        if (picture != null) column.Children.Add(picture);
                        break;
                    }
                    case BlockKind.Math: {
                        // Its TeX source is part of the page's text (and copied) but drawn as the formula.
                        string tex = b.Text;
                        offset += tex.Length + 1;
                        var formula = MathControl.Create(tex, true, s, fonts, pal.PageInk);
                        if (formula != null) { formula.HorizontalAlignment = HorizontalAlignment.Center; formula.Margin = new Thickness(0, s * .3, 0, gap); column.Children.Add(formula); }
                        else column.Children.Add(new TextBlock { Text = tex, FontFamily = new FontFamily(Fonts.Mono), FontSize = s * .9, Foreground = B(pal.Muted), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, gap) });
                        break;
                    }
                    case BlockKind.Table:
                        column.Children.Add(Table(b, s, fonts, (spans, header) => {
                            var part = Text(spans, BlockKind.Table, 0, false);
                            if (header) part.Block.FontWeight = FontWeight.SemiBold;
                            return part.Block;
                        }, gap));
                        break;
                    default: {
                        var t = Text(b.Inlines, b.Kind, b.Level, b.Centered).Block;
                        t.Margin = new Thickness(0, 0, 0, b.Kind == BlockKind.Caption ? gap * 1.2 : gap);
                        column.Children.Add(t);
                        break;
                    }
                }
            }
            return column;
        }

        Control Table(RichBlock b, double s, string fonts, Func<List<RichInline>, bool, SelectableTextBlock> cell, double gap) {
            int columns = b.Rows.Count == 0 ? 0 : b.Rows.Max(r => r.Count);
            var grid = new Grid();
            for (int c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            for (int r = 0; r < b.Rows.Count; r++) {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                bool header = r == 0 && b.HeaderRow;
                for (int c = 0; c < b.Rows[r].Count; c++) {
                    var text = cell(b.Rows[r][c], header);
                    var box = new Border {
                        Child = text, BorderBrush = B(pal.Line), BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1),
                        Padding = new Thickness(s * .45, s * .25), Background = header ? B(pal.Well) : null
                    };
                    Grid.SetRow(box, r); Grid.SetColumn(box, c);
                    grid.Children.Add(box);
                }
            }
            return new Border { Child = grid, Margin = new Thickness(0, s * .2, 0, gap) };
        }

        // A picture at the size the document asks, at most the width of the text column; dimmed a little at night.
        Control Picture(RichImage image) {
            var bytes = image == null ? null : image.Bytes;
            if (bytes == null || bytes.Length == 0) return null;
            Bitmap bitmap;
            try { using (var ms = new MemoryStream(bytes)) bitmap = new Bitmap(ms); }
            catch (Exception) { return image.Alt == null ? null : new TextBlock { Text = "[" + image.Alt + "]", Foreground = B(pal.Muted), FontSize = pref.FontSize * .85 }; }
            double column = TextWidth - 84;
            double width = image.Fraction > 0 ? column * image.Fraction : image.Width > 0 ? image.Width : bitmap.Size.Width;
            width = Math.Min(column, width);
            var view = new Image { Source = bitmap, Width = width, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, pref.FontSize * .3, 0, pref.FontSize * .7) };
            if (pal.Night) view.Opacity = .82;
            if (!string.IsNullOrEmpty(image.Alt)) ToolTip.SetTip(view, image.Alt);
            return view;
        }

        // Fills a formatted text block: each span in its style, split by the font list and by the matches marked in it.
        // An inline formula is one character in the block; part.Plain records where each block position is in the text.
        void PaintRich(TextPart part, List<KeyValuePair<int, bool>> marks) {
            var block = part.Block;
            string fonts = block.Tag as string ?? Fonts.Body(pref);
            int len = searchedQuery == null ? 0 : searchedQuery.Length;
            var inlines = new InlineCollection();
            var plain = new List<int>();
            int offset = 0;
            bool any = false;
            foreach (var span in part.Spans) {
                if ((span.Style & InlineStyle.Math) != 0) {
                    var formula = MathControl.Create(span.Text, false, block.FontSize, fonts, pal.PageInk);
                    if (formula != null) {
                        inlines.Add(new InlineUIContainer(formula) { BaselineAlignment = BaselineAlignment.Baseline });
                        plain.Add(offset);
                        offset += span.Text.Length;
                        any = true;
                        continue;
                    }
                }
                string text = span.Text;
                int pos = 0;
                while (pos < text.Length) {
                    // The next boundary: the start or end of a match, or the end of the span.
                    int at = offset + pos, end = offset + text.Length;
                    bool marked = false, current = false;
                    foreach (var m in marks) {
                        if (m.Key <= at && m.Key + len > at) { marked = true; current = m.Value; end = Math.Min(end, m.Key + len); }
                        else if (m.Key > at) end = Math.Min(end, m.Key);
                    }
                    int count = end - at;
                    IBrush mark = marked ? Faded(pal.Accent, current ? .45 : .2) : null;
                    bool code = (span.Style & InlineStyle.Code) != 0 || part.Kind == BlockKind.Code;
                    FontRuns.Split(text, pos, count, code ? Fonts.Mono : fonts, (st, l, family, weight) => {
                        var run = new Run(text.Substring(st, l)) { FontFamily = family };
                        if ((span.Style & InlineStyle.Bold) != 0) run.FontWeight = FontWeight.Bold;
                        else if (weight != null && part.Kind != BlockKind.Heading) run.FontWeight = weight.Value;
                        if ((span.Style & InlineStyle.Italic) != 0) run.FontStyle = FontStyle.Italic;
                        if ((span.Style & InlineStyle.Code) != 0 && part.Kind != BlockKind.Code) run.Background = B(pal.Well);
                        if ((span.Style & InlineStyle.Small) != 0) run.FontSize = block.FontSize * .85;
                        if ((span.Style & (InlineStyle.Super | InlineStyle.Sub)) != 0) {
                            run.FontSize = block.FontSize * .7;
                            run.BaselineAlignment = (span.Style & InlineStyle.Super) != 0 ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
                        }
                        var decorations = new TextDecorationCollection();
                        if ((span.Style & InlineStyle.Strike) != 0) decorations.AddRange(TextDecorations.Strikethrough);
                        if ((span.Style & InlineStyle.Underline) != 0 || span.Link != null) decorations.AddRange(TextDecorations.Underline);
                        if (decorations.Count > 0) run.TextDecorations = decorations;
                        if (span.Link != null) run.Foreground = B(pal.Accent);
                        if (mark != null) run.Background = mark;
                        inlines.Add(run);
                    });
                    for (int i = 0; i < count; i++) plain.Add(offset + pos + i);
                    pos += count;
                }
                offset += text.Length;
            }
            plain.Add(offset);
            part.Plain = any ? plain.ToArray() : null;
            block.Text = null;
            block.Inlines = inlines;
        }
    }

    // A TeX formula drawn with the layout of Math.cs (shared with the Windows app's MathView.cs).
    sealed class MathControl : Control {
        readonly TexMath.Box box;
        readonly Device device;
        MathControl(TexMath.Box b, Device d) { box = b; device = d; IsHitTestVisible = false; }
        public static string MathFonts { get { return OperatingSystem.IsMacOS() ? "STIX Two Math, Times New Roman" : "Cambria Math, Segoe UI Symbol, Segoe UI"; } }
        public static Control Create(string tex, bool display, double fontSize, string fonts, Color ink) {
            if (string.IsNullOrWhiteSpace(tex)) return null;
            try {
                var d = new Device(FontRuns.Primary(fonts), new SolidColorBrush(ink));
                double size = fontSize * (display ? 1.12 : 1.02);
                var b = TexMath.Layout(tex, display, size, d);
                if (b.W <= 0) return null;
                var c = new MathControl(b, d) { Width = Math.Ceiling(b.W + 2), Height = Math.Ceiling(b.A + b.D + 2) };
                ToolTip.SetTip(c, tex);
                return c;
            } catch (Exception) { return null; }
        }
        // Inline formulas sit on the text's baseline.
        public double Baseline { get { return box.A + 1; } }
        public override void Render(DrawingContext context) {
            device.Context = context;
            try { box.Draw(device, 1, box.A + 1); } finally { device.Context = null; }
        }

        sealed class Device : IMathDevice {
            static readonly Typeface MathFace = new Typeface(new FontFamily(MathFonts));
            readonly Typeface textFace;
            readonly IBrush ink;
            public DrawingContext Context;
            public Device(FontFamily text, IBrush brush) { textFace = new Typeface(text); ink = brush; }
            FormattedText Format(string text, double size, bool textFont) {
                return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, textFont ? textFace : MathFace, Math.Max(1, size), ink);
            }
            public void Measure(string text, double size, bool textFont, out double width, out double ascent, out double descent) {
                var f = Format(text, size, textFont);
                width = f.WidthIncludingTrailingWhitespace;
                if (f.Extent <= 0) { ascent = 0; descent = 0; return; }
                double inkBottom = f.Height + f.OverhangAfter, inkTop = inkBottom - f.Extent;
                ascent = f.Baseline - inkTop;
                descent = inkBottom - f.Baseline;
            }
            public void Text(string text, double size, bool textFont, double x, double baseline, double scaleX, double scaleY) {
                if (Context == null) return;
                var f = Format(text, size, textFont);
                bool scaled = Math.Abs(scaleX - 1) > .001 || Math.Abs(scaleY - 1) > .001;
                using (scaled ? Context.PushTransform(Matrix.CreateTranslation(-x, -baseline) * Matrix.CreateScale(scaleX, scaleY) * Matrix.CreateTranslation(x, baseline)) : default(DrawingContext.PushedState?))
                    Context.DrawText(f, new Point(x, baseline - f.Baseline));
            }
            public void Rule(double x, double top, double width, double height) {
                Context?.DrawRectangle(ink, null, new Rect(x, top, Math.Max(0, width), Math.Max(.5, height)));
            }
            public void Line(double x1, double y1, double x2, double y2, double thickness) {
                Context?.DrawLine(new Pen(ink, thickness) { LineCap = PenLineCap.Round }, new Point(x1, y1), new Point(x2, y2));
            }
        }
    }
}
