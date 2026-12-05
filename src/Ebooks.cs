using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WRead {
    // Rich Text Format: paragraphs and headings, bold and italic, lists, tables, pictures (PNG and JPEG),
    // footnotes, links, Unicode and the old Chinese code pages.
    public static class Rtf {
        public static RichDocument Read(string path) {
            if (new FileInfo(path).Length > 80L * 1024 * 1024) throw new InvalidDataException(Lang.L("RTF 文件超过 80 MB。", "The RTF file is larger than 80 MB."));
            string text = Encoding.GetEncoding(1252).GetString(File.ReadAllBytes(path));
            if (!text.StartsWith("{\\rtf")) throw new InvalidDataException(Lang.L("这不是有效的 RTF 文件。", "This is not a valid RTF file."));
            var p = new Parser(text);
            p.Run();
            var doc = new RichDocument { Title = p.Title, Author = p.Author };
            string title;
            doc.Chapters = RichText.Cut(p.Finish(), doc.Title ?? Path.GetFileNameWithoutExtension(path), out title);
            if (doc.Title == null) doc.Title = title;
            return doc;
        }

        sealed class State {
            public InlineStyle Style;
            public int Font = -1, Skip = 1, StyleIndex;
            public bool Ignore, Center, InTable;
            public int Outline = -1;
            public string Destination;
            public State Copy() { return (State)MemberwiseClone(); }
        }

        sealed class Parser {
            readonly string s;
            int i;
            State st = new State();
            readonly Stack<State> stack = new Stack<State>();
            BlockWriter writer = new BlockWriter();
            readonly Stack<BlockWriter> writers = new Stack<BlockWriter>();
            readonly Dictionary<int, int> fontCodePages = new Dictionary<int, int>();
            readonly Dictionary<int, string> styleNames = new Dictionary<int, string>();
            readonly List<List<RichInline>> notes = new List<List<RichInline>>();
            int codePage = 1252, defaultFont = -1;
            readonly List<byte> bytes = new List<byte>();
            // Destination text being collected: style names, field instructions, picture data, metadata.
            readonly StringBuilder collected = new StringBuilder();
            string link, pendingLink;
            int pictureWidth, pictureGoal;
            bool picturePng, pictureJpeg;
            List<List<RichInline>> row = new List<List<RichInline>>();
            readonly List<List<List<RichInline>>> table = new List<List<List<RichInline>>>();
            public string Title, Author;

            static readonly HashSet<string> Skipped = new HashSet<string> { "colortbl", "header", "headerl", "headerr", "headerf", "footer", "footerl", "footerr", "footerf",
                "listtable", "listoverridetable", "revtbl", "rsidtbl", "generator", "xmlnstbl", "themedata", "colorschememapping", "datastore", "latentstyles", "pgdsctbl",
                "object", "objdata", "fldinst_ignored", "bkmkstart", "bkmkend", "nonshppict", "shpinst", "shp", "do", "private", "userprops", "docvar", "template",
                "operator", "company", "manager", "category", "keywords", "comment", "doccomm", "hlinkbase", "subject", "creatim", "revtim", "printim", "buptim", "atnid", "atnauthor", "annotation" };

            public Parser(string text) { s = text; }

            Encoding Current {
                get {
                    int cp = codePage, f = st.Font >= 0 ? st.Font : defaultFont;
                    int fc; if (f >= 0 && fontCodePages.TryGetValue(f, out fc)) cp = fc;
                    try { return Encoding.GetEncoding(cp); } catch (Exception) { return Encoding.GetEncoding(1252); }
                }
            }
            void FlushBytes() {
                if (bytes.Count == 0) return;
                string t = Current.GetString(bytes.ToArray());
                bytes.Clear();
                Emit(t);
            }
            // Text in these destinations is body text; in the others it is collected (style names, field codes, picture data).
            bool Collecting { get { return st.Destination != null && st.Destination != "footnote" && st.Destination != "fldrslt"; } }
            void Emit(string t) {
                if (st.Ignore) return;
                if (Collecting) { collected.Append(t); return; }
                writer.Text(t, st.Style, link);
            }

            public void Run() {
                int n = s.Length;
                while (i < n) {
                    char c = s[i];
                    if (c == '{') { FlushBytes(); stack.Push(st); st = st.Copy(); i++; continue; }
                    if (c == '}') { FlushBytes(); EndGroup(); i++; continue; }
                    if (c == '\\') { Control(); continue; }
                    if (c == '\r' || c == '\n') { i++; continue; }
                    FlushBytes();
                    int start = i;
                    while (i < n && s[i] != '{' && s[i] != '}' && s[i] != '\\' && s[i] != '\r' && s[i] != '\n') i++;
                    if (!st.Ignore) {
                        string chunk = s.Substring(start, i - start);
                        if (st.Destination == "pict") collected.Append(chunk);
                        // Plain bytes above 127 are in the document's code page, like \'hh.
                        else Emit(Current.GetString(Encoding.GetEncoding(1252).GetBytes(chunk)));
                    }
                }
                FlushBytes();
            }

            void EndGroup() {
                string dest = st.Destination;
                var inner = st;
                st = stack.Count > 0 ? stack.Pop() : new State();
                if (dest == null || dest == st.Destination) return;
                string value = collected.ToString();
                switch (dest) {
                    case "title": Title = value.Trim(); break;
                    case "author": Author = value.Trim(); break;
                    case "stylename": {
                        string name = value.Trim().TrimEnd(';').Trim().ToLowerInvariant();
                        styleNames[inner.StyleIndex] = name;
                        break;
                    }
                    case "fldinst": {
                        var m = Regex.Match(value, "HYPERLINK\\s+\"([^\"]+)\"");
                        pendingLink = m.Success ? m.Groups[1].Value : null;
                        break;
                    }
                    case "fldrslt": link = null; break;
                    case "pict": Picture(value); break;
                    case "footnote": {
                        writer.EndBlock(BlockKind.Paragraph, 0);
                        var collectedNote = writer.Blocks.SelectMany(b => b.Inlines.Concat(new[] { new RichInline(" ", InlineStyle.None) })).ToList();
                        var rest = writer.Trimmed();
                        writer = writers.Pop();
                        notes.Add(collectedNote.Concat(rest).ToList());
                        writer.Text(notes.Count.ToString(CultureInfo.InvariantCulture), InlineStyle.Super, null);
                        break;
                    }
                }
                collected.Clear();
            }

            void Picture(string hex) {
                if (!(picturePng || pictureJpeg)) { writer.Text("[" + Lang.L("图片", "Picture") + "]", InlineStyle.Italic); return; }
                var data = new List<byte>(hex.Length / 2);
                int hi = -1;
                foreach (char c in hex) {
                    int v = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                    if (v < 0) continue;
                    if (hi < 0) hi = v; else { data.Add((byte)(hi * 16 + v)); hi = -1; }
                }
                if (data.Count < 16) return;
                writer.EndBlock(BlockKind.Paragraph, 0);
                var img = new RichImage { Data = data.ToArray() };
                if (pictureGoal > 0) img.Width = pictureGoal / 15.0;
                writer.Add(new RichBlock(BlockKind.Image) { Image = img });
            }

            void EndParagraph() {
                if (st.Ignore || Collecting) return;
                if (st.InTable) { writer.Break(); return; }
                FlushTable();
                string name;
                styleNames.TryGetValue(st.StyleIndex, out name);
                int heading = st.Outline >= 0 ? st.Outline + 1 : -1;
                if (heading < 0 && name != null) {
                    var m = Regex.Match(name, "^(heading|标题)\\s*([1-9])$");
                    if (m.Success) heading = int.Parse(m.Groups[2].Value);
                    else if (name == "title") heading = 0;
                }
                RichBlock b;
                if (heading >= 0) b = writer.EndBlock(BlockKind.Heading, heading);
                else b = writer.EndBlock(name != null && name.Contains("quote") ? BlockKind.Quote : BlockKind.Paragraph, 0);
                if (b != null && st.Center) b.Centered = true;
            }
            void FlushTable() {
                if (row.Count > 0) { table.Add(row); row = new List<List<RichInline>>(); }
                if (table.Count == 0) return;
                writer.Add(new RichBlock(BlockKind.Table) { Rows = table.ToList() });
                table.Clear();
            }

            void Control() {
                i++;
                if (i >= s.Length) return;
                char c = s[i];
                if (!char.IsLetter(c)) {
                    i++;
                    switch (c) {
                        case '\'': {
                            if (i + 2 > s.Length) return;
                            int v;
                            if (int.TryParse(s.Substring(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) {
                                if (st.Skip > 0 && skipping > 0) { skipping--; i += 2; return; }
                                if (!st.Ignore) bytes.Add((byte)v);
                            }
                            i += 2; return;
                        }
                        case '*': st.Ignore = true; return; // an optional destination this reader does not know, unless named below
                        case '~': FlushBytes(); Emit("\u00A0"); return;
                        case '_': FlushBytes(); Emit("‑"); return;
                        case '-': return;
                        case '\n': case '\r': FlushBytes(); EndParagraph(); return;
                        case '{': case '}': case '\\': FlushBytes(); Emit(c.ToString()); return;
                        default: return;
                    }
                }
                int start = i;
                while (i < s.Length && char.IsLetter(s[i])) i++;
                string word = s.Substring(start, i - start);
                int param = 0; bool has = false;
                int ps = i;
                if (i < s.Length && (s[i] == '-' || char.IsDigit(s[i]))) {
                    i++;
                    while (i < s.Length && char.IsDigit(s[i])) i++;
                    has = int.TryParse(s.Substring(ps, i - ps), NumberStyles.Integer, CultureInfo.InvariantCulture, out param);
                }
                if (i < s.Length && s[i] == ' ') i++;
                if (word != "u") skipping = 0;
                Word(word, param, has);
            }
            int skipping;

            void Word(string w, int p, bool has) {
                // A destination named after \* that this reader does know replaces the "ignore" set by \*.
                switch (w) {
                    case "fonttbl": st.Destination = "fonttbl"; st.Ignore = false; return;
                    case "stylesheet": st.Destination = "stylesheet"; return;
                    case "info": st.Destination = "info"; return;
                    case "title": case "author": st.Destination = w; st.Ignore = false; collected.Clear(); return;
                    case "field": return;
                    case "fldinst": st.Ignore = false; st.Destination = "fldinst"; collected.Clear(); return;
                    case "fldrslt": st.Ignore = false; st.Destination = "fldrslt"; link = pendingLink; return;
                    case "pict": FlushBytes(); st.Ignore = false; st.Destination = "pict"; collected.Clear(); picturePng = pictureJpeg = false; pictureGoal = pictureWidth = 0; return;
                    case "shppict": st.Ignore = false; return;
                    case "pngblip": picturePng = true; return;
                    case "jpegblip": pictureJpeg = true; return;
                    case "picwgoal": pictureGoal = p; return;
                    case "picw": pictureWidth = p; return;
                    case "footnote":
                        FlushBytes();
                        st.Ignore = false; st.Destination = "footnote";
                        writers.Push(writer); writer = new BlockWriter();
                        return;
                }
                if (Skipped.Contains(w)) { st.Ignore = true; return; }
                if (st.Destination == "fonttbl") {
                    if (w == "f" && has) currentFont = p;
                    else if (w == "fcharset" && has && currentFont >= 0) fontCodePages[currentFont] = Charset(p);
                    else if (w == "cpg" && has && currentFont >= 0) fontCodePages[currentFont] = p;
                    return;
                }
                if (st.Destination == "stylesheet") {
                    if ((w == "s" || w == "cs" || w == "ds") && has) { st.StyleIndex = w == "s" ? p : -1 - p; st.Destination = "stylename"; collected.Clear(); }
                    return;
                }
                if (st.Destination == "stylename") {
                    if ((w == "s" || w == "cs") && has) st.StyleIndex = w == "s" ? p : -1 - p;
                    return;
                }
                if (st.Destination == "info") { st.Ignore = true; return; }
                if (st.Destination == "pict") return;
                if (st.Destination == "fldinst" || st.Destination == "title" || st.Destination == "author") { if (w == "u" && has) collected.Append((char)(p < 0 ? p + 65536 : p)); return; }
                if (st.Ignore) return;
                switch (w) {
                    case "ansicpg": codePage = p; return;
                    case "deff": defaultFont = p; return;
                    case "f": FlushBytes(); st.Font = p; return;
                    case "uc": st.Skip = p; return;
                    case "u": {
                        FlushBytes();
                        int code = p < 0 ? p + 65536 : p;
                        EmitChar((char)code);
                        skipping = st.Skip;
                        // The replacement characters after \u are skipped: plain ones here, \'hh ones in Control.
                        while (skipping > 0 && i < s.Length && s[i] != '\\' && s[i] != '{' && s[i] != '}') { i++; skipping--; }
                        return;
                    }
                    case "par": case "sect": case "page": FlushBytes(); if (st.Destination == "footnote") writer.EndBlock(BlockKind.Paragraph, 0); else EndParagraph(); return;
                    case "line": FlushBytes(); if (!st.Ignore) writer.Break(); return;
                    case "tab": FlushBytes(); Emit("\u2003"); return;
                    case "pard": st.Center = false; st.Outline = -1; st.StyleIndex = 0; st.InTable = false; return;
                    case "plain": FlushBytes(); st.Style = InlineStyle.None; return;
                    case "s": st.StyleIndex = p; return;
                    case "outlinelevel": st.Outline = p; return;
                    case "qc": st.Center = true; return;
                    case "ql": case "qr": case "qj": st.Center = false; return;
                    case "b": FlushBytes(); st.Style = has && p == 0 ? st.Style & ~InlineStyle.Bold : st.Style | InlineStyle.Bold; return;
                    case "i": FlushBytes(); st.Style = has && p == 0 ? st.Style & ~InlineStyle.Italic : st.Style | InlineStyle.Italic; return;
                    case "ul": FlushBytes(); st.Style = has && p == 0 ? st.Style & ~InlineStyle.Underline : st.Style | InlineStyle.Underline; return;
                    case "ulnone": FlushBytes(); st.Style &= ~InlineStyle.Underline; return;
                    case "strike": FlushBytes(); st.Style = has && p == 0 ? st.Style & ~InlineStyle.Strike : st.Style | InlineStyle.Strike; return;
                    case "super": FlushBytes(); st.Style |= InlineStyle.Super; return;
                    case "sub": FlushBytes(); st.Style |= InlineStyle.Sub; return;
                    case "nosupersub": FlushBytes(); st.Style &= ~(InlineStyle.Super | InlineStyle.Sub); return;
                    case "intbl": st.InTable = true; return;
                    case "cell": FlushBytes(); row.Add(writer.Trimmed()); return;
                    case "row": FlushBytes(); if (row.Count > 0) { table.Add(row); row = new List<List<RichInline>>(); } return;
                    case "bullet": FlushBytes(); Emit("•"); return;
                    case "emdash": FlushBytes(); Emit("—"); return;
                    case "endash": FlushBytes(); Emit("–"); return;
                    case "emspace": FlushBytes(); Emit("\u2003"); return;
                    case "enspace": FlushBytes(); Emit("\u2002"); return;
                    case "lquote": FlushBytes(); Emit("‘"); return;
                    case "rquote": FlushBytes(); Emit("’"); return;
                    case "ldblquote": FlushBytes(); Emit("“"); return;
                    case "rdblquote": FlushBytes(); Emit("”"); return;
                    case "chftn": return;
                    case "bin": if (has && p > 0) i = Math.Min(s.Length, i + p); return;
                }
            }
            int currentFont = -1;
            void EmitChar(char c) {
                if (st.Ignore) return;
                if (Collecting) { collected.Append(c); return; }
                writer.Text(c.ToString(), st.Style, link);
            }
            static int Charset(int c) {
                switch (c) {
                    case 134: return 936; case 136: return 950; case 128: return 932; case 129: return 949; case 130: return 1361;
                    case 161: return 1253; case 162: return 1254; case 163: return 1258; case 177: return 1255; case 178: return 1256;
                    case 186: return 1257; case 204: return 1251; case 222: return 874; case 238: return 1250; case 77: return 10000; case 2: return 1252;
                }
                return 1252;
            }

            public List<RichBlock> Finish() {
                FlushBytes();
                EndParagraph();
                FlushTable();
                if (notes.Count > 0) {
                    writer.Add(new RichBlock(BlockKind.Rule));
                    for (int k = 0; k < notes.Count; k++) {
                        var b = new RichBlock(BlockKind.Note);
                        b.Inlines.Add(new RichInline((k + 1) + "  ", InlineStyle.Super));
                        b.Inlines.AddRange(notes[k].Where(x => x.Text.Trim().Length > 0 || x.Text == " "));
                        writer.Add(b);
                    }
                }
                return writer.Blocks;
            }
        }
    }

    // FictionBook (.fb2): sections and their titles, epigraphs, poems, quotes, pictures and notes.
    public static class Fb2 {
        static string L(XElement e) { return e.Name.LocalName; }
        static string A(XElement e, string name) { var a = e.Attributes().FirstOrDefault(x => x.Name.LocalName == name); return a == null ? null : a.Value; }

        public static RichDocument Read(string path) {
            XDocument x;
            using (var r = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 120000000 })) x = XDocument.Load(r, LoadOptions.PreserveWhitespace);
            var root = x.Root;
            var info = root.Descendants().FirstOrDefault(e => L(e) == "title-info");
            var doc = new RichDocument();
            if (info != null) {
                var t = info.Elements().FirstOrDefault(e => L(e) == "book-title");
                if (t != null) doc.Title = t.Value.Trim();
                var a = info.Elements().FirstOrDefault(e => L(e) == "author");
                if (a != null) doc.Author = string.Join(" ", a.Elements().Where(e => L(e) == "first-name" || L(e) == "middle-name" || L(e) == "last-name" || L(e) == "nickname").Select(e => e.Value.Trim()).Where(v => v.Length > 0));
            }
            var binaries = root.Elements().Where(e => L(e) == "binary").ToDictionary(e => A(e, "id") ?? "", e => e, StringComparer.Ordinal);
            var reader = new Reader(binaries);
            var bodies = root.Elements().Where(e => L(e) == "body").ToList();
            foreach (var body in bodies.Where(b => A(b, "name") != "notes" && A(b, "name") != "comments")) reader.Section(body, 0);
            foreach (var body in bodies.Where(b => A(b, "name") == "notes" || A(b, "name") == "comments")) reader.Notes(body);
            string title;
            doc.Chapters = RichText.Cut(reader.Writer.Blocks, doc.Title ?? Path.GetFileNameWithoutExtension(path), out title);
            if (doc.Title == null) doc.Title = title;
            return doc;
        }

        sealed class Reader {
            public readonly BlockWriter Writer = new BlockWriter();
            readonly Dictionary<string, XElement> binaries;
            bool notesStarted;
            public Reader(Dictionary<string, XElement> b) { binaries = b; }

            public void Section(XElement section, int depth) {
                foreach (var e in section.Elements()) {
                    switch (L(e)) {
                        case "title": {
                            var lines = e.Elements().Where(p => L(p) == "p").ToList();
                            foreach (var p in lines) { if (!Writer.Empty) Writer.Text(" ", InlineStyle.None); Inline(p, InlineStyle.None, null); }
                            Writer.EndBlock(depth == 0 && L(section) == "body" ? BlockKind.Caption : BlockKind.Heading, Math.Max(1, depth));
                            break;
                        }
                        case "section": Section(e, depth + 1); break;
                        case "epigraph": case "cite": case "annotation": {
                            foreach (var p in e.Elements()) {
                                if (L(p) == "text-author") { Inline(p, InlineStyle.Italic, null); var b = Writer.EndBlock(BlockKind.Quote, 0); if (b != null) b.Centered = false; continue; }
                                if (L(p) == "poem") { Poem(p, true); continue; }
                                Inline(p, InlineStyle.None, null); Writer.EndBlock(BlockKind.Quote, 0);
                            }
                            break;
                        }
                        case "poem": Poem(e, false); break;
                        case "subtitle": { Inline(e, InlineStyle.Bold, null); var b = Writer.EndBlock(BlockKind.Paragraph, 0); if (b != null) b.Centered = true; break; }
                        case "empty-line": break;
                        case "image": Image(e); break;
                        case "table": Table(e); break;
                        default: Inline(e, InlineStyle.None, null); Writer.EndBlock(BlockKind.Paragraph, 0); break;
                    }
                }
            }
            void Poem(XElement poem, bool quoted) {
                foreach (var part in poem.Elements()) {
                    if (L(part) == "title") { foreach (var p in part.Elements()) Inline(p, InlineStyle.Bold, null); Writer.EndBlock(BlockKind.Quote, 0); continue; }
                    if (L(part) == "stanza") {
                        bool first = true;
                        foreach (var v in part.Elements().Where(x => L(x) == "v")) { if (!first) Writer.Break(); Inline(v, InlineStyle.None, null); first = false; }
                        Writer.EndBlock(BlockKind.Quote, 0);
                        continue;
                    }
                    Inline(part, InlineStyle.Italic, null); Writer.EndBlock(BlockKind.Quote, 0);
                }
            }
            void Image(XElement e) {
                string href = (A(e, "href") ?? "").TrimStart('#');
                XElement bin;
                if (!binaries.TryGetValue(href, out bin)) return;
                var source = bin;
                Writer.EndBlock(BlockKind.Paragraph, 0);
                Writer.Add(new RichBlock(BlockKind.Image) { Image = new RichImage { Loader = () => Convert.FromBase64String(source.Value.Trim()), Alt = A(e, "title") ?? "" } });
            }
            void Table(XElement t) {
                var rows = new List<List<List<RichInline>>>();
                foreach (var tr in t.Elements().Where(x => L(x) == "tr")) {
                    var row = new List<List<RichInline>>();
                    foreach (var td in tr.Elements()) { var w = new Reader(binaries); w.Inline(td, L(td) == "th" ? InlineStyle.Bold : InlineStyle.None, null); row.Add(w.Writer.Trimmed()); }
                    rows.Add(row);
                }
                if (rows.Count > 0) Writer.Add(new RichBlock(BlockKind.Table) { Rows = rows });
            }
            void Inline(XElement parent, InlineStyle style, string link) {
                foreach (var node in parent.Nodes()) {
                    var t = node as XText;
                    if (t != null) { Writer.Text(t.Value, style, link); continue; }
                    var e = node as XElement;
                    if (e == null) continue;
                    switch (L(e)) {
                        case "strong": Inline(e, style | InlineStyle.Bold, link); break;
                        case "emphasis": Inline(e, style | InlineStyle.Italic, link); break;
                        case "strikethrough": Inline(e, style | InlineStyle.Strike, link); break;
                        case "sup": Inline(e, style | InlineStyle.Super, link); break;
                        case "sub": Inline(e, style | InlineStyle.Sub, link); break;
                        case "code": Inline(e, style | InlineStyle.Code, link); break;
                        case "a": {
                            string href = A(e, "href") ?? "";
                            bool note = A(e, "type") == "note" || href.StartsWith("#");
                            Inline(e, note ? style | InlineStyle.Super : style, note ? link : href);
                            break;
                        }
                        case "image": Image(e); break;
                        default: Inline(e, style, link); break;
                    }
                }
            }
            public void Notes(XElement body) {
                foreach (var section in body.Descendants().Where(x => L(x) == "section")) {
                    if (!notesStarted) { Writer.Add(new RichBlock(BlockKind.Rule)); notesStarted = true; }
                    var title = section.Elements().FirstOrDefault(x => L(x) == "title");
                    if (title != null) Writer.Text(Regex.Replace(title.Value, "\\s+", " ").Trim() + "  ", InlineStyle.Super);
                    foreach (var p in section.Elements().Where(x => L(x) == "p" || L(x) == "poem")) { if (!Writer.Empty) Writer.Text(" ", InlineStyle.None); Inline(p, InlineStyle.None, null); }
                    Writer.EndBlock(BlockKind.Note, 0);
                }
            }
        }
    }

    // Kindle books (.mobi, .azw, .azw3, .prc): the PalmDB container, PalmDOC and HUFF/CDIC compression,
    // the book's HTML and its pictures. Books with DRM cannot be read.
    public static class Mobi {
        static int U16(byte[] b, int o) { return o + 2 <= b.Length ? b[o] << 8 | b[o + 1] : 0; }
        static uint U32(byte[] b, int o) { return o + 4 <= b.Length ? (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]) : 0; }

        public static RichDocument Read(string path) {
            string full = Path.GetFullPath(path);
            byte[] file = File.ReadAllBytes(path);
            if (file.Length < 86) throw Bad();
            string type = Encoding.ASCII.GetString(file, 60, 8);
            if (type != "BOOKMOBI" && type != "TEXtREAd") throw Bad();
            int count = U16(file, 76);
            var offsets = new int[count + 1];
            for (int k = 0; k < count; k++) offsets[k] = (int)U32(file, 78 + 8 * k);
            offsets[count] = file.Length;
            Func<int, byte[]> record = k => {
                if (k < 0 || k >= count) return new byte[0];
                int start = offsets[k], end = Math.Min(file.Length, offsets[k + 1]);
                if (start < 0 || end < start) return new byte[0];
                var r = new byte[end - start]; Buffer.BlockCopy(file, start, r, 0, r.Length); return r;
            };
            byte[] r0 = record(0);
            int first = 0;
            var header = new Header(r0);
            // A combined MOBI 6 and KF8 file: the older part is plain HTML and simpler to read.
            if (header.Encryption != 0) throw new InvalidDataException(Lang.L("这本书有 DRM 版权保护，无法打开。", "This book is protected by DRM and cannot be opened."));
            string html = Text(header, record, first);
            var doc = new RichDocument { Title = header.Title, Author = header.Author };
            int imageBase = header.FirstImage;
            var root = Html.Parse(html);
            var blocks = Html.ToBlocks(root, src => {
                int index = -1;
                if (src.StartsWith("recindex:")) { int v; if (int.TryParse(src.Substring(9).Trim('"'), out v)) index = imageBase + v - 1; }
                else if (src.StartsWith("kindle:embed:", StringComparison.OrdinalIgnoreCase)) {
                    string code = src.Substring(13); int q = code.IndexOf('?'); if (q >= 0) code = code.Substring(0, q);
                    int v = 0; foreach (char c in code.ToUpperInvariant()) v = v * 32 + (char.IsDigit(c) ? c - '0' : c - 'A' + 10);
                    index = imageBase + v - 1;
                }
                if (index < imageBase || index >= count || imageBase <= 0) return null;
                int start = offsets[index], length = offsets[index + 1] - start;
                if (length <= 0 || length > 40 * 1024 * 1024) return null;
                // Read from the file when shown; the whole book is not kept in memory.
                return new RichImage { Loader = () => {
                    using (var f = File.OpenRead(full)) { var b = new byte[length]; f.Seek(start, SeekOrigin.Begin); int got = 0; while (got < length) { int n = f.Read(b, got, length - got); if (n <= 0) break; got += n; } return Formats.ImageType(b) == null ? null : b; }
                } };
            });
            file = null;
            string title;
            doc.Chapters = RichText.Cut(blocks, doc.Title ?? Path.GetFileNameWithoutExtension(path), out title);
            if (doc.Title == null) doc.Title = title;
            return doc;
        }
        static Exception Bad() { return new InvalidDataException(Lang.L("这不是有效的 MOBI / AZW 文件。", "This is not a valid MOBI or AZW file.")); }

        sealed class Header {
            public int Compression, TextRecords, Encryption, Encoding = 1252, FirstImage = -1, ExtraFlags, HuffRecord, HuffCount, Version, Kf8Boundary;
            public string Title, Author;
            public Header(byte[] r0) {
                Compression = U16(r0, 0); TextRecords = U16(r0, 8); Encryption = U16(r0, 12);
                if (r0.Length >= 20 && Encoding_(r0, 16) == "MOBI") {
                    int length = (int)U32(r0, 20);
                    Encoding = (int)U32(r0, 28);
                    Version = (int)U32(r0, 36);
                    int nameOffset = (int)U32(r0, 84), nameLength = (int)U32(r0, 88);
                    if (nameOffset > 0 && nameOffset + nameLength <= r0.Length && nameLength > 0) Title = Decode(r0, nameOffset, nameLength);
                    FirstImage = (int)U32(r0, 108);
                    HuffRecord = (int)U32(r0, 112); HuffCount = (int)U32(r0, 116);
                    if (length >= 0xE4) ExtraFlags = U16(r0, 242);
                    if ((U32(r0, 128) & 0x40) != 0) Exth(r0, 16 + length);
                } else Encoding = 1252;
            }
            static string Encoding_(byte[] b, int o) { return System.Text.Encoding.ASCII.GetString(b, o, 4); }
            string Decode(byte[] b, int o, int n) {
                try { return (Encoding == 65001 ? System.Text.Encoding.UTF8 : System.Text.Encoding.GetEncoding(1252)).GetString(b, o, n).Trim('\0', ' '); } catch (ArgumentException) { return null; }
            }
            void Exth(byte[] r0, int at) {
                if (at + 12 > r0.Length || System.Text.Encoding.ASCII.GetString(r0, at, 4) != "EXTH") return;
                int n = (int)U32(r0, at + 8), p = at + 12;
                for (int k = 0; k < n && p + 8 <= r0.Length; k++) {
                    int type = (int)U32(r0, p), len = (int)U32(r0, p + 4);
                    if (len < 8 || p + len > r0.Length) break;
                    if (type == 100 && Author == null) Author = Decode(r0, p + 8, len - 8);
                    else if (type == 503) Title = Decode(r0, p + 8, len - 8) ?? Title;
                    else if (type == 121 && len >= 12) Kf8Boundary = (int)U32(r0, p + 8);
                    p += len;
                }
            }
        }

        static string Text(Header h, Func<int, byte[]> record, int first) {
            var output = new MemoryStream();
            Huff huff = h.Compression == 17480 ? new Huff(record, h.HuffRecord, h.HuffCount) : null;
            for (int k = 1; k <= h.TextRecords; k++) {
                byte[] r = record(first + k);
                int size = r.Length - Trailing(r, h.ExtraFlags);
                if (size <= 0) continue;
                byte[] text;
                if (h.Compression == 2) text = PalmDoc(r, size);
                else if (h.Compression == 17480) text = huff.Unpack(r, size);
                else if (h.Compression == 1) { text = new byte[size]; Buffer.BlockCopy(r, 0, text, 0, size); }
                else throw new InvalidDataException(Lang.L("不支持这种 MOBI 压缩方式。", "This MOBI compression is not supported."));
                output.Write(text, 0, text.Length);
                if (output.Length > 200L * 1024 * 1024) break;
            }
            byte[] all = output.ToArray();
            return h.Encoding == 65001 ? new UTF8Encoding(false, false).GetString(all) : Formats.Decode(all, "windows-1252");
        }

        // Bytes at the end of a text record that are not text.
        static int Trailing(byte[] r, int flags) {
            int size = r.Length, num = 0;
            for (int f = flags >> 1; f != 0; f >>= 1) {
                if ((f & 1) == 0) continue;
                int result = 0, shift = 0, end = size - num;
                while (end > 0) {
                    byte v = r[end - 1];
                    result |= (v & 0x7F) << shift;
                    shift += 7; end--;
                    if ((v & 0x80) != 0 || shift >= 28) break;
                }
                num += result;
            }
            if ((flags & 1) != 0 && size - num - 1 >= 0) num += (r[size - num - 1] & 3) + 1;
            return Math.Min(num, size);
        }

        static byte[] PalmDoc(byte[] r, int size) {
            var o = new List<byte>(size * 2);
            for (int i = 0; i < size;) {
                int c = r[i++];
                if (c >= 1 && c <= 8) { for (int k = 0; k < c && i < size; k++) o.Add(r[i++]); }
                else if (c < 0x80) o.Add((byte)c);
                else if (c >= 0xC0) { o.Add(32); o.Add((byte)(c ^ 0x80)); }
                else if (i < size) {
                    c = c << 8 | r[i++];
                    int distance = (c >> 3) & 0x7FF, length = (c & 7) + 3;
                    if (distance <= 0 || distance > o.Count) continue;
                    int from = o.Count - distance;
                    for (int k = 0; k < length; k++) o.Add(o[from + k]);
                }
            }
            return o.ToArray();
        }

        // HUFF/CDIC compression, used by some Kindle books.
        sealed class Huff {
            readonly uint[] codeLength = new uint[256], term = new uint[256], max1 = new uint[256];
            readonly ulong[] minCode = new ulong[33], maxCode = new ulong[33];
            readonly List<byte[]> phrases = new List<byte[]>();
            readonly List<bool> done = new List<bool>();
            public Huff(Func<int, byte[]> record, int index, int count) {
                byte[] huff = record(index);
                if (huff.Length < 16 || Encoding.ASCII.GetString(huff, 0, 4) != "HUFF") throw Bad();
                int off1 = (int)U32(huff, 8), off2 = (int)U32(huff, 12);
                for (int k = 0; k < 256; k++) {
                    uint v = U32(huff, off1 + 4 * k);
                    codeLength[k] = v & 0x1F; term[k] = v & 0x80;
                    uint len = codeLength[k];
                    max1[k] = len == 0 ? 0 : (uint)((((ulong)(v >> 8) + 1) << (int)(32 - len)) - 1);
                }
                for (int len = 1; len <= 32; len++) {
                    minCode[len] = (ulong)U32(huff, off2 + 8 * (len - 1)) << (32 - len);
                    maxCode[len] = (((ulong)U32(huff, off2 + 8 * (len - 1) + 4) + 1) << (32 - len)) - 1;
                }
                for (int k = 1; k < count; k++) {
                    byte[] cdic = record(index + k);
                    if (cdic.Length < 16 || Encoding.ASCII.GetString(cdic, 0, 4) != "CDIC") continue;
                    int total = (int)U32(cdic, 8), bits = (int)U32(cdic, 12);
                    int n = Math.Min(1 << bits, total - phrases.Count);
                    for (int e = 0; e < n; e++) {
                        int off = U16(cdic, 16 + 2 * e), blen = U16(cdic, 16 + off);
                        int length = blen & 0x7FFF, start = 18 + off;
                        var slice = new byte[Math.Max(0, Math.Min(length, cdic.Length - start))];
                        Buffer.BlockCopy(cdic, start, slice, 0, slice.Length);
                        phrases.Add(slice); done.Add((blen & 0x8000) != 0);
                    }
                }
            }
            public byte[] Unpack(byte[] r, int size) { var o = new List<byte>(); Unpack(r, size, o, 0); return o.ToArray(); }
            void Unpack(byte[] data, int size, List<byte> o, int depth) {
                if (depth > 32) return;
                var d = new byte[size + 8];
                Buffer.BlockCopy(data, 0, d, 0, size);
                long bitsLeft = size * 8L;
                int pos = 0, n = 32;
                ulong x = Read64(d, 0);
                while (true) {
                    if (n <= 0) { pos += 4; x = Read64(d, pos); n += 32; }
                    ulong code = (x >> n) & 0xFFFFFFFF;
                    int top = (int)(code >> 24);
                    int len = (int)codeLength[top];
                    ulong max = max1[top];
                    if (term[top] == 0) {
                        while (len < 32 && code < minCode[len]) len++;
                        max = maxCode[len];
                    }
                    if (len == 0) return;
                    n -= len; bitsLeft -= len;
                    if (bitsLeft < 0) return;
                    int index = (int)((max - code) >> (32 - len));
                    if (index < 0 || index >= phrases.Count) return;
                    if (!done[index]) {
                        var inner = new List<byte>();
                        var phrase = phrases[index];
                        Unpack(phrase, phrase.Length, inner, depth + 1);
                        phrases[index] = inner.ToArray(); done[index] = true;
                    }
                    o.AddRange(phrases[index]);
                }
            }
            static ulong Read64(byte[] b, int o) {
                ulong v = 0;
                for (int k = 0; k < 8; k++) v = v << 8 | (o + k < b.Length ? b[o + k] : (byte)0);
                return v;
            }
        }
    }
}
