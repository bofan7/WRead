using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WRead {
    static class Zip {
        public static ZipArchiveEntry Find(ZipArchive zip, string name) {
            return zip.GetEntry(name) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase));
        }
        public static XDocument Xml(ZipArchive zip, string name) {
            var e = Find(zip, name);
            if (e == null) return null;
            if (e.Length > 64L * 1024 * 1024) throw new InvalidDataException(Lang.L("文档内容过大。", "The document is too large."));
            using (var s = e.Open())
            using (var x = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 80000000 }))
                return XDocument.Load(x, LoadOptions.PreserveWhitespace);
        }
        // A picture inside the file, read only when it is shown.
        public static RichImage Picture(string file, string name) {
            return new RichImage { Loader = () => {
                using (var z = ZipFile.OpenRead(file)) {
                    var e = Find(z, name);
                    if (e == null || e.Length > 40L * 1024 * 1024) return null;
                    using (var s = e.Open()) using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
                }
            } };
        }
        public static string Join(string folder, string target) {
            if (target.StartsWith("/")) return target.Substring(1);
            var parts = (folder.Length > 0 ? folder.TrimEnd('/') + "/" + target : target).Split('/').ToList();
            for (int i = 0; i < parts.Count; i++) {
                if (parts[i] == ".") { parts.RemoveAt(i--); continue; }
                if (parts[i] == ".." && i > 0) { parts.RemoveAt(i); parts.RemoveAt(i - 1); i -= 2; }
            }
            return string.Join("/", parts);
        }
    }

    // Word documents (.docx): headings by style or outline level, numbered and bulleted lists, tables, pictures,
    // equations (OMML), footnotes and endnotes, links, and character formatting.
    public static class Docx {
        static string L(XElement e) { return e.Name.LocalName; }
        static XElement C(XElement e, string name) { return e == null ? null : e.Elements().FirstOrDefault(x => L(x) == name); }
        static IEnumerable<XElement> Cs(XElement e, string name) { return e == null ? Enumerable.Empty<XElement>() : e.Elements().Where(x => L(x) == name); }
        static string A(XElement e, string name) {
            if (e == null) return null;
            var a = e.Attributes().FirstOrDefault(x => x.Name.LocalName == name);
            return a == null ? null : a.Value;
        }
        // A switch such as <w:b/> is on unless its value says off.
        static bool On(XElement e) { if (e == null) return false; string v = A(e, "val"); return v == null || v == "1" || v == "true" || v == "on"; }

        sealed class Style { public string Name, BasedOn; public int Outline = -1; public bool Bold, Italic, Code; public bool Centered; }
        sealed class Level { public string Format; public int Start = 1; public string Text; }

        public static RichDocument Read(string path) {
            string full = Path.GetFullPath(path);
            using (var zip = ZipFile.OpenRead(path)) {
                string main = "word/document.xml";
                var rootRels = Zip.Xml(zip, "_rels/.rels");
                if (rootRels != null) {
                    var r = rootRels.Root.Elements().FirstOrDefault(x => (A(x, "Type") ?? "").EndsWith("/officeDocument"));
                    if (r != null) main = Zip.Join("", A(r, "Target"));
                }
                var doc = Zip.Xml(zip, main);
                if (doc == null) throw new InvalidDataException(Lang.L("这不是有效的 Word 文档。", "This is not a valid Word document."));
                string folder = main.Contains("/") ? main.Substring(0, main.LastIndexOf('/')) : "";
                var reader = new Reader(full, zip, folder, main);
                var body = doc.Root.Descendants().FirstOrDefault(x => L(x) == "body");
                if (body != null) reader.Body(body);
                reader.Notes();
                var result = new RichDocument();
                var core = Zip.Xml(zip, "docProps/core.xml");
                if (core != null) {
                    var t = core.Root.Elements().FirstOrDefault(x => L(x) == "title");
                    var c = core.Root.Elements().FirstOrDefault(x => L(x) == "creator");
                    if (t != null && t.Value.Trim().Length > 0) result.Title = t.Value.Trim();
                    if (c != null && c.Value.Trim().Length > 0) result.Author = c.Value.Trim();
                }
                string title;
                result.Chapters = RichText.Cut(reader.Writer.Blocks, result.Title ?? Path.GetFileNameWithoutExtension(path), out title);
                if (title != null) result.Title = title;
                return result;
            }
        }

        sealed class Reader {
            public readonly BlockWriter Writer = new BlockWriter();
            readonly string file, folder;
            readonly ZipArchive zip;
            readonly Dictionary<string, string> rels = new Dictionary<string, string>(), links = new Dictionary<string, string>();
            readonly Dictionary<string, Style> styles = new Dictionary<string, Style>();
            readonly Dictionary<string, string> numToAbstract = new Dictionary<string, string>();
            readonly Dictionary<string, Dictionary<int, Level>> abstracts = new Dictionary<string, Dictionary<int, Level>>();
            readonly Dictionary<string, int[]> counters = new Dictionary<string, int[]>();
            readonly Dictionary<string, XElement> footnotes = new Dictionary<string, XElement>(), endnotes = new Dictionary<string, XElement>();
            readonly List<XElement> usedNotes = new List<XElement>();

            public Reader(string path, ZipArchive z, string dir, string main) {
                file = path; zip = z; folder = dir;
                var r = Zip.Xml(zip, Zip.Join(folder, "_rels/" + main.Substring(main.LastIndexOf('/') + 1) + ".rels"));
                if (r != null) foreach (var x in r.Root.Elements()) {
                    string id = A(x, "Id"), target = A(x, "Target") ?? "";
                    if (id == null) continue;
                    if (A(x, "TargetMode") == "External") links[id] = target; else rels[id] = Zip.Join(folder, target);
                }
                var st = Zip.Xml(zip, Zip.Join(folder, "styles.xml"));
                if (st != null) foreach (var s in st.Root.Elements().Where(x => L(x) == "style")) {
                    string id = A(s, "styleId");
                    if (id == null) continue;
                    var pPr = C(s, "pPr"); var rPr = C(s, "rPr");
                    var style = new Style { Name = (A(C(s, "name"), "val") ?? "").ToLowerInvariant(), BasedOn = A(C(s, "basedOn"), "val") };
                    int o; if (int.TryParse(A(C(pPr, "outlineLvl"), "val"), out o)) style.Outline = o;
                    style.Bold = On(C(rPr, "b")); style.Italic = On(C(rPr, "i"));
                    string font = A(C(rPr, "rFonts"), "ascii") ?? "";
                    style.Code = Regex.IsMatch(font, "Consolas|Courier|Mono|Menlo", RegexOptions.IgnoreCase) || Regex.IsMatch(style.Name, "code|source|html preformatted|verbatim");
                    style.Centered = A(C(pPr, "jc"), "val") == "center";
                    styles[id] = style;
                }
                var num = Zip.Xml(zip, Zip.Join(folder, "numbering.xml"));
                if (num != null) {
                    foreach (var a in num.Root.Elements().Where(x => L(x) == "abstractNum")) {
                        var levels = new Dictionary<int, Level>();
                        foreach (var lvl in Cs(a, "lvl")) {
                            int ilvl; int.TryParse(A(lvl, "ilvl"), out ilvl);
                            int start = 1; int.TryParse(A(C(lvl, "start"), "val") ?? "1", out start);
                            levels[ilvl] = new Level { Format = A(C(lvl, "numFmt"), "val") ?? "decimal", Start = start, Text = A(C(lvl, "lvlText"), "val") };
                        }
                        string id = A(a, "abstractNumId");
                        if (id != null) abstracts[id] = levels;
                    }
                    foreach (var n in num.Root.Elements().Where(x => L(x) == "num")) {
                        string id = A(n, "numId"), abs = A(C(n, "abstractNumId"), "val");
                        if (id != null && abs != null) numToAbstract[id] = abs;
                    }
                }
                foreach (var pair in new[] { new { Name = "footnotes.xml", Map = footnotes, Tag = "footnote" }, new { Name = "endnotes.xml", Map = endnotes, Tag = "endnote" } }) {
                    var x = Zip.Xml(zip, Zip.Join(folder, pair.Name));
                    if (x == null) continue;
                    foreach (var n in x.Root.Elements().Where(e => L(e) == pair.Tag)) { string id = A(n, "id"); if (id != null) pair.Map[id] = n; }
                }
            }

            Style StyleOf(string id) { Style s; return id != null && styles.TryGetValue(id, out s) ? s : null; }
            // Heading level from the paragraph's style (or the styles it is based on) or its own outline level; 0 for a title, -1 for none.
            int HeadingLevel(XElement pPr) {
                int own;
                if (int.TryParse(A(C(pPr, "outlineLvl"), "val"), out own) && own < 9) return own + 1;
                string id = A(C(pPr, "pStyle"), "val");
                for (int depth = 0; id != null && depth < 10; depth++) {
                    var s = StyleOf(id);
                    if (s == null) break;
                    var m = Regex.Match(s.Name, "^heading\\s*([1-9])$|^标题\\s*([1-9])$");
                    if (m.Success) return int.Parse(m.Groups[1].Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : m.Groups[2].Value);
                    if (s.Name == "title" || s.Name == "标题") return 0;
                    if (s.Outline >= 0 && s.Outline < 9) return s.Outline + 1;
                    id = s.BasedOn;
                }
                return -1;
            }
            Style ParagraphStyle(XElement pPr) { return StyleOf(A(C(pPr, "pStyle"), "val")); }

            public void Body(XElement body) {
                foreach (var e in body.Elements()) Block(e);
            }
            void Block(XElement e) {
                switch (L(e)) {
                    case "p": Paragraph(e); break;
                    case "tbl": Table(e); break;
                    case "sdt": foreach (var x in Cs(C(e, "sdtContent"), "p").Concat(Cs(C(e, "sdtContent"), "tbl"))) Block(x); break;
                    case "customXml": case "smartTag": foreach (var x in e.Elements()) Block(x); break;
                    case "AlternateContent": { var branch = C(e, "Choice") ?? C(e, "Fallback"); if (branch != null) foreach (var x in branch.Elements()) Block(x); break; }
                }
            }

            void Paragraph(XElement p) {
                var pPr = C(p, "pPr");
                var style = ParagraphStyle(pPr);
                // A paragraph that is only an equation is shown as a display formula.
                var para = C(p, "oMathPara");
                if (para != null && p.Elements().All(x => L(x) == "pPr" || L(x) == "oMathPara" || L(x) == "bookmarkStart" || L(x) == "bookmarkEnd" || (L(x) == "r" && x.Value.Trim().Length == 0))) {
                    foreach (var m in Cs(para, "oMath")) MathBlock(MathMarkup.FromOmml(m));
                    return;
                }
                bool code = style != null && style.Code;
                Writer.Preserve = code;
                Runs(p, style == null ? InlineStyle.None : (style.Bold ? InlineStyle.Bold : 0) | (style.Italic ? InlineStyle.Italic : 0), null);
                Writer.Preserve = false;
                int heading = HeadingLevel(pPr);
                bool center = A(C(pPr, "jc"), "val") == "center" || style != null && style.Centered && A(C(pPr, "jc"), "val") == null;
                string name = style == null ? "" : style.Name;
                RichBlock b;
                var numPr = C(pPr, "numPr");
                if (heading >= 0) b = Writer.EndBlock(BlockKind.Heading, heading);
                else if (code) b = Writer.EndBlock(BlockKind.Code, 0);
                else if (name.Contains("quote") || name.Contains("引用")) b = Writer.EndBlock(BlockKind.Quote, 0);
                else if (name == "caption" || name == "题注") b = Writer.EndBlock(BlockKind.Caption, 0);
                else if (numPr != null && A(C(numPr, "numId"), "val") != "0") {
                    int level; int.TryParse(A(C(numPr, "ilvl"), "val") ?? "0", out level);
                    string id = A(C(numPr, "numId"), "val");
                    b = Writer.EndBlock(BlockKind.Item, Math.Min(6, level));
                    if (b != null) Number(b, id, level);
                } else b = Writer.EndBlock(BlockKind.Paragraph, 0);
                if (b != null && center && b.Kind != BlockKind.Item) b.Centered = true;
            }

            // List numbers: each list counts its levels; a level restarts after a higher one.
            void Number(RichBlock b, string numId, int level) {
                string abs; Dictionary<int, Level> levels; Level lvl = null;
                if (numId != null && numToAbstract.TryGetValue(numId, out abs) && abstracts.TryGetValue(abs, out levels)) levels.TryGetValue(level, out lvl);
                string format = lvl == null ? "bullet" : lvl.Format;
                b.Ordered = format != "bullet" && format != "none";
                int[] count;
                if (!counters.TryGetValue(numId ?? "", out count)) { count = new int[9]; counters[numId ?? ""] = count; }
                int l = Math.Min(8, level);
                count[l] = count[l] == 0 ? (lvl == null ? 1 : lvl.Start) : count[l] + 1;
                for (int k = l + 1; k < 9; k++) count[k] = 0;
                b.Number = count[l];
                // Chinese and lettered numbering is written out at the start of the item, as Word shows it.
                if (b.Ordered && format != "decimal" && format != "decimalZero" && lvl != null && lvl.Text != null) {
                    string mark = lvl.Text;
                    for (int k = 0; k <= l; k++) mark = mark.Replace("%" + (k + 1), Format(count[k] == 0 ? 1 : count[k], k == l ? format : "decimal"));
                    b.Ordered = false;
                    b.Inlines.Insert(0, new RichInline(mark + (BlockWriter.Wide(mark.LastOrDefault()) ? "" : " "), InlineStyle.None));
                    b.Kind = BlockKind.Paragraph;
                }
            }
            static string Format(int n, string format) {
                switch (format) {
                    case "lowerLetter": return ((char)('a' + (n - 1) % 26)).ToString();
                    case "upperLetter": return ((char)('A' + (n - 1) % 26)).ToString();
                    case "lowerRoman": return Roman(n).ToLowerInvariant();
                    case "upperRoman": return Roman(n);
                    case "chineseCounting": case "chineseCountingThousand": case "ideographTraditional": case "japaneseCounting": case "taiwaneseCounting": return Chapters.HanNumber(n);
                    case "chineseLegalSimplified": return Chapters.HanNumber(n);
                    case "decimalEnclosedCircle": case "decimalEnclosedCircleChinese": return n >= 1 && n <= 20 ? ((char)(0x2460 + n - 1)).ToString() : n.ToString();
                    case "decimalEnclosedParen": return "(" + n + ")";
                }
                return n.ToString(CultureInfo.InvariantCulture);
            }
            static string Roman(int n) {
                var b = new StringBuilder();
                int[] v = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
                string[] s = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
                for (int i = 0; i < v.Length; i++) while (n >= v[i]) { b.Append(s[i]); n -= v[i]; }
                return b.ToString();
            }

            void MathBlock(string tex) {
                if (tex.Length == 0) return;
                Writer.EndBlock(BlockKind.Paragraph, 0);
                var b = new RichBlock(BlockKind.Math);
                b.Inlines.Add(new RichInline(tex, InlineStyle.Math));
                Writer.Add(b);
            }

            void Runs(XElement parent, InlineStyle style, string link) {
                foreach (var e in parent.Elements()) {
                    switch (L(e)) {
                        case "r": Run(e, style, link); break;
                        case "hyperlink": {
                            string id = A(e, "id"), target = null;
                            if (id != null) links.TryGetValue(id, out target);
                            Runs(e, style, target ?? link);
                            break;
                        }
                        case "oMath": { string tex = MathMarkup.FromOmml(e); if (tex.Length > 0) Writer.Text(tex, InlineStyle.Math); break; }
                        case "oMathPara": foreach (var m in Cs(e, "oMath")) MathBlock(MathMarkup.FromOmml(m)); break;
                        case "ins": case "smartTag": case "customXml": case "fldSimple": case "sdtContent": case "bdo": case "dir": Runs(e, style, link); break;
                        case "sdt": Runs(C(e, "sdtContent") ?? e, style, link); break;
                        case "AlternateContent": { var branch = C(e, "Choice") ?? C(e, "Fallback"); if (branch != null) Runs(branch, style, link); break; }
                        // Deleted text (tracked changes) is not shown.
                    }
                }
            }

            void Run(XElement r, InlineStyle style, string link) {
                var rPr = C(r, "rPr");
                var s = style;
                var rs = StyleOf(A(C(rPr, "rStyle"), "val"));
                if (rs != null) { if (rs.Bold) s |= InlineStyle.Bold; if (rs.Italic) s |= InlineStyle.Italic; if (rs.Code) s |= InlineStyle.Code; }
                var b = C(rPr, "b"); if (b != null) s = On(b) ? s | InlineStyle.Bold : s & ~InlineStyle.Bold;
                var i = C(rPr, "i"); if (i != null) s = On(i) ? s | InlineStyle.Italic : s & ~InlineStyle.Italic;
                var u = C(rPr, "u"); if (u != null && A(u, "val") != "none") s |= InlineStyle.Underline;
                if (On(C(rPr, "strike")) || On(C(rPr, "dstrike"))) s |= InlineStyle.Strike;
                string va = A(C(rPr, "vertAlign"), "val");
                if (va == "superscript") s |= InlineStyle.Super; else if (va == "subscript") s |= InlineStyle.Sub;
                string font = A(C(rPr, "rFonts"), "ascii") ?? "";
                if (Regex.IsMatch(font, "Consolas|Courier|Mono|Menlo", RegexOptions.IgnoreCase)) s |= InlineStyle.Code;
                if (On(C(rPr, "vanish"))) return;
                foreach (var e in r.Elements()) {
                    switch (L(e)) {
                        case "t": Writer.Text(e.Value, s, link); break;
                        case "tab": Writer.Text("\u2003", s, link); break;
                        case "br": case "cr": if (A(e, "type") != "page" && A(e, "type") != "column") Writer.Break(); break;
                        case "noBreakHyphen": Writer.Text("‑", s, link); break;
                        case "softHyphen": break;
                        case "sym": {
                            int code;
                            if (int.TryParse(A(e, "char") ?? "", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) {
                                if (code >= 0xF000) code -= 0xF000;
                                Writer.Text(code == 0xB7 || code == 0xA7 ? "•" : char.ConvertFromUtf32(Math.Max(32, code)), s, link);
                            }
                            break;
                        }
                        case "drawing": case "pict": case "object": Pictures(e); break;
                        case "AlternateContent": { var branch = C(e, "Choice") ?? C(e, "Fallback"); if (branch != null) foreach (var x in branch.Elements()) if (L(x) == "drawing" || L(x) == "pict") Pictures(x); break; }
                        case "footnoteReference": case "endnoteReference": {
                            string id = A(e, "id");
                            XElement note;
                            if (id != null && (L(e) == "footnoteReference" ? footnotes : endnotes).TryGetValue(id, out note)) {
                                usedNotes.Add(note);
                                Writer.Text(usedNotes.Count.ToString(CultureInfo.InvariantCulture), InlineStyle.Super, null);
                            }
                            break;
                        }
                    }
                }
            }

            void Pictures(XElement e) {
                foreach (var blip in e.Descendants().Where(x => L(x) == "blip" || L(x) == "imagedata")) {
                    string id = A(blip, "embed") ?? A(blip, "id") ?? A(blip, "link");
                    string target;
                    if (id == null || !rels.TryGetValue(id, out target)) continue;
                    var ext = target.ToLowerInvariant();
                    // Windows metafiles (EMF, WMF) are not drawn; their place is kept.
                    if (ext.EndsWith(".emf") || ext.EndsWith(".wmf")) { Writer.Text("[" + Lang.L("图片", "Picture") + "]", InlineStyle.Italic); continue; }
                    var img = Zip.Picture(file, target);
                    var extent = e.Descendants().FirstOrDefault(x => L(x) == "extent");
                    long cx;
                    if (extent != null && long.TryParse(A(extent, "cx"), out cx) && cx > 0) img.Width = cx / 9525.0;
                    var doc = e.Descendants().FirstOrDefault(x => L(x) == "docPr");
                    img.Alt = doc == null ? "" : (A(doc, "descr") ?? A(doc, "title") ?? "");
                    // A small picture inside a line (such as an icon) still gets its own line: pages show pictures as blocks.
                    Writer.EndBlock(BlockKind.Paragraph, 0);
                    Writer.Add(new RichBlock(BlockKind.Image) { Image = img });
                    break;
                }
            }

            void Table(XElement tbl) {
                Writer.EndBlock(BlockKind.Paragraph, 0);
                var rows = new List<List<List<RichInline>>>();
                bool header = false;
                foreach (var tr in Cs(tbl, "tr")) {
                    var row = new List<List<RichInline>>();
                    foreach (var tc in Cs(tr, "tc").Concat(Cs(tr, "sdt").SelectMany(s => Cs(C(s, "sdtContent"), "tc")))) {
                        var cell = new Reader(this);
                        foreach (var p in tc.Elements().Where(x => L(x) == "p" || L(x) == "tbl")) {
                            if (L(p) == "tbl") { cell.Writer.Text(Lang.L("[表格]", "[table]"), InlineStyle.Italic); continue; }
                            if (cell.Writer.Blocks.Count > 0 || !cell.Writer.Empty) cell.Writer.Break();
                            cell.Runs(p, InlineStyle.None, null);
                        }
                        row.Add(cell.Writer.Trimmed());
                    }
                    if (rows.Count == 0 && On(C(C(tr, "trPr"), "tblHeader"))) header = true;
                    if (row.Count > 0) rows.Add(row);
                }
                if (rows.Count == 0) return;
                // A table with one cell is a box around text: read its text as paragraphs.
                if (rows.Count == 1 && rows[0].Count == 1) { foreach (var i in rows[0][0]) Writer.Text(i.Text, i.Style, i.Link); Writer.EndBlock(BlockKind.Quote, 0); return; }
                if (header) foreach (var c in rows[0]) foreach (var i in c) i.Style |= InlineStyle.Bold;
                Writer.Add(new RichBlock(BlockKind.Table) { Rows = rows, HeaderRow = header });
            }
            // A reader for a table cell, sharing this document's styles, links, pictures and notes.
            Reader(Reader parent) {
                file = parent.file; zip = parent.zip; folder = parent.folder;
                rels = parent.rels; links = parent.links; styles = parent.styles; numToAbstract = parent.numToAbstract;
                abstracts = parent.abstracts; counters = parent.counters; footnotes = parent.footnotes; endnotes = parent.endnotes; usedNotes = parent.usedNotes;
            }

            public void Notes() {
                if (usedNotes.Count == 0) return;
                Writer.Add(new RichBlock(BlockKind.Rule));
                for (int n = 0; n < usedNotes.Count; n++) {
                    var cell = new Reader(this);
                    foreach (var p in Cs(usedNotes[n], "p")) { if (!cell.Writer.Empty) cell.Writer.Text(" ", InlineStyle.None); cell.Runs(p, InlineStyle.None, null); }
                    var inlines = cell.Writer.Trimmed();
                    // The note's own reference mark at its start is replaced by the number.
                    var b = new RichBlock(BlockKind.Note);
                    b.Inlines.Add(new RichInline((n + 1) + "  ", InlineStyle.Super));
                    b.Inlines.AddRange(inlines.Where(x => x.Style != InlineStyle.Super || x.Text.Trim().Length > 3));
                    Writer.Add(b);
                }
            }
        }
    }

    // OpenDocument text (.odt): headings, paragraphs, lists, tables, pictures, notes, links and formulas.
    public static class Odt {
        static string L(XElement e) { return e.Name.LocalName; }
        static string A(XElement e, string name) { var a = e.Attributes().FirstOrDefault(x => x.Name.LocalName == name); return a == null ? null : a.Value; }

        public static RichDocument Read(string path) {
            string full = Path.GetFullPath(path);
            using (var zip = ZipFile.OpenRead(path)) {
                var content = Zip.Xml(zip, "content.xml");
                if (content == null) throw new InvalidDataException(Lang.L("这不是有效的 ODT 文档。", "This is not a valid ODT document."));
                var r = new Reader(full, zip);
                foreach (var st in content.Descendants().Where(x => L(x) == "style")) r.StyleFrom(st);
                var stylesDoc = Zip.Xml(zip, "styles.xml");
                if (stylesDoc != null) foreach (var st in stylesDoc.Descendants().Where(x => L(x) == "style")) r.StyleFrom(st);
                var text = content.Descendants().FirstOrDefault(x => L(x) == "text" && x.Parent != null && L(x.Parent) == "body");
                if (text != null) r.Blocks(text, 0);
                r.Notes();
                var doc = new RichDocument();
                var meta = Zip.Xml(zip, "meta.xml");
                if (meta != null) {
                    var t = meta.Descendants().FirstOrDefault(x => L(x) == "title");
                    var c = meta.Descendants().FirstOrDefault(x => L(x) == "creator" || L(x) == "initial-creator");
                    if (t != null && t.Value.Trim().Length > 0) doc.Title = t.Value.Trim();
                    if (c != null && c.Value.Trim().Length > 0) doc.Author = c.Value.Trim();
                }
                string title;
                doc.Chapters = RichText.Cut(r.Writer.Blocks, doc.Title ?? Path.GetFileNameWithoutExtension(path), out title);
                if (title != null) doc.Title = title;
                return doc;
            }
        }

        sealed class Reader {
            public readonly BlockWriter Writer = new BlockWriter();
            readonly string file;
            readonly ZipArchive zip;
            readonly Dictionary<string, InlineStyle> styles = new Dictionary<string, InlineStyle>();
            readonly HashSet<string> centered = new HashSet<string>();
            readonly List<List<RichInline>> notes = new List<List<RichInline>>();
            public Reader(string f, ZipArchive z) { file = f; zip = z; }

            public void StyleFrom(XElement st) {
                string name = A(st, "name");
                if (name == null || styles.ContainsKey(name)) return;
                var s = InlineStyle.None;
                var tp = st.Elements().FirstOrDefault(x => L(x) == "text-properties");
                if (tp != null) {
                    string weight = A(tp, "font-weight") ?? "", fstyle = A(tp, "font-style") ?? "", pos = A(tp, "text-position") ?? "", line = A(tp, "text-underline-style") ?? "", through = A(tp, "text-line-through-style") ?? "", font = A(tp, "font-name") ?? "";
                    if (weight == "bold" || weight.StartsWith("6") || weight.StartsWith("7") || weight.StartsWith("8") || weight.StartsWith("9")) s |= InlineStyle.Bold;
                    if (fstyle == "italic" || fstyle == "oblique") s |= InlineStyle.Italic;
                    if (pos.StartsWith("super") || pos.StartsWith("33%")) s |= InlineStyle.Super; else if (pos.StartsWith("sub") || pos.StartsWith("-33%")) s |= InlineStyle.Sub;
                    if (line.Length > 0 && line != "none") s |= InlineStyle.Underline;
                    if (through.Length > 0 && through != "none") s |= InlineStyle.Strike;
                    if (Regex.IsMatch(font, "Courier|Mono|Consolas", RegexOptions.IgnoreCase)) s |= InlineStyle.Code;
                }
                var pp = st.Elements().FirstOrDefault(x => L(x) == "paragraph-properties");
                if (pp != null && A(pp, "text-align") == "center") centered.Add(name);
                styles[name] = s;
            }
            InlineStyle StyleOf(XElement e) { InlineStyle s; string n = A(e, "style-name"); return n != null && styles.TryGetValue(n, out s) ? s : InlineStyle.None; }

            public void Blocks(XElement parent, int list) {
                foreach (var e in parent.Elements()) {
                    switch (L(e)) {
                        case "h": {
                            int level; int.TryParse(A(e, "outline-level") ?? "1", out level);
                            Inline(e, InlineStyle.None, null);
                            Writer.EndBlock(BlockKind.Heading, Math.Max(1, level));
                            break;
                        }
                        case "p": {
                            string style = A(e, "style-name") ?? "";
                            Inline(e, StyleOf(e), null);
                            var b = Writer.EndBlock(style.IndexOf("Quot", StringComparison.OrdinalIgnoreCase) >= 0 ? BlockKind.Quote : Regex.IsMatch(style, "Preformatted|Source", RegexOptions.IgnoreCase) ? BlockKind.Code : BlockKind.Paragraph, 0);
                            if (b != null && centered.Contains(style)) b.Centered = true;
                            break;
                        }
                        case "list": {
                            int number = 0;
                            bool ordered = Regex.IsMatch(A(e, "style-name") ?? "", "Num|L[0-9]*N|Numbering", RegexOptions.IgnoreCase);
                            foreach (var item in e.Elements().Where(x => L(x) == "list-item" || L(x) == "list-header")) {
                                number++;
                                int start = Writer.Blocks.Count;
                                Blocks(item, list + 1);
                                bool first = true;
                                for (int k = start; k < Writer.Blocks.Count; k++) {
                                    var b = Writer.Blocks[k];
                                    if (b.Kind == BlockKind.Paragraph) { b.Kind = BlockKind.Item; b.Level = list; b.Ordered = ordered; b.Number = number; b.Continued = !first; first = false; }
                                }
                            }
                            break;
                        }
                        case "table": Table(e); break;
                        case "section": case "index-body": case "table-of-content": case "illustration-index": case "soft-page-break": case "deletion": case "tracked-changes":
                            if (L(e) == "section" || L(e) == "index-body") Blocks(e, list);
                            break;
                        default: Blocks(e, list); break;
                    }
                }
            }

            void Inline(XElement parent, InlineStyle style, string link) {
                foreach (var node in parent.Nodes()) {
                    var t = node as XText;
                    if (t != null) { Writer.Text(t.Value, style, link); continue; }
                    var e = node as XElement;
                    if (e == null) continue;
                    switch (L(e)) {
                        case "span": Inline(e, style | StyleOf(e), link); break;
                        case "a": Inline(e, style, A(e, "href") ?? link); break;
                        case "s": { int c = 1; int.TryParse(A(e, "c") ?? "1", out c); Writer.Text(new string('\u00A0', Math.Max(1, Math.Min(40, c))), style, link); break; }
                        case "tab": Writer.Text("\u2003", style, link); break;
                        case "line-break": Writer.Break(); break;
                        case "note": {
                            var body = e.Elements().FirstOrDefault(x => L(x) == "note-body");
                            if (body == null) break;
                            var r = new Reader(file, zip);
                            foreach (var kv in styles) r.styles[kv.Key] = kv.Value;
                            foreach (var p in body.Elements()) { if (!r.Writer.Empty) r.Writer.Text(" ", InlineStyle.None); r.Inline(p, InlineStyle.None, null); }
                            notes.Add(r.Writer.Trimmed());
                            Writer.Text(notes.Count.ToString(CultureInfo.InvariantCulture), InlineStyle.Super, null);
                            break;
                        }
                        case "frame": Frame(e); break;
                        case "bookmark": case "bookmark-start": case "bookmark-end": case "reference-mark": case "annotation": case "change": case "change-start": case "change-end": break;
                        default: Inline(e, style, link); break;
                    }
                }
            }

            void Frame(XElement frame) {
                var image = frame.Elements().FirstOrDefault(x => L(x) == "image");
                var obj = frame.Elements().FirstOrDefault(x => L(x) == "object");
                if (obj != null) {
                    // A formula object: its MathML (or the StarMath annotation) becomes a formula.
                    string href = (A(obj, "href") ?? "").TrimStart('.', '/');
                    var math = href.Length == 0 ? null : Zip.Xml(zip, href + "/content.xml");
                    if (math != null) {
                        var root = Html.Parse(math.ToString());
                        var m = root.Descendants().FirstOrDefault(d => d.Name == "math");
                        if (m != null) { string tex = MathMarkup.FromMathMl(m); if (tex.Length > 0) Writer.Text(tex, InlineStyle.Math); return; }
                    }
                }
                if (image != null) {
                    string href = A(image, "href") ?? "";
                    if (href.Length == 0 || href.StartsWith("http")) return;
                    var img = Zip.Picture(file, Zip.Join("", href.TrimStart('.', '/')));
                    double cm;
                    string w = A(frame, "width") ?? "";
                    var m = Regex.Match(w, "^([0-9.]+)(cm|mm|in|pt)$");
                    if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out cm))
                        img.Width = m.Groups[2].Value == "cm" ? cm / 2.54 * 96 : m.Groups[2].Value == "mm" ? cm / 25.4 * 96 : m.Groups[2].Value == "in" ? cm * 96 : cm / 72 * 96;
                    img.Alt = (frame.Elements().FirstOrDefault(x => L(x) == "desc") ?? frame.Elements().FirstOrDefault(x => L(x) == "title") ?? new XElement("x")).Value;
                    Writer.EndBlock(BlockKind.Paragraph, 0);
                    Writer.Add(new RichBlock(BlockKind.Image) { Image = img });
                    return;
                }
                // A text box: its paragraphs are read in place.
                var box = frame.Elements().FirstOrDefault(x => L(x) == "text-box");
                if (box != null) { Writer.EndBlock(BlockKind.Paragraph, 0); Blocks(box, 0); }
            }

            void Table(XElement table) {
                Writer.EndBlock(BlockKind.Paragraph, 0);
                var rows = new List<List<List<RichInline>>>();
                bool header = table.Elements().Any(x => L(x) == "table-header-rows");
                foreach (var tr in table.Descendants().Where(x => L(x) == "table-row")) {
                    var row = new List<List<RichInline>>();
                    foreach (var tc in tr.Elements().Where(x => L(x) == "table-cell")) {
                        var r = new Reader(file, zip);
                        foreach (var kv in styles) r.styles[kv.Key] = kv.Value;
                        foreach (var p in tc.Elements()) { if (!r.Writer.Empty) r.Writer.Break(); r.Inline(p, InlineStyle.None, null); }
                        row.Add(r.Writer.Trimmed());
                    }
                    if (row.Count > 0) rows.Add(row);
                }
                if (rows.Count == 0) return;
                if (header) foreach (var c in rows[0]) foreach (var i in c) i.Style |= InlineStyle.Bold;
                Writer.Add(new RichBlock(BlockKind.Table) { Rows = rows, HeaderRow = header });
            }

            public void Notes() {
                if (notes.Count == 0) return;
                Writer.Add(new RichBlock(BlockKind.Rule));
                for (int k = 0; k < notes.Count; k++) {
                    var b = new RichBlock(BlockKind.Note);
                    b.Inlines.Add(new RichInline((k + 1) + "  ", InlineStyle.Super));
                    b.Inlines.AddRange(notes[k]);
                    Writer.Add(b);
                }
            }
        }
    }
}
