using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WRead {
    // Lies over a drawn PDF page and holds its text (PdfPageLayout): finds the character under the pointer and
    // paints the selection and search matches on the page. PageSelection does the selecting and copying.
    public sealed class PdfTextLayer : FrameworkElement {
        public readonly PdfPageLayout Layout;
        int selectFrom, selectTo;
        IList<int> matches = new int[0];
        int matchLength, current = -1;
        Brush selectFill, matchFill, currentFill;
        Pen currentPen;

        public PdfTextLayer(PdfPageLayout layout) {
            Layout = layout;
            Focusable = true; FocusVisualStyle = null;
        }
        public int Length { get { return Layout.Text.Length; } }

        Rect Box(int i) {
            var b = Layout.Boxes;
            float l = b[i * 4], t = b[i * 4 + 1], r = b[i * 4 + 2], bottom = b[i * 4 + 3];
            if (float.IsNaN(l)) return Rect.Empty;
            double w = ActualWidth, h = ActualHeight;
            return new Rect(l * w, t * h, Math.Max(0, r - l) * w, Math.Max(0, bottom - t) * h);
        }

        // The character under p (in this element's coordinates), or -1.
        int Under(Point p) {
            for (int i = 0; i < Length; i++) { var r = Box(i); if (!r.IsEmpty && r.Contains(p)) return i; }
            return -1;
        }
        // The caret position nearest p: before or after the nearest character, by which half p is in.
        public int IndexAt(Point p) {
            int best = -1; double distance = double.MaxValue;
            for (int i = 0; i < Length; i++) {
                var r = Box(i);
                if (r.IsEmpty) continue;
                double dx = p.X < r.Left ? r.Left - p.X : Math.Max(0, p.X - r.Right);
                double dy = p.Y < r.Top ? r.Top - p.Y : Math.Max(0, p.Y - r.Bottom);
                // Being on the line counts for more than being near along it.
                double d = dy * 3 + dx;
                if (d < distance) { distance = d; best = i; if (d == 0) break; }
            }
            if (best < 0) return 0;
            var b = Box(best);
            bool after = Across(best) ? p.X > b.Left + b.Width / 2 : p.Y > b.Top + b.Height / 2;
            return Math.Min(Length, after ? best + 1 : best);
        }
        // Whether the text at character i runs across the page (rather than down it, as on a turned page),
        // from where the next character, or else the one before, sits.
        bool Across(int i) {
            var b = Box(i);
            foreach (int j in new[] { i + 1, i - 1 }) {
                if (j < 0 || j >= Length || Layout.Text[Math.Min(i, j)] == '\n') continue;
                var o = Box(j);
                if (o.IsEmpty) continue;
                double dx = Math.Abs(o.Left + o.Width / 2 - b.Left - b.Width / 2), dy = Math.Abs(o.Top + o.Height / 2 - b.Top - b.Height / 2);
                return dx >= dy;
            }
            return true;
        }

        // Rectangles over characters from to to, one per run of characters on a line.
        public List<Rect> Rects(int from, int to) {
            var rects = new List<Rect>();
            from = Math.Max(0, from); to = Math.Min(Length, to);
            Rect run = Rect.Empty;
            for (int i = from; i < to; i++) {
                var r = Box(i);
                if (r.IsEmpty) continue;
                // Joins the run when it overlaps the run's line by at least half its height.
                if (!run.IsEmpty) {
                    double overlap = Math.Min(run.Bottom, r.Bottom) - Math.Max(run.Top, r.Top);
                    if (overlap >= Math.Min(run.Height, r.Height) * .5 && r.Left >= run.Left - r.Height) { run.Union(r); continue; }
                    rects.Add(run);
                }
                run = r;
            }
            if (!run.IsEmpty) rects.Add(run);
            return rects;
        }

        static Brush Faded(Brush accent, double opacity) { var b = accent.CloneCurrentValue(); b.Opacity = opacity; b.Freeze(); return b; }
        void Paints(Brush accent) {
            if (selectFill != null) return;
            selectFill = Faded(accent, .3); matchFill = Faded(accent, .2); currentFill = Faded(accent, .45);
            currentPen = new Pen(accent, 1.2); currentPen.Freeze();
        }
        // Shows characters from to to as selected; an empty range clears it.
        public void Select(int from, int to, Brush accent) {
            Paints(accent);
            if (from == selectFrom && to == selectTo) return;
            selectFrom = from; selectTo = to; InvalidateVisual();
        }
        public int SelectionStart { get { return selectFrom; } }
        public int SelectionEnd { get { return selectTo; } }
        // Marks search matches; current is the start of the match being shown, or -1.
        public void Mark(IList<int> starts, int length, int now, Brush accent) {
            Paints(accent);
            matches = starts; matchLength = length; current = now; InvalidateVisual();
        }
        public IList<int> Matches { get { return matches; } }
        public int CurrentMatch { get { return current; } }

        protected override void OnRender(DrawingContext dc) {
            // A clear fill, so the whole page takes the pointer.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (matchFill != null)
                foreach (int start in matches)
                    foreach (var r in Rects(start, start + matchLength)) {
                        var g = r; g.Inflate(1, 0);
                        bool now = start == current;
                        dc.DrawRoundedRectangle(now ? currentFill : matchFill, now ? currentPen : null, g, 2, 2);
                    }
            if (selectTo > selectFrom && selectFill != null)
                foreach (var r in Rects(selectFrom, selectTo)) dc.DrawRectangle(selectFill, null, r);
        }
        // A text cursor over text, the arrow elsewhere (over pictures and margins).
        protected override void OnQueryCursor(QueryCursorEventArgs e) {
            e.Cursor = Under(e.GetPosition(this)) >= 0 ? Cursors.IBeam : Cursors.Arrow;
            e.Handled = true;
        }
    }
}
