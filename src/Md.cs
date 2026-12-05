using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WRead {
    // Markdown as CommonMark and GitHub write it: headings, emphasis, links, pictures, quotes, nested and task lists,
    // fenced and indented code, tables, rules, footnotes, HTML, YAML front matter, and $…$ / $$…$$ formulas.
    public static class Markdown {
        public static RichDocument Read(string path) {
            string text = Book.ReadAllText(path);
            return Parse(text, Path.GetFileNameWithoutExtension(path), Formats.LocalImages(Path.GetDirectoryName(Path.GetFullPath(path))));
        }

        public static RichDocument Parse(string text, string name, Func<string, RichImage> images) {
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n').ToList();
            var doc = new RichDocument();
            FrontMatter(lines, doc);
            var refs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var notes = new List<KeyValuePair<string, string>>();
            Definitions(lines, refs, notes);
            var parser = new Parser(new Inlines(refs, images, notes.Select(n => n.Key).ToList()), images);
            parser.Blocks(lines, 0, 0);
            // Footnotes, numbered in the order they are defined, go at the end.
            if (notes.Count > 0) {
                parser.Writer.Add(new RichBlock(BlockKind.Rule));
                for (int i = 0; i < notes.Count; i++) parser.Paragraph(new List<string> { "[" + (i + 1) + "] " + notes[i].Value }, BlockKind.Note, 0);
            }
            string title;
            doc.Chapters = RichText.Cut(parser.Writer.Blocks, doc.Title ?? name, out title);
            if (doc.Title == null) doc.Title = title;
            return doc;
        }

        // YAML front matter between --- lines: its title and author are the document's, the rest is not shown.
        static void FrontMatter(List<string> lines, RichDocument doc) {
            if (lines.Count < 2 || lines[0].Trim() != "---") return;
            int end = -1;
            for (int i = 1; i < Math.Min(lines.Count, 80); i++) if (lines[i].Trim() == "---" || lines[i].Trim() == "...") { end = i; break; }
            if (end < 0) return;
            for (int i = 1; i < end; i++) {
                var m = Regex.Match(lines[i], "^(title|author)\\s*:\\s*(.+)$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string v = m.Groups[2].Value.Trim().Trim('"', '\'');
                if (m.Groups[1].Value.ToLowerInvariant() == "title") doc.Title = v; else doc.Author = v;
            }
            lines.RemoveRange(0, end + 1);
        }

        static readonly Regex Fence = new Regex("^ {0,3}(`{3,}|~{3,})\\s*([^`]*)$", RegexOptions.CultureInvariant);
        static readonly Regex RefDef = new Regex("^ {0,3}\\[([^\\]^][^\\]]*)\\]:\\s*<?(\\S+?)>?(?:\\s+(?:\"[^\"]*\"|'[^']*'|\\([^)]*\\)))?\\s*$", RegexOptions.CultureInvariant);
        static readonly Regex NoteDef = new Regex("^ {0,3}\\[\\^([^\\]]+)\\]:\\s*(.*)$", RegexOptions.CultureInvariant);

        // Link references and footnotes are taken out of the text before it is read.
        static void Definitions(List<string> lines, Dictionary<string, string> refs, List<KeyValuePair<string, string>> notes) {
            bool code = false; string fence = null;
            for (int i = 0; i < lines.Count; i++) {
                var f = Fence.Match(lines[i]);
                if (f.Success) {
                    string mark = f.Groups[1].Value;
                    if (!code) { code = true; fence = mark; } else if (mark[0] == fence[0] && mark.Length >= fence.Length && f.Groups[2].Value.Trim().Length == 0) code = false;
                    continue;
                }
                if (code) continue;
                var n = NoteDef.Match(lines[i]);
                if (n.Success) {
                    var text = new StringBuilder(n.Groups[2].Value);
                    int k = i + 1;
                    while (k < lines.Count && lines[k].StartsWith("    ")) { text.Append(' ').Append(lines[k].Trim()); k++; }
                    notes.Add(new KeyValuePair<string, string>(n.Groups[1].Value, text.ToString()));
                    lines.RemoveRange(i, k - i); i--;
                    continue;
                }
                var r = RefDef.Match(lines[i]);
                if (r.Success && (i == 0 || lines[i - 1].Trim().Length == 0 || RefDef.IsMatch(lines[i - 1]))) {
                    string key = Regex.Replace(r.Groups[1].Value.Trim(), "\\s+", " ");
                    if (!refs.ContainsKey(key)) refs[key] = r.Groups[2].Value;
                    lines.RemoveAt(i); i--;
                }
            }
        }

        // ---------- Blocks ----------
        sealed class Parser {
            public readonly BlockWriter Writer = new BlockWriter();
            readonly Inlines inline;
            readonly Func<string, RichImage> images;
            public Parser(Inlines i, Func<string, RichImage> img) { inline = i; images = img; }

            static readonly Regex Atx = new Regex("^ {0,3}(#{1,6})(?:[ \\t]+(.*?))?(?:[ \\t]+#+)?[ \\t]*$", RegexOptions.CultureInvariant);
            static readonly Regex Setext = new Regex("^ {0,3}(=+|-+)[ \\t]*$", RegexOptions.CultureInvariant);
            static readonly Regex Thematic = new Regex("^ {0,3}([-*_])(?:[ \\t]*\\1){2,}[ \\t]*$", RegexOptions.CultureInvariant);
            static readonly Regex Bullet = new Regex("^( {0,3})([-*+]|\\d{1,9}[.)])( +|$)(.*)$", RegexOptions.CultureInvariant);
            static readonly Regex TableRule = new Regex("^ {0,3}\\|?\\s*:?-+:?\\s*(\\|\\s*:?-+:?\\s*)*\\|?\\s*$", RegexOptions.CultureInvariant);
            static readonly Regex HtmlStart = new Regex("^ {0,3}<(/?)(div|p|table|thead|tbody|tr|td|th|ul|ol|li|dl|details|summary|figure|figcaption|center|blockquote|pre|section|article|aside|header|footer|nav|h[1-6]|hr|img|picture|video|audio|iframe|br|!--)(\\s|/?>|$|>)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            static int Indent(string line) { int n = 0; while (n < line.Length && line[n] == ' ') n++; return n; }
            static bool Blank(string line) { return line.Trim().Length == 0; }

            // Does this line start a block other than a paragraph? Used to end a paragraph without a blank line.
            bool Interrupts(string line) {
                if (Atx.IsMatch(line) || Thematic.IsMatch(line) || Fence.IsMatch(line)) return true;
                string t = line.TrimStart();
                if (t.StartsWith(">") || t.StartsWith("$$") || t.StartsWith("\\[")) return true;
                var b = Bullet.Match(line);
                if (b.Success && b.Groups[4].Value.Trim().Length > 0 && (!char.IsDigit(b.Groups[2].Value[0]) || b.Groups[2].Value.StartsWith("1"))) return true;
                return HtmlStart.IsMatch(line);
            }

            public void Blocks(List<string> lines, int quote, int list) {
                var paragraph = new List<string>();
                Action end = () => { if (paragraph.Count > 0) { Paragraph(paragraph, quote > 0 ? BlockKind.Quote : BlockKind.Paragraph, Math.Max(0, quote - 1)); paragraph.Clear(); } };
                int i = 0;
                while (i < lines.Count) {
                    string line = lines[i];
                    if (Blank(line)) { end(); i++; continue; }
                    // Indented code, only where it cannot be the rest of a paragraph.
                    if (paragraph.Count == 0 && Indent(line) >= 4) {
                        var code = new List<string>();
                        while (i < lines.Count && (Indent(lines[i]) >= 4 || Blank(lines[i]))) { code.Add(lines[i].Length >= 4 ? lines[i].Substring(4) : ""); i++; }
                        while (code.Count > 0 && Blank(code[code.Count - 1])) code.RemoveAt(code.Count - 1);
                        Code(string.Join("\n", code));
                        continue;
                    }
                    var f = Fence.Match(line);
                    if (f.Success) {
                        end();
                        string mark = f.Groups[1].Value, info = f.Groups[2].Value.Trim().ToLowerInvariant();
                        int indent = Indent(line);
                        var code = new List<string>();
                        i++;
                        while (i < lines.Count) {
                            var close = Fence.Match(lines[i]);
                            if (close.Success && close.Groups[1].Value[0] == mark[0] && close.Groups[1].Value.Length >= mark.Length && close.Groups[2].Value.Trim().Length == 0) { i++; break; }
                            string l = lines[i];
                            int strip = Math.Min(indent, Indent(l));
                            code.Add(l.Substring(strip));
                            i++;
                        }
                        if (info == "math" || info == "latex" || info == "tex" && code.Any(c => c.Contains("\\"))) Formula(string.Join("\n", code));
                        else Code(string.Join("\n", code));
                        continue;
                    }
                    string trimmed = line.Trim();
                    // Display formulas: $$ … $$ and \[ … \], on one line or several.
                    if (trimmed.StartsWith("$$") || trimmed.StartsWith("\\[")) {
                        string close = trimmed.StartsWith("$$") ? "$$" : "\\]";
                        string rest = trimmed.Substring(2);
                        var tex = new StringBuilder();
                        int k = i;
                        bool done = false;
                        while (true) {
                            int at = rest.IndexOf(close, StringComparison.Ordinal);
                            if (at >= 0) { tex.Append(rest.Substring(0, at)); done = true; break; }
                            tex.Append(rest).Append('\n');
                            k++;
                            if (k >= lines.Count || k - i > 200) break;
                            rest = lines[k];
                        }
                        if (done) { end(); Formula(tex.ToString()); i = k + 1; continue; }
                    }
                    var atx = Atx.Match(line);
                    if (atx.Success) {
                        end();
                        Paragraph(new List<string> { atx.Groups[2].Value }, BlockKind.Heading, atx.Groups[1].Value.Length);
                        i++; continue;
                    }
                    // A paragraph line underlined with === or --- is a heading.
                    var setext = Setext.Match(line);
                    if (setext.Success && paragraph.Count > 0 && quote == 0) {
                        var heading = paragraph.ToList(); paragraph.Clear();
                        Paragraph(heading, BlockKind.Heading, setext.Groups[1].Value[0] == '=' ? 1 : 2);
                        i++; continue;
                    }
                    if (Thematic.IsMatch(line)) { end(); Writer.Add(new RichBlock(BlockKind.Rule)); i++; continue; }
                    if (trimmed.StartsWith(">") && Indent(line) < 4) {
                        end();
                        var inner = new List<string>();
                        while (i < lines.Count && !Blank(lines[i])) {
                            string l = lines[i], t = l.TrimStart();
                            if (t.StartsWith(">")) { t = t.Substring(1); if (t.StartsWith(" ")) t = t.Substring(1); inner.Add(t); }
                            else if (inner.Count > 0 && !Interrupts(l)) inner.Add(l); // lazy continuation
                            else break;
                            i++;
                        }
                        Blocks(inner, quote + 1, list);
                        continue;
                    }
                    var bullet = Bullet.Match(line);
                    if (bullet.Success && (paragraph.Count == 0 || Interrupts(line))) {
                        end();
                        i = List(lines, i, quote, list);
                        continue;
                    }
                    // A table: a row with pipes, then a row of dashes.
                    if (paragraph.Count == 0 && line.Contains("|") && i + 1 < lines.Count && TableRule.IsMatch(lines[i + 1]) && lines[i + 1].Contains("-")) {
                        var rows = new List<string> { line };
                        int k = i + 2;
                        while (k < lines.Count && !Blank(lines[k]) && lines[k].Contains("|")) rows.Add(lines[k++]);
                        Table(rows);
                        i = k; continue;
                    }
                    if (paragraph.Count == 0 && HtmlStart.IsMatch(line)) {
                        var html = new List<string>();
                        while (i < lines.Count && !Blank(lines[i])) html.Add(lines[i++]);
                        foreach (var b in Html.ToBlocks(string.Join("\n", html), images)) {
                            if (quote > 0 && b.Kind == BlockKind.Paragraph) { b.Kind = BlockKind.Quote; b.Level = quote - 1; }
                            Writer.Add(b);
                        }
                        continue;
                    }
                    if (paragraph.Count > 0 && Interrupts(line)) end();
                    paragraph.Add(line);
                    i++;
                }
                end();
            }

            // One list, from its first item; returns the line after it.
            int List(List<string> lines, int i, int quote, int level) {
                var first = Bullet.Match(lines[i]);
                bool ordered = char.IsDigit(first.Groups[2].Value[0]);
                char kind = first.Groups[2].Value[first.Groups[2].Value.Length - 1];
                int number = 1;
                if (ordered) int.TryParse(first.Groups[2].Value.TrimEnd('.', ')'), out number);
                while (i < lines.Count) {
                    var m = Bullet.Match(lines[i]);
                    if (!m.Success) break;
                    bool o = char.IsDigit(m.Groups[2].Value[0]);
                    if (o != ordered || m.Groups[2].Value[m.Groups[2].Value.Length - 1] != kind) break;
                    int marker = m.Groups[1].Value.Length + m.Groups[2].Value.Length;
                    int content = marker + Math.Max(1, Math.Min(4, m.Groups[3].Value.Length));
                    if (m.Groups[4].Value.Length == 0) content = marker + 1;
                    var item = new List<string> { m.Groups[4].Value };
                    i++;
                    bool blank = false;
                    while (i < lines.Count) {
                        string l = lines[i];
                        if (Blank(l)) { blank = true; item.Add(""); i++; continue; }
                        if (Indent(l) >= content) { item.Add(l.Substring(content)); blank = false; i++; continue; }
                        // A line that is not indented continues the item's paragraph, unless it starts something new.
                        if (!blank && !Interrupts(l) && !Bullet.IsMatch(l)) { item.Add(l.TrimStart()); i++; continue; }
                        break;
                    }
                    while (item.Count > 0 && Blank(item[item.Count - 1])) item.RemoveAt(item.Count - 1);
                    Item(item, ordered, number++, quote, level);
                    // A blank line followed by something other than the next item ends the list.
                    if (i < lines.Count && !Bullet.IsMatch(lines[i])) break;
                }
                return i;
            }

            void Item(List<string> lines, bool ordered, int number, int quote, int level) {
                int start = Writer.Blocks.Count;
                // Task lists: [ ] and [x] become boxes.
                if (lines.Count > 0) {
                    var task = Regex.Match(lines[0], "^\\[([ xX])\\]\\s+(.*)$");
                    if (task.Success) lines[0] = (task.Groups[1].Value == " " ? "☐ " : "☑ ") + task.Groups[2].Value;
                }
                Blocks(lines, 0, level + 1);
                bool first = true;
                for (int k = start; k < Writer.Blocks.Count; k++) {
                    var b = Writer.Blocks[k];
                    if (b.Kind == BlockKind.Item) continue; // a nested list's items keep their own level
                    if (b.Kind == BlockKind.Paragraph || b.Kind == BlockKind.Quote && quote == 0) {
                        b.Kind = BlockKind.Item; b.Level = level; b.Ordered = ordered; b.Number = number; b.Continued = !first;
                        first = false;
                    }
                }
                if (first) {
                    var empty = new RichBlock(BlockKind.Item) { Level = level, Ordered = ordered, Number = number };
                    empty.Inlines.Add(new RichInline("\u00A0", InlineStyle.None));
                    Writer.Blocks.Insert(start, empty);
                }
                // Items inside quotes stay marked as quoted by their level of indentation only.
            }

            public void Paragraph(List<string> lines, BlockKind kind, int level) {
                // Two spaces or a backslash at the end of a line is a line break.
                var text = new StringBuilder();
                for (int k = 0; k < lines.Count; k++) {
                    string l = k == 0 ? lines[k].TrimStart() : lines[k].TrimStart();
                    bool last = k == lines.Count - 1;
                    if (!last && (l.EndsWith("  ") || l.EndsWith("\\") && !l.EndsWith("\\\\"))) text.Append(l.TrimEnd(' ').TrimEnd('\\')).Append(Inlines.HardBreak);
                    else text.Append(last ? l.TrimEnd() : l).Append(last ? "" : "\n");
                }
                var items = inline.Parse(text.ToString());
                foreach (var item in items) {
                    var image = item as RichImage;
                    if (image != null) {
                        Writer.EndBlock(kind, level);
                        Writer.Add(new RichBlock(BlockKind.Image) { Image = image });
                        continue;
                    }
                    if (item == (object)Inlines.Break) { Writer.Break(); continue; }
                    var r = (RichInline)item;
                    Writer.Text(r.Text, r.Style, r.Link);
                }
                Writer.EndBlock(kind, level);
            }

            void Code(string text) {
                if (text.Trim().Length == 0) return;
                var b = new RichBlock(BlockKind.Code);
                b.Inlines.Add(new RichInline(text.TrimEnd('\n'), InlineStyle.None));
                Writer.Add(b);
            }
            void Formula(string tex) {
                tex = tex.Trim();
                if (tex.Length == 0) return;
                var b = new RichBlock(BlockKind.Math);
                var tag = Regex.Match(tex, "\\\\tag\\{([^}]*)\\}");
                if (tag.Success) { b.Tag = "(" + tag.Groups[1].Value + ")"; tex = tex.Remove(tag.Index, tag.Length).Trim(); }
                b.Inlines.Add(new RichInline(tex, InlineStyle.Math));
                Writer.Add(b);
            }

            static List<string> Cells(string row) {
                string r = row.Trim();
                if (r.StartsWith("|")) r = r.Substring(1);
                if (r.EndsWith("|") && !r.EndsWith("\\|")) r = r.Substring(0, r.Length - 1);
                var cells = new List<string>();
                var cell = new StringBuilder();
                bool code = false;
                for (int k = 0; k < r.Length; k++) {
                    char c = r[k];
                    if (c == '\\' && k + 1 < r.Length && r[k + 1] == '|') { cell.Append('|'); k++; continue; }
                    if (c == '`') code = !code;
                    if (c == '|' && !code) { cells.Add(cell.ToString().Trim()); cell.Clear(); continue; }
                    cell.Append(c);
                }
                cells.Add(cell.ToString().Trim());
                return cells;
            }
            void Table(List<string> rows) {
                var table = new RichBlock(BlockKind.Table) { HeaderRow = true, Rows = new List<List<List<RichInline>>>() };
                int columns = Cells(rows[0]).Count;
                foreach (string row in rows) {
                    var cells = Cells(row);
                    var parsed = new List<List<RichInline>>();
                    for (int c = 0; c < columns; c++) {
                        var w = new BlockWriter();
                        foreach (var item in inline.Parse(c < cells.Count ? cells[c] : "")) {
                            var r = item as RichInline;
                            var img = item as RichImage;
                            if (r != null) w.Text(r.Text, r.Style, r.Link);
                            else if (img != null && !string.IsNullOrEmpty(img.Alt)) w.Text("[" + img.Alt + "]", InlineStyle.Italic);
                        }
                        parsed.Add(w.Trimmed());
                    }
                    table.Rows.Add(parsed);
                }
                if (table.Rows.Count > 0) {
                    foreach (var cell in table.Rows[0]) foreach (var r in cell) r.Style |= InlineStyle.Bold;
                    Writer.Add(table);
                }
            }
        }

        // ---------- Inline text ----------
        sealed class Inlines {
            public const char HardBreak = '\u0001';
            public static readonly object Break = new object();
            readonly Dictionary<string, string> refs;
            readonly Func<string, RichImage> images;
            readonly List<string> notes;
            public Inlines(Dictionary<string, string> r, Func<string, RichImage> i, List<string> n) { refs = r; images = i; notes = n; }

            static readonly Regex Tag = new Regex("^<(/?)([a-zA-Z][a-zA-Z0-9]*)([^>]*)>", RegexOptions.CultureInvariant);
            static readonly Regex Auto = new Regex("^<((?:https?|ftp|mailto):[^\\s<>]+|[^\\s<>@]+@[^\\s<>@]+\\.[a-zA-Z]{2,})>", RegexOptions.CultureInvariant);
            static readonly Regex Bare = new Regex("^(?:https?://|www\\.)[^\\s<]+", RegexOptions.CultureInvariant);

            public List<object> Parse(string text) {
                var output = new List<object>();
                Parse(text, InlineStyle.None, null, output, 0);
                return output;
            }

            void Parse(string text, InlineStyle style, string link, List<object> output, int depth) {
                var plain = new StringBuilder();
                Action flush = () => { if (plain.Length > 0) { var r = new RichInline(plain.ToString(), style); r.Link = link; output.Add(r); plain.Clear(); } };
                int i = 0, n = text.Length;
                while (i < n) {
                    char c = text[i];
                    if (c == HardBreak) { flush(); output.Add(Break); i++; continue; }
                    if (c == '\\' && i + 1 < n) {
                        char next = text[i + 1];
                        if (next == '(' || next == '[') {
                            string close = next == '(' ? "\\)" : "\\]";
                            int end = text.IndexOf(close, i + 2, StringComparison.Ordinal);
                            if (end > i + 2) { flush(); output.Add(new RichInline(text.Substring(i + 2, end - i - 2).Trim(), style | InlineStyle.Math)); i = end + 2; continue; }
                        }
                        if (next < 128 && char.IsPunctuation(next) || next < 128 && char.IsSymbol(next)) { plain.Append(next); i += 2; continue; }
                    }
                    if (c == '`') {
                        int run = Run(text, i, '`');
                        int close = FindRun(text, i + run, '`', run);
                        if (close >= 0) {
                            flush();
                            string code = text.Substring(i + run, close - i - run).Replace('\n', ' ');
                            if (code.Length > 2 && code[0] == ' ' && code[code.Length - 1] == ' ' && code.Trim().Length > 0) code = code.Substring(1, code.Length - 2);
                            var r = new RichInline(code, style | InlineStyle.Code); r.Link = link; output.Add(r);
                            i = close + run; continue;
                        }
                        plain.Append(text, i, run); i += run; continue;
                    }
                    if (c == '$') {
                        int end = MathEnd(text, i);
                        if (end > 0) {
                            flush();
                            int open = text.Length > i + 1 && text[i + 1] == '$' ? 2 : 1;
                            output.Add(new RichInline(text.Substring(i + open, end - i - open).Trim(), style | InlineStyle.Math));
                            i = end + open; continue;
                        }
                        plain.Append(c); i++; continue;
                    }
                    if ((c == '!' && i + 1 < n && text[i + 1] == '[') || c == '[') {
                        bool picture = c == '!';
                        int start = picture ? i + 1 : i;
                        string label, target; int after;
                        if (!picture && i + 1 < n && text[i + 1] == '^') {
                            int close = text.IndexOf(']', i);
                            if (close > 0) {
                                int number = notes.IndexOf(text.Substring(i + 2, close - i - 2)) + 1;
                                if (number > 0) { flush(); output.Add(new RichInline("[" + number + "]", style | InlineStyle.Super)); i = close + 1; continue; }
                            }
                        }
                        if (Link(text, start, out label, out target, out after)) {
                            flush();
                            if (picture) {
                                var img = images == null ? null : images(target);
                                if (img != null) { img.Alt = Strip(label); output.Add(img); }
                                else if (label.Trim().Length > 0) output.Add(new RichInline("[" + Strip(label) + "]", style | InlineStyle.Italic));
                            } else if (depth < 8) Parse(label, style, target, output, depth + 1);
                            i = after; continue;
                        }
                    }
                    if (c == '<') {
                        var a = Auto.Match(text.Substring(i, Math.Min(400, n - i)));
                        if (a.Success) {
                            flush();
                            string url = a.Groups[1].Value;
                            var r = new RichInline(url, style); r.Link = url.Contains("@") && !url.Contains(":") ? "mailto:" + url : url; output.Add(r);
                            i += a.Length; continue;
                        }
                        if (string.CompareOrdinal(text, i, "<!--", 0, 4) == 0) { int end = text.IndexOf("-->", i, StringComparison.Ordinal); i = end < 0 ? n : end + 3; continue; }
                        var t = Tag.Match(text.Substring(i, Math.Min(200, n - i)));
                        if (t.Success) {
                            string name = t.Groups[2].Value.ToLowerInvariant();
                            if (name == "br") { flush(); output.Add(Break); i += t.Length; continue; }
                            if (name == "img") {
                                var src = Regex.Match(t.Groups[3].Value, "src\\s*=\\s*[\"']([^\"']+)[\"']");
                                var alt = Regex.Match(t.Groups[3].Value, "alt\\s*=\\s*[\"']([^\"']*)[\"']");
                                var img = src.Success && images != null ? images(src.Groups[1].Value) : null;
                                flush();
                                if (img != null) { img.Alt = alt.Success ? alt.Groups[1].Value : ""; output.Add(img); }
                                i += t.Length; continue;
                            }
                            if (t.Groups[1].Value.Length == 0 && depth < 8) {
                                InlineStyle add = name == "b" || name == "strong" ? InlineStyle.Bold : name == "i" || name == "em" ? InlineStyle.Italic
                                    : name == "u" || name == "ins" ? InlineStyle.Underline : name == "s" || name == "del" || name == "strike" ? InlineStyle.Strike
                                    : name == "sup" ? InlineStyle.Super : name == "sub" ? InlineStyle.Sub : name == "code" || name == "kbd" ? InlineStyle.Code
                                    : name == "small" ? InlineStyle.Small : InlineStyle.None;
                                int close = text.IndexOf("</" + name, i + t.Length, StringComparison.OrdinalIgnoreCase);
                                if (close > 0) {
                                    flush();
                                    string href = name == "a" ? Regex.Match(t.Groups[3].Value, "href\\s*=\\s*[\"']([^\"']+)[\"']").Groups[1].Value : null;
                                    Parse(text.Substring(i + t.Length, close - i - t.Length), style | add, string.IsNullOrEmpty(href) ? link : href, output, depth + 1);
                                    int gt = text.IndexOf('>', close);
                                    i = gt < 0 ? n : gt + 1; continue;
                                }
                            }
                            // Other tags are left out; their text stays.
                            i += t.Length; continue;
                        }
                    }
                    if ((c == '*' || c == '_' || c == '~') && depth < 8) {
                        int run = Run(text, i, c);
                        int use = c == '~' ? 2 : Math.Min(3, run);
                        if ((c != '~' || run == 2) && CanOpen(text, i, run, c)) {
                            int close = FindCloser(text, i + run, c, use);
                            if (close > i + run) {
                                flush();
                                InlineStyle add = c == '~' ? InlineStyle.Strike : use == 1 ? InlineStyle.Italic : use == 2 ? InlineStyle.Bold : InlineStyle.Bold | InlineStyle.Italic;
                                if (run > use) plain.Append(c, run - use);
                                flush();
                                Parse(text.Substring(i + run, close - i - run), style | add, link, output, depth + 1);
                                i = close + use; continue;
                            }
                        }
                        plain.Append(c, run); i += run; continue;
                    }
                    if ((c == 'h' || c == 'w') && link == null && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))) {
                        var b = Bare.Match(text.Substring(i, Math.Min(2000, n - i)));
                        if (b.Success) {
                            string url = b.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', '"', '\'', '。', '，', '）');
                            flush();
                            var r = new RichInline(url, style); r.Link = url.StartsWith("www.") ? "http://" + url : url; output.Add(r);
                            i += url.Length; continue;
                        }
                    }
                    plain.Append(c); i++;
                }
                flush();
            }

            static int Run(string s, int i, char c) { int k = i; while (k < s.Length && s[k] == c) k++; return k - i; }
            static int FindRun(string s, int from, char c, int length) {
                for (int k = from; k < s.Length; k++) {
                    if (s[k] != c) continue;
                    int r = Run(s, k, c);
                    if (r == length) return k;
                    k += r - 1;
                }
                return -1;
            }
            static bool CanOpen(string s, int i, int run, char c) {
                if (i + run >= s.Length || char.IsWhiteSpace(s[i + run])) return false;
                // Underscores inside words (snake_case) are not emphasis.
                if (c == '_' && i > 0 && char.IsLetterOrDigit(s[i - 1])) return false;
                return true;
            }
            static int FindCloser(string s, int from, char c, int length) {
                for (int k = from; k < s.Length; k++) {
                    if (s[k] == '`') { int r = Run(s, k, '`'); int close = FindRun(s, k + r, '`', r); if (close > 0) { k = close + r - 1; continue; } }
                    if (s[k] != c) continue;
                    int run = Run(s, k, c);
                    bool left = !char.IsWhiteSpace(s[k - 1]);
                    bool right = c != '_' || k + run >= s.Length || !char.IsLetterOrDigit(s[k + run]);
                    if (left && right && (run == length || run > length && length < 3 && k + run >= s.Length)) return k + (run - length);
                    if (left && right && run > length && length == 1 && run != 2) return k + (run - length);
                    k += run - 1;
                }
                return -1;
            }
            // The end of a formula starting at i ($…$ or $$…$$), or -1 when the dollar is just a dollar.
            static int MathEnd(string s, int i) {
                bool display = i + 1 < s.Length && s[i + 1] == '$';
                int open = display ? 2 : 1;
                int from = i + open;
                if (from >= s.Length || char.IsWhiteSpace(s[from]) && !display) return -1;
                for (int k = from; k < s.Length; k++) {
                    if (s[k] == '\\') { k++; continue; }
                    if (s[k] != '$') continue;
                    if (display) { if (k + 1 < s.Length && s[k + 1] == '$') return k > from ? k : -1; continue; }
                    // A closing dollar follows a non-space and is not followed by a digit, so "$5 and $6" stays text.
                    if (char.IsWhiteSpace(s[k - 1]) || k + 1 < s.Length && char.IsDigit(s[k + 1])) continue;
                    return k > from ? k : -1;
                }
                return -1;
            }

            // [label](target "title"), [label][ref], [label][] and [label] when label is a defined reference.
            bool Link(string s, int start, out string label, out string target, out int after) {
                label = target = null; after = start;
                int depth = 0, close = -1;
                for (int k = start; k < s.Length; k++) {
                    if (s[k] == '\\') { k++; continue; }
                    if (s[k] == '`') { int r = Run(s, k, '`'); int e = FindRun(s, k + r, '`', r); if (e > 0) { k = e + r - 1; continue; } }
                    if (s[k] == '[') depth++;
                    else if (s[k] == ']' && --depth == 0) { close = k; break; }
                }
                if (close < 0) return false;
                label = s.Substring(start + 1, close - start - 1);
                int p = close + 1;
                if (p < s.Length && s[p] == '(') {
                    int q = p + 1;
                    while (q < s.Length && char.IsWhiteSpace(s[q])) q++;
                    int urlStart = q, parens = 0;
                    if (q < s.Length && s[q] == '<') {
                        int gt = s.IndexOf('>', q);
                        if (gt < 0) return false;
                        target = s.Substring(q + 1, gt - q - 1); q = gt + 1;
                    } else {
                        while (q < s.Length && !char.IsWhiteSpace(s[q])) {
                            if (s[q] == '(') parens++;
                            else if (s[q] == ')') { if (parens == 0) break; parens--; }
                            q++;
                        }
                        target = s.Substring(urlStart, q - urlStart);
                    }
                    while (q < s.Length && s[q] != ')') {
                        // A title in quotes is skipped.
                        if (s[q] == '"' || s[q] == '\'') { int e = s.IndexOf(s[q], q + 1); if (e < 0) return false; q = e + 1; continue; }
                        if (!char.IsWhiteSpace(s[q])) return false;
                        q++;
                    }
                    if (q >= s.Length) return false;
                    after = q + 1;
                    return true;
                }
                string key = label;
                if (p + 1 < s.Length && s[p] == '[') {
                    int e = s.IndexOf(']', p);
                    if (e > 0) { string k = s.Substring(p + 1, e - p - 1); if (k.Length > 0) key = k; p = e + 1; }
                }
                key = Regex.Replace(key.Trim(), "\\s+", " ");
                string url;
                if (!refs.TryGetValue(key, out url)) return false;
                target = url; after = p;
                return true;
            }
            static string Strip(string label) { return Regex.Replace(label, "[*_`~]", ""); }
        }
    }
}
