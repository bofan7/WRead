using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace WRead {
    // What the benchmark needs from the reading area.
    public partial class MainWindow {
        internal ScrollViewer BenchViewer { get { return viewer; } }
        internal SelectableTextBlock BenchBody(int n) { List<TextPart> b; return bodies.TryGetValue(n, out b) ? b[0].Block : null; }
        // How many paragraph blocks page n's body is drawn as, for the self-test.
        public string PagesOnScreen { get {
            string realized = pageList == null ? "-" : string.Join(",", pageList.GetRealizedContainers().Select(c => pageList.IndexFromContainer(c) + 1 + (c.IsVisible ? "" : "h")));
            return string.Join(",", bodies.Keys.OrderBy(k => k).Select(k => k + 1)) + " [realized " + realized + "]";
        } }
        public int BodyParts(int n) { List<TextPart> b; return bodies.TryGetValue(n, out b) ? b.Count : 0; }
        public double PageWidth(int n) { List<TextPart> b; var paper = bodies.TryGetValue(n, out b) ? b[0].Block.FindAncestorOfType<Border>() : null; while (paper != null && paper.Child is not StackPanel) paper = paper.FindAncestorOfType<Border>(); return paper == null ? 0 : paper.Bounds.Width; }
        internal void BenchHidePanels() { navOpen = false; settingsOpen = false; Panels(); }
        // Milliseconds to lay out text split by the font list as page text is, for the self-test.
        public static double LayoutMs(string fonts, string text) {
            var inlines = new Avalonia.Controls.Documents.InlineCollection();
            FontRuns.Split(text, 0, text.Length, fonts, (s, l, family, weight) => {
                var run = new Avalonia.Controls.Documents.Run(text.Substring(s, l)) { FontFamily = family };
                if (weight != null) run.FontWeight = weight.Value;
                inlines.Add(run);
            });
            var block = new SelectableTextBlock { FontSize = 18, FontFamily = FontRuns.Primary(fonts), TextWrapping = Avalonia.Media.TextWrapping.Wrap, Inlines = inlines };
            var watch = Stopwatch.StartNew();
            block.Measure(new Size(556, double.PositiveInfinity));
            return watch.Elapsed.TotalMilliseconds;
        }
        // Which family each piece of text is drawn with in the current body font list, for the self-test.
        public Dictionary<string, string> FontsUsed(string text) {
            var used = new Dictionary<string, string>();
            FontRuns.Split(text, 0, text.Length, Fonts.Body(pref), (s, l, family, weight) => used[text.Substring(s, l)] = family.FamilyNames.PrimaryFamilyName);
            return used;
        }
    }

    // Benchmark of the Avalonia reader, run as: WRead --bench <folder> <book>. tests/bench.ps1 runs it next to
    // the WPF benchmark (tests/Bench.cs), which takes the same steps, and compares the two.
    static class Bench {
        static Task NextFrame(TopLevel top) {
            var done = new TaskCompletionSource<bool>();
            top.RequestAnimationFrame(_ => done.TrySetResult(true));
            return done.Task;
        }
        static async Task Frames(TopLevel top, int n) { for (int i = 0; i < n; i++) await NextFrame(top); }
        static async Task Until(TopLevel top, Func<bool> done, int ms) {
            var w = Stopwatch.StartNew();
            while (!done() && w.ElapsedMilliseconds < ms) await NextFrame(top);
        }
        // Scrolls at a steady speed, one step per frame, and records the time between frames.
        static Task<List<double>> Drive(TopLevel top, ScrollViewer v, double speed, double ms) {
            var done = new TaskCompletionSource<List<double>>();
            var list = new List<double>();
            var watch = Stopwatch.StartNew();
            double last = -1, y0 = v.Offset.Y;
            Action<TimeSpan> tick = null;
            tick = _ => {
                double now = watch.Elapsed.TotalMilliseconds;
                if (last >= 0) list.Add(now - last);
                last = now;
                if (now >= ms) { done.TrySetResult(list); return; }
                v.Offset = new Vector(v.Offset.X, y0 + speed * now / 1000);
                top.RequestAnimationFrame(tick);
            };
            top.RequestAnimationFrame(tick);
            return done.Task;
        }

        static void Shoot(MainWindow w, int n, string folder, string name) {
            var body = w.BenchBody(n);
            var view = w.BenchViewer;
            if (body == null) { BenchLog.Note(name + ": page " + (n + 1) + " is not on screen"); return; }
            PixelPoint a = body.PointToScreen(new Point(0, 0)), b = body.PointToScreen(new Point(body.Bounds.Width, body.Bounds.Height));
            PixelPoint va = view.PointToScreen(new Point(0, 0)), vb = view.PointToScreen(new Point(view.Viewport.Width, view.Viewport.Height));
            int x = Math.Max(a.X, va.X), y = Math.Max(a.Y, va.Y);
            int cw = Math.Min(b.X, vb.X) - x, ch = Math.Min(b.Y, vb.Y) - y;
            BenchLog.Note(name + " capture " + x + "," + y + " " + cw + "x" + ch + " px");
            var hwnd = w.TryGetPlatformHandle().Handle;
            var px = ScreenGrab.Capture(hwnd, x, y, cw, ch);
            ScreenGrab.SaveBmp(Path.Combine(folder, name + ".bmp"), px, cw, ch);
            ScreenGrab.Analyze(name, px, cw, ch);
            int ww = vb.X - va.X, wh = vb.Y - va.Y;
            ScreenGrab.SaveBmp(Path.Combine(folder, name + "-view.bmp"), ScreenGrab.Capture(hwnd, va.X, va.Y, ww, wh), ww, wh);
            // Lines as laid out, and which font each run of text was drawn with.
            var text = (body.Inlines != null && body.Inlines.Count > 0 ? body.Inlines.Text : body.Text) ?? "";
            var lines = new List<string>();
            var fonts = new Dictionary<string, int>();
            foreach (var line in body.TextLayout.TextLines) {
                int start = line.FirstTextSourceIndex, len = Math.Min(line.Length, Math.Max(0, text.Length - start));
                lines.Add(text.Substring(start, len));
                foreach (var run in line.TextRuns.OfType<ShapedTextRun>()) {
                    // The weight Skia draws with: a variable font's own table only gives its default instance.
                    var face = run.GlyphRun.GlyphTypeface;
                    var sk = face.GetType().GetProperty("SKTypeface")?.GetValue(face) as SkiaSharp.SKTypeface;
                    string family = face.FamilyName + " " + (sk != null ? sk.FontWeight.ToString() : face.Weight.ToString()) + (face.FontSimulations != FontSimulations.None ? " +" + face.FontSimulations : "");
                    int k; fonts.TryGetValue(family, out k); fonts[family] = k + run.Length;
                }
            }
            LineRules.Report(name, lines);
            foreach (var f in fonts.OrderByDescending(f => f.Value)) BenchLog.Note(name + " font " + f.Key + ": " + f.Value + " chars");
        }

        public static async Task<int> Run(MainWindow w, Preferences prefs, string folder, string bookPath) {
            int result = 0;
            try {
                double refresh = ScreenGrab.RefreshMs();
                BenchLog.Metric("display.refresh", 1000 / refresh, "Hz");
                w.Topmost = true; w.Activate();
                await Task.Delay(800);
                w.BenchHidePanels();
                await Frames(w, 4);
                var view = w.BenchViewer;
                for (int i = 0; i < 3; i++) {
                    w.Width += 1000 - view.Viewport.Width; w.Height += 560 - view.Viewport.Height;
                    await Frames(w, 3);
                }
                BenchLog.Metric("viewport.width", view.Viewport.Width, "DIP");
                BenchLog.Metric("viewport.height", view.Viewport.Height, "DIP");
                BenchLog.Metric("display.scale", w.RenderScaling, "x");
                // ANGLE (av_libglesv2) loaded means GPU drawing; without it Avalonia draws in software.
                var modules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Select(m => m.ModuleName.ToLowerInvariant()).ToList();
                BenchLog.Note("graphics: " + (modules.Contains("av_libglesv2.dll") ? "ANGLE (GPU)" : "software") + "; d3d11 " + modules.Contains("d3d11.dll"));
                await Task.Delay(1500);
                BenchLog.Memory("idle");

                string title = Path.GetFileNameWithoutExtension(bookPath);
                var watch = Stopwatch.StartNew();
                await w.Open(new[] { bookPath });
                await Until(w, () => w.CurrentBook != null && w.CurrentBook.Title == title && w.BenchBody(0) != null, 30000);
                await NextFrame(w);
                BenchLog.Metric("open.ms", watch.ElapsedMilliseconds, "ms");
                int count = w.CurrentBook.Count;
                BenchLog.Metric("book.pages", count, "");
                await Task.Delay(2500);
                BenchLog.Memory("opened");

                w.Go(1); await Until(w, () => w.BenchBody(1) != null, 3000); await Task.Delay(600);
                Shoot(w, 1, folder, "avalonia-zoom100");
                w.SetZoom(0); await Task.Delay(300); w.Go(1); await Until(w, () => w.BenchBody(1) != null, 3000); await Task.Delay(600);
                BenchLog.Metric("auto.zoom", w.ZoomPercent, "%");
                Shoot(w, 1, folder, "avalonia-auto");
                prefs.Serif = false; w.SetZoom(100); await Task.Delay(300); w.Go(1); await Until(w, () => w.BenchBody(1) != null, 3000); await Task.Delay(600);
                Shoot(w, 1, folder, "avalonia-sans");
                prefs.Kai = true; w.SetZoom(100); await Task.Delay(300); w.Go(1); await Until(w, () => w.BenchBody(1) != null, 3000); await Task.Delay(600);
                Shoot(w, 1, folder, "avalonia-kai");
                prefs.Kai = false; prefs.Serif = true; w.SetZoom(100); await Task.Delay(300);

                w.Go(200); await Until(w, () => w.BenchBody(200) != null, 3000); await Task.Delay(800);
                int from = w.CurrentPage; double y = view.Offset.Y;
                var slow = await Drive(w, view, 1500, 6000);
                BenchLog.Frames("scroll_slow", slow, refresh, view.Offset.Y - y, w.CurrentPage - from);
                await Task.Delay(500);
                from = w.CurrentPage; y = view.Offset.Y;
                var fast = await Drive(w, view, 8000, 4000);
                BenchLog.Frames("scroll_fast", fast, refresh, view.Offset.Y - y, w.CurrentPage - from);
                await Task.Delay(1000);
                BenchLog.Memory("scrolled");

                var jumps = new List<double>();
                foreach (int target in new[] { count / 8, count / 2, count * 5 / 6, count - 3, 1000 }) {
                    watch.Restart();
                    w.Go(target);
                    await Until(w, () => w.BenchBody(target) != null && w.CurrentPage == target, 5000);
                    await NextFrame(w);
                    jumps.Add(watch.Elapsed.TotalMilliseconds);
                    await Task.Delay(300);
                }
                jumps.Sort();
                BenchLog.Metric("jump.median", BenchLog.Pct(jumps, .5), "ms");
                BenchLog.Metric("jump.max", jumps.Last(), "ms");
                await Task.Delay(1000);
                BenchLog.Memory("end");
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                await Task.Delay(500);
                BenchLog.Memory("end_after_gc");
                BenchLog.Peak();
            } catch (Exception ex) {
                BenchLog.Note("FAILED " + ex);
                result = 1;
            }
            BenchLog.Close();
            return result;
        }
    }
}
