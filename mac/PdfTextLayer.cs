using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace WRead {
    // A PDF page's text laid over its picture, as in the Windows app (src/PdfLayer.cs): invisible itself, it shows
    // the selection and the search matches as boxes over the characters, and finds the character under the pointer.
    // Positions come from PDFium (PdfMac.cs) as fractions of the page, so the layer fits the page at any zoom.
    sealed class PdfTextLayer : Control {
        readonly PdfPageLayout layout;
        int selFrom, selTo;
        List<KeyValuePair<int, bool>> marks = new List<KeyValuePair<int, bool>>();
        int markLength;
        public IBrush Selection, Mark, Current;
        public PdfTextLayer(PdfPageLayout layout) { this.layout = layout; Cursor = new Cursor(StandardCursorType.Ibeam); }
        public int Length { get { return layout.Text.Length; } }
        public string Text { get { return layout.Text; } }

        public void SetSelection(int from, int to) {
            if (from == selFrom && to == selTo) return;
            selFrom = from; selTo = to; InvalidateVisual();
        }
        public void SetMarks(List<KeyValuePair<int, bool>> found, int length) { marks = found; markLength = length; InvalidateVisual(); }

        Rect Box(int i) {
            var b = layout.Boxes;
            if (i < 0 || 4 * i + 3 >= b.Length || float.IsNaN(b[4 * i])) return default(Rect);
            double w = Bounds.Width, h = Bounds.Height;
            return new Rect(b[4 * i] * w, b[4 * i + 1] * h, Math.Max(0, (b[4 * i + 2] - b[4 * i]) * w), Math.Max(0, (b[4 * i + 3] - b[4 * i + 1]) * h));
        }
        // Where a character is, for scrolling a search match into view.
        public Rect CharacterRect(int i) { return Box(Math.Max(0, Math.Min(Length - 1, i))); }

        // The character position nearest a point: on the same line the one whose middle is to the right of the point.
        public int IndexAt(Point p) {
            int best = -1; double bestScore = double.MaxValue;
            for (int i = 0; i < Length; i++) {
                var r = Box(i);
                if (r.Width <= 0 && r.Height <= 0) continue;
                double dy = p.Y < r.Top ? r.Top - p.Y : p.Y > r.Bottom ? p.Y - r.Bottom : 0;
                double dx = p.X < r.Left ? r.Left - p.X : p.X > r.Right ? p.X - r.Right : 0;
                double score = dy * 4 + dx;
                if (score < bestScore) { bestScore = score; best = i; }
            }
            if (best < 0) return 0;
            var hit = Box(best);
            return p.X > hit.Left + hit.Width / 2 ? best + 1 : best;
        }

        public override void Render(DrawingContext context) {
            // Hit testing needs something drawn over the whole page; fully transparent paint is not drawn.
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            foreach (var m in marks)
                for (int i = Math.Max(0, m.Key); i < Math.Min(Length, m.Key + markLength); i++) {
                    var r = Box(i);
                    if (r.Width > 0) context.FillRectangle(m.Value ? Current : Mark, r);
                }
            for (int i = Math.Max(0, selFrom); i < Math.Min(Length, selTo); i++) {
                var r = Box(i);
                if (r.Width > 0) context.FillRectangle(Selection, r);
            }
        }
    }
}
