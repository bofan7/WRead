using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WRead {
    // A forgiving HTML reader for EPUB chapters, web pages, MOBI books and HTML inside Markdown.
    // It builds a small tree: unclosed paragraphs and list items close themselves, stray end tags are ignored,
    // and scripts, styles and comments are skipped.
    public sealed class HtmlNode {
        public string Name; // lower case; null for text
        public string Text;
        public Dictionary<string, string> Attrs = new Dictionary<string, string>();
        public List<HtmlNode> Children = new List<HtmlNode>();
        public HtmlNode Parent;
        public string Attr(string key) { string v; return Attrs.TryGetValue(key, out v) ? v : null; }
        public IEnumerable<HtmlNode> Descendants() {
            foreach (var c in Children) { yield return c; foreach (var d in c.Descendants()) yield return d; }
        }
        public string InnerText { get { return Name == null ? Text : string.Concat(Children.Select(c => c.InnerText)); } }
    }

    public static class Html {
        static readonly HashSet<string> Void = new HashSet<string> { "br", "img", "hr", "meta", "link", "input", "col", "area", "base", "wbr", "source", "param", "embed", "track", "image", "mbp:pagebreak", "pagebreak" };
        static readonly HashSet<string> Raw = new HashSet<string> { "script", "style", "title", "textarea", "noscript", "template" };
        // Opening one of these closes an open <p>.
        static readonly HashSet<string> ClosesP = new HashSet<string> { "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "dl", "table", "blockquote", "pre", "hr", "section", "article", "header", "footer", "figure", "aside", "nav", "address", "center" };

        public static HtmlNode Parse(string html) {
            var root = new HtmlNode { Name = "#root" };
            var current = root;
            int i = 0, n = html.Length;
            var text = new StringBuilder();
            Action flush = () => {
                if (text.Length == 0) return;
                current.Children.Add(new HtmlNode { Text = Decode(text.ToString()), Parent = current });
                text.Clear();
            };
            while (i < n) {
                char c = html[i];
                if (c != '<') { text.Append(c); i++; continue; }
                if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0) {
                    flush(); int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal); i = end < 0 ? n : end + 3; continue;
                }
                if (string.CompareOrdinal(html, i, "<![CDATA[", 0, 9) == 0) {
                    int end = html.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                    flush(); current.Children.Add(new HtmlNode { Text = html.Substring(i + 9, (end < 0 ? n : end) - i - 9), Parent = current });
                    i = end < 0 ? n : end + 3; continue;
                }
                if (i + 1 < n && (html[i + 1] == '!' || html[i + 1] == '?')) { flush(); int end = html.IndexOf('>', i); i = end < 0 ? n : end + 1; continue; }
                bool closing = i + 1 < n && html[i + 1] == '/';
                int p = i + (closing ? 2 : 1);
                int start = p;
                while (p < n && (char.IsLetterOrDigit(html[p]) || html[p] == ':' || html[p] == '-' || html[p] == '_')) p++;
                if (p == start) { text.Append(c); i++; continue; }
                string name = html.Substring(start, p - start).ToLowerInvariant();
                int colon = name.IndexOf(':');
                if (colon >= 0 && name != "mbp:pagebreak") name = name.Substring(colon + 1);
                var attrs = new Dictionary<string, string>();
                bool selfClose = false;
                while (p < n && html[p] != '>') {
                    if (html[p] == '/' && p + 1 < n && html[p + 1] == '>') { selfClose = true; p++; continue; }
                    if (char.IsWhiteSpace(html[p]) || html[p] == '/') { p++; continue; }
                    int a = p;
                    while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '=' && html[p] != '>' && !(html[p] == '/' && p + 1 < n && html[p + 1] == '>')) p++;
                    string key = html.Substring(a, p - a).ToLowerInvariant();
                    int kc = key.IndexOf(':');
                    if (kc >= 0 && !key.StartsWith("xml")) key = key.Substring(kc + 1);
                    while (p < n && char.IsWhiteSpace(html[p])) p++;
                    string value = "";
                    if (p < n && html[p] == '=') {
                        p++;
                        while (p < n && char.IsWhiteSpace(html[p])) p++;
                        if (p < n && (html[p] == '"' || html[p] == '\'')) {
                            char q = html[p++]; int v = p;
                            while (p < n && html[p] != q) p++;
                            value = html.Substring(v, p - v); if (p < n) p++;
                        } else {
                            int v = p;
                            while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '>') p++;
                            value = html.Substring(v, p - v);
                        }
                    }
                    if (key.Length > 0 && !attrs.ContainsKey(key)) attrs[key] = Decode(value);
                }
                i = p < n ? p + 1 : n;
                flush();
                if (closing) {
                    // Close up to the matching element, if one is open; otherwise ignore the stray end tag.
                    for (var e = current; e != null && e != root; e = e.Parent) {
                        if (e.Name == name) { current = e.Parent; break; }
                    }
                    continue;
                }
                if (ClosesP.Contains(name)) CloseOpen(ref current, root, "p");
                if (name == "li") CloseUntil(ref current, root, "li", "ul", "ol");
                if (name == "dt" || name == "dd") { CloseUntil(ref current, root, "dt", "dl"); CloseUntil(ref current, root, "dd", "dl"); }
                if (name == "tr") CloseUntil(ref current, root, "tr", "table");
                if (name == "td" || name == "th") { CloseUntil(ref current, root, "td", "tr"); CloseUntil(ref current, root, "th", "tr"); }
                if (name == "option") CloseOpen(ref current, root, "option");
                var node = new HtmlNode { Name = name, Attrs = attrs, Parent = current };
                current.Children.Add(node);
                if (Raw.Contains(name) && !selfClose) {
                    int end = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                    string inner = html.Substring(i, (end < 0 ? n : end) - i);
                    if (name == "title") node.Children.Add(new HtmlNode { Text = Decode(inner), Parent = node });
                    if (end < 0) i = n; else { int gt = html.IndexOf('>', end); i = gt < 0 ? n : gt + 1; }
                    continue;
                }
                if (!selfClose && !Void.Contains(name)) current = node;
            }
            flush();
            return root;
        }
        static void CloseOpen(ref HtmlNode current, HtmlNode root, string name) {
            for (var e = current; e != null && e != root; e = e.Parent) {
                if (e.Name == name) { current = e.Parent; return; }
                if (e.Name == "td" || e.Name == "th" || e.Name == "li" || e.Name == "blockquote" || e.Name == "div" || e.Name == "section" || e.Name == "body") return;
            }
        }
        static void CloseUntil(ref HtmlNode current, HtmlNode root, string name, params string[] stops) {
            for (var e = current; e != null && e != root; e = e.Parent) {
                if (e.Name == name) { current = e.Parent; return; }
                if (stops.Contains(e.Name)) return;
            }
        }

        static readonly Dictionary<string, string> Entities = new Dictionary<string, string> {
            {"amp","&"},{"lt","<"},{"gt",">"},{"quot","\""},{"apos","'"},{"nbsp","\u00A0"},{"copy","©"},{"reg","®"},{"trade","™"},
            {"hellip","…"},{"mdash","—"},{"ndash","–"},{"lsquo","‘"},{"rsquo","’"},{"ldquo","“"},{"rdquo","”"},{"sbquo","‚"},{"bdquo","„"},
            {"middot","·"},{"bull","•"},{"times","×"},{"divide","÷"},{"deg","°"},{"plusmn","±"},{"sect","§"},{"para","¶"},{"laquo","«"},{"raquo","»"},
            {"emsp","\u2003"},{"ensp","\u2002"},{"thinsp","\u2009"},{"shy",""},{"zwnj",""},{"zwj",""},{"lrm",""},{"rlm",""},{"cent","¢"},{"pound","£"},
            {"yen","¥"},{"euro","€"},{"micro","µ"},{"frac12","½"},{"frac14","¼"},{"frac34","¾"},{"sup2","²"},{"sup3","³"},{"iexcl","¡"},{"iquest","¿"},
            {"prime","′"},{"Prime","″"},{"larr","←"},{"rarr","→"},{"uarr","↑"},{"darr","↓"},{"harr","↔"},{"rArr","⇒"},{"lArr","⇐"},{"hArr","⇔"},
            {"le","≤"},{"ge","≥"},{"ne","≠"},{"asymp","≈"},{"equiv","≡"},{"infin","∞"},{"minus","−"},{"radic","√"},{"sum","∑"},{"prod","∏"},{"int","∫"},
            {"alpha","α"},{"beta","β"},{"gamma","γ"},{"delta","δ"},{"epsilon","ε"},{"theta","θ"},{"lambda","λ"},{"mu","μ"},{"pi","π"},{"sigma","σ"},
            {"tau","τ"},{"phi","φ"},{"omega","ω"},{"Delta","Δ"},{"Sigma","Σ"},{"Omega","Ω"},{"Pi","Π"},{"aacute","á"},{"eacute","é"},{"iacute","í"},
            {"oacute","ó"},{"uacute","ú"},{"agrave","à"},{"egrave","è"},{"auml","ä"},{"ouml","ö"},{"uuml","ü"},{"szlig","ß"},{"ccedil","ç"},{"ntilde","ñ"},
            {"Auml","Ä"},{"Ouml","Ö"},{"Uuml","Ü"},{"oslash","ø"},{"aring","å"},{"aelig","æ"},{"loz","◊"},{"spades","♠"},{"clubs","♣"},{"hearts","♥"},{"diams","♦"}
        };
        static readonly Regex Entity = new Regex("&(#[0-9]{1,7}|#[xX][0-9A-Fa-f]{1,6}|[A-Za-z][A-Za-z0-9]{1,8});?", RegexOptions.CultureInvariant);
        public static string Decode(string s) {
            if (s.IndexOf('&') < 0) return s;
            return Entity.Replace(s, m => {
                string e = m.Groups[1].Value;
                if (e[0] == '#') {
                    int v;
                    bool ok = e.Length > 1 && (e[1] == 'x' || e[1] == 'X')
                        ? int.TryParse(e.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)
                        : int.TryParse(e.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
                    if (!ok || v <= 0 || v > 0x10FFFF || (v >= 0xD800 && v <= 0xDFFF)) return m.Value;
                    // Windows-1252 code points written as numbers, as old pages do.
                    if (v >= 0x80 && v <= 0x9F) { try { return Encoding.GetEncoding(1252).GetString(new[] { (byte)v }); } catch (ArgumentException) { } }
                    return char.ConvertFromUtf32(v);
                }
                string r;
                return Entities.TryGetValue(e, out r) ? r : m.Value;
            });
        }

        // ---------- HTML to blocks ----------
        static readonly Regex HeadingName = new Regex("^h([1-6])$", RegexOptions.CultureInvariant);

        // Turns a document (or part of one) into blocks. image finds a picture from its src (with its bytes or a loader), or returns null.
        public static List<RichBlock> ToBlocks(HtmlNode root, Func<string, RichImage> image) {
            var c = new HtmlConverter(image);
            var body = root.Descendants().FirstOrDefault(d => d.Name == "body") ?? root;
            c.Block(body, 0);
            c.EndParagraph();
            return c.Writer.Blocks;
        }
        public static List<RichBlock> ToBlocks(string html, Func<string, RichImage> image) { return ToBlocks(Parse(html), image); }

        sealed class HtmlConverter {
            public readonly BlockWriter Writer = new BlockWriter();
            readonly Func<string, RichImage> image;
            int quote, list;
            bool center;
            public HtmlConverter(Func<string, RichImage> resolve) { image = resolve; }

            static readonly HashSet<string> Blocks = new HashSet<string> { "p", "div", "section", "article", "header", "footer", "main", "aside", "nav", "address",
                "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "ul", "ol", "li", "dl", "dt", "dd", "table", "tr", "td", "th", "thead", "tbody", "tfoot",
                "figure", "figcaption", "hr", "center", "body", "html", "caption", "form", "fieldset", "legend", "details", "summary", "mbp:pagebreak", "pagebreak", "svg" };
            static readonly HashSet<string> Skip = new HashSet<string> { "head", "script", "style", "title", "noscript", "template", "rt", "rp", "button", "select", "option", "input", "iframe", "object", "audio", "video", "canvas", "map" };

            BlockKind Kind { get { return quote > 0 ? BlockKind.Quote : BlockKind.Paragraph; } }
            public void EndParagraph() {
                var b = Writer.EndBlock(Kind, Math.Max(0, quote - 1));
                if (b != null && center) b.Centered = true;
            }
            static bool Centered(HtmlNode e) {
                string align = (e.Attr("align") ?? "").ToLowerInvariant(), style = (e.Attr("style") ?? "").ToLowerInvariant(), cls = (e.Attr("class") ?? "").ToLowerInvariant();
                return align == "center" || Regex.IsMatch(style, "text-align\\s*:\\s*center") || Regex.IsMatch(cls, "(^|[\\s_-])(center|centre|ct|tc|cent)([\\s_-]|$)");
            }
            static bool IsNote(HtmlNode e) {
                string type = (e.Attr("type") ?? "") + " " + (e.Attr("role") ?? "") + " " + (e.Attr("class") ?? "");
                return Regex.IsMatch(type, "footnote|endnote|rearnote|doc-footnote|doc-endnote", RegexOptions.IgnoreCase) && (e.Name == "aside" || e.Name == "div" || e.Name == "section" || e.Name == "li" || e.Name == "p");
            }

            public void Block(HtmlNode node, int depth) {
                if (depth > 200) return;
                foreach (var e in node.Children) {
                    if (e.Name == null) { Writer.Text(e.Text, InlineStyle.None); continue; }
                    if (Skip.Contains(e.Name) || IsEquationNumber(e)) continue;
                    if (!Blocks.Contains(e.Name) && e.Name != "img" && e.Name != "image" && e.Name != "math" && !IsNote(e)) {
                        // An inline element (<b>, <i>, <a>…) brings its own style, so it is read through a holder.
                        var holder = new HtmlNode { Name = "#holder" };
                        holder.Children.Add(e);
                        Inline(holder, InlineStyle.None, null, depth + 1);
                        continue;
                    }
                    Element(e, depth + 1);
                }
            }

            void Element(HtmlNode e, int depth) {
                string name = e.Name;
                Match h = HeadingName.Match(name);
                if (h.Success) {
                    EndParagraph();
                    Inline(e, InlineStyle.None, null, depth);
                    var b = Writer.EndBlock(BlockKind.Heading, int.Parse(h.Groups[1].Value));
                    if (b != null && Centered(e)) b.Centered = true;
                    return;
                }
                if (IsNote(e)) {
                    EndParagraph();
                    var inner = new HtmlConverter(image);
                    inner.Block(e, depth);
                    inner.EndParagraph();
                    foreach (var b in inner.Writer.Blocks) { if (b.Kind == BlockKind.Paragraph) b.Kind = BlockKind.Note; Writer.Add(b); }
                    return;
                }
                switch (name) {
                    case "br": Writer.Break(); return;
                    case "hr": EndParagraph(); Writer.Add(new RichBlock(BlockKind.Rule)); return;
                    case "mbp:pagebreak": case "pagebreak": EndParagraph(); return;
                    case "img": case "image": Picture(e); return;
                    case "math": Formula(e); return;
                    case "pre": {
                        EndParagraph();
                        Writer.Preserve = true;
                        Inline(e, InlineStyle.None, null, depth);
                        Writer.EndBlock(BlockKind.Code, 0);
                        Writer.Preserve = false;
                        return;
                    }
                    case "blockquote": {
                        EndParagraph();
                        // Books often indent their contents (a list of links) with <blockquote>: that is not a quotation.
                        bool links = LinksOnly(e);
                        int start = Writer.Blocks.Count;
                        if (!links) quote++;
                        Block(e, depth); EndParagraph();
                        if (!links) quote--;
                        // Contents lines start at the margin, without a first-line indent.
                        else for (int k = start; k < Writer.Blocks.Count; k++) Writer.Blocks[k].Continued = true;
                        return;
                    }
                    case "ul": case "ol": {
                        EndParagraph();
                        bool ordered = name == "ol";
                        int number = 1; int.TryParse(e.Attr("start") ?? "1", out number);
                        list++;
                        foreach (var item in e.Children) {
                            if (item.Name == null) { if (item.Text.Trim().Length > 0) { Writer.Text(item.Text, InlineStyle.None); EndParagraph(); } continue; }
                            if (item.Name != "li") { Element(item, depth + 1); continue; }
                            Item(item, ordered, number++, depth + 1);
                        }
                        list--;
                        return;
                    }
                    case "li": Item(e, false, 1, depth); return;
                    case "dl": EndParagraph(); Block(e, depth); EndParagraph(); return;
                    case "dt": EndParagraph(); Inline(e, InlineStyle.Bold, null, depth); EndParagraph(); return;
                    case "dd": {
                        EndParagraph(); quote++; Block(e, depth); EndParagraph(); quote--; return;
                    }
                    case "table": Table(e, depth); return;
                    case "figcaption": case "caption": {
                        EndParagraph(); Inline(e, InlineStyle.None, null, depth);
                        var b = Writer.EndBlock(BlockKind.Caption, 0);
                        if (b != null) b.Centered = true;
                        return;
                    }
                    case "svg":
                        // An SVG wrapper around a picture, as many EPUB covers are.
                        foreach (var img in e.Descendants().Where(d => d.Name == "image" || d.Name == "img")) Picture(img);
                        return;
                }
                // Other blocks: paragraphs and containers.
                EndParagraph();
                bool was = center;
                if (Centered(e) || name == "center") center = true;
                Block(e, depth);
                EndParagraph();
                center = was;
            }

            // MathML: a formula of its own when it is displayed as a block, otherwise part of the text.
            void Formula(HtmlNode e) {
                string tex = MathMarkup.FromMathMl(e);
                if (tex.Length == 0) return;
                if (e.Attr("display") == "block" || e.Attr("mode") == "display") {
                    EndParagraph();
                    var b = new RichBlock(BlockKind.Math);
                    b.Inlines.Add(new RichInline(tex, InlineStyle.Math));
                    Writer.Add(b);
                } else Writer.Text(tex, InlineStyle.Math);
            }
            // The number WRead writes next to a formula picture; it is read back as the formula's own number.
            static bool IsEquationNumber(HtmlNode e) {
                return e.Name == "span" && e.Attr("class") == "tag" && e.Parent != null && (e.Parent.Attr("class") ?? "") == "math";
            }
            // All the text inside is link text (and there is some).
            static bool LinksOnly(HtmlNode e) {
                bool any = false;
                foreach (var t in e.Descendants().Where(d => d.Name == null && d.Text.Trim().Length > 0)) {
                    bool inLink = false;
                    for (var p = t.Parent; p != null && p != e; p = p.Parent) if (p.Name == "a") { inLink = true; break; }
                    if (!inLink) return false;
                    any = true;
                }
                return any;
            }
            void Item(HtmlNode li, bool ordered, int number, int depth) {
                EndParagraph();
                var inner = new HtmlConverter(image) { list = list, quote = 0 };
                inner.Block(li, depth);
                inner.EndParagraph();
                bool first = true;
                foreach (var b in inner.Writer.Blocks) {
                    if (first && (b.Kind == BlockKind.Paragraph || b.Kind == BlockKind.Quote)) {
                        b.Kind = BlockKind.Item; b.Ordered = ordered; b.Number = number; b.Level = Math.Max(0, list - 1);
                        first = false;
                    } else if (b.Kind == BlockKind.Paragraph) { b.Kind = BlockKind.Item; b.Level = Math.Max(0, list - 1); b.Continued = true; }
                    Writer.Add(b);
                }
                if (first) {
                    var empty = new RichBlock(BlockKind.Item) { Ordered = ordered, Number = number, Level = Math.Max(0, list - 1) };
                    empty.Inlines.Add(new RichInline("\u00A0", InlineStyle.None));
                    Writer.Blocks.Insert(Writer.Blocks.Count - inner.Writer.Blocks.Count, empty);
                }
            }

            void Table(HtmlNode table, int depth) {
                EndParagraph();
                var rows = new List<List<List<RichInline>>>();
                bool header = false;
                foreach (var tr in table.Descendants().Where(d => d.Name == "tr" && Nearest(d, "table") == table)) {
                    var row = new List<List<RichInline>>();
                    foreach (var cell in tr.Children.Where(d => d.Name == "td" || d.Name == "th")) {
                        var w = new HtmlConverter(image);
                        w.Inline(cell, cell.Name == "th" ? InlineStyle.Bold : InlineStyle.None, null, depth + 1);
                        row.Add(w.Writer.Trimmed());
                    }
                    if (rows.Count == 0 && tr.Children.Any(d => d.Name == "th")) header = true;
                    if (row.Count > 0) rows.Add(row);
                }
                if (rows.Count == 0) return;
                // A table with one cell, or one column of long text, is a layout table: read it as paragraphs.
                if (rows.All(r => r.Count == 1)) {
                    foreach (var r in rows) { foreach (var i in r[0]) Writer.Text(i.Text, i.Style, i.Link); EndParagraph(); }
                    return;
                }
                Writer.Add(new RichBlock(BlockKind.Table) { Rows = rows, HeaderRow = header });
            }
            static HtmlNode Nearest(HtmlNode n, string name) {
                for (var p = n.Parent; p != null; p = p.Parent) if (p.Name == name) return p;
                return null;
            }

            void Picture(HtmlNode e) {
                // Formula pictures written by WRead keep their TeX as alt text: draw the formula itself, in the reader's colours.
                string cls = e.Attr("class") ?? "", tex = e.Attr("alt") ?? "";
                if ((cls == "imath" || cls == "dmath") && tex.Trim().Length > 0) {
                    if (cls == "dmath") {
                        EndParagraph();
                        var m = new RichBlock(BlockKind.Math);
                        m.Inlines.Add(new RichInline(tex.Trim(), InlineStyle.Math));
                        var number = e.Parent == null ? null : e.Parent.Children.FirstOrDefault(IsEquationNumber);
                        if (number != null) m.Tag = number.InnerText.Trim();
                        Writer.Add(m);
                    }
                    else Writer.Text(tex.Trim(), InlineStyle.Math);
                    return;
                }
                string src = e.Attr("src") ?? e.Attr("href") ?? e.Attr("recindex") ?? "";
                RichImage img = src.Length > 0 && image != null ? image(e.Attr("recindex") != null ? "recindex:" + src : src) : null;
                string alt = e.Attr("alt") ?? e.Attr("title") ?? "";
                if (img == null) {
                    if (alt.Trim().Length > 0) Writer.Text("[" + alt.Trim() + "]", InlineStyle.Italic);
                    return;
                }
                EndParagraph();
                if (string.IsNullOrEmpty(img.Alt)) img.Alt = alt;
                double w, hgt;
                if (double.TryParse(Regex.Match(e.Attr("width") ?? "", "^[0-9.]+").Value, NumberStyles.Float, CultureInfo.InvariantCulture, out w)) img.Width = w;
                if (double.TryParse(Regex.Match(e.Attr("height") ?? "", "^[0-9.]+").Value, NumberStyles.Float, CultureInfo.InvariantCulture, out hgt)) img.Height = hgt;
                Writer.Add(new RichBlock(BlockKind.Image) { Image = img });
            }

            public void Inline(HtmlNode node, InlineStyle style, string link, int depth) {
                if (depth > 200) return;
                foreach (var e in node.Children) {
                    if (e.Name == null) { Writer.Text(e.Text, style, link); continue; }
                    if (Skip.Contains(e.Name)) continue;
                    if (e.Name == "math") { Formula(e); continue; }
                    if (Blocks.Contains(e.Name) || e.Name == "img" || e.Name == "image" || IsNote(e)) {
                        // A block inside inline text (such as a <div> in a <span>) still breaks the paragraph.
                        if (e.Name == "br") { Writer.Break(); continue; }
                        Element(e, depth + 1);
                        continue;
                    }
                    var s = style;
                    string l = link;
                    switch (e.Name) {
                        case "b": case "strong": s |= InlineStyle.Bold; break;
                        case "i": case "em": case "cite": case "dfn": case "var": case "address": s |= InlineStyle.Italic; break;
                        case "u": case "ins": s |= InlineStyle.Underline; break;
                        case "s": case "strike": case "del": s |= InlineStyle.Strike; break;
                        case "code": case "kbd": case "samp": case "tt": s |= InlineStyle.Code; break;
                        case "sup": s |= InlineStyle.Super; break;
                        case "sub": s |= InlineStyle.Sub; break;
                        case "small": s |= InlineStyle.Small; break;
                        case "math": s |= InlineStyle.Math; break;
                        case "a": { string href = e.Attr("href"); if (!string.IsNullOrEmpty(href)) l = href; break; }
                        case "br": Writer.Break(); continue;
                    }
                    string css = (e.Attr("style") ?? "").ToLowerInvariant();
                    if (Regex.IsMatch(css, "font-weight\\s*:\\s*(bold|[6-9]00)")) s |= InlineStyle.Bold;
                    if (Regex.IsMatch(css, "font-style\\s*:\\s*italic")) s |= InlineStyle.Italic;
                    if (Regex.IsMatch(css, "vertical-align\\s*:\\s*super")) s |= InlineStyle.Super;
                    Inline(e, s, l, depth + 1);
                }
            }
        }

        // The title and the first author named in a page's metadata, if any.
        public static string Title(HtmlNode root) {
            var t = root.Descendants().FirstOrDefault(d => d.Name == "title");
            string s = t == null ? null : Regex.Replace(t.InnerText, "\\s+", " ").Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }
        public static string Meta(HtmlNode root, string name) {
            var m = root.Descendants().FirstOrDefault(d => d.Name == "meta" && string.Equals(d.Attr("name"), name, StringComparison.OrdinalIgnoreCase));
            string s = m == null ? null : (m.Attr("content") ?? "").Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }
    }
}
