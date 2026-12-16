using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WRead {
    // Reads the text of a PDF, page by page with a line break at the end of each printed line, for conversion.
    // Windows has no PDF text API apart from the search filter, which runs all lines together, so this reads
    // the file itself: objects are found by scanning (which also copes with damaged cross-reference tables),
    // streams are inflated, standard encryption without an open password is undone, and text is mapped to
    // Unicode through each font's ToUnicode map, its CMap or its encoding.
    // A PDF page's text as the reading view uses it: for selecting, copying and searching it over the drawn page.
    // Positions are fractions of the page as shown (its crop box, turned by /Rotate), from 0,0 at the top left to 1,1.
    public sealed class PdfPageLayout {
        public static readonly PdfPageLayout Empty = new PdfPageLayout();
        // The text in drawing order, a line break after each printed line.
        public string Text = "";
        // Left, top, right and bottom of each character of Text; NaN for spaces and line breaks added between pieces.
        public float[] Boxes = new float[0];
        // Where images are drawn, so recolouring the page for the theme can leave them as they are.
        public List<PdfPicture> Pictures = new List<PdfPicture>();
    }
    public sealed class PdfPicture {
        public double Left, Top, Right, Bottom;
        // The image has a soft mask or colour key, so the paper shows through parts of its box.
        public bool Transparent;
    }

    public sealed class PdfTextReader {
        sealed class Ref { public int Num, Gen; }
        sealed class Name { public string Value; public override string ToString() { return Value; } }
        sealed class PdfString { public byte[] Bytes; }
        sealed class Operator { public string Value; }
        sealed class PdfStream { public Dictionary<string, object> Dict; public byte[] Raw; public int Num, Gen; }

        readonly byte[] data;
        readonly Dictionary<int, int> offsets = new Dictionary<int, int>();
        readonly Dictionary<int, int[]> packed = new Dictionary<int, int[]>();
        readonly Dictionary<int, object> cache = new Dictionary<int, object>();
        readonly Dictionary<int, List<object>> streamObjects = new Dictionary<int, List<object>>();
        Decryptor crypt;
        int encryptNum = -1;

        PdfTextReader(byte[] bytes) { data = bytes; }

        public static List<string> Read(string path) {
            var r = new PdfTextReader(File.ReadAllBytes(path));
            return r.Pages();
        }
        // A reader for one page at a time (Layout), for the reading view.
        public static PdfTextReader Open(string path) {
            var r = new PdfTextReader(File.ReadAllBytes(path));
            r.Prepare();
            return r;
        }
        List<Dictionary<string, object>> pageList;
        public int PageCount { get { return pageList.Count; } }
        public bool Incomplete { get; private set; }

        List<string> Pages() {
            Prepare();
            var result = new List<string>();
            foreach (var page in pageList) {
                var text = new PageText();
                try {
                    var resources = Get(page, "Resources") as Dictionary<string, object>;
                    Run(ContentOf(Get(page, "Contents")), resources, Matrix.Identity, text, 0, null, null);
                } catch (InvalidDataException) { throw; } catch (Exception) { Incomplete = true; }
                if (Incomplete) throw new InvalidDataException(Lang.L("无法完整提取 PDF 第 " + (result.Count + 1) + " 页的文字。",
                    "Incomplete text extraction on PDF page " + (result.Count + 1) + "."));
                result.Add(text.ToString());
            }
            return result;
        }

        // Where a page's characters and pictures are, as fractions of the page as shown.
        public PdfPageLayout Layout(int index) {
            var page = pageList[index];
            var media = Box(page, "MediaBox") ?? new[] { 0.0, 0, 612, 792 };
            var crop = Box(page, "CropBox");
            if (crop != null) {
                crop = new[] { Math.Max(crop[0], media[0]), Math.Max(crop[1], media[1]), Math.Min(crop[2], media[2]), Math.Min(crop[3], media[3]) };
                if (crop[2] - crop[0] < 1 || crop[3] - crop[1] < 1) crop = null;
            }
            var box = crop ?? media;
            object turn = Get(page, "Rotate");
            int rotate = turn is double ? ((int)Math.Round((double)turn / 90) % 4 + 4) % 4 * 90 : 0;
            var layout = new LayoutBuilder(box, rotate);
            try {
                var resources = Get(page, "Resources") as Dictionary<string, object>;
                Run(ContentOf(Get(page, "Contents")), resources, Matrix.Identity, null, 0, null, layout);
            } catch (Exception) { Incomplete = true; }
            return layout.Finish();
        }
        // A rectangle [x1 y1 x2 y2] with its corners in order, or null.
        double[] Box(Dictionary<string, object> d, string key) {
            var list = Get(d, key) as List<object>;
            if (list == null || list.Count < 4) return null;
            var v = list.Take(4).Select(o => Num(Resolve(o))).ToArray();
            var r = new[] { Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Max(v[0], v[2]), Math.Max(v[1], v[3]) };
            return r[2] - r[0] < 1 || r[3] - r[1] < 1 ? null : r;
        }

        void Prepare() {
            Scan();
            Dictionary<string, object> trailer = Trailer();
            object enc = trailer == null ? null : Get(trailer, "Encrypt");
            if (enc != null) {
                var encRef = trailer["Encrypt"] as Ref;
                if (encRef != null) encryptNum = encRef.Num;
                var ids = trailer.ContainsKey("ID") ? Resolve(trailer["ID"]) as List<object> : null;
                byte[] id = ids != null && ids.Count > 0 && ids[0] is PdfString ? ((PdfString)ids[0]).Bytes : new byte[0];
                crypt = Decryptor.Create(enc as Dictionary<string, object>, id);
                if (crypt == null) throw new InvalidDataException(Lang.L("这个 PDF 设有打开密码，无法读取文字。", "This PDF needs a password to open, so its text cannot be read."));
                cache.Clear();
            }
            IndexObjectStreams();
            cache.Clear();
            var root = trailer == null ? null : Get(trailer, "Root") as Dictionary<string, object>;
            if (root == null) root = FindCatalog();
            if (root == null) throw new InvalidDataException(Lang.L("无法读取这个 PDF 文件。", "This PDF file cannot be read."));
            var pages = new List<Dictionary<string, object>>();
            CollectPages(Get(root, "Pages") as Dictionary<string, object>, null, pages, 0);
            pageList = pages;
        }

        // ---------- Finding objects ----------
        static bool White(byte b) { return b == 0 || b == 9 || b == 10 || b == 12 || b == 13 || b == 32; }
        static bool Delim(byte b) { return b == '(' || b == ')' || b == '<' || b == '>' || b == '[' || b == ']' || b == '{' || b == '}' || b == '/' || b == '%'; }
        static bool Digit(byte b) { return b >= '0' && b <= '9'; }

        // Every "n g obj" in the file; later definitions (incremental updates) replace earlier ones.
        void Scan() {
            for (int i = 1; i + 3 <= data.Length; i++) {
                if (data[i] != 'o' || data[i + 1] != 'b' || data[i + 2] != 'j') continue;
                if (i + 3 < data.Length && !White(data[i + 3]) && !Delim(data[i + 3])) continue;
                int p = i - 1;
                if (!White(data[p])) continue;
                while (p > 0 && White(data[p])) p--;
                int genEnd = p;
                while (p > 0 && Digit(data[p])) p--;
                if (p == genEnd || !White(data[p])) continue;
                while (p > 0 && White(data[p])) p--;
                int numEnd = p;
                while (p > 0 && Digit(data[p])) p--;
                int start = Digit(data[p]) ? p : p + 1;
                if (start > numEnd || (start > 0 && !White(data[start - 1]) && !Delim(data[start - 1]))) continue;
                int num;
                if (!int.TryParse(Encoding.ASCII.GetString(data, start, numEnd - start + 1), out num)) continue;
                offsets[num] = start;
            }
        }

        // Objects packed into object streams, unless also written directly. Runs once the encryption key is known.
        void IndexObjectStreams() {
            foreach (var entry in offsets.ToList()) {
                var s = ParseAt(entry.Value, false) as PdfStream;
                if (s == null || !(s.Dict.ContainsKey("Type") && s.Dict["Type"] is Name && ((Name)s.Dict["Type"]).Value == "ObjStm")) continue;
                byte[] body;
                try { body = Decode(s); } catch (Exception) { continue; }
                streamObjects.Remove(entry.Key);
                int n = Int(s.Dict, "N"), first = Int(s.Dict, "First");
                var lex = new Lexer(body, 0);
                for (int k = 0; k < n; k++) {
                    object a = lex.Next(), b = lex.Next();
                    if (!(a is double) || !(b is double)) break;
                    int num = (int)(double)a;
                    if (!offsets.ContainsKey(num) && !packed.ContainsKey(num)) packed[num] = new[] { entry.Key, k, first + (int)(double)b };
                }
            }
        }

        Dictionary<string, object> Trailer() {
            Dictionary<string, object> best = null;
            byte[] word = Encoding.ASCII.GetBytes("trailer");
            for (int i = IndexOf(word, 0); i >= 0; i = IndexOf(word, i + 1)) {
                var lex = new Lexer(data, i + word.Length);
                var d = lex.Next() as Dictionary<string, object>;
                if (d != null && d.ContainsKey("Root")) best = d;
            }
            if (best != null) return best;
            // Cross-reference streams carry the trailer entries in their dictionary.
            int at = -1;
            foreach (var e in offsets) {
                var s = ParseAt(e.Value, false) as PdfStream;
                if (s != null && s.Dict.ContainsKey("Type") && s.Dict["Type"] is Name && ((Name)s.Dict["Type"]).Value == "XRef" && s.Dict.ContainsKey("Root") && e.Value > at) {
                    at = e.Value; best = s.Dict;
                }
            }
            return best;
        }

        Dictionary<string, object> FindCatalog() {
            foreach (int num in offsets.Keys.Concat(packed.Keys).ToList()) {
                var d = Object(num) as Dictionary<string, object>;
                if (d != null && d.ContainsKey("Type") && d["Type"] is Name && ((Name)d["Type"]).Value == "Catalog") return d;
            }
            return null;
        }

        int IndexOf(byte[] word, int from) {
            for (int i = from; i + word.Length <= data.Length; i++) {
                int k = 0;
                while (k < word.Length && data[i + k] == word[k]) k++;
                if (k == word.Length) return i;
            }
            return -1;
        }

        object Object(int num) {
            object o;
            if (cache.TryGetValue(num, out o)) return o;
            cache[num] = null;
            int at;
            if (offsets.TryGetValue(num, out at)) o = ParseAt(at, true);
            else {
                int[] where;
                if (packed.TryGetValue(num, out where)) {
                    List<object> list;
                    if (!streamObjects.TryGetValue(where[0], out list)) {
                        list = new List<object>();
                        var s = Object(where[0]) as PdfStream;
                        if (s != null) {
                            byte[] body = Decode(s);
                            var lex = new Lexer(body, 0);
                            int n = Int(s.Dict, "N"), first = Int(s.Dict, "First");
                            var starts = new List<int>();
                            for (int k = 0; k < n; k++) { lex.Next(); object b = lex.Next(); starts.Add(b is double ? first + (int)(double)b : -1); }
                            foreach (int st in starts) { object v = null; if (st >= 0 && st < body.Length) try { v = new Lexer(body, st).Next(); } catch (Exception) { } list.Add(v); }
                        }
                        streamObjects[where[0]] = list;
                    }
                    o = where[1] < list.Count ? list[where[1]] : null;
                }
            }
            cache[num] = o;
            return o;
        }

        // Parses "n g obj …" at offset; decrypts strings when asked (not while still looking for the encryption dictionary).
        object ParseAt(int offset, bool decrypt) {
            try {
                var lex = new Lexer(data, offset);
                object num = lex.Next(), gen = lex.Next(), word = lex.Next();
                if (!(num is double) || !(gen is double) || !(word is Operator) || ((Operator)word).Value != "obj") return null;
                int n = (int)(double)num, g = (int)(double)gen;
                object value = lex.Next();
                var dict = value as Dictionary<string, object>;
                if (dict != null) {
                    int after = lex.Position;
                    object next = lex.Next();
                    if (next is Operator && ((Operator)next).Value == "stream") {
                        int p = lex.Position;
                        if (p < data.Length && data[p] == '\r') p++;
                        if (p < data.Length && data[p] == '\n') p++;
                        int length = -1;
                        object len = dict.ContainsKey("Length") ? dict["Length"] : null;
                        if (len is double) length = (int)(double)len;
                        else if (len is Ref) { int lo; if (offsets.TryGetValue(((Ref)len).Num, out lo)) { var l = ParseAt(lo, false); if (l is double) length = (int)(double)l; } }
                        if (length < 0 || p + length > data.Length || !EndStreamNear(p + length)) length = FindEndStream(p) - p;
                        var raw = new byte[Math.Max(0, length)];
                        Buffer.BlockCopy(data, p, raw, 0, raw.Length);
                        var s = new PdfStream { Dict = dict, Raw = raw, Num = n, Gen = g };
                        if (decrypt && crypt != null && n != encryptNum) Decrypt(dict, n, g);
                        return s;
                    }
                    lex.Position = after;
                }
                if (decrypt && crypt != null && n != encryptNum) value = Decrypt(value, n, g);
                return value;
            } catch (Exception) { return null; }
        }
        bool EndStreamNear(int p) {
            for (int i = p; i < Math.Min(data.Length - 9, p + 12); i++) if (data[i] == 'e' && Encoding.ASCII.GetString(data, i, 9) == "endstream") return true;
            return false;
        }
        int FindEndStream(int p) {
            byte[] word = Encoding.ASCII.GetBytes("endstream");
            int i = IndexOf(word, p);
            if (i < 0) return data.Length;
            while (i > p && (data[i - 1] == '\n' || data[i - 1] == '\r')) i--;
            return i;
        }

        object Decrypt(object v, int num, int gen) {
            var s = v as PdfString;
            if (s != null) { s.Bytes = crypt.Decrypt(s.Bytes, num, gen, false); return s; }
            var list = v as List<object>;
            if (list != null) { for (int i = 0; i < list.Count; i++) list[i] = Decrypt(list[i], num, gen); return list; }
            var dict = v as Dictionary<string, object>;
            if (dict != null) foreach (var k in dict.Keys.ToList()) dict[k] = Decrypt(dict[k], num, gen);
            return v;
        }

        object Resolve(object o) {
            for (int depth = 0; o is Ref && depth < 32; depth++) o = Object(((Ref)o).Num);
            return o;
        }
        object Get(Dictionary<string, object> d, string key) {
            object v;
            return d != null && d.TryGetValue(key, out v) ? Resolve(v) : null;
        }
        int Int(Dictionary<string, object> d, string key) { object v = Get(d, key); return v is double ? (int)(double)v : 0; }
        static string NameOf(object o) { var n = o as Name; return n == null ? null : n.Value; }

        byte[] Decode(PdfStream s) {
            byte[] bytes = s.Raw;
            if (crypt != null && s.Num != encryptNum && NameOf(Get(s.Dict, "Type")) != "XRef") bytes = crypt.Decrypt(bytes, s.Num, s.Gen, true);
            object f = Get(s.Dict, "Filter");
            var filters = f is List<object> ? ((List<object>)f).Select(x => NameOf(Resolve(x))).ToList() : new List<string> { NameOf(f) };
            foreach (string name in filters) {
                if (name == null) continue;
                if (name == "FlateDecode" || name == "Fl") bytes = Inflate(bytes);
                else if (name == "ASCIIHexDecode" || name == "AHx") bytes = Hex(bytes);
                else if (name == "ASCII85Decode" || name == "A85") bytes = Ascii85(bytes);
                else throw new NotSupportedException(name);
            }
            return bytes;
        }
        static byte[] Inflate(byte[] z) {
            int start = z.Length > 2 && (z[0] & 0x0F) == 8 ? 2 : 0;
            using (var input = new MemoryStream(z, start, z.Length - start))
            using (var d = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream()) {
                var buffer = new byte[65536];
                try { int n; while ((n = d.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, n); }
                catch (InvalidDataException) { if (output.Length == 0) throw; }
                return output.ToArray();
            }
        }
        static byte[] Hex(byte[] b) {
            var o = new List<byte>(); int hi = -1;
            foreach (byte c in b) {
                if (c == '>') break;
                int v = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                if (v < 0) continue;
                if (hi < 0) hi = v; else { o.Add((byte)(hi * 16 + v)); hi = -1; }
            }
            if (hi >= 0) o.Add((byte)(hi * 16));
            return o.ToArray();
        }
        static byte[] Ascii85(byte[] b) {
            var o = new List<byte>(); var group = new int[5]; int n = 0;
            for (int i = 0; i < b.Length; i++) {
                byte c = b[i];
                if (c == '~') break;
                if (White(c)) continue;
                if (c == 'z' && n == 0) { o.AddRange(new byte[4]); continue; }
                group[n++] = c - 33;
                if (n == 5) { long v = 0; for (int k = 0; k < 5; k++) v = v * 85 + group[k]; for (int k = 3; k >= 0; k--) o.Add((byte)(v >> (8 * k))); n = 0; }
            }
            if (n > 1) { for (int k = n; k < 5; k++) group[k] = 84; long v = 0; for (int k = 0; k < 5; k++) v = v * 85 + group[k]; for (int k = 0; k < n - 1; k++) o.Add((byte)(v >> (8 * (3 - k)))); }
            return o.ToArray();
        }

        // Page attributes a page takes from the page tree above it when it does not have its own.
        static readonly string[] Inherited = { "Resources", "MediaBox", "CropBox", "Rotate" };
        void CollectPages(Dictionary<string, object> node, Dictionary<string, object> inherited, List<Dictionary<string, object>> pages, int depth) {
            if (node == null || depth > 64 || pages.Count > 20000) return;
            var mine = new Dictionary<string, object>();
            foreach (string key in Inherited) {
                object v = node.ContainsKey(key) ? node[key] : inherited != null && inherited.ContainsKey(key) ? inherited[key] : null;
                if (v != null) mine[key] = v;
            }
            var kids = Get(node, "Kids") as List<object>;
            if (kids == null || NameOf(Get(node, "Type")) == "Page") {
                foreach (var kv in mine) if (!node.ContainsKey(kv.Key)) node[kv.Key] = kv.Value;
                pages.Add(node);
                return;
            }
            foreach (object k in kids) CollectPages(Resolve(k) as Dictionary<string, object>, mine, pages, depth + 1);
        }

        byte[] ContentOf(object contents) {
            var s = contents as PdfStream;
            if (s != null) { try { return Decode(s); } catch (Exception) { Incomplete = true; return new byte[0]; } }
            var list = contents as List<object>;
            if (list == null) return new byte[0];
            var all = new MemoryStream();
            foreach (object part in list) {
                var p = Resolve(part) as PdfStream;
                if (p == null) continue;
                try { byte[] b = Decode(p); all.Write(b, 0, b.Length); all.WriteByte(10); } catch (Exception) { Incomplete = true; }
            }
            return all.ToArray();
        }

        // ---------- Lexer ----------
        sealed class Lexer {
            readonly byte[] b;
            public int Position;
            public Lexer(byte[] bytes, int position) { b = bytes; Position = position; }
            void Skip() {
                while (Position < b.Length) {
                    if (White(b[Position])) Position++;
                    else if (b[Position] == '%') { while (Position < b.Length && b[Position] != '\n' && b[Position] != '\r') Position++; }
                    else break;
                }
            }
            public bool AtEnd { get { Skip(); return Position >= b.Length; } }
            // The next object; "n g R" becomes a Ref. Returns null at the end.
            public object Next() {
                object o = Token();
                if (o is double) {
                    int save = Position;
                    object g = Token();
                    if (g is double) {
                        object r = Token();
                        if (r is Operator && ((Operator)r).Value == "R") return new Ref { Num = (int)(double)o, Gen = (int)(double)g };
                    }
                    Position = save;
                }
                return o;
            }
            object Token() {
                Skip();
                if (Position >= b.Length) return null;
                byte c = b[Position];
                if (c == '/') {
                    int s = ++Position;
                    while (Position < b.Length && !White(b[Position]) && !Delim(b[Position])) Position++;
                    string raw = Encoding.ASCII.GetString(b, s, Position - s);
                    if (raw.IndexOf('#') >= 0) raw = System.Text.RegularExpressions.Regex.Replace(raw, "#([0-9A-Fa-f]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
                    return new Name { Value = raw };
                }
                if (c == '(') return Literal();
                if (c == '<') {
                    if (Position + 1 < b.Length && b[Position + 1] == '<') {
                        Position += 2;
                        var d = new Dictionary<string, object>();
                        while (true) {
                            Skip();
                            if (Position >= b.Length) break;
                            if (b[Position] == '>' && Position + 1 < b.Length && b[Position + 1] == '>') { Position += 2; break; }
                            var key = Token() as Name;
                            if (key == null) continue;
                            d[key.Value] = Next();
                        }
                        return d;
                    }
                    int s = ++Position;
                    while (Position < b.Length && b[Position] != '>') Position++;
                    var hex = new byte[Position - s];
                    Buffer.BlockCopy(b, s, hex, 0, hex.Length);
                    Position++;
                    return new PdfString { Bytes = Hex(hex) };
                }
                if (c == '[') {
                    Position++;
                    var list = new List<object>();
                    while (true) {
                        Skip();
                        if (Position >= b.Length) break;
                        if (b[Position] == ']') { Position++; break; }
                        object item = Next();
                        if (item == null && Position >= b.Length) break;
                        list.Add(item);
                    }
                    return list;
                }
                if (c == ']' || c == '>' || c == ')' || c == '{' || c == '}') { Position++; return new Operator { Value = ((char)c).ToString() }; }
                int start = Position;
                while (Position < b.Length && !White(b[Position]) && !Delim(b[Position])) Position++;
                if (Position == start) { Position++; return new Operator { Value = ((char)c).ToString() }; }
                string word = Encoding.ASCII.GetString(b, start, Position - start);
                double num;
                if ((char.IsDigit(word[0]) || word[0] == '-' || word[0] == '+' || word[0] == '.') && double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out num)) return num;
                if (word == "true") return true;
                if (word == "false") return false;
                if (word == "null") return null;
                return new Operator { Value = word };
            }
            PdfString Literal() {
                Position++;
                var o = new List<byte>();
                int depth = 1;
                while (Position < b.Length) {
                    byte c = b[Position++];
                    if (c == '\\' && Position < b.Length) {
                        byte e = b[Position++];
                        switch (e) {
                            case (byte)'n': o.Add(10); break;
                            case (byte)'r': o.Add(13); break;
                            case (byte)'t': o.Add(9); break;
                            case (byte)'b': o.Add(8); break;
                            case (byte)'f': o.Add(12); break;
                            case (byte)'\r': if (Position < b.Length && b[Position] == '\n') Position++; break;
                            case (byte)'\n': break;
                            default:
                                if (e >= '0' && e <= '7') {
                                    int v = e - '0';
                                    for (int k = 0; k < 2 && Position < b.Length && b[Position] >= '0' && b[Position] <= '7'; k++) v = v * 8 + b[Position++] - '0';
                                    o.Add((byte)v);
                                } else o.Add(e);
                                break;
                        }
                        continue;
                    }
                    if (c == '(') depth++;
                    else if (c == ')' && --depth == 0) break;
                    o.Add(c);
                }
                return new PdfString { Bytes = o.ToArray() };
            }
            // Skips an inline image's data, which ends at "EI" between white space.
            public void SkipInlineImage() {
                while (Position + 2 < b.Length) {
                    if (White(b[Position]) && b[Position + 1] == 'E' && b[Position + 2] == 'I' && (Position + 3 >= b.Length || White(b[Position + 3]) || Delim(b[Position + 3]))) { Position += 3; return; }
                    Position++;
                }
                Position = b.Length;
            }
        }

        // ---------- Content streams ----------
        struct Matrix {
            public double A, B, C, D, E, F;
            public static readonly Matrix Identity = new Matrix { A = 1, D = 1 };
            public static Matrix Of(double a, double b, double c, double d, double e, double f) { return new Matrix { A = a, B = b, C = c, D = d, E = e, F = f }; }
            // this × m: apply this, then m.
            public Matrix Times(Matrix m) {
                return Of(A * m.A + B * m.C, A * m.B + B * m.D, C * m.A + D * m.C, C * m.B + D * m.D, E * m.A + F * m.C + m.E, E * m.B + F * m.D + m.F);
            }
        }

        // Text pieces of a page with where they start and end, joined into lines.
        // A line that starts well right of the page's left margin is marked with a full-width indent,
        // which is how paragraph starts (and centred lines) are told apart from wrapped lines.
        sealed class PageText {
            readonly List<StringBuilder> lines = new List<StringBuilder>();
            readonly List<double> starts = new List<double>(), sizes = new List<double>(), heights = new List<double>();
            double lastY = double.NaN, lastEnd, lastSize;
            public void Add(string s, double x, double y, double endX, double size) {
                // Control characters come from fonts that map some glyphs to nothing readable.
                if (s.Any(ch => ch < 32 || ch == '\uFFFD')) s = new string(s.Where(ch => ch >= 32 && ch != '\uFFFD').ToArray());
                if (s.Length == 0) return;
                size = Math.Abs(size) < .01 ? 10 : Math.Abs(size);
                if (double.IsNaN(lastY) || Math.Abs(y - lastY) > Math.Max(size, lastSize) * .5) {
                    lines.Add(new StringBuilder()); starts.Add(x); sizes.Add(size); heights.Add(y);
                } else {
                    var line = lines[lines.Count - 1];
                    char last = line.Length > 0 ? line[line.Length - 1] : ' ';
                    double gap = x - lastEnd;
                    if (last != ' ' && s[0] != ' ' && (gap > size * 1.5 || gap > size * .25 && (last < 0x2E80 || s[0] < 0x2E80))) line.Append(' ');
                }
                lines[lines.Count - 1].Append(s);
                lastY = y; lastEnd = endX; lastSize = size;
            }
            public override string ToString() {
                var text = new StringBuilder();
                // Top to bottom, as printed; files do not always draw their text in reading order (headers often come last).
                var real = Enumerable.Range(0, lines.Count).Where(i => lines[i].ToString().Trim().Length > 0)
                    .OrderByDescending(i => heights[i]).ThenBy(i => i).ToList();
                if (real.Count == 0) return "";
                double margin = real.Min(i => starts[i]);
                foreach (int i in real) {
                    if (starts[i] - margin > sizes[i] * 1.2) text.Append("\u3000\u3000");
                    text.Append(lines[i].ToString().Trim()).Append('\n');
                }
                return text.ToString();
            }
        }

        // Interprets a content stream: text goes to output (for conversion) and, with positions, to layout (for
        // reading), which also gets the pictures. clip is the clipping area as a box on the shown page, or null.
        void Run(byte[] content, Dictionary<string, object> resources, Matrix ctm, PageText output, int depth, double[] clip, LayoutBuilder layout) {
            if (content == null || content.Length == 0 || depth > 8) return;
            var fonts = Get(resources, "Font") as Dictionary<string, object>;
            var xobjects = Get(resources, "XObject") as Dictionary<string, object>;
            var lex = new Lexer(content, 0);
            var args = new List<object>();
            var stack = new Stack<Matrix>();
            var clips = new Stack<double[]>();
            Matrix tm = Matrix.Identity, tlm = Matrix.Identity;
            Font font = null;
            double size = 10, tc = 0, tw = 0, th = 1, tl = 0, rise = 0;
            // The path being built, as a box on the shown page, and whether it will become the clipping path.
            double[] path = null;
            bool clipping = false;
            int guard = 0;
            while (!lex.AtEnd && guard++ < 5000000) {
                object t = lex.Next();
                var op = t as Operator;
                if (op == null) { args.Add(t); continue; }
                switch (op.Value) {
                    case "q": stack.Push(ctm); clips.Push(clip); break;
                    case "Q": if (stack.Count > 0) { ctm = stack.Pop(); clip = clips.Pop(); } break;
                    case "cm": if (args.Count >= 6) ctm = M(args).Times(ctm); break;
                    case "re": case "m": case "l": case "c": case "v": case "y":
                        if (layout != null) {
                            var p = args.Select(a => Num(a)).ToList();
                            if (op.Value == "re" && p.Count >= 4) {
                                double x = p[p.Count - 4], y = p[p.Count - 3], w = p[p.Count - 2], h = p[p.Count - 1];
                                p = new List<double> { x, y, x + w, y, x, y + h, x + w, y + h };
                            }
                            for (int i = 0; i + 1 < p.Count; i += 2) path = layout.Extend(path, ctm, p[i], p[i + 1]);
                        }
                        break;
                    case "W": case "W*": clipping = true; break;
                    case "n": case "f": case "F": case "f*": case "S": case "s": case "B": case "B*": case "b": case "b*":
                        if (clipping && path != null) clip = LayoutBuilder.Intersect(clip, path);
                        path = null; clipping = false;
                        break;
                    case "BT": tm = tlm = Matrix.Identity; break;
                    case "Tf":
                        if (args.Count >= 2) { font = FontFor(fonts, NameOf(args[args.Count - 2])); size = Num(args[args.Count - 1]); }
                        break;
                    case "Tc": if (args.Count >= 1) tc = Num(args[0]); break;
                    case "Tw": if (args.Count >= 1) tw = Num(args[0]); break;
                    case "Tz": if (args.Count >= 1) th = Num(args[0]) / 100; break;
                    case "TL": if (args.Count >= 1) tl = Num(args[0]); break;
                    case "Ts": if (args.Count >= 1) rise = Num(args[0]); break;
                    case "Td": if (args.Count >= 2) { tlm = Matrix.Of(1, 0, 0, 1, Num(args[0]), Num(args[1])).Times(tlm); tm = tlm; } break;
                    case "TD": if (args.Count >= 2) { tl = -Num(args[1]); tlm = Matrix.Of(1, 0, 0, 1, Num(args[0]), Num(args[1])).Times(tlm); tm = tlm; } break;
                    case "Tm": if (args.Count >= 6) { tlm = M(args); tm = tlm; } break;
                    case "T*": tlm = Matrix.Of(1, 0, 0, 1, 0, -tl).Times(tlm); tm = tlm; break;
                    case "Tj": case "'": case "\"": case "TJ": {
                        if (op.Value == "'" || op.Value == "\"") {
                            if (op.Value == "\"" && args.Count >= 3) { tw = Num(args[0]); tc = Num(args[1]); }
                            tlm = Matrix.Of(1, 0, 0, 1, 0, -tl).Times(tlm); tm = tlm;
                        }
                        if (font == null || args.Count == 0) break;
                        var items = op.Value == "TJ" && args[args.Count - 1] is List<object> ? (List<object>)args[args.Count - 1] : new List<object> { args[args.Count - 1] };
                        var piece = new StringBuilder();
                        Matrix startM = Matrix.Of(size * th, 0, 0, size, 0, rise).Times(tm).Times(ctm);
                        double startX = startM.E, startY = startM.F, scale = Math.Sqrt(startM.C * startM.C + startM.D * startM.D);
                        foreach (object item in items) {
                            if (item is double) {
                                double adjust = -(double)item / 1000 * size * th;
                                // A large gap inside TJ stands for a space between words.
                                if ((double)item < -250 && piece.Length > 0 && piece[piece.Length - 1] != ' ' && piece[piece.Length - 1] < 0x2E80) piece.Append(' ');
                                tm = Matrix.Of(1, 0, 0, 1, adjust, 0).Times(tm);
                                continue;
                            }
                            var str = item as PdfString;
                            if (str == null) continue;
                            foreach (var code in font.Codes(str.Bytes)) {
                                string glyph = font.Text(code);
                                piece.Append(glyph);
                                if (layout != null) layout.Glyph(glyph, Matrix.Of(size * th, 0, 0, size, 0, rise).Times(tm).Times(ctm), font.Width(code) / 1000);
                                double w = font.Width(code) / 1000 * size;
                                double advance = (w + tc + (code == 32 && font.Simple ? tw : 0)) * th;
                                tm = Matrix.Of(1, 0, 0, 1, advance, 0).Times(tm);
                            }
                        }
                        Matrix endM = Matrix.Of(size * th, 0, 0, size, 0, rise).Times(tm).Times(ctm);
                        if (output != null) output.Add(piece.ToString(), startX, startY, endM.E, scale);
                        break;
                    }
                    case "Do": {
                        var x = Get(xobjects, args.Count > 0 ? NameOf(args[args.Count - 1]) ?? "" : "") as PdfStream;
                        string subtype = x == null ? null : NameOf(Get(x.Dict, "Subtype"));
                        if (subtype == "Form") {
                            var matrix = Get(x.Dict, "Matrix") as List<object>;
                            Matrix m = matrix != null && matrix.Count >= 6 ? M(matrix) : Matrix.Identity;
                            byte[] body;
                            try { body = Decode(x); } catch (Exception) { break; }
                            // A form draws only inside its bounding box.
                            double[] inner = clip;
                            var bbox = Box(x.Dict, "BBox");
                            if (layout != null && bbox != null) {
                                double[] area = null;
                                foreach (var corner in new[] { new[] { bbox[0], bbox[1] }, new[] { bbox[2], bbox[1] }, new[] { bbox[0], bbox[3] }, new[] { bbox[2], bbox[3] } })
                                    area = layout.Extend(area, m.Times(ctm), corner[0], corner[1]);
                                inner = LayoutBuilder.Intersect(clip, area);
                            }
                            Run(body, Get(x.Dict, "Resources") as Dictionary<string, object> ?? resources, m.Times(ctm), output, depth + 1, inner, layout);
                        } else if (subtype == "Image" && layout != null) {
                            // A stencil mask paints in the fill colour, like text, so it is not a picture.
                            if (Get(x.Dict, "ImageMask") is bool && (bool)Get(x.Dict, "ImageMask")) break;
                            layout.Picture(ctm, clip, x.Dict.ContainsKey("SMask") || x.Dict.ContainsKey("Mask"));
                        }
                        break;
                    }
                    case "BI": {
                        // An inline image: its entries up to ID, then its data up to EI.
                        bool stencil = false;
                        string key = null;
                        while (!lex.AtEnd) {
                            object entry = lex.Next();
                            var word = entry as Operator;
                            if (word != null) { if (word.Value == "ID") break; continue; }
                            if (key == null && entry is Name) { key = ((Name)entry).Value; continue; }
                            if ((key == "IM" || key == "ImageMask") && entry is bool) stencil = (bool)entry;
                            key = null;
                        }
                        lex.SkipInlineImage();
                        if (layout != null && !stencil) layout.Picture(ctm, clip, false);
                        break;
                    }
                }
                args.Clear();
            }
        }

        // Collects a page's characters and pictures for the reading view (PdfPageLayout).
        sealed class LayoutBuilder {
            readonly double left, top, width, height;
            readonly int rotate;
            readonly StringBuilder text = new StringBuilder();
            readonly List<float> boxes = new List<float>();
            readonly List<PdfPicture> pictures = new List<PdfPicture>();
            // The line being read: its direction, where its last glyph ended (in page space) and its font size.
            bool inLine;
            double dirX, dirY, endX, endY, lineSize;
            public LayoutBuilder(double[] box, int rotation) {
                left = box[0]; top = box[3]; width = box[2] - box[0]; height = box[3] - box[1]; rotate = rotation;
            }

            // A point in page space as fractions of the page as shown, after /Rotate turns it clockwise.
            void Shown(double x, double y, out double fx, out double fy) {
                double u = (x - left) / width, v = (top - y) / height;
                switch (rotate) {
                    case 90: fx = 1 - v; fy = u; break;
                    case 180: fx = 1 - u; fy = 1 - v; break;
                    case 270: fx = v; fy = 1 - u; break;
                    default: fx = u; fy = v; break;
                }
            }
            // The box (left, top, right, bottom on the shown page) grown to take in point x, y of the space m maps from.
            public double[] Extend(double[] box, Matrix m, double x, double y) {
                double fx, fy;
                Shown(x * m.A + y * m.C + m.E, x * m.B + y * m.D + m.F, out fx, out fy);
                if (box == null) return new[] { fx, fy, fx, fy };
                return new[] { Math.Min(box[0], fx), Math.Min(box[1], fy), Math.Max(box[2], fx), Math.Max(box[3], fy) };
            }
            public static double[] Intersect(double[] a, double[] b) {
                if (a == null) return b;
                if (b == null) return a;
                return new[] { Math.Max(a[0], b[0]), Math.Max(a[1], b[1]), Math.Min(a[2], b[2]), Math.Min(a[3], b[3]) };
            }

            // An image drawn in the unit square that m maps to the page, cut to the clipping area.
            public void Picture(Matrix m, double[] clip, bool transparent) {
                double[] box = null;
                foreach (var corner in new[] { new[] { 0.0, 0 }, new[] { 1.0, 0 }, new[] { 0.0, 1 }, new[] { 1.0, 1 } }) box = Extend(box, m, corner[0], corner[1]);
                box = Intersect(Intersect(box, clip), new[] { 0.0, 0, 1, 1 });
                if (box[2] - box[0] < 1e-4 || box[3] - box[1] < 1e-4 || pictures.Count >= 2000) return;
                pictures.Add(new PdfPicture { Left = box[0], Top = box[1], Right = box[2], Bottom = box[3], Transparent = transparent });
            }

            // One glyph: its text, the matrix from glyph space (1 unit = the font size) to page space, and its width in glyph space.
            public void Glyph(string s, Matrix trm, double em) {
                double size = Math.Sqrt(trm.C * trm.C + trm.D * trm.D), length = Math.Sqrt(trm.A * trm.A + trm.B * trm.B);
                if (size < 1e-6 || length < 1e-6) return;
                if (em <= 0) em = .5;
                double ux = trm.A / length, uy = trm.B / length;
                double ox = trm.E, oy = trm.F;
                if (s.Any(ch => ch < 32 || ch == '\uFFFD')) s = new string(s.Where(ch => ch >= 32 && ch != '\uFFFD').ToArray());
                if (inLine) {
                    double rx = ox - endX, ry = oy - endY, along = rx * dirX + ry * dirY, across = Math.Abs(rx * dirY - ry * dirX);
                    double scale = Math.Max(size, lineSize);
                    bool sameWay = ux * dirX + uy * dirY > .99;
                    if (!sameWay || across > scale * .5 || along < -scale * 1.5) {
                        if (text.Length > 0 && text[text.Length - 1] != '\n') Add('\n', null);
                    } else if (s.Length > 0 && text.Length > 0) {
                        char last = text[text.Length - 1];
                        if (last != ' ' && last != '\n' && s[0] != ' ' && (along > scale * 1.5 || along > scale * .25 && (last < 0x2E80 || s[0] < 0x2E80))) Add(' ', null);
                    }
                }
                // The glyph's box: from a little below the baseline to about the cap height, split evenly between its characters.
                for (int k = 0; k < s.Length; k++) {
                    double from = em * k / s.Length, to = em * (k + 1) / s.Length;
                    double[] box = null;
                    foreach (var corner in new[] { new[] { from, -.22 }, new[] { to, -.22 }, new[] { from, .88 }, new[] { to, .88 } }) box = Extend(box, trm, corner[0], corner[1]);
                    Add(s[k], box);
                }
                inLine = true; dirX = ux; dirY = uy; lineSize = size;
                endX = ox + trm.A * em; endY = oy + trm.B * em;
            }
            void Add(char c, double[] box) {
                text.Append(c);
                if (box == null) { for (int i = 0; i < 4; i++) boxes.Add(float.NaN); }
                else foreach (double v in box) boxes.Add((float)v);
            }

            public PdfPageLayout Finish() {
                if (text.Length > 0 && text[text.Length - 1] == '\n') { text.Length--; boxes.RemoveRange(boxes.Count - 4, 4); }
                return new PdfPageLayout { Text = text.ToString(), Boxes = boxes.ToArray(), Pictures = pictures };
            }
        }
        static double Num(object o) { return o is double ? (double)o : 0; }
        static Matrix M(List<object> a) { int i = a.Count - 6; return Matrix.Of(Num(a[i]), Num(a[i + 1]), Num(a[i + 2]), Num(a[i + 3]), Num(a[i + 4]), Num(a[i + 5])); }

        // ---------- Fonts ----------
        readonly Dictionary<object, Font> fontCache = new Dictionary<object, Font>();
        Font FontFor(Dictionary<string, object> fonts, string name) {
            if (fonts == null || name == null || !fonts.ContainsKey(name)) return null;
            object key = fonts[name] is Ref ? (object)((Ref)fonts[name]).Num : fonts[name];
            Font f;
            if (fontCache.TryGetValue(key, out f)) return f;
            var dict = Resolve(fonts[name]) as Dictionary<string, object>;
            f = dict == null ? null : new Font(this, dict);
            fontCache[key] = f;
            return f;
        }

        sealed class Font {
            public readonly bool Simple;
            readonly Dictionary<int, string> unicode = new Dictionary<int, string>();
            readonly Dictionary<int, double> widths = new Dictionary<int, double>();
            readonly double defaultWidth;
            readonly List<int[]> ranges = new List<int[]>(); // code space: bytes, low, high
            readonly Encoding multibyte;
            readonly bool utf16;
            static readonly Encoding Ansi = Encoding.GetEncoding(1252);

            public Font(PdfTextReader r, Dictionary<string, object> d) {
                string subtype = NameOf(r.Get(d, "Subtype"));
                Simple = subtype != "Type0";
                object enc = r.Get(d, "Encoding");
                if (Simple) {
                    defaultWidth = 500;
                    var w = r.Get(d, "Widths") as List<object>;
                    int first = r.Int(d, "FirstChar");
                    if (w != null) for (int i = 0; i < w.Count; i++) widths[first + i] = Num(r.Resolve(w[i]));
                    // Base encoding, then the differences, as Unicode.
                    string baseName = NameOf(enc);
                    var encDict = enc as Dictionary<string, object>;
                    if (encDict != null) baseName = NameOf(r.Get(encDict, "BaseEncoding"));
                    for (int c = 32; c < 256; c++) unicode[c] = baseName == "MacRomanEncoding" ? Encoding.GetEncoding(10000).GetString(new[] { (byte)c }) : Ansi.GetString(new[] { (byte)c });
                    var diff = encDict == null ? null : r.Get(encDict, "Differences") as List<object>;
                    if (diff != null) {
                        int code = 0;
                        foreach (object o in diff) {
                            if (o is double) code = (int)(double)o;
                            else if (o is Name) { string u = GlyphName(((Name)o).Value); if (u != null) unicode[code] = u; code++; }
                        }
                    }
                    ranges.Add(new[] { 1, 0, 255 });
                } else {
                    var descendants = r.Get(d, "DescendantFonts") as List<object>;
                    var cid = descendants != null && descendants.Count > 0 ? r.Resolve(descendants[0]) as Dictionary<string, object> : null;
                    defaultWidth = cid != null && cid.ContainsKey("DW") ? Num(r.Get(cid, "DW")) : 1000;
                    var w = cid == null ? null : r.Get(cid, "W") as List<object>;
                    if (w != null) {
                        for (int i = 0; i + 1 < w.Count;) {
                            int c1 = (int)Num(r.Resolve(w[i]));
                            object next = r.Resolve(w[i + 1]);
                            if (next is List<object>) { var list = (List<object>)next; for (int k = 0; k < list.Count; k++) widths[c1 + k] = Num(r.Resolve(list[k])); i += 2; }
                            else if (i + 2 < w.Count) { int c2 = (int)Num(next); double v = Num(r.Resolve(w[i + 2])); for (int c = c1; c <= c2 && c - c1 < 65536; c++) widths[c] = v; i += 3; }
                            else break;
                        }
                    }
                    string cmapName = NameOf(enc) ?? "";
                    if (cmapName.StartsWith("Uni") && (cmapName.Contains("UCS2") || cmapName.Contains("UTF16"))) utf16 = true;
                    else if (cmapName.StartsWith("GB")) multibyte = Encoding.GetEncoding(936);
                    else if (cmapName.StartsWith("B5") || cmapName.StartsWith("ETen") || cmapName.StartsWith("HKscs")) multibyte = Encoding.GetEncoding(950);
                    if (enc is PdfStream) ReadCMap(r, (PdfStream)enc, false);
                    if (multibyte != null) { ranges.Add(new[] { 1, 0, 0x80 }); ranges.Add(new[] { 2, 0x8140, 0xFEFE }); }
                    else if (ranges.Count == 0) ranges.Add(new[] { 2, 0, 0xFFFF });
                }
                var toUnicode = r.Get(d, "ToUnicode") as PdfStream;
                if (toUnicode != null) ReadCMap(r, toUnicode, true);
            }

            // Code space ranges, and (for ToUnicode) the character each code stands for.
            void ReadCMap(PdfTextReader r, PdfStream s, bool map) {
                byte[] body;
                try { body = r.Decode(s); } catch (Exception) { return; }
                var lex = new Lexer(body, 0);
                var args = new List<object>();
                bool space = false, chars = false, rangesNow = false;
                var codeSpace = new List<int[]>();
                while (!lex.AtEnd) {
                    object t = lex.Next();
                    var op = t as Operator;
                    if (op == null) {
                        args.Add(t);
                        if (space && args.Count == 2) { var lo = args[0] as PdfString; var hi = args[1] as PdfString; if (lo != null && hi != null) codeSpace.Add(new[] { lo.Bytes.Length, Code(lo.Bytes), Code(hi.Bytes) }); args.Clear(); }
                        else if (map && chars && args.Count == 2) { var src = args[0] as PdfString; var dst = args[1] as PdfString; if (src != null && dst != null) unicode[Code(src.Bytes)] = Utf16(dst.Bytes); args.Clear(); }
                        else if (map && rangesNow && args.Count == 3) {
                            var lo = args[0] as PdfString; var hi = args[1] as PdfString;
                            if (lo != null && hi != null) {
                                int a = Code(lo.Bytes), b = Code(hi.Bytes);
                                var dst = args[2] as PdfString; var list = args[2] as List<object>;
                                for (int c = a; c <= b && c - a < 65536; c++) {
                                    if (dst != null) {
                                        var bytes = (byte[])dst.Bytes.Clone();
                                        int add = c - a;
                                        for (int k = bytes.Length - 1; k >= 0 && add > 0; k--) { int v = bytes[k] + add; bytes[k] = (byte)v; add = v >> 8; }
                                        unicode[c] = Utf16(bytes);
                                    } else if (list != null && c - a < list.Count && list[c - a] is PdfString) unicode[c] = Utf16(((PdfString)list[c - a]).Bytes);
                                }
                            }
                            args.Clear();
                        }
                        continue;
                    }
                    switch (op.Value) {
                        case "begincodespacerange": space = true; break;
                        case "endcodespacerange": space = false; break;
                        case "beginbfchar": case "begincidchar": chars = op.Value == "beginbfchar"; break;
                        case "endbfchar": case "endcidchar": chars = false; break;
                        case "beginbfrange": case "begincidrange": rangesNow = op.Value == "beginbfrange"; break;
                        case "endbfrange": case "endcidrange": rangesNow = false; break;
                    }
                    args.Clear();
                }
                // A ToUnicode map's code space tells how many bytes each code has, unless the font's own CMap did.
                if (codeSpace.Count > 0 && (ranges.Count == 0 || (map && !Simple && multibyte == null && !utf16 && ranges.Count == 1 && ranges[0][0] == 2 && ranges[0][2] == 0xFFFF)))
                    { ranges.Clear(); ranges.AddRange(codeSpace); }
            }
            static int Code(byte[] b) { int v = 0; foreach (byte x in b.Take(4)) v = v << 8 | x; return v; }
            static string Utf16(byte[] b) {
                if (b.Length == 1) return ((char)b[0]).ToString();
                var s = Encoding.BigEndianUnicode.GetString(b, 0, b.Length & ~1);
                return s.Replace("\0", "");
            }

            List<int[]> sorted;
            List<int[]> sortedRanges { get { if (sorted == null || sorted.Count != ranges.Count) sorted = ranges.OrderBy(x => x[0]).ToList(); return sorted; } }
            public IEnumerable<int> Codes(byte[] bytes) {
                for (int i = 0; i < bytes.Length;) {
                    int length = 0;
                    if (utf16) length = 2;
                    else foreach (var r in sortedRanges) {
                        if (i + r[0] > bytes.Length) continue;
                        int v = 0;
                        for (int k = 0; k < r[0]; k++) v = v << 8 | bytes[i + k];
                        if (v >= r[1] && v <= r[2]) { length = r[0]; break; }
                    }
                    if (length == 0) length = Simple ? 1 : Math.Min(2, bytes.Length - i);
                    int code = 0;
                    for (int k = 0; k < length && i + k < bytes.Length; k++) code = code << 8 | bytes[i + k];
                    i += length;
                    yield return code;
                }
            }
            public string Text(int code) {
                string s;
                if (unicode.TryGetValue(code, out s)) return s;
                if (utf16) return code > 0 ? ((char)code).ToString() : "";
                if (multibyte != null) return multibyte.GetString(code > 0xFF ? new[] { (byte)(code >> 8), (byte)code } : new[] { (byte)code });
                return Simple && code >= 32 && code < 127 ? ((char)code).ToString() : "";
            }
            public double Width(int code) { double w; return widths.TryGetValue(code, out w) ? w : defaultWidth; }

            static readonly Dictionary<string, string> Names = new Dictionary<string, string> {
                {"space"," "},{"exclam","!"},{"quotedbl","\""},{"numbersign","#"},{"dollar","$"},{"percent","%"},{"ampersand","&"},
                {"quotesingle","'"},{"parenleft","("},{"parenright",")"},{"asterisk","*"},{"plus","+"},{"comma",","},{"hyphen","-"},
                {"period","."},{"slash","/"},{"zero","0"},{"one","1"},{"two","2"},{"three","3"},{"four","4"},{"five","5"},{"six","6"},
                {"seven","7"},{"eight","8"},{"nine","9"},{"colon",":"},{"semicolon",";"},{"less","<"},{"equal","="},{"greater",">"},
                {"question","?"},{"at","@"},{"bracketleft","["},{"backslash","\\"},{"bracketright","]"},{"asciicircum","^"},
                {"underscore","_"},{"grave","`"},{"braceleft","{"},{"bar","|"},{"braceright","}"},{"asciitilde","~"},
                {"quoteleft","\u2018"},{"quoteright","\u2019"},{"quotedblleft","\u201C"},{"quotedblright","\u201D"},{"endash","\u2013"},
                {"emdash","\u2014"},{"bullet","\u2022"},{"ellipsis","\u2026"},{"fi","fi"},{"fl","fl"},{"ff","ff"},{"ffi","ffi"},{"ffl","ffl"},
                {"nbspace"," "},{"periodcentered","\u00B7"},{"copyright","\u00A9"},{"registered","\u00AE"},{"degree","\u00B0"}
            };
            static string GlyphName(string n) {
                string s;
                if (Names.TryGetValue(n, out s)) return s;
                if (n.Length == 1) return n;
                int v;
                if (n.StartsWith("uni") && n.Length >= 7 && int.TryParse(n.Substring(3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return ((char)v).ToString();
                if (n.StartsWith("u") && n.Length >= 5 && n.Length <= 7 && int.TryParse(n.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) && v <= 0x10FFFF) return char.ConvertFromUtf32(v);
                return null;
            }
        }

        // ---------- Standard security handler, with an empty open password ----------
        sealed class Decryptor {
            byte[] key;
            bool v4, aesStrings, aesStreams, identityStreams, identityStrings;
            static readonly byte[] Pad = {
                0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
                0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A };

            public static Decryptor Create(Dictionary<string, object> e, byte[] id) {
                if (e == null || NameOf(e.ContainsKey("Filter") ? e["Filter"] : null) != "Standard") return null;
                int v = (int)Num(e.ContainsKey("V") ? e["V"] : null), r = (int)Num(e.ContainsKey("R") ? e["R"] : null);
                byte[] o = Bytes(e, "O"), u = Bytes(e, "U");
                var d = new Decryptor();
                if (v == 4 || v == 5) {
                    var cf = e.ContainsKey("CF") ? e["CF"] as Dictionary<string, object> : null;
                    string stmF = NameOf(e.ContainsKey("StmF") ? e["StmF"] : null), strF = NameOf(e.ContainsKey("StrF") ? e["StrF"] : null);
                    Func<string, string> method = name => {
                        var f = cf != null && name != null && cf.ContainsKey(name) ? cf[name] as Dictionary<string, object> : null;
                        return f == null ? null : NameOf(f.ContainsKey("CFM") ? f["CFM"] : null);
                    };
                    string sm = method(stmF), tm = method(strF);
                    d.identityStreams = stmF == "Identity" || stmF == null; d.identityStrings = strF == "Identity" || strF == null;
                    d.aesStreams = sm == "AESV2" || sm == "AESV3"; d.aesStrings = tm == "AESV2" || tm == "AESV3";
                    d.v4 = true;
                }
                if (r >= 5) {
                    if (u == null || u.Length < 48) return null;
                    byte[] salt = u.Skip(32).Take(8).ToArray(), keySalt = u.Skip(40).Take(8).ToArray();
                    if (!Hash6(new byte[0], salt, new byte[0], r).SequenceEqual(u.Take(32))) return null;
                    byte[] ue = Bytes(e, "UE");
                    if (ue == null || ue.Length < 32) return null;
                    byte[] k = Hash6(new byte[0], keySalt, new byte[0], r);
                    using (var a = Aes.Create()) {
                        a.Key = k; a.Mode = CipherMode.CBC; a.Padding = PaddingMode.None; a.IV = new byte[16];
                        d.key = a.CreateDecryptor().TransformFinalBlock(ue, 0, 32);
                    }
                    return d;
                }
                int length = e.ContainsKey("Length") ? (int)Num(e["Length"]) / 8 : 5;
                if (r < 3) length = 5;
                length = Math.Max(5, Math.Min(16, length));
                int p = (int)(long)Num(e.ContainsKey("P") ? e["P"] : null);
                bool meta = !(e.ContainsKey("EncryptMetadata") && e["EncryptMetadata"] is bool && !(bool)e["EncryptMetadata"]);
                using (var md5 = MD5.Create()) {
                    var input = new List<byte>(Pad);
                    input.AddRange(o.Take(32));
                    input.AddRange(BitConverter.GetBytes(p));
                    input.AddRange(id);
                    if (r >= 4 && !meta) input.AddRange(new byte[] { 255, 255, 255, 255 });
                    byte[] hash = md5.ComputeHash(input.ToArray());
                    if (r >= 3) for (int i = 0; i < 50; i++) hash = md5.ComputeHash(hash, 0, length);
                    d.key = hash.Take(length).ToArray();
                    // Check the empty password against /U.
                    byte[] check;
                    if (r == 2) check = Rc4(d.key, Pad);
                    else {
                        var x = new List<byte>(Pad); x.AddRange(id);
                        check = Rc4(d.key, md5.ComputeHash(x.ToArray()));
                        for (int i = 1; i <= 19; i++) check = Rc4(d.key.Select(b => (byte)(b ^ i)).ToArray(), check);
                    }
                    int n = r == 2 ? 32 : 16;
                    if (u == null || u.Length < n || !check.Take(n).SequenceEqual(u.Take(n))) return null;
                }
                return d;
            }
            static byte[] Bytes(Dictionary<string, object> e, string k) { var s = e.ContainsKey(k) ? e[k] as PdfString : null; return s == null ? null : s.Bytes; }

            // Algorithm 2.B of ISO 32000-2 (revision 6); revision 5 is a single SHA-256.
            static byte[] Hash6(byte[] password, byte[] salt, byte[] extra, int r) {
                byte[] k;
                using (var sha = SHA256.Create()) k = sha.ComputeHash(password.Concat(salt).Concat(extra).ToArray());
                if (r < 6) return k;
                for (int round = 0; ; round++) {
                    var k1 = new List<byte>();
                    for (int i = 0; i < 64; i++) { k1.AddRange(password); k1.AddRange(k); k1.AddRange(extra); }
                    byte[] enc;
                    using (var a = Aes.Create()) {
                        a.Key = k.Take(16).ToArray(); a.IV = k.Skip(16).Take(16).ToArray(); a.Mode = CipherMode.CBC; a.Padding = PaddingMode.None;
                        enc = a.CreateEncryptor().TransformFinalBlock(k1.ToArray(), 0, k1.Count);
                    }
                    int mod = 0; for (int i = 0; i < 16; i++) mod += enc[i]; mod %= 3;
                    HashAlgorithm h = mod == 0 ? (HashAlgorithm)SHA256.Create() : mod == 1 ? (HashAlgorithm)SHA384.Create() : SHA512.Create();
                    using (h) k = h.ComputeHash(enc);
                    if (round + 1 >= 64 && enc[enc.Length - 1] <= round + 1 - 32) break;
                }
                return k.Take(32).ToArray();
            }

            public byte[] Decrypt(byte[] b, int num, int gen, bool stream) {
                if (b == null || b.Length == 0) return b;
                // Crypt filters (V4 and V5) may leave streams or strings as they are.
                if (v4 && (stream ? identityStreams : identityStrings)) return b;
                bool useAes = stream ? aesStreams : aesStrings;
                byte[] k = key;
                if (key.Length != 32) {
                    var input = new List<byte>(key);
                    input.Add((byte)num); input.Add((byte)(num >> 8)); input.Add((byte)(num >> 16));
                    input.Add((byte)gen); input.Add((byte)(gen >> 8));
                    if (useAes) input.AddRange(new byte[] { 0x73, 0x41, 0x6C, 0x54 });
                    using (var md5 = MD5.Create()) k = md5.ComputeHash(input.ToArray()).Take(Math.Min(16, key.Length + 5)).ToArray();
                }
                if (!useAes) return Rc4(k, b);
                if (b.Length < 32 || b.Length % 16 != 0) return b.Length < 16 ? new byte[0] : AesDecrypt(k, b, PaddingMode.None);
                return AesDecrypt(k, b, PaddingMode.PKCS7);
            }
            static byte[] AesDecrypt(byte[] k, byte[] b, PaddingMode padding) {
                using (var a = Aes.Create()) {
                    a.Key = k; a.IV = b.Take(16).ToArray(); a.Mode = CipherMode.CBC; a.Padding = padding;
                    try { return a.CreateDecryptor().TransformFinalBlock(b, 16, (b.Length - 16) / 16 * 16); }
                    catch (CryptographicException) { a.Padding = PaddingMode.None; return a.CreateDecryptor().TransformFinalBlock(b, 16, (b.Length - 16) / 16 * 16); }
                }
            }
            static byte[] Rc4(byte[] k, byte[] b) {
                var s = new byte[256];
                for (int i = 0; i < 256; i++) s[i] = (byte)i;
                for (int i = 0, j = 0; i < 256; i++) { j = (j + s[i] + k[i % k.Length]) & 255; byte t = s[i]; s[i] = s[j]; s[j] = t; }
                var o = new byte[b.Length];
                for (int n = 0, i = 0, j = 0; n < b.Length; n++) {
                    i = (i + 1) & 255; j = (j + s[i]) & 255; byte t = s[i]; s[i] = s[j]; s[j] = t;
                    o[n] = (byte)(b[n] ^ s[(s[i] + s[j]) & 255]);
                }
                return o;
            }
        }
    }
}
