using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WRead {
    // A formula drawn with the layout from Math.cs, in Cambria Math (part of Windows) and the page's text font.
    public sealed class MathElement : FrameworkElement {
        readonly TexMath.Box box;
        readonly Device device;
        public readonly string Tex;
        MathElement(string tex, TexMath.Box b, Device d) { Tex = tex; box = b; device = d; IsHitTestVisible = false; }

        public static FrameworkElement Create(string tex, bool display, RichStyle st) {
            if (string.IsNullOrWhiteSpace(tex)) return null;
            try {
                var d = new Device(st.Font, st.Ink);
                double size = st.Size * (display ? 1.12 : 1.02);
                var b = TexMath.Layout(tex, display, size, d);
                if (b.W <= 0) return null;
                var e = new MathElement(tex, b, d) { ToolTip = null };
                e.Width = Math.Ceiling(b.W + 2);
                e.Height = Math.Ceiling(b.A + b.D + 2);
                // Inline formulas sit on the text's baseline: the part below it hangs into the line gap.
                if (!display) e.Margin = new Thickness(1, 0, 1, -Math.Ceiling(b.D + 1));
                return e;
            } catch (Exception ex) { LastError = ex; return null; }
        }
        // Why the last formula could not be drawn, for tests.
        public static Exception LastError;
        // Sets the formula hooks the app uses, for tests and tools that convert without opening a window.
        public static void Hook() { RichView.Formula = Create; Media.Formula = Picture; }

        // A formula as a PNG for EPUB output: black on transparent, drawn at three times its size, measured in em.
        public static FormulaPicture Picture(string tex, bool display) {
            const double em = 20, scale = 3;
            var d = new Device(new FontFamily("Times New Roman, SimSun"), Brushes.Black);
            var b = TexMath.Layout(tex, display, em, d);
            if (b.W <= 0) return null;
            double w = Math.Ceiling(b.W + 2), h = Math.Ceiling(b.A + b.D + 2);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) {
                dc.PushTransform(new ScaleTransform(scale, scale));
                d.Context = dc;
                b.Draw(d, 1, b.A + 1);
                d.Context = null;
            }
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var ms = new System.IO.MemoryStream()) {
                png.Save(ms);
                return new FormulaPicture { Png = ms.ToArray(), Width = w / em, Height = h / em, Depth = (b.D + 1) / em };
            }
        }
        public TexMath.Box Box { get { return box; } }
        protected override void OnRender(DrawingContext dc) {
            device.Context = dc;
            box.Draw(device, 1, box.A + 1);
            device.Context = null;
        }

        sealed class Device : IMathDevice {
            static readonly Typeface MathFace = new Typeface(new FontFamily("Cambria Math, Segoe UI Symbol, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            readonly Typeface textFace;
            readonly Brush ink;
            readonly Pen pen;
            public DrawingContext Context;
            public Device(FontFamily font, Brush brush) {
                textFace = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                ink = brush; pen = null;
            }
            FormattedText Format(string text, double size, bool textFont) {
#pragma warning disable 618
                return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, textFont ? textFace : MathFace, Math.Max(1, size), ink);
#pragma warning restore 618
            }
            public void Measure(string text, double size, bool textFont, out double width, out double ascent, out double descent) {
                var f = Format(text, size, textFont);
                width = f.WidthIncludingTrailingWhitespace;
                if (f.Extent <= 0) { ascent = 0; descent = 0; return; }
                double inkBottom = f.Height + f.OverhangAfter, inkTop = inkBottom - f.Extent;
                // Raw values: a mark such as a hat has its ink above the baseline, so its descent is negative.
                ascent = f.Baseline - inkTop;
                descent = inkBottom - f.Baseline;
            }
            public void Text(string text, double size, bool textFont, double x, double baseline, double scaleX, double scaleY) {
                if (Context == null) return;
                var f = Format(text, size, textFont);
                bool scaled = Math.Abs(scaleX - 1) > .001 || Math.Abs(scaleY - 1) > .001;
                if (scaled) Context.PushTransform(new ScaleTransform(scaleX, scaleY, x, baseline));
                Context.DrawText(f, new Point(x, baseline - f.Baseline));
                if (scaled) Context.Pop();
            }
            public void Rule(double x, double top, double width, double height) {
                if (Context != null) Context.DrawRectangle(ink, null, new Rect(x, top, Math.Max(0, width), Math.Max(.5, height)));
            }
            public void Line(double x1, double y1, double x2, double y2, double thickness) {
                if (Context == null) return;
                var p = new Pen(ink, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                Context.DrawLine(p, new Point(x1, y1), new Point(x2, y2));
            }
        }
    }
}
