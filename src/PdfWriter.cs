using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace WRead {
    // A TrueType font for PDF output: a .ttf file, or one face of a .ttc collection.
    public sealed class PdfFontChoice {
        public string Path;
        public int Face;
        public string Name;
        // Installed fonts with TrueType outlines, by reading style: serif, sans, KaiTi. Windows first, then macOS.
        static readonly string[][] Candidates = {
            new[] { "simsun.ttc", "/System/Library/Fonts/Supplemental/Songti.ttc", "/Library/Fonts/Songti.ttc", "/System/Library/Fonts/STSong.ttf" },
            new[] { "msyh.ttc", "simhei.ttf", "/System/Library/Fonts/STHeiti Light.ttc", "/System/Library/Fonts/STHeiti Medium.ttc" },
            new[] { "simkai.ttf", "/System/Library/Fonts/Supplemental/Kaiti.ttc", "/Library/Fonts/Kaiti.ttc", "/System/Library/Fonts/Supplemental/STKaiti.ttf" }
        };
        static readonly string[] Fallbacks = { "simsun.ttc", "msyh.ttc", "simhei.ttf", "/System/Library/Fonts/Supplemental/Arial Unicode.ttf", "/Library/Fonts/Arial Unicode.ttf" };

        static readonly Dictionary<int, PdfFontChoice> found = new Dictionary<int, PdfFontChoice>();
        // The first installed font for the style (0 serif, 1 sans, 2 KaiTi) that a PDF can embed, or null. Remembered once found.
        public static PdfFontChoice Find(int style) {
            style = Math.Max(0, Math.Min(2, style));
            PdfFontChoice choice;
            lock (found) { if (found.TryGetValue(style, out choice)) return choice; }
            choice = Search(style);
            lock (found) found[style] = choice;
            return choice;
        }
        static PdfFontChoice Search(int style) {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            foreach (string name in Candidates[Math.Max(0, Math.Min(2, style))].Concat(Fallbacks)) {
                string path = System.IO.Path.IsPathRooted(name) ? name : string.IsNullOrEmpty(windows) ? null : System.IO.Path.Combine(windows, name);
                if (path == null || !File.Exists(path)) continue;
                try {
                    int face;
                    var font = TrueTypeFont.LoadBest(path, out face);
                    if (font != null) return new PdfFontChoice { Path = path, Face = face, Name = font.PostScriptName };
                } catch (Exception) { }
            }
            return null;
        }
    }

    // Reads the parts of a TrueType font that PDF output needs, and makes a subset with only the glyphs used.
    sealed class TrueTypeFont {
        readonly byte[] data;
        readonly Dictionary<string, int[]> tables = new Dictionary<string, int[]>();
        public int UnitsPerEm, NumGlyphs, Ascent, Descent, CapHeight, XMin, YMin, XMax, YMax;
        public string PostScriptName = "Font";
        bool longLoca;
        int hMetrics, cmap, cmapFormat;
        readonly Dictionary<int, ushort> glyphs = new Dictionary<int, ushort>();

        TrueTypeFont(byte[] data) { this.data = data; }
        int U16(int o) { return data[o] << 8 | data[o + 1]; }
        int S16(int o) { return (short)(data[o] << 8 | data[o + 1]); }
        uint U32(int o) { return (uint)(data[o] << 24 | data[o + 1] << 16 | data[o + 2] << 8 | data[o + 3]); }
        int Table(string tag) { int[] t; return tables.TryGetValue(tag, out t) ? t[0] : -1; }
        int Length(string tag) { int[] t; return tables.TryGetValue(tag, out t) ? t[1] : 0; }

        // The regular face of a collection, or the font itself.
        public static TrueTypeFont LoadBest(string path, out int face) {
            byte[] bytes = File.ReadAllBytes(path);
            int count = bytes.Length > 12 && bytes[0] == 't' && bytes[1] == 't' && bytes[2] == 'c' && bytes[3] == 'f'
                ? (int)Math.Min(16, (uint)(bytes[8] << 24 | bytes[9] << 16 | bytes[10] << 8 | bytes[11])) : 1;
            TrueTypeFont best = null; face = 0; int bestScore = int.MinValue;
            string[] heavy = { "bold", "black", "heavy", "light", "thin", "medium", "semibold", "demibold", "extralight", "ultralight", "italic", "oblique" };
            for (int i = 0; i < count; i++) {
                var f = Load(bytes, i);
                if (f == null) continue;
                string n = f.PostScriptName.ToLowerInvariant();
                int score = (n.Contains("regular") ? 2 : 0) - (heavy.Any(h => n.Contains(h)) ? 5 : 0) - i;
                if (score > bestScore) { best = f; face = i; bestScore = score; }
            }
            return best;
        }

        // Null when the font has no TrueType outlines (such as a CFF-based OpenType font) or may not be embedded.
        public static TrueTypeFont Load(byte[] bytes, int face) {
            var f = new TrueTypeFont(bytes);
            int dir = 0;
            if (f.U32(0) == 0x74746366) {
                int n = (int)f.U32(8);
                if (face >= n) return null;
                dir = (int)f.U32(12 + 4 * face);
            }
            uint version = f.U32(dir);
            if (version != 0x00010000 && version != 0x74727565) return null;
            int tableCount = f.U16(dir + 4);
            for (int i = 0; i < tableCount; i++) {
                int rec = dir + 12 + 16 * i;
                string tag = Encoding.ASCII.GetString(bytes, rec, 4);
                int off = (int)f.U32(rec + 8), len = (int)f.U32(rec + 12);
                if (off >= 0 && len >= 0 && (long)off + len <= bytes.Length) f.tables[tag] = new[] { off, len };
            }
            foreach (string need in new[] { "head", "hhea", "maxp", "hmtx", "loca", "glyf", "cmap" }) if (f.Table(need) < 0) return null;
            int head = f.Table("head"), hhea = f.Table("hhea"), os2 = f.Table("OS/2");
            f.UnitsPerEm = Math.Max(16, f.U16(head + 18));
            f.XMin = f.S16(head + 36); f.YMin = f.S16(head + 38); f.XMax = f.S16(head + 40); f.YMax = f.S16(head + 42);
            f.longLoca = f.S16(head + 50) == 1;
            f.Ascent = f.S16(hhea + 4); f.Descent = f.S16(hhea + 6); f.hMetrics = Math.Max(1, f.U16(hhea + 34));
            f.NumGlyphs = f.U16(f.Table("maxp") + 4);
            f.CapHeight = f.Ascent;
            if (os2 >= 0 && f.Length("OS/2") >= 10) {
                int fsType = f.U16(os2 + 8);
                // Restricted licence, or bitmap embedding only.
                if ((fsType & 0x000F) == 2 || (fsType & 0x0200) != 0) return null;
                if (f.U16(os2) >= 2 && f.Length("OS/2") >= 90) f.CapHeight = f.S16(os2 + 88);
            }
            if (!f.FindCmap()) return null;
            f.ReadName();
            return f;
        }

        bool FindCmap() {
            int c = Table("cmap"), count = U16(c + 2);
            int best = -1, bestRank = 0;
            for (int i = 0; i < count; i++) {
                int rec = c + 4 + 8 * i, platform = U16(rec), encoding = U16(rec + 2), sub = c + (int)U32(rec + 4);
                if (sub + 4 > data.Length) continue;
                int format = U16(sub);
                int rank = format == 12 && (platform == 3 && encoding == 10 || platform == 0) ? 3
                    : format == 4 && (platform == 3 && encoding == 1 || platform == 0) ? 2 : 0;
                if (rank > bestRank) { best = sub; bestRank = rank; }
            }
            if (best < 0) return false;
            cmap = best; cmapFormat = U16(best);
            return true;
        }

        void ReadName() {
            int t = Table("name");
            if (t < 0) return;
            int count = U16(t + 2), strings = t + U16(t + 4);
            for (int i = 0; i < count; i++) {
                int rec = t + 6 + 12 * i;
                int platform = U16(rec), nameId = U16(rec + 6), len = U16(rec + 8), off = strings + U16(rec + 10);
                if (nameId != 6 || off + len > data.Length) continue;
                string s = platform == 3 || platform == 0 ? Encoding.BigEndianUnicode.GetString(data, off, len) : Encoding.ASCII.GetString(data, off, len);
                s = new string(s.Where(ch => ch < 128 && (char.IsLetterOrDigit(ch) || ch == '-')).ToArray());
                if (s.Length > 0) { PostScriptName = s; if (platform == 3) return; }
            }
        }

        // The glyph for a character, 0 when the font has none.
        public ushort Glyph(int codepoint) {
            ushort g;
            if (glyphs.TryGetValue(codepoint, out g)) return g;
            g = cmapFormat == 12 ? Lookup12(codepoint) : codepoint > 0xFFFF ? (ushort)0 : Lookup4(codepoint);
            glyphs[codepoint] = g;
            return g;
        }
        ushort Lookup4(int c) {
            int segX2 = U16(cmap + 6), ends = cmap + 14, starts = ends + segX2 + 2, deltas = starts + segX2, ranges = deltas + segX2;
            int lo = 0, hi = segX2 / 2 - 1;
            while (lo < hi) { int mid = (lo + hi) / 2; if (U16(ends + 2 * mid) < c) lo = mid + 1; else hi = mid; }
            int start = U16(starts + 2 * lo);
            if (U16(ends + 2 * lo) < c || start > c) return 0;
            int delta = S16(deltas + 2 * lo), range = U16(ranges + 2 * lo);
            if (range == 0) return (ushort)((c + delta) & 0xFFFF);
            int at = ranges + 2 * lo + range + 2 * (c - start);
            if (at + 1 >= data.Length) return 0;
            int g = U16(at);
            return g == 0 ? (ushort)0 : (ushort)((g + delta) & 0xFFFF);
        }
        ushort Lookup12(int c) {
            int groups = (int)U32(cmap + 12), lo = 0, hi = groups - 1;
            while (lo <= hi) {
                int mid = (lo + hi) / 2, g = cmap + 16 + 12 * mid;
                if (c < U32(g)) hi = mid - 1;
                else if (c > U32(g + 4)) lo = mid + 1;
                else return (ushort)(U32(g + 8) + (uint)(c - (int)U32(g)));
            }
            return 0;
        }
        // Advance width in font units.
        public int Advance(ushort gid) {
            int hmtx = Table("hmtx"), i = Math.Min(gid, hMetrics - 1);
            return U16(hmtx + 4 * i);
        }

        int GlyphOffset(int gid) {
            int loca = Table("loca");
            return longLoca ? (int)U32(loca + 4 * gid) : U16(loca + 2 * gid) * 2;
        }

        // A font program with every glyph index kept, but outlines only for the glyphs used (and their components).
        public byte[] Subset(IEnumerable<ushort> used) {
            int glyf = Table("glyf");
            var keep = new HashSet<int> { 0 };
            var queue = new Queue<int>(used.Select(g => (int)g));
            while (queue.Count > 0) {
                int g = queue.Dequeue();
                if (g >= NumGlyphs || !keep.Add(g) && g != 0) continue;
                int start = GlyphOffset(g), end = GlyphOffset(g + 1);
                if (end - start < 10 || S16(glyf + start) >= 0) continue;
                // A composite glyph is built from other glyphs, which must come along.
                int p = glyf + start + 10;
                while (p + 4 <= glyf + end) {
                    int flags = U16(p), component = U16(p + 2);
                    if (!keep.Contains(component)) queue.Enqueue(component);
                    p += 4 + ((flags & 0x0001) != 0 ? 4 : 2) + ((flags & 0x0008) != 0 ? 2 : (flags & 0x0040) != 0 ? 4 : (flags & 0x0080) != 0 ? 8 : 0);
                    if ((flags & 0x0020) == 0) break;
                }
            }
            var newGlyf = new MemoryStream();
            var newLoca = new byte[4 * (NumGlyphs + 1)];
            for (int g = 0; g < NumGlyphs; g++) {
                PutU32(newLoca, 4 * g, (uint)newGlyf.Length);
                if (!keep.Contains(g)) continue;
                int start = GlyphOffset(g), end = GlyphOffset(g + 1);
                if (end <= start || glyf + end > data.Length) continue;
                newGlyf.Write(data, glyf + start, end - start);
                while (newGlyf.Length % 4 != 0) newGlyf.WriteByte(0);
            }
            PutU32(newLoca, 4 * NumGlyphs, (uint)newGlyf.Length);
            var parts = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            // Renderers such as DirectWrite refuse fonts without cmap, name, OS/2 and post, so those come along unchanged.
            foreach (string tag in new[] { "head", "hhea", "maxp", "hmtx", "cvt ", "fpgm", "prep", "cmap", "name", "OS/2", "post" }) {
                int t = Table(tag);
                if (t < 0) continue;
                var copy = new byte[Length(tag)];
                Buffer.BlockCopy(data, t, copy, 0, copy.Length);
                parts[tag] = copy;
            }
            // Long glyph offsets, and no checksum adjustment until the whole font is known.
            PutU32(parts["head"], 8, 0); parts["head"][50] = 0; parts["head"][51] = 1;
            parts["loca"] = newLoca;
            parts["glyf"] = newGlyf.ToArray();
            return Build(parts);
        }

        static byte[] Build(SortedDictionary<string, byte[]> parts) {
            int n = parts.Count, power = 1, log = 0;
            while (power * 2 <= n) { power *= 2; log++; }
            int offset = 12 + 16 * n;
            var output = new MemoryStream();
            var header = new byte[offset];
            PutU32(header, 0, 0x00010000);
            header[4] = (byte)(n >> 8); header[5] = (byte)n;
            header[6] = (byte)(power * 16 >> 8); header[7] = (byte)(power * 16);
            header[8] = 0; header[9] = (byte)log;
            header[10] = (byte)((n * 16 - power * 16) >> 8); header[11] = (byte)(n * 16 - power * 16);
            int i = 0, headAt = 0;
            foreach (var p in parts) {
                int rec = 12 + 16 * i++;
                Buffer.BlockCopy(Encoding.ASCII.GetBytes(p.Key), 0, header, rec, 4);
                PutU32(header, rec + 4, Sum(p.Value));
                PutU32(header, rec + 8, (uint)offset);
                PutU32(header, rec + 12, (uint)p.Value.Length);
                if (p.Key == "head") headAt = offset;
                offset += (p.Value.Length + 3) & ~3;
            }
            output.Write(header, 0, header.Length);
            foreach (var p in parts) {
                output.Write(p.Value, 0, p.Value.Length);
                while (output.Length % 4 != 0) output.WriteByte(0);
            }
            byte[] font = output.ToArray();
            PutU32(font, headAt + 8, 0xB1B0AFBA - Sum(font));
            return font;
        }
        static uint Sum(byte[] b) {
            uint sum = 0;
            for (int i = 0; i < b.Length; i += 4)
                sum += (uint)(b[i] << 24 | (i + 1 < b.Length ? b[i + 1] << 16 : 0) | (i + 2 < b.Length ? b[i + 2] << 8 : 0) | (i + 3 < b.Length ? b[i + 3] : 0));
            return sum;
        }
        static void PutU32(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
    }

    // Typesets a book as an A5 PDF: a title page, contents with page numbers and links, then each chapter
    // from a new page with its title, justified paragraphs, a running chapter title and page numbers.
    // Text stays text: the font subset is embedded with a Unicode map, so it can be searched and copied.
    public static class PdfBook {
        const double PageW = 419.53, PageH = 595.28, Left = 52, Right = 52, Top = 62, Bottom = 66;
        const double BodySize = 11.5, Leading = BodySize * 1.78, HeadSize = 17, HeadLeading = HeadSize * 1.45, MetaSize = 8.5;
        const string NoStart = "，。、；：？！）》」』】〕〉’”…—·,.;:?!)]}%～";
        const string NoEnd = "（《「『【〔〈‘“([{";
        const double Ink = .13, Grey = .55, RuleGrey = .78;

        sealed class Glyph { public ushort Id; public int Code; public double Width; }
        sealed class Unit { public List<Glyph> Glyphs = new List<Glyph>(); public double Width; public bool Space; public char First; }
        sealed class Line { public List<Glyph> Glyphs = new List<Glyph>(); public double Width, Indent; public bool Last; }
        sealed class Page {
            public StringBuilder Ops = new StringBuilder();
            public List<string> Links = new List<string>();
            public string Running;
            public bool Numbered = true;
        }

        public static int LastPageCount { get; private set; }

        public static void Write(string path, string title, string author, IList<TextChapter> chapters, bool indent, bool removeBlankLines, PdfFontChoice choice) {
            if (choice == null) throw new InvalidDataException(Lang.L("没有找到可嵌入 PDF 的中文字体。", "No Chinese font that can be embedded in a PDF was found."));
            int face;
            var font = TrueTypeFont.Load(File.ReadAllBytes(choice.Path), choice.Face) ?? TrueTypeFont.LoadBest(choice.Path, out face);
            if (font == null) throw new InvalidDataException(Lang.L("这个字体不能嵌入 PDF：", "This font cannot be embedded in a PDF: ") + choice.Path);
            var w = new Writer(font);
            bool chinese = (title + string.Concat(chapters.Take(3).Select(c => c.Heading))).Any(c => c >= 0x4E00 && c <= 0x9FFF);
            double width = PageW - Left - Right;

            // Chapters first, so the contents can give their page numbers.
            var body = new List<Page>();
            var starts = new List<int>();
            var startY = new List<double>();
            foreach (var c in chapters) {
                var page = new Page { Numbered = true };
                body.Add(page);
                starts.Add(body.Count - 1);
                double y = PageH - Top - 64;
                startY.Add(y + HeadSize);
                foreach (var line in w.Break(c.Heading, HeadSize, width, 0)) {
                    w.Draw(page, line, Left, y, HeadSize, false, true, Ink);
                    y -= HeadLeading;
                }
                y += HeadLeading - HeadSize * .9;
                page.Ops.AppendFormat(CultureInfo.InvariantCulture, "{0} G 0.6 w {1:0.##} {2:0.##} m {3:0.##} {2:0.##} l S\n", RuleGrey, Left, y, Left + 36);
                y -= 30;
                var paragraphs = Conversion.Paragraphs(c.Body, removeBlankLines);
                if (paragraphs.Count == 1 && paragraphs[0] == c.Heading) paragraphs.Clear();
                foreach (string p in paragraphs) {
                    if (p.Length == 0) { y -= Leading * .6; continue; }
                    foreach (var line in w.Break(p, BodySize, width, indent ? BodySize * 2 : 0)) {
                        if (y < Bottom + BodySize * .2) {
                            page = new Page { Running = c.Heading };
                            body.Add(page);
                            y = PageH - Top - BodySize;
                        }
                        w.Draw(page, line, Left, y, BodySize, !line.Last, false, Ink);
                        y -= Leading;
                    }
                    if (!indent) y -= Leading * .45;
                }
            }

            // Title page and contents.
            var front = new List<Page>();
            var cover = new Page { Numbered = false };
            front.Add(cover);
            double ty = PageH * .64;
            foreach (var line in w.Break(title, 25, width - 30, 0)) {
                w.Draw(cover, line, (PageW - line.Width) / 2, ty, 25, false, true, Ink);
                ty -= 25 * 1.5;
            }
            ty += 25 * 1.5 - 30;
            cover.Ops.AppendFormat(CultureInfo.InvariantCulture, "{0} G 0.8 w {1:0.##} {2:0.##} m {3:0.##} {2:0.##} l S\n", RuleGrey, PageW / 2 - 22, ty, PageW / 2 + 22);
            if (!string.IsNullOrEmpty(author)) {
                foreach (var line in w.Break(author, 12.5, width, 0)) {
                    ty -= 34;
                    w.Draw(cover, line, (PageW - line.Width) / 2, ty, 12.5, false, false, Grey);
                }
            }
            const double TocSize = 10.5, TocLeading = 23;
            double firstTop = PageH - Top - 64 - HeadLeading - 30, nextTop = PageH - Top - TocSize;
            int perFirst = (int)((firstTop - Bottom) / TocLeading) + 1, perPage = (int)((nextTop - Bottom) / TocLeading) + 1;
            int tocPages = chapters.Count <= perFirst ? 1 : 1 + (chapters.Count - perFirst + perPage - 1) / perPage;
            int firstBody = 1 + tocPages;
            string contents = chinese ? "目录" : "Contents";
            var toc = new Page();
            front.Add(toc);
            w.Draw(toc, w.Break(contents, HeadSize, width, 0)[0], Left, PageH - Top - 64, HeadSize, false, true, Ink);
            double cy = firstTop;
            int onPage = 0, capacity = perFirst;
            for (int i = 0; i < chapters.Count; i++) {
                if (onPage == capacity) { toc = new Page { Running = contents }; front.Add(toc); cy = nextTop; onPage = 0; capacity = perPage; }
                onPage++;
                string number = (firstBody + starts[i] + 1).ToString(CultureInfo.InvariantCulture);
                var num = w.Break(number, TocSize, width, 0)[0];
                var name = w.Fit(chapters[i].Heading, TocSize, width - num.Width - 28);
                w.Draw(toc, name, Left, cy, TocSize, false, false, Ink);
                w.Draw(toc, num, PageW - Right - num.Width, cy, TocSize, false, false, Grey);
                w.Leaders(toc, Left + name.Width + 8, PageW - Right - num.Width - 8, cy, TocSize);
                toc.Links.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.##} {1:0.##} {2:0.##} {3:0.##}|{4}|{5:0.##}",
                    Left, cy - 6, PageW - Right, cy + TocSize + 2, firstBody + starts[i], startY[i]));
                cy -= TocLeading;
            }

            var pages = front.Concat(body).ToList();
            w.Save(path, pages, title, author, chapters.Select((c, i) => new KeyValuePair<string, int[]>(c.Heading, new[] { firstBody + starts[i], (int)startY[i] })).ToList(), chinese);
            LastPageCount = pages.Count;
        }

        sealed class Writer {
            readonly TrueTypeFont font;
            readonly Dictionary<ushort, int> unicode = new Dictionary<ushort, int>();
            public Writer(TrueTypeFont f) { font = f; }

            Glyph Make(int code, double size) {
                ushort id = font.Glyph(code);
                if (id == 0 && code == 0x3000) id = font.Glyph(' ');
                if (id != 0 && !unicode.ContainsKey(id)) unicode[id] = code;
                return new Glyph { Id = id, Code = code, Width = font.Advance(id) * size / font.UnitsPerEm };
            }
            static bool WordChar(int c) { return c < 0x2E80 && (char.IsLetterOrDigit((char)c) || c == '\'' || c == '’' || c == '-') && c != '—'; }

            List<Unit> Units(string text, double size) {
                var units = new List<Unit>();
                Unit word = null;
                for (int i = 0; i < text.Length; i++) {
                    int code = text[i];
                    if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) code = char.ConvertToUtf32(text[i], text[++i]);
                    if (code == '\t') code = ' ';
                    if (code < 32) continue;
                    var g = Make(code, size);
                    if (WordChar(code)) {
                        if (word == null) { word = new Unit { First = (char)code }; units.Add(word); }
                        word.Glyphs.Add(g); word.Width += g.Width;
                        continue;
                    }
                    word = null;
                    var u = new Unit { Space = code == ' ', First = code > 0xFFFF ? 'x' : (char)code, Width = g.Width };
                    u.Glyphs.Add(g);
                    units.Add(u);
                }
                return units;
            }

            // Lines of at most `width`: Chinese breaks between any characters, Latin words stay whole, and
            // closing punctuation never starts a line (it may hang a little past the margin instead).
            public List<Line> Break(string text, double size, double width, double firstIndent) {
                var lines = new List<Line>();
                var units = Units(text, size);
                var line = new Line { Indent = firstIndent };
                Action finish = () => {
                    while (line.Glyphs.Count > 0 && line.Glyphs[line.Glyphs.Count - 1].Code == ' ') { line.Width -= line.Glyphs[line.Glyphs.Count - 1].Width; line.Glyphs.RemoveAt(line.Glyphs.Count - 1); }
                    lines.Add(line);
                    line = new Line();
                };
                for (int i = 0; i < units.Count; i++) {
                    var u = units[i];
                    if (u.Space && line.Glyphs.Count == 0) continue;
                    double room = width - line.Indent;
                    if (line.Width + u.Width <= room + .01) { Add(line, u); continue; }
                    if (u.Glyphs.Count > 1 && u.Width > room) {
                        // A word longer than a whole line is broken by letters.
                        foreach (var g in u.Glyphs) {
                            if (line.Width + g.Width > width - line.Indent && line.Glyphs.Count > 0) finish();
                            line.Glyphs.Add(g); line.Width += g.Width;
                        }
                        continue;
                    }
                    if (NoStart.IndexOf(u.First) >= 0 && line.Glyphs.Count > 0 && line.Width + u.Width <= room + size) { Add(line, u); finish(); continue; }
                    var carry = new List<Glyph>();
                    if (NoStart.IndexOf(u.First) >= 0 && line.Glyphs.Count > 1) { carry.Add(Pop(line)); }
                    while (line.Glyphs.Count > 1 && NoEnd.IndexOf(Last(line)) >= 0 && carry.Count < 3) carry.Insert(0, Pop(line));
                    if (line.Glyphs.Count > 0) finish();
                    foreach (var g in carry) { line.Glyphs.Add(g); line.Width += g.Width; }
                    if (!u.Space) Add(line, u);
                }
                if (line.Glyphs.Count > 0 || lines.Count == 0) finish();
                lines[lines.Count - 1].Last = true;
                return lines;
            }
            static void Add(Line line, Unit u) { line.Glyphs.AddRange(u.Glyphs); line.Width += u.Width; }
            static char Last(Line line) { int c = line.Glyphs[line.Glyphs.Count - 1].Code; return c > 0xFFFF ? 'x' : (char)c; }
            static Glyph Pop(Line line) { var g = line.Glyphs[line.Glyphs.Count - 1]; line.Glyphs.RemoveAt(line.Glyphs.Count - 1); line.Width -= g.Width; return g; }

            // One line, cut short with "…" when it is wider than width.
            public Line Fit(string text, double size, double width) {
                var all = Units(text, size).SelectMany(u => u.Glyphs).ToList();
                var line = new Line { Last = true };
                double total = all.Sum(g => g.Width);
                if (total <= width) { line.Glyphs = all; line.Width = total; return line; }
                var dots = Make('…', size);
                foreach (var g in all) {
                    if (line.Width + g.Width + dots.Width > width) break;
                    line.Glyphs.Add(g); line.Width += g.Width;
                }
                line.Glyphs.Add(dots); line.Width += dots.Width;
                return line;
            }

            public void Draw(Page page, Line line, double x, double y, double size, bool justify, bool bold, double grey) {
                if (line.Glyphs.Count == 0) return;
                double spacing = 0, room = PageW - Left - Right - line.Indent;
                if (justify && line.Glyphs.Count > 1) {
                    spacing = (room - line.Width) / (line.Glyphs.Count - 1);
                    if (spacing > size * .6) spacing = 0;
                }
                var hex = new StringBuilder(line.Glyphs.Count * 4);
                foreach (var g in line.Glyphs) hex.Append(g.Id.ToString("X4"));
                page.Ops.AppendFormat(CultureInfo.InvariantCulture, "BT {0} g {0} G /F1 {1:0.##} Tf {2:0.###} Tc {3} {4:0.##} {5:0.##} Td <{6}> Tj ET\n",
                    grey, size, spacing, bold ? "2 Tr " + (size * .028).ToString("0.###", CultureInfo.InvariantCulture) + " w" : "0 Tr", x + line.Indent, y, hex);
            }

            public void Leaders(Page page, double from, double to, double y, double size) {
                var dot = Make('.', size);
                const double step = 4.2;
                int n = (int)((to - from) / step);
                if (n < 2) return;
                var hex = new StringBuilder();
                for (int i = 0; i < n; i++) hex.Append(dot.Id.ToString("X4"));
                page.Ops.AppendFormat(CultureInfo.InvariantCulture, "BT {0} g /F1 {1:0.##} Tf {2:0.###} Tc {3:0.##} {4:0.##} Td <{5}> Tj ET\n",
                    RuleGrey * .8, size, step - dot.Width, to - n * step, y, hex);
            }

            void Meta(Page page, string text, double y, double grey) {
                var line = Fit(text, MetaSize, PageW - Left - Right);
                Draw(page, line, (PageW - line.Width) / 2, y, MetaSize, false, false, grey);
            }

            public void Save(string path, List<Page> pages, string title, string author, List<KeyValuePair<string, int[]>> outline, bool chinese) {
                for (int i = 0; i < pages.Count; i++) {
                    if (pages[i].Running != null) Meta(pages[i], pages[i].Running, PageH - 36, Grey);
                    if (pages[i].Numbered) Meta(pages[i], (i + 1).ToString(CultureInfo.InvariantCulture), 34, Grey);
                }
                var pdf = new PdfObjects();
                int catalog = pdf.Reserve(), pagesRoot = pdf.Reserve(), info = pdf.Reserve(), type0 = pdf.Reserve(), cid = pdf.Reserve(),
                    descriptor = pdf.Reserve(), file = pdf.Reserve(), toUnicode = pdf.Reserve(), outlines = pdf.Reserve();
                var pageIds = pages.Select(p => pdf.Reserve()).ToList();
                double scale = 1000.0 / font.UnitsPerEm;
                string tag = new string(Enumerable.Range(0, 6).Select(i => (char)('A' + (Math.Abs((title ?? "").GetHashCode() + i * 7919) / (i + 1)) % 26)).ToArray());
                string baseFont = "/" + tag + "+" + font.PostScriptName;
                var used = unicode.Keys.OrderBy(g => g).ToList();
                byte[] subset = font.Subset(used);
                pdf.Stream(file, "/Length1 " + subset.Length, subset);
                pdf.Set(descriptor, string.Format(CultureInfo.InvariantCulture,
                    "<< /Type /FontDescriptor /FontName {0} /Flags 4 /FontBBox [{1} {2} {3} {4}] /ItalicAngle 0 /Ascent {5} /Descent {6} /CapHeight {7} /StemV 80 /FontFile2 {8} 0 R >>",
                    baseFont, (int)(font.XMin * scale), (int)(font.YMin * scale), (int)(font.XMax * scale), (int)(font.YMax * scale),
                    (int)(font.Ascent * scale), (int)(font.Descent * scale), (int)(font.CapHeight * scale), file));
                var widths = new StringBuilder();
                foreach (var g in used) widths.Append(g).Append(" [").Append((int)Math.Round(font.Advance(g) * scale)).Append("] ");
                pdf.Set(cid, "<< /Type /Font /Subtype /CIDFontType2 /BaseFont " + baseFont + " /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >>"
                    + " /FontDescriptor " + descriptor + " 0 R /DW 1000 /W [" + widths + "] /CIDToGIDMap /Identity >>");
                pdf.Set(type0, "<< /Type /Font /Subtype /Type0 /BaseFont " + baseFont + " /Encoding /Identity-H /DescendantFonts [" + cid + " 0 R] /ToUnicode " + toUnicode + " 0 R >>");
                var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n"
                    + "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
                for (int i = 0; i < used.Count; i += 100) {
                    var chunk = used.Skip(i).Take(100).ToList();
                    cmap.Append(chunk.Count).Append(" beginbfchar\n");
                    foreach (var g in chunk) cmap.Append('<').Append(g.ToString("X4")).Append("> <").Append(Utf16Hex(char.ConvertFromUtf32(unicode[g]))).Append(">\n");
                    cmap.Append("endbfchar\n");
                }
                cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
                pdf.Stream(toUnicode, "", Encoding.ASCII.GetBytes(cmap.ToString()));

                for (int i = 0; i < pages.Count; i++) {
                    int contentId = pdf.Reserve();
                    pdf.Stream(contentId, "", Encoding.ASCII.GetBytes(pages[i].Ops.ToString()));
                    var annots = new StringBuilder();
                    foreach (string link in pages[i].Links) {
                        string[] parts = link.Split('|');
                        int target = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        int a = pdf.Reserve();
                        pdf.Set(a, "<< /Type /Annot /Subtype /Link /Rect [" + parts[0] + "] /Border [0 0 0] /Dest [" + pageIds[target] + " 0 R /XYZ 0 " + parts[2] + " 0] >>");
                        annots.Append(a).Append(" 0 R ");
                    }
                    pdf.Set(pageIds[i], string.Format(CultureInfo.InvariantCulture,
                        "<< /Type /Page /Parent {0} 0 R /MediaBox [0 0 {1:0.##} {2:0.##}] /Resources << /Font << /F1 {3} 0 R >> >> /Contents {4} 0 R{5} >>",
                        pagesRoot, PageW, PageH, type0, contentId, annots.Length > 0 ? " /Annots [" + annots + "]" : ""));
                }
                pdf.Set(pagesRoot, "<< /Type /Pages /Kids [" + string.Join(" ", pageIds.Select(p => p + " 0 R")) + "] /Count " + pages.Count + " >>");

                var items = outline.Select(o => pdf.Reserve()).ToList();
                for (int i = 0; i < items.Count; i++) {
                    pdf.Set(items[i], "<< /Title <" + Utf16Hex("\uFEFF" + outline[i].Key) + "> /Parent " + outlines + " 0 R"
                        + (i > 0 ? " /Prev " + items[i - 1] + " 0 R" : "") + (i + 1 < items.Count ? " /Next " + items[i + 1] + " 0 R" : "")
                        + " /Dest [" + pageIds[outline[i].Value[0]] + " 0 R /XYZ 0 " + outline[i].Value[1] + " 0] >>");
                }
                pdf.Set(outlines, items.Count == 0 ? "<< /Type /Outlines /Count 0 >>"
                    : "<< /Type /Outlines /First " + items[0] + " 0 R /Last " + items[items.Count - 1] + " 0 R /Count " + items.Count + " >>");
                pdf.Set(catalog, "<< /Type /Catalog /Pages " + pagesRoot + " 0 R /Outlines " + outlines + " 0 R /PageMode /UseOutlines"
                    + " /ViewerPreferences << /DisplayDocTitle true >> /Lang (" + (chinese ? "zh-CN" : "en") + ") >>");
                pdf.Set(info, "<< /Title <" + Utf16Hex("\uFEFF" + title) + ">" + (string.IsNullOrEmpty(author) ? "" : " /Author <" + Utf16Hex("\uFEFF" + author) + ">")
                    + " /Creator (WRead) /Producer (WRead) /CreationDate (D:" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ") >>");
                pdf.Save(path, catalog, info);
            }

            static string Utf16Hex(string s) {
                var b = new StringBuilder();
                foreach (char c in s) b.Append(((int)c).ToString("X4"));
                return b.ToString();
            }
        }

        // Numbered PDF objects, written with a cross-reference table.
        sealed class PdfObjects {
            readonly List<byte[]> objects = new List<byte[]>();
            public int Reserve() { objects.Add(null); return objects.Count; }
            public void Set(int id, string dictionary) { objects[id - 1] = Encoding.ASCII.GetBytes(id + " 0 obj\n" + dictionary + "\nendobj\n"); }
            public void Stream(int id, string extra, byte[] data) {
                byte[] packed = Zlib(data);
                var ms = new MemoryStream();
                byte[] head = Encoding.ASCII.GetBytes(id + " 0 obj\n<< /Length " + packed.Length + " /Filter /FlateDecode " + extra + " >>\nstream\n");
                ms.Write(head, 0, head.Length); ms.Write(packed, 0, packed.Length);
                byte[] tail = Encoding.ASCII.GetBytes("\nendstream\nendobj\n");
                ms.Write(tail, 0, tail.Length);
                objects[id - 1] = ms.ToArray();
            }
            public void Save(string path, int root, int info) {
                using (var f = File.Create(path)) {
                    byte[] header = { (byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-', (byte)'1', (byte)'.', (byte)'7', (byte)'\n', (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' };
                    f.Write(header, 0, header.Length);
                    var offsets = new long[objects.Count];
                    for (int i = 0; i < objects.Count; i++) {
                        offsets[i] = f.Position;
                        byte[] o = objects[i] ?? Encoding.ASCII.GetBytes((i + 1) + " 0 obj\nnull\nendobj\n");
                        f.Write(o, 0, o.Length);
                    }
                    long xref = f.Position;
                    var t = new StringBuilder("xref\n0 " + (objects.Count + 1) + "\n0000000000 65535 f \n");
                    foreach (long o in offsets) t.Append(o.ToString("D10")).Append(" 00000 n \n");
                    t.Append("trailer\n<< /Size " + (objects.Count + 1) + " /Root " + root + " 0 R /Info " + info + " 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
                    byte[] tail = Encoding.ASCII.GetBytes(t.ToString());
                    f.Write(tail, 0, tail.Length);
                }
            }
            static byte[] Zlib(byte[] data) {
                var ms = new MemoryStream();
                ms.WriteByte(0x78); ms.WriteByte(0xDA);
                using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true)) d.Write(data, 0, data.Length);
                uint a = 1, b = 0;
                foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
                uint adler = b << 16 | a;
                ms.WriteByte((byte)(adler >> 24)); ms.WriteByte((byte)(adler >> 16)); ms.WriteByte((byte)(adler >> 8)); ms.WriteByte((byte)adler);
                return ms.ToArray();
            }
        }
    }
}
