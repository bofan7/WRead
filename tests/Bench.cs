// Benchmark of the WPF reader, the baseline for the Avalonia version (mac/Bench.cs runs the same steps).
// Built and run by tests/bench.ps1. C# 5: compiled by the .NET Framework csc.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WRead;

static class WpfBench {
    static Task NextFrame() {
        var done = new TaskCompletionSource<bool>();
        EventHandler h = null;
        h = delegate { CompositionTarget.Rendering -= h; done.TrySetResult(true); };
        CompositionTarget.Rendering += h;
        return done.Task;
    }
    static async Task Frames(int n) { for (int i = 0; i < n; i++) await NextFrame(); }
    // Scrolls at a steady speed, one step per frame, and records the time between frames.
    static Task<List<double>> Drive(ScrollViewer v, double speed, double ms) {
        var done = new TaskCompletionSource<List<double>>();
        var list = new List<double>();
        var watch = Stopwatch.StartNew();
        double last = -1, y0 = v.VerticalOffset;
        TimeSpan lastFrame = TimeSpan.Zero;
        EventHandler h = null;
        h = (s, e) => {
            // WPF can raise Rendering more than once for the same frame.
            var at = ((RenderingEventArgs)e).RenderingTime;
            if (at == lastFrame) return;
            lastFrame = at;
            double now = watch.Elapsed.TotalMilliseconds;
            if (last >= 0) list.Add(now - last);
            last = now;
            if (now >= ms) { CompositionTarget.Rendering -= h; done.TrySetResult(list); return; }
            v.ScrollToVerticalOffset(y0 + speed * now / 1000);
        };
        CompositionTarget.Rendering += h;
        return done.Task;
    }
    static void Fire(Button b) { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
    static int PageShown(Reader r) { int n; return int.TryParse(r.UI<TextBox>("PageEntry").Text, out n) ? n - 1 : -1; }
    static FrameworkElement PageElement(Reader r, int n) {
        var host = r.UI<StackPanel>("Pages");
        var strip = host.Children.Count > 0 ? host.Children[0] as Canvas : null;
        if (strip == null) return null;
        return strip.Children.OfType<FrameworkElement>().FirstOrDefault(p => p.Tag is int && (int)p.Tag == n);
    }
    static TextBox Body(Reader r, int n) {
        var paper = PageElement(r, n) as Border;
        var content = paper == null ? null : paper.Child as StackPanel;
        return content == null ? null : content.Children.OfType<TextBox>().FirstOrDefault(t => "body".Equals(t.Tag));
    }
    static async Task Until(Func<bool> done, int ms) {
        var w = Stopwatch.StartNew();
        while (!done() && w.ElapsedMilliseconds < ms) await NextFrame();
    }
    static void Refresh(Reader r) {
        typeof(Reader).GetMethod("UpdateView", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(r, null);
    }

    // Captures the body text of page n as shown on screen, clipped to the reading area.
    static void Shoot(Reader r, int n, string folder, string name) {
        var body = Body(r, n);
        var view = r.UI<ScrollViewer>("Viewport");
        if (body == null) { BenchLog.Note(name + ": page " + (n + 1) + " is not on screen"); return; }
        Point a = body.PointToScreen(new Point(0, 0)), b = body.PointToScreen(new Point(body.ActualWidth, body.ActualHeight));
        Point va = view.PointToScreen(new Point(0, 0)), vb = view.PointToScreen(new Point(view.ViewportWidth, view.ViewportHeight));
        int x = (int)Math.Max(a.X, va.X), y = (int)Math.Max(a.Y, va.Y);
        int w = (int)(Math.Min(b.X, vb.X) - x), h = (int)(Math.Min(b.Y, vb.Y) - y);
        BenchLog.Note(name + " capture " + x + "," + y + " " + w + "x" + h + " px");
        var hwnd = new System.Windows.Interop.WindowInteropHelper(r.Window).Handle;
        var px = ScreenGrab.Capture(hwnd, x, y, w, h);
        ScreenGrab.SaveBmp(Path.Combine(folder, name + ".bmp"), px, w, h);
        ScreenGrab.Analyze(name, px, w, h);
        int wx = (int)va.X, wy = (int)va.Y, ww = (int)(vb.X - va.X), wh = (int)(vb.Y - va.Y);
        ScreenGrab.SaveBmp(Path.Combine(folder, name + "-view.bmp"), ScreenGrab.Capture(hwnd, wx, wy, ww, wh), ww, wh);
        var lines = new List<string>();
        for (int i = 0; i < body.LineCount; i++) lines.Add(body.GetLineText(i));
        LineRules.Report(name, lines);
    }

    static async Task Run(string folder, string bookPath) {
        double refresh = ScreenGrab.RefreshMs();
        BenchLog.Metric("display.refresh", 1000 / refresh, "Hz");
        var prefs = Preferences.Read(Path.Combine(folder, "settings-wpf"));
        prefs.Zoom = 100; prefs.RestReminder = false; prefs.Remember = false; prefs.Layout = 0;
        var r = new Reader(prefs);
        var win = r.Window;
        win.WindowStartupLocation = WindowStartupLocation.Manual; win.Left = 20; win.Top = 20;
        win.Width = 1100; win.Height = 860; win.Topmost = true;
        win.Show(); win.Activate();
        await Task.Delay(800);
        if (r.UI<FrameworkElement>("Nav").Visibility == Visibility.Visible) Fire(r.UI<Button>("NavToggle"));
        if (r.UI<FrameworkElement>("Settings").Visibility == Visibility.Visible) Fire(r.UI<Button>("SettingsToggle"));
        await Frames(4);
        // The same reading area in both apps: 1000 × 560, small enough for a 1280 × 800 screen at 150 %.
        var view = r.UI<ScrollViewer>("Viewport");
        for (int i = 0; i < 3; i++) {
            win.Width += 1000 - view.ViewportWidth; win.Height += 560 - view.ViewportHeight;
            await Frames(3);
        }
        BenchLog.Metric("viewport.width", view.ViewportWidth, "DIP");
        BenchLog.Metric("viewport.height", view.ViewportHeight, "DIP");
        BenchLog.Metric("display.scale", PresentationSource.FromVisual(win).CompositionTarget.TransformToDevice.M11, "x");
        await Task.Delay(1500);
        BenchLog.Memory("idle");

        string title = Path.GetFileNameWithoutExtension(bookPath);
        var watch = Stopwatch.StartNew();
        await r.Open(new[] { bookPath });
        await Until(() => win.Title.StartsWith(title) && Body(r, 0) != null, 30000);
        await NextFrame();
        BenchLog.Metric("open.ms", watch.ElapsedMilliseconds, "ms");
        int count = int.Parse(r.UI<TextBlock>("Total").Text.TrimStart('/', ' '));
        BenchLog.Metric("book.pages", count, "");
        await Task.Delay(2500);
        BenchLog.Memory("opened");

        // Text rendering at 100 % and at the default automatic zoom.
        r.Go(1); await Until(() => Body(r, 1) != null, 3000); await Task.Delay(600);
        Shoot(r, 1, folder, "wpf-zoom100");
        prefs.Zoom = 0; Refresh(r); await Task.Delay(300); r.Go(1); await Until(() => Body(r, 1) != null, 3000); await Task.Delay(600);
        BenchLog.Metric("auto.zoom", r.ZoomPercent, "%");
        Shoot(r, 1, folder, "wpf-auto");
        prefs.Zoom = 100;
        // The other two body fonts: sans (Microsoft YaHei UI for Chinese) and KaiTi.
        prefs.Serif = false; Refresh(r); await Task.Delay(300); r.Go(1); await Until(() => Body(r, 1) != null, 3000); await Task.Delay(600);
        Shoot(r, 1, folder, "wpf-sans");
        prefs.Kai = true; Refresh(r); await Task.Delay(300); r.Go(1); await Until(() => Body(r, 1) != null, 3000); await Task.Delay(600);
        Shoot(r, 1, folder, "wpf-kai");
        prefs.Kai = false; prefs.Serif = true; Refresh(r); await Task.Delay(300);

        // Scrolling: a steady reading-speed scroll, then a fast one like dragging the scroll bar.
        r.Go(200); await Until(() => Body(r, 200) != null, 3000); await Task.Delay(800);
        int from = PageShown(r); double y = view.VerticalOffset;
        var slow = await Drive(view, 1500, 6000);
        BenchLog.Frames("scroll_slow", slow, refresh, view.VerticalOffset - y, PageShown(r) - from);
        await Task.Delay(500);
        from = PageShown(r); y = view.VerticalOffset;
        var fast = await Drive(view, 8000, 4000);
        BenchLog.Frames("scroll_fast", fast, refresh, view.VerticalOffset - y, PageShown(r) - from);
        await Task.Delay(1000);
        BenchLog.Memory("scrolled");

        // Jumping far into the book, as from the contents or the page box.
        var jumps = new List<double>();
        foreach (int target in new[] { count / 8, count / 2, count * 5 / 6, count - 3, 1000 }) {
            watch.Restart();
            r.Go(target);
            await Until(() => Body(r, target) != null && PageShown(r) == target, 5000);
            await NextFrame();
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
        win.Close();
    }

    [STAThread] static int Main(string[] args) {
        if (args.Length == 3 && args[0] == "--make-novel") { Novel.Write(args[1], long.Parse(args[2])); return 0; }
        if (args.Length == 2 && args[0] == "--parse") { BenchParse.Run(args[1]); return 0; }
        if (args.Length != 3 || args[0] != "--run") { Console.Error.WriteLine("Bench --run <folder> <book> | --make-novel <path> <bytes>"); return 2; }
        Directory.CreateDirectory(args[1]);
        BenchLog.Open(Path.Combine(args[1], "wpf.log"));
        BenchLog.Note("WPF " + Environment.Version + " " + Environment.OSVersion);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int result = 0;
        app.Dispatcher.BeginInvoke(new Action(async delegate {
            try { await Run(args[1], args[2]); }
            catch (Exception ex) { BenchLog.Note("FAILED " + ex); result = 1; }
            finally { BenchLog.Close(); app.Shutdown(); }
        }));
        app.Run();
        return result;
    }
}
