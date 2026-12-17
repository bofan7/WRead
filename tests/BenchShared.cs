// Shared by the WPF benchmark (tests/Bench.cs, compiled by the .NET Framework csc, so C# 5 only)
// and the Avalonia benchmark (mac/Bench.cs). Both apps use the same statistics, screen capture
// and pixel analysis, so their numbers can be compared directly.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace WRead {
    public static class BenchLog {
        static StreamWriter log;
        public static void Open(string path) {
            log = new StreamWriter(path, false, new UTF8Encoding(false));
        }
        public static void Close() { if (log != null) { log.Dispose(); log = null; } }
        static void Line(string text) {
            Console.WriteLine(text);
            if (log != null) { log.WriteLine(text); log.Flush(); }
        }
        public static void Metric(string name, double value, string unit) {
            Line("METRIC " + name + " " + value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " " + unit);
        }
        public static void Note(string text) { Line("NOTE " + text.Replace('\n', ' ')); }

        // Working set is what Task Manager shows; private bytes is memory only this process uses.
        public static void Memory(string phase) {
            var p = Process.GetCurrentProcess();
            p.Refresh();
            Metric(phase + ".working_set", p.WorkingSet64 / 1048576.0, "MiB");
            Metric(phase + ".private", p.PrivateMemorySize64 / 1048576.0, "MiB");
            Metric(phase + ".managed", GC.GetTotalMemory(false) / 1048576.0, "MiB");
            // Memory the .NET 8 GC holds for its heap, live or not (.NET Framework has no such call).
            var info = typeof(GC).GetMethod("GetGCMemoryInfo", Type.EmptyTypes);
            if (info != null) {
                object gc = info.Invoke(null, null);
                var committed = gc.GetType().GetProperty("TotalCommittedBytes");
                if (committed != null) Metric(phase + ".gc_committed", (long)committed.GetValue(gc, null) / 1048576.0, "MiB");
            }
        }
        public static void Peak() {
            var p = Process.GetCurrentProcess();
            p.Refresh();
            Metric("peak.working_set", p.PeakWorkingSet64 / 1048576.0, "MiB");
            Metric("peak.private", p.PeakPagedMemorySize64 / 1048576.0, "MiB");
        }

        // Frame-to-frame intervals while scrolling. A frame is counted as dropped when it took more
        // than 1.5 display refreshes; a long frame is one the eye sees as a hitch (over 50 ms).
        public static void Frames(string name, List<double> intervals, double refreshMs, double pixelsMoved, int pagesMoved) {
            if (intervals.Count == 0) { Note(name + ": no frames"); return; }
            var sorted = intervals.OrderBy(x => x).ToList();
            double total = intervals.Sum();
            Metric(name + ".frames", intervals.Count, "");
            Metric(name + ".fps", intervals.Count * 1000.0 / total, "fps");
            Metric(name + ".p50", Pct(sorted, .50), "ms");
            Metric(name + ".p95", Pct(sorted, .95), "ms");
            Metric(name + ".p99", Pct(sorted, .99), "ms");
            Metric(name + ".max", sorted[sorted.Count - 1], "ms");
            Metric(name + ".dropped", intervals.Count(x => x > refreshMs * 1.5), "frames");
            Metric(name + ".long", intervals.Count(x => x > 50), "frames");
            Metric(name + ".distance", pixelsMoved, "DIP");
            Metric(name + ".pages", pagesMoved, "pages");
        }
        public static double Pct(List<double> sorted, double q) {
            if (sorted.Count == 0) return 0;
            int i = (int)Math.Ceiling(q * sorted.Count) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, i))];
        }
    }

    public static class ScreenGrab {
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);
        [StructLayout(LayoutKind.Sequential)]
        struct BitmapInfo {
            public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant;
            public int Colors;
        }
        const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000, VREFRESH = 116;

        public static double RefreshMs() {
            IntPtr dc = GetDC(IntPtr.Zero);
            try { int hz = GetDeviceCaps(dc, VREFRESH); return hz > 1 ? 1000.0 / hz : 1000.0 / 60; }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, int flags);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        const int PW_RENDERFULLCONTENT = 2;

        // The window's own drawing in the given screen rectangle (physical pixels), as BGRA rows from the top.
        // PrintWindow asks the window to draw itself, so other windows on top of it never appear in the picture.
        public static byte[] Capture(IntPtr window, int x, int y, int w, int h) {
            Rect r;
            GetWindowRect(window, out r);
            int ww = r.Right - r.Left, wh = r.Bottom - r.Top;
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, ww, wh);
            IntPtr old = SelectObject(mem, bmp);
            try {
                PrintWindow(window, mem, PW_RENDERFULLCONTENT);
                SelectObject(mem, old);
                var info = new BitmapInfo { Size = 40, Width = ww, Height = -wh, Planes = 1, BitCount = 32 };
                var all = new byte[ww * wh * 4];
                GetDIBits(mem, bmp, 0, (uint)wh, all, ref info, 0);
                var bits = new byte[w * h * 4];
                for (int row = 0; row < h; row++) {
                    int sy = y - r.Top + row, sx = x - r.Left;
                    if (sy < 0 || sy >= wh) continue;
                    int from = Math.Max(0, sx), to = Math.Min(ww, sx + w);
                    if (to > from) Buffer.BlockCopy(all, (sy * ww + from) * 4, bits, (row * w + from - sx) * 4, (to - from) * 4);
                }
                for (int i = 3; i < bits.Length; i += 4) bits[i] = 255;
                return bits;
            } finally { DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
        }

        // Measures dark text on light paper. "ink" is how dark the text is on average, "solid" the share of
        // text pixels that are nearly full ink (crisp stems), "fringe" the share that are coloured (ClearType),
        // "edge" the mean brightness step across text pixels (higher is sharper).
        public static void Analyze(string name, byte[] px, int w, int h) {
            var lum = new double[w * h];
            double paper = 0;
            for (int i = 0; i < w * h; i++) {
                int b = px[i * 4], g = px[i * 4 + 1], r = px[i * 4 + 2];
                lum[i] = .2126 * r + .7152 * g + .0722 * b;
                paper = Math.Max(paper, lum[i]);
            }
            long text = 0, solid = 0, fringe = 0; double ink = 0, edge = 0;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
                int i = y * w + x;
                double l = lum[i];
                ink += (paper - l) / Math.Max(1, paper);
                if (l > paper - 12) continue;
                text++;
                if (l < paper * .3) solid++;
                int b = px[i * 4], g = px[i * 4 + 1], r = px[i * 4 + 2];
                if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 28) fringe++;
                if (x + 1 < w) edge += Math.Abs(lum[i + 1] - l);
                if (y + 1 < h) edge += Math.Abs(lum[i + w] - l);
            }
            BenchLog.Metric(name + ".ink", 1000 * ink / (w * h), "per-mille");
            BenchLog.Metric(name + ".text_pixels", 100.0 * text / (w * h), "%");
            BenchLog.Metric(name + ".solid", text == 0 ? 0 : 100.0 * solid / text, "%");
            BenchLog.Metric(name + ".fringe", text == 0 ? 0 : 100.0 * fringe / text, "%");
            BenchLog.Metric(name + ".edge", text == 0 ? 0 : edge / text, "");
        }
        // Uncompressed 32-bit BMP: no image library needed on either side.
        public static void SaveBmp(string path, byte[] px, int w, int h) {
            using (var f = new BinaryWriter(File.Create(path))) {
                int size = 54 + px.Length;
                f.Write((byte)'B'); f.Write((byte)'M'); f.Write(size); f.Write(0); f.Write(54);
                f.Write(40); f.Write(w); f.Write(-h); f.Write((short)1); f.Write((short)32); f.Write(0); f.Write(px.Length); f.Write(3780); f.Write(3780); f.Write(0); f.Write(0);
                f.Write(px);
            }
        }
    }

    // Reading and paginating a book with no window, three times: the runtime's share of opening time and memory.
    public static class BenchParse {
        public static void Run(string path) {
            var times = new List<double>();
            long before = 0;
            for (int i = 0; i < 3; i++) {
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                if (i == 0) before = GC.GetTotalMemory(true);
                var watch = Stopwatch.StartNew();
                var book = Book.Open(path).Result;
                times.Add(watch.Elapsed.TotalMilliseconds);
                if (i == 2) {
                    long held = GC.GetTotalMemory(true) - before;
                    Console.WriteLine("METRIC parse.pages " + book.Count + " ");
                    Console.WriteLine("METRIC parse.book_managed " + (held / 1048576.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MiB");
                }
                book = null;
            }
            times.Sort();
            Console.WriteLine("METRIC parse.ms " + times[1].ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ms");
            var p = Process.GetCurrentProcess(); p.Refresh();
            Console.WriteLine("METRIC parse.peak_working_set " + (p.PeakWorkingSet64 / 1048576.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " MiB");
        }
    }

    // Checks of Chinese line breaking: lines must not start with closing punctuation
    // or end with opening punctuation.
    public static class LineRules {
        const string NoStart = "，。、；：？！）》」』”’】〉…·";
        const string NoEnd = "（《「『“‘【〈";
        public static void Report(string name, IList<string> lines) {
            int badStart = 0, badEnd = 0;
            foreach (var raw in lines) {
                string line = raw.TrimEnd('\r', '\n');
                if (line.Length == 0) continue;
                if (NoStart.IndexOf(line[0]) >= 0) badStart++;
                if (NoEnd.IndexOf(line[line.Length - 1]) >= 0) badEnd++;
            }
            BenchLog.Metric(name + ".lines", lines.Count, "");
            BenchLog.Metric(name + ".bad_line_start", badStart, "");
            BenchLog.Metric(name + ".bad_line_end", badEnd, "");
            for (int i = 0; i < Math.Min(4, lines.Count); i++)
                BenchLog.Note(name + " line " + (i + 1) + " (" + lines[i].TrimEnd('\r', '\n').Length + " chars): " + lines[i].TrimEnd('\r', '\n'));
        }
    }

    // A long synthetic Chinese novel, the same bytes every time: chapters of about 7,000 characters,
    // paragraphs indented with two ideographic spaces, dialogue and the usual punctuation.
    public static class Novel {
        static uint seed;
        static int Next(int n) { seed = seed * 1664525 + 1013904223; return (int)((seed >> 8) % (uint)n); }
        static string Pick(string[] a) { return a[Next(a.Length)]; }
        static readonly string[] Who = { "林舟", "沈青禾", "老周", "阿蘅", "顾先生", "她", "他", "少年", "掌柜", "守夜人", "船夫", "那位客人" };
        static readonly string[] Where = { "在银河渡口", "沿着石阶", "从旧书铺门口", "在雨后的长街上", "隔着半开的木窗", "在灯塔底下", "穿过竹林", "站在桥头", "在客栈的楼梯口", "顺着河岸" };
        static readonly string[] Did = { "停下了脚步", "回头看了一眼", "把信折好收进袖中", "慢慢点了点头", "轻声笑了起来", "望着远处的灯火出神", "把伞递了过去", "数着落在掌心的雨点", "想起了很多年前的事", "没有再说话" };
        static readonly string[] Scene = { "天色暗了下来，", "风从河面吹过来，", "远处传来几声犬吠，", "屋檐的水一滴一滴落下，", "街灯一盏接一盏亮起，", "潮水退去以后，", "银杏叶落了满地，", "夜里起了薄雾，", "钟声敲过三下，", "炉上的茶又开了，" };
        static readonly string[] Tail = { "像是要把这一刻记住。", "谁也没有去点破。", "仿佛什么都没有发生过。", "心里却比往常安静。", "直到最后一班船离岸。", "那声音很快就散了。", "一切都和昨天一样。", "只是比平时慢了一些。" };
        static readonly string[] Say = { "我们明天再走吧", "你还记得这条路吗", "灯还亮着，就说明有人在等", "别急，雨总会停的", "这封信，请替我交给她", "渡口的船今晚不开了", "我早就知道会是这样", "再往前走一段就到了" };
        static readonly string[] Titles = { "银河渡口", "雨后的石阶", "旧书铺", "灯塔", "竹影", "长街", "夜航", "潮汐", "来信", "归途", "雾中", "钟声" };
        static string Sentence() {
            switch (Next(5)) {
                case 0: return Pick(Scene) + Pick(Who) + Pick(Where) + Pick(Did) + "，" + Pick(Tail);
                case 1: return Pick(Who) + "说：“" + Pick(Say) + (Next(3) == 0 ? "？”" : "。”");
                case 2: return "“" + Pick(Say) + "！”" + Pick(Who) + Pick(Did) + "。";
                case 3: return Pick(Who) + Pick(Where) + Pick(Did) + "；" + Pick(Scene) + Pick(Tail);
                default: return Pick(Scene) + Pick(Scene) + Pick(Who) + Pick(Did) + "……";
            }
        }
        public static void Write(string path, long targetBytes) {
            seed = 20261215;
            var enc = new UTF8Encoding(false);
            using (var w = new StreamWriter(path, false, enc, 1 << 20)) {
                long bytes = 0; int chapter = 0;
                var sb = new StringBuilder();
                while (bytes < targetBytes) {
                    chapter++;
                    sb.Clear();
                    sb.Append("第").Append(chapter).Append("章 ").Append(Pick(Titles)).Append(Next(4) == 0 ? "（上）" : "").Append("\r\n\r\n");
                    int chars = 0;
                    while (chars < 7000) {
                        sb.Append("\u3000\u3000");
                        int n = 2 + Next(6), start = sb.Length;
                        for (int i = 0; i < n; i++) sb.Append(Sentence());
                        chars += sb.Length - start;
                        sb.Append("\r\n\r\n");
                    }
                    string s = sb.ToString();
                    w.Write(s);
                    bytes += enc.GetByteCount(s);
                }
            }
        }
    }
}
