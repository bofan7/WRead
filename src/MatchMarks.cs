using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace WRead {
    // Paints search matches behind a page's text. A TextBox selection cannot do this: without keyboard
    // focus it is drawn in the system's inactive colour, which is almost invisible on the paper.
    public sealed class MatchMarks : Adorner {
        readonly TextBox box;
        readonly Brush others, current;
        readonly Pen outline;
        public IList<int> Starts { get; private set; }
        public int Length { get; private set; }
        // Start of the current match in this box, or -1.
        public int Current { get; private set; }

        MatchMarks(TextBox adorned, Brush accent) : base(adorned) {
            box = adorned; IsHitTestVisible = false;
            others = Faded(accent, .2); current = Faded(accent, .45);
            outline = new Pen(accent, 1.2); outline.Freeze();
        }
        static Brush Faded(Brush accent, double opacity) {
            var b = accent.CloneCurrentValue(); b.Opacity = opacity; b.Freeze(); return b;
        }

        // Shows the given matches on the box, or removes the marks when there are none.
        public static void Set(TextBox box, IList<int> starts, int length, int current, Brush accent) {
            var layer = AdornerLayer.GetAdornerLayer(box);
            if (layer == null) return;
            var existing = layer.GetAdorners(box);
            var marks = existing == null ? null : existing.OfType<MatchMarks>().FirstOrDefault();
            if (starts.Count == 0) { if (marks != null) layer.Remove(marks); return; }
            if (marks == null) { marks = new MatchMarks(box, accent); layer.Add(marks); }
            marks.Starts = starts; marks.Length = length; marks.Current = current;
            marks.InvalidateVisual();
        }
        public static MatchMarks Of(TextBox box) {
            var layer = AdornerLayer.GetAdornerLayer(box);
            var existing = layer == null ? null : layer.GetAdorners(box);
            return existing == null ? null : existing.OfType<MatchMarks>().FirstOrDefault();
        }

        protected override void OnRender(DrawingContext dc) {
            if (Starts == null) return;
            // Adjacent hits share a fill. Lay them out once per line, keeping the
            // selected hit separate so it still gets its own outline.
            for (int i = 0; i < Starts.Count; ) {
                int start = Starts[i++], end = start + Length;
                bool now = start == Current;
                while (!now && i < Starts.Count && Starts[i] == end && end != Current) {
                    end += Length;
                    i++;
                }
                foreach (var r in TextRuns.Of(box, start, end))
                    dc.DrawRoundedRectangle(now ? current : others, now ? outline : null, r, 2, 2);
            }
        }
    }

    // Paints a selection that spans several text boxes, one part per box, in the same colour as a normal selection.
    public sealed class SelectionMarks : Adorner {
        readonly TextBox box;
        readonly Brush fill;
        public int Start { get; private set; }
        public int End { get; private set; }
        SelectionMarks(TextBox adorned, Brush accent) : base(adorned) {
            box = adorned; IsHitTestVisible = false;
            var b = accent.CloneCurrentValue(); b.Opacity = .3; b.Freeze(); fill = b;
        }
        // Shows characters start to end of the box as selected, or removes the marks when the range is empty.
        public static void Set(TextBox box, int start, int end, Brush accent) {
            var layer = AdornerLayer.GetAdornerLayer(box);
            if (layer == null) return;
            var marks = Of(box);
            if (end <= start) { if (marks != null) layer.Remove(marks); return; }
            if (marks == null) { marks = new SelectionMarks(box, accent); layer.Add(marks); }
            marks.Start = start; marks.End = end; marks.InvalidateVisual();
        }
        public static SelectionMarks Of(TextBox box) {
            var layer = AdornerLayer.GetAdornerLayer(box);
            var existing = layer == null ? null : layer.GetAdorners(box);
            return existing == null ? null : existing.OfType<SelectionMarks>().FirstOrDefault();
        }
        protected override void OnRender(DrawingContext dc) {
            foreach (var r in TextRuns.Of(box, Start, End, false)) dc.DrawRectangle(fill, null, r);
        }
    }

    public static class TextRuns {
        // One rectangle per visual line of characters start to end. Glyph-sized for search marks;
        // full line height for selections, so the lines of a selection join up as a normal selection does.
        // Lines are found from character positions: TextBox's line-index methods disagree with the
        // layout once a custom line height is set, so they cannot be used here.
        public static IEnumerable<Rect> Of(TextBox box, int start, int end, bool glyphs = true) {
            string text = box.Text;
            end = Math.Min(text.Length, end); start = Math.Max(0, start);
            if (end <= start) yield break;
            double glyph = box.FontSize * 1.3, lineHeight = TextBlock.GetLineHeight(box);
            for (int i = start; i < end; ) {
                Rect lead = box.GetRectFromCharacterIndex(i);
                if (lead.IsEmpty) yield break;
                // The last character on this line: positions only move down, so binary search on the line's top.
                int lo = i, hi = end - 1;
                while (lo < hi) {
                    int mid = (lo + hi + 1) / 2;
                    if (Math.Abs(box.GetRectFromCharacterIndex(mid).Top - lead.Top) < 1) lo = mid; else hi = mid - 1;
                }
                int last = lo;
                while (last > i && text[last] == '\n') last--;
                double right;
                if (text[last] == '\n') {
                    // A selected empty line shows a small block, as a normal selection does; search marks skip it.
                    if (glyphs) { i = lo + 1; continue; }
                    right = lead.Left + box.FontSize * .4;
                } else {
                    Rect lastLead = box.GetRectFromCharacterIndex(last), lastTrail = box.GetRectFromCharacterIndex(last, true);
                    // The trailing edge of a line's last character can report the next line.
                    right = Math.Abs(lastTrail.Top - lastLead.Top) < 1 ? lastTrail.Left : lastLead.Left + box.FontSize * .6;
                }
                Rect r;
                if (glyphs) {
                    r = new Rect(lead.Left, lead.Top + Math.Max(0, (lead.Height - glyph) / 2), Math.Max(1, right - lead.Left), Math.Min(glyph, lead.Height));
                    r.Inflate(1.5, 0);
                } else {
                    double h = double.IsNaN(lineHeight) || lineHeight < lead.Height ? lead.Height : lineHeight;
                    r = new Rect(lead.Left, lead.Top - (h - lead.Height) / 2, Math.Max(1, right - lead.Left), h);
                }
                yield return r;
                i = lo + 1;
            }
        }
    }
}
