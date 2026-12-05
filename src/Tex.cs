using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WRead {
    // LaTeX documents rendered for reading, the way a compiled PDF would show them: numbered sections, formulas and
    // numbered equations, lists, theorems, figures, tables, footnotes, citations, cross-references and the bibliography.
    // \input and \include are followed, and the document's own macros (\newcommand, \def, \DeclareMathOperator) are expanded.
    public static class Latex {
        const long MaxSource = 24L * 1024 * 1024;

        public static RichDocument Read(string path) {
            string full = Path.GetFullPath(path), folder = Path.GetDirectoryName(full);
            long total = 0;
            string text = Load(full, folder, 0, ref total);
            text = StripComments(text);
            var macros = new Macros();
            text = macros.Collect(text);
            text = macros.Expand(text);
            int begin = text.IndexOf("\\begin{document}", StringComparison.Ordinal);
            string preamble = begin >= 0 ? text.Substring(0, begin) : "";
            string body = begin >= 0 ? text.Substring(begin + 16) : text;
            int end = body.IndexOf("\\end{document}", StringComparison.Ordinal);
            if (end >= 0) body = body.Substring(0, end);
            var ctx = new Context { Folder = folder };
            ctx.Chinese = Regex.Matches(body, "[\u4e00-\u9fff]").Count > Math.Max(20, body.Length / 50) || Regex.IsMatch(preamble, "ctex|xeCJK|CJK", RegexOptions.IgnoreCase);
            ctx.Chapters = Regex.IsMatch(preamble, "\\\\documentclass(\\[[^\\]]*\\])?\\{(book|report|ctexbook|ctexrep|memoir|scrbook|scrreprt)\\}") || body.Contains("\\chapter");
            foreach (Match m in Regex.Matches(preamble, "\\\\graphicspath\\{((?:\\{[^}]*\\})+)\\}")) foreach (Match p in Regex.Matches(m.Groups[1].Value, "\\{([^}]*)\\}")) ctx.GraphicsPaths.Add(p.Groups[1].Value);
            string all = preamble + "\n" + body;
            ctx.Title = Meta(all, "title");
            ctx.Author = Meta(all, "author");
            ctx.Date = Meta(all, "date");
            // Two passes: the first finds what labels and citations number, the second writes the text with them.
            var first = new Reader(ctx, body); first.Run();
            ctx.Reset();
            var second = new Reader(ctx, body); second.Run();
            var blocks = second.Finish();
            var doc = new RichDocument { Title = ctx.Title == null ? null : Plain(ctx, ctx.Title), Author = ctx.Author == null ? null : Plain(ctx, ctx.Author) };
            string name = Path.GetFileNameWithoutExtension(path), title;
            doc.Chapters = RichText.Cut(blocks, doc.Title ?? name, out title);
            if (doc.Title == null) doc.Title = title;
            return doc;
        }

        // ---------- Source ----------
        static string Load(string file, string folder, int depth, ref long total) {
            if (!File.Exists(file)) return "";
            total += new FileInfo(file).Length;
            if (total > MaxSource) throw new InvalidDataException(Lang.L("LaTeX 源文件超过 24 MB。", "The LaTeX source is larger than 24 MB."));
            string text = Book.ReadAllText(file).Replace("\r\n", "\n").Replace('\r', '\n');
            if (depth >= 6) return text;
            var result = new StringBuilder();
            int at = 0;
            foreach (Match m in Regex.Matches(text, "\\\\(input|include|subfile)\\s*\\{([^}]+)\\}")) {
                // A commented-out \input stays as it is; comments are removed later.
                int lineStart = text.LastIndexOf('\n', Math.Max(0, m.Index - 1)) + 1;
                if (Uncommented(text.Substring(lineStart, m.Index - lineStart)) != text.Substring(lineStart, m.Index - lineStart)) continue;
                result.Append(text, at, m.Index - at);
                string name = m.Groups[2].Value.Trim();
                string target = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(target) && File.Exists(target + ".tex")) target += ".tex";
                string inner = File.Exists(target) ? Load(Path.GetFullPath(target), folder, depth + 1, ref total) : "";
                if (m.Groups[1].Value == "subfile") {
                    int b = inner.IndexOf("\\begin{document}", StringComparison.Ordinal), e = inner.IndexOf("\\end{document}", StringComparison.Ordinal);
                    if (b >= 0) inner = inner.Substring(b + 16, (e > b ? e : inner.Length) - b - 16);
                }
                result.Append(m.Groups[1].Value == "include" ? "\n\\clearpage\n" : "").Append(inner).Append('\n');
                at = m.Index + m.Length;
            }
            result.Append(text, at, text.Length - at);
            return result.ToString();
        }
        static string Uncommented(string line) {
            for (int i = 0; i < line.Length; i++) {
                if (line[i] != '%') continue;
                int slashes = 0;
                for (int k = i - 1; k >= 0 && line[k] == '\\'; k--) slashes++;
                if (slashes % 2 == 0) return line.Substring(0, i);
            }
            return line;
        }
        static readonly Regex VerbatimBegin = new Regex("\\\\begin\\{(verbatim\\*?|lstlisting|minted|Verbatim|BVerbatim|comment)\\}", RegexOptions.CultureInvariant);
        // A % starts a comment to the end of the line, which also swallows the line end, as in TeX.
        static string StripComments(string text) {
            var b = new StringBuilder(text.Length);
            string verbatim = null;
            bool joinNext = false;
            foreach (string raw in text.Split('\n')) {
                string line = raw;
                if (verbatim != null) {
                    b.Append(line).Append('\n');
                    if (line.Contains("\\end{" + verbatim + "}")) verbatim = null;
                    continue;
                }
                if (joinNext) line = line.TrimStart(' ', '\t');
                var v = VerbatimBegin.Match(line);
                if (v.Success && !line.Substring(v.Index).Contains("\\end{" + v.Groups[1].Value + "}") && Uncommented(line.Substring(0, v.Index)) == line.Substring(0, v.Index)) {
                    b.Append(line).Append('\n'); verbatim = v.Groups[1].Value; joinNext = false; continue;
                }
                string kept = Uncommented(line);
                joinNext = kept.Length != line.Length;
                b.Append(kept);
                if (!joinNext) b.Append('\n');
            }
            return b.ToString();
        }

        // The argument of \title, \author or \date, wherever it is given.
        static string Meta(string text, string name) {
            var m = Regex.Match(text, "\\\\" + name + "\\s*(?:\\[[^\\]]*\\])?\\s*\\{");
            if (!m.Success) return null;
            int close = Close(text, m.Index + m.Length - 1);
            string v = text.Substring(m.Index + m.Length, Math.Max(0, close - m.Index - m.Length)).Trim();
            return v.Length == 0 ? null : v;
        }
        // The position of the } matching the { at open.
        static int Close(string s, int open) {
            int depth = 0;
            for (int i = open; i < s.Length; i++) {
                char c = s[i];
                if (c == '\\') { i++; continue; }
                if (c == '{') depth++;
                else if (c == '}' && --depth == 0) return i;
            }
            return s.Length;
        }
        static string Plain(Context ctx, string tex) {
            var r = new Reader(ctx, tex) { Inline = true };
            r.Run();
            return RichBlock.Join(r.Writer.Trimmed()).Replace("\n", " ").Trim();
        }

        // ---------- Macros ----------
        sealed class Macros {
            sealed class Macro { public int Args; public string Default, Body; }
            readonly Dictionary<string, Macro> table = new Dictionary<string, Macro>();
            static readonly Regex Definition = new Regex("\\\\(?:(?:re|provide)?newcommand\\*?|DeclareRobustCommand\\*?|DeclareMathOperator(\\*?)|def|gdef|let)", RegexOptions.CultureInvariant);

            // Takes the definitions out of the text and remembers them.
            public string Collect(string s) {
                var b = new StringBuilder();
                int at = 0;
                for (var m = Definition.Match(s); m.Success; m = Definition.Match(s, Math.Max(at, m.Index + 1))) {
                    if (m.Index < at) continue;
                    if (m.Index + m.Length < s.Length && char.IsLetter(s[m.Index + m.Length]) && !m.Value.EndsWith("*")) continue; // \definecolor and the like
                    int p = m.Index + m.Length;
                    string kind = m.Value;
                    string name = Name(s, ref p);
                    if (name == null) continue;
                    int args = 0; string def = null, body;
                    if (kind == "\\let") {
                        Skip(s, ref p); if (p < s.Length && s[p] == '=') p++;
                        string target = Name(s, ref p);
                        Macro existing;
                        body = target == null ? "" : table.TryGetValue(target, out existing) ? existing.Body : "\\" + target;
                    } else if (kind.StartsWith("\\def") || kind.StartsWith("\\gdef")) {
                        int brace = s.IndexOf('{', p);
                        if (brace < 0) continue;
                        args = Regex.Matches(s.Substring(p, brace - p), "#[1-9]").Count;
                        p = brace;
                        body = Group(s, ref p);
                    } else {
                        Skip(s, ref p);
                        if (p < s.Length && s[p] == '[') { int e = s.IndexOf(']', p); int n; if (e > 0 && int.TryParse(s.Substring(p + 1, e - p - 1).Trim(), out n)) args = n; p = e + 1; }
                        Skip(s, ref p);
                        if (p < s.Length && s[p] == '[') { int e = Bracket(s, p); def = s.Substring(p + 1, e - p - 1); p = e + 1; }
                        Skip(s, ref p);
                        body = p < s.Length && s[p] == '{' ? Group(s, ref p) : "";
                        if (kind.StartsWith("\\DeclareMathOperator")) body = "\\operatorname" + (m.Groups[1].Value == "*" ? "*" : "") + "{" + body + "}";
                    }
                    // \renewcommand of a built-in that WRead draws itself is left alone, so \vec stays an arrow.
                    if (!(kind.StartsWith("\\renewcommand") && Builtin(name))) table[name] = new Macro { Args = args, Default = def, Body = body };
                    b.Append(s, at, m.Index - at);
                    at = p;
                }
                b.Append(s, at, s.Length - at);
                return b.ToString();
            }
            static bool Builtin(string name) {
                return Regex.IsMatch(name, "^(section|subsection|chapter|item|label|ref|cite|emph|textbf|vec|frac|sqrt|begin|end|caption|footnote|maketitle)$");
            }
            static void Skip(string s, ref int p) { while (p < s.Length && char.IsWhiteSpace(s[p])) p++; }
            static string Name(string s, ref int p) {
                Skip(s, ref p);
                bool braced = p < s.Length && s[p] == '{';
                if (braced) p++;
                Skip(s, ref p);
                if (p >= s.Length || s[p] != '\\') return null;
                int start = ++p;
                if (p < s.Length && char.IsLetter(s[p])) { while (p < s.Length && (char.IsLetter(s[p]) || s[p] == '@')) p++; }
                else p++;
                string n = s.Substring(start, p - start);
                if (braced) { Skip(s, ref p); if (p < s.Length && s[p] == '}') p++; }
                return n;
            }
            static string Group(string s, ref int p) {
                int close = Close(s, p);
                string v = s.Substring(p + 1, Math.Max(0, close - p - 1));
                p = Math.Min(s.Length, close + 1);
                return v;
            }
            static int Bracket(string s, int p) {
                int depth = 0;
                for (int i = p; i < s.Length; i++) { if (s[i] == '{') depth++; else if (s[i] == '}') depth--; else if (s[i] == ']' && depth == 0) return i; }
                return s.Length - 1;
            }

            public string Expand(string s) {
                if (table.Count == 0) return s;
                var names = table.Keys.OrderByDescending(k => k.Length).ToList();
                var pattern = new Regex("\\\\(" + string.Join("|", names.Select(Regex.Escape)) + ")(?![A-Za-z@])", RegexOptions.CultureInvariant);
                long limit = s.Length * 3L + 1000000;
                for (int pass = 0; pass < 10; pass++) {
                    bool changed = false;
                    var b = new StringBuilder();
                    int at = 0;
                    foreach (Match m in pattern.Matches(s)) {
                        if (m.Index < at) continue;
                        // An escaped backslash (\\name) is a line break followed by text, not a macro.
                        int slashes = 0;
                        for (int k = m.Index - 1; k >= 0 && s[k] == '\\'; k--) slashes++;
                        if (slashes % 2 == 1) continue;
                        var macro = table[m.Groups[1].Value];
                        int p = m.Index + m.Length;
                        var args = new List<string>();
                        if (macro.Default != null) {
                            int q = p; Skip(s, ref q);
                            if (q < s.Length && s[q] == '[') { int e = Bracket(s, q); args.Add(s.Substring(q + 1, e - q - 1)); p = e + 1; } else args.Add(macro.Default);
                        }
                        while (args.Count < macro.Args) {
                            int q = p; Skip(s, ref q);
                            if (q >= s.Length) break;
                            if (s[q] == '{') { args.Add(Group(s, ref q)); p = q; }
                            else if (s[q] == '\\') { int st = q; q++; if (q < s.Length && char.IsLetter(s[q])) while (q < s.Length && char.IsLetter(s[q])) q++; else q++; args.Add(s.Substring(st, q - st)); p = q; }
                            else { args.Add(s[q].ToString()); p = q + 1; }
                        }
                        string body = macro.Body;
                        for (int k = args.Count; k >= 1; k--) body = body.Replace("#" + k, args[k - 1]);
                        b.Append(s, at, m.Index - at);
                        // Keep a control word followed by a letter from running together with it.
                        b.Append(body);
                        if (body.Length > 0 && Regex.IsMatch(body, "\\\\[A-Za-z]+$") && p < s.Length && char.IsLetter(s[p])) b.Append(' ');
                        at = p;
                        changed = true;
                        if (b.Length > limit) break;
                    }
                    b.Append(s, at, s.Length - at);
                    s = b.ToString();
                    if (!changed || s.Length > limit) break;
                }
                return s;
            }
        }

        // ---------- Reading ----------
        sealed class Context {
            public string Folder, Title, Author, Date;
            public bool Chinese, Chapters;
            public readonly List<string> GraphicsPaths = new List<string>();
            public readonly Dictionary<string, string> Labels = new Dictionary<string, string>();
            public readonly List<string> Citations = new List<string>();
            public readonly List<string> Bibliography = new List<string>();
            public int Chapter, Section, Subsection, Subsubsection, Equation, Figure, Table, Theorem, Footnote;
            public string LastNumber = "";
            public void Reset() { Chapter = Section = Subsection = Subsubsection = Equation = Figure = Table = Theorem = Footnote = 0; LastNumber = ""; }
            public string L(string zh, string en) { return Chinese ? zh : en; }
        }

        sealed class Reader {
            readonly Context ctx;
            readonly string s;
            int i;
            public readonly BlockWriter Writer = new BlockWriter();
            public bool Inline;
            InlineStyle style;
            string link;
            int quote;
            bool center;
            // Lists being read, innermost last: numbered or not, the item number, and whether the item's first paragraph is done.
            sealed class ListState { public bool Ordered, Description; public int Number; public bool ItemOpen, FirstDone; }
            readonly List<ListState> lists = new List<ListState>();
            readonly List<List<RichInline>> notes = new List<List<RichInline>>();

            public Reader(Context c, string text) { ctx = c; s = text; }

            public void Run() { Run(s.Length); EndParagraph(); }

            public List<RichBlock> Finish() {
                EndParagraph();
                if (notes.Count > 0) {
                    Writer.Add(new RichBlock(BlockKind.Rule));
                    for (int k = 0; k < notes.Count; k++) {
                        var b = new RichBlock(BlockKind.Note);
                        b.Inlines.Add(new RichInline((k + 1) + "  ", InlineStyle.Super));
                        b.Inlines.AddRange(notes[k]);
                        Writer.Add(b);
                    }
                }
                return Writer.Blocks;
            }

            // ---------- Paragraphs ----------
            void EndParagraph() {
                if (Inline) return;
                if (lists.Count > 0) {
                    var l = lists[lists.Count - 1];
                    if (!l.ItemOpen) { Writer.EndBlock(BlockKind.Paragraph, 0); return; }
                    var b = Writer.EndBlock(BlockKind.Item, lists.Count - 1);
                    if (b == null) return;
                    b.Ordered = l.Ordered; b.Number = l.Number; b.Continued = l.FirstDone; l.FirstDone = true;
                    return;
                }
                var p = Writer.EndBlock(quote > 0 ? BlockKind.Quote : BlockKind.Paragraph, Math.Max(0, quote - 1));
                if (p != null && center) p.Centered = true;
            }
            void Text(string t) { Writer.Text(t, style, link); }

            // ---------- Scanner ----------
            void SkipSpace() { while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' && !(i + 1 < s.Length && s[i + 1] == '\n'))) i++; }
            void SkipAllSpace() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
            string Word() {
                int start = ++i;
                if (i < s.Length && (char.IsLetter(s[i]) || s[i] == '@')) { while (i < s.Length && (char.IsLetter(s[i]) || s[i] == '@')) i++; if (i < s.Length && s[i] == '*') i++; }
                else if (i < s.Length) i++;
                return s.Substring(start, i - start);
            }
            // A braced argument's text, or the next character or command when there are no braces.
            string Arg() {
                SkipAllSpace();
                if (i >= s.Length) return "";
                if (s[i] == '{') { int close = Close(s, i); string v = s.Substring(i + 1, Math.Max(0, close - i - 1)); i = Math.Min(s.Length, close + 1); return v; }
                if (s[i] == '\\') { int st = i; Word(); return s.Substring(st, i - st); }
                return s[i++].ToString();
            }
            // Positions of a braced argument's contents, for reading it in place.
            bool ArgRange(out int start, out int end) {
                SkipAllSpace();
                start = end = i;
                if (i >= s.Length || s[i] != '{') return false;
                int close = Close(s, i);
                start = i + 1; end = Math.Min(s.Length, close);
                return true;
            }
            string Opt() {
                int save = i;
                SkipAllSpace();
                if (i >= s.Length || s[i] != '[') { i = save; return null; }
                int depth = 0;
                for (int k = i; k < s.Length; k++) {
                    if (s[k] == '{') depth++; else if (s[k] == '}') depth--;
                    else if (s[k] == ']' && depth == 0) { string v = s.Substring(i + 1, k - i - 1); i = k + 1; return v; }
                }
                i = save; return null;
            }
            // Reads the text of a braced argument with a style added.
            void Styled(InlineStyle add) {
                int a, b;
                if (!ArgRange(out a, out b)) { var save = style; style |= add; string one = Arg(); Text(one); style = save; return; }
                var old = style; style |= add; i = a; Run(b); style = old; i = Math.Min(s.Length, b + 1);
            }
            // The position of the \end{name} matching the \begin{name} just read.
            int EndOf(string name) {
                string open = "\\begin{" + name + "}", close = "\\end{" + name + "}";
                int depth = 1, k = i;
                while (k < s.Length) {
                    int o = s.IndexOf(open, k, StringComparison.Ordinal), c = s.IndexOf(close, k, StringComparison.Ordinal);
                    if (c < 0) return s.Length;
                    if (o >= 0 && o < c) { depth++; k = o + open.Length; continue; }
                    if (--depth == 0) return c;
                    k = c + close.Length;
                }
                return s.Length;
            }

            void Run(int limit) {
                while (i < limit) {
                    char c = s[i];
                    if (c == '\\') { Command(limit); continue; }
                    if (c == '{') {
                        int close = Math.Min(limit, Close(s, i));
                        var old = style; bool wasCenter = center; string oldLink = link;
                        i++; Run(close);
                        style = old; center = wasCenter; link = oldLink;
                        i = close + 1; continue;
                    }
                    if (c == '}') { i++; continue; }
                    if (c == '$') { MathDollar(limit); continue; }
                    if (c == '\n') {
                        int k = i; int lines = 0;
                        while (k < limit && char.IsWhiteSpace(s[k])) { if (s[k] == '\n') lines++; k++; }
                        if (lines >= 2) EndParagraph(); else Text("\n");
                        i = k; continue;
                    }
                    if (c == '~') { Text("\u00A0"); i++; continue; }
                    if (c == '-' && i + 1 < limit && s[i + 1] == '-') {
                        if (i + 2 < limit && s[i + 2] == '-') { Text("—"); i += 3; } else { Text("–"); i += 2; }
                        continue;
                    }
                    if (c == '`') { if (i + 1 < limit && s[i + 1] == '`') { Text("“"); i += 2; } else { Text("‘"); i++; } continue; }
                    if (c == '\'') { if (i + 1 < limit && s[i + 1] == '\'') { Text("”"); i += 2; } else { Text("’"); i++; } continue; }
                    if (c == '&') { Text(" "); i++; continue; }
                    if (c == '^' || c == '_') { i++; Styled(c == '^' ? InlineStyle.Super : InlineStyle.Sub); continue; }
                    int start = i;
                    while (i < limit && "\\{}$\n~-`'&^_".IndexOf(s[i]) < 0) i++;
                    if (i == start) i++;
                    Text(s.Substring(start, i - start));
                }
            }

            // ---------- Formulas ----------
            void MathDollar(int limit) {
                bool display = i + 1 < limit && s[i + 1] == '$';
                int open = display ? 2 : 1, k = i + open;
                for (; k < limit; k++) {
                    if (s[k] == '\\') { k++; continue; }
                    if (s[k] == '$' && (!display || k + 1 < limit && s[k + 1] == '$')) break;
                }
                string tex = s.Substring(i + open, Math.Min(limit, k) - i - open);
                i = Math.Min(limit, k + open);
                if (display) Display(tex, false); else InlineMath(tex);
            }
            void InlineMath(string tex) {
                tex = tex.Trim();
                if (tex.Length > 0) Writer.Text(tex, style | InlineStyle.Math, link);
            }
            // A display formula. Aligned equations (rows) number each row, as LaTeX does, unless a row says \nonumber.
            void Display(string tex, bool numbered, bool rows) {
                tex = tex.Trim();
                string tag = null;
                var tags = new List<string>();
                if (numbered && rows) {
                    foreach (string row in TopRows(tex)) {
                        if (row.Trim().Length == 0) continue;
                        var own = Regex.Match(row, "\\\\tag\\*?\\{([^}]*)\\}");
                        if (own.Success) { tags.Add("(" + own.Groups[1].Value + ")"); continue; }
                        if (Regex.IsMatch(row, "\\\\(nonumber|notag)")) { tags.Add(""); continue; }
                        ctx.Equation++;
                        foreach (Match m in Regex.Matches(row, "\\\\label\\{([^}]*)\\}")) Label(m.Groups[1].Value, ctx.Equation.ToString(CultureInfo.InvariantCulture));
                        tags.Add("(" + ctx.Equation + ")");
                    }
                    numbered = false;
                    tex = Regex.Replace(tex, "\\\\(label|nonumber|notag)(\\{[^}]*\\})?|\\\\tag\\*?\\{[^}]*\\}", "").Trim();
                    if (tags.Any(x => x.Length > 0)) tag = string.Join("\n", tags);
                } else {
                    foreach (Match m in Regex.Matches(tex, "\\\\label\\{([^}]*)\\}")) if (numbered) Label(m.Groups[1].Value, (ctx.Equation + 1).ToString(CultureInfo.InvariantCulture));
                    var t = Regex.Match(tex, "\\\\tag\\*?\\{([^}]*)\\}");
                    if (t.Success) { tag = "(" + t.Groups[1].Value + ")"; tex = tex.Remove(t.Index, t.Length); numbered = false; }
                    if (Regex.IsMatch(tex, "\\\\(nonumber|notag)")) numbered = false;
                    tex = Regex.Replace(tex, "\\\\(label|nonumber|notag)(\\{[^}]*\\})?", "").Trim();
                }
                if (tex.Length == 0) return;
                if (Inline) { InlineMath(tex); return; }
                EndParagraph();
                if (numbered) { ctx.Equation++; tag = "(" + ctx.Equation + ")"; }
                var b = new RichBlock(BlockKind.Math) { Tag = tag };
                b.Inlines.Add(new RichInline(tex, InlineStyle.Math));
                Writer.Add(b);
            }
            void Display(string tex, bool numbered) { Display(tex, numbered, false); }
            void Label(string key, string number) { if (!ctx.Labels.ContainsKey(key)) ctx.Labels[key] = number; }
            // The rows of an aligned block: split at \\ outside braces and nested environments (such as a matrix in a row).
            static List<string> TopRows(string tex) {
                var rows = new List<string>();
                int depth = 0, env = 0, start = 0;
                for (int k = 0; k < tex.Length; k++) {
                    char c = tex[k];
                    if (c == '{') depth++;
                    else if (c == '}') depth--;
                    else if (c == '\\') {
                        if (string.CompareOrdinal(tex, k, "\\begin{", 0, 7) == 0) env++;
                        else if (string.CompareOrdinal(tex, k, "\\end{", 0, 5) == 0) env--;
                        else if (k + 1 < tex.Length && tex[k + 1] == '\\' && depth == 0 && env == 1) { rows.Add(tex.Substring(start, k - start)); start = k + 2; }
                        k++;
                    }
                }
                rows.Add(tex.Substring(start));
                // The text before the first row holds \begin{aligned}; keep rows only for counting.
                return rows;
            }

            // ---------- Commands ----------
            static readonly Dictionary<string, string> Accents = new Dictionary<string, string> {
                {"'", "\u0301"}, {"`", "\u0300"}, {"^", "\u0302"}, {"\"", "\u0308"}, {"~", "\u0303"}, {"=", "\u0304"}, {".", "\u0307"},
                {"u", "\u0306"}, {"v", "\u030C"}, {"H", "\u030B"}, {"c", "\u0327"}, {"k", "\u0328"}, {"r", "\u030A"}, {"d", "\u0323"}, {"b", "\u0331"} };
            static readonly Dictionary<string, string> Words = new Dictionary<string, string> {
                {"LaTeX", "LaTeX"}, {"TeX", "TeX"}, {"LaTeXe", "LaTeX2ε"}, {"XeTeX", "XeTeX"}, {"ldots", "…"}, {"dots", "…"}, {"textellipsis", "…"},
                {"S", "§"}, {"P", "¶"}, {"dag", "†"}, {"ddag", "‡"}, {"copyright", "©"}, {"textregistered", "®"}, {"texttrademark", "™"}, {"pounds", "£"},
                {"euro", "€"}, {"textbackslash", "\\"}, {"textasciitilde", "~"}, {"textasciicircum", "^"}, {"textbar", "|"}, {"textless", "<"}, {"textgreater", ">"},
                {"textendash", "–"}, {"textemdash", "—"}, {"textquotedblleft", "“"}, {"textquotedblright", "”"}, {"textquoteleft", "‘"}, {"textquoteright", "’"},
                {"textbullet", "•"}, {"textdegree", "°"}, {"textperiodcentered", "·"}, {"ss", "ß"}, {"ae", "æ"}, {"AE", "Æ"}, {"oe", "œ"}, {"OE", "Œ"},
                {"aa", "å"}, {"AA", "Å"}, {"o", "ø"}, {"O", "Ø"}, {"l", "ł"}, {"L", "Ł"}, {"i", "ı"}, {"j", "ȷ"}, {"%", "%"}, {"&", "&"}, {"$", "$"},
                {"#", "#"}, {"_", "_"}, {"{", "{"}, {"}", "}"}, {" ", " "}, {",", "\u2009"}, {";", "\u2005"}, {":", "\u2005"}, {"!", ""}, {"/", ""},
                {"-", ""}, {"@", ""}, {"quad", "\u2003"}, {"qquad", "\u2003\u2003"}, {"enspace", "\u2002"}, {"thinspace", "\u2009"}, {"textvisiblespace", "␣"},
                {"slash", "/"}, {"checkmark", "✓"}, {"textcelsius", "℃"}, {"nobreakspace", "\u00A0"}, {"guillemotleft", "«"}, {"guillemotright", "»"}
            };
            static readonly HashSet<string> Ignore = new HashSet<string> { "noindent", "indent", "centering", "raggedright", "raggedleft", "small", "footnotesize", "scriptsize",
                "tiny", "normalsize", "large", "Large", "LARGE", "huge", "Huge", "selectfont", "protect", "relax", "null", "hfill", "vfill", "hfil", "vfil", "nopagebreak",
                "nobreak", "allowbreak", "sloppy", "fussy", "frenchspacing", "noindentafter", "tableofcontents", "listoffigures", "listoftables", "printbibliography",
                "bibliographystyle", "bibliography", "addbibresource", "pagestyle", "thispagestyle", "pagenumbering", "setlength", "addtolength", "setcounter",
                "addtocounter", "stepcounter", "refstepcounter", "linespread", "onehalfspacing", "doublespacing", "singlespacing", "appendix", "frontmatter",
                "mainmatter", "backmatter", "makeatletter", "makeatother", "hline", "toprule", "midrule", "bottomrule", "cline", "cmidrule", "vline",
                "phantomsection", "index", "glossary", "nocite", "FloatBarrier", "suppressfloats", "balance", "leavevmode", "strut", "ignorespaces",
                "unskip", "usetikzlibrary", "hypersetup", "captionsetup", "lstset", "definecolor", "color", "pagecolor", "geometry", "newgeometry", "restoregeometry" };

            void Command(int limit) {
                int at = i;
                string name = Word();
                bool star = name.EndsWith("*") && name.Length > 1;
                string bare = star ? name.Substring(0, name.Length - 1) : name;
                if (name == "\\") { Opt(); if (!Inline) Writer.Break(); return; }
                string w;
                if (Accents.ContainsKey(name) && (name.Length == 1 && !char.IsLetter(name[0]) || i < s.Length && (s[i] == '{' || char.IsWhiteSpace(s[i])))) {
                    string target = Arg();
                    if (target == "\\i") target = "i"; else if (target == "\\j") target = "j";
                    Text((target.Length > 0 ? target.Substring(0, 1) + Accents[name] + target.Substring(1) : Accents[name]).Normalize(NormalizationForm.FormC));
                    return;
                }
                if (Words.TryGetValue(name, out w)) { if (char.IsLetter(name[0])) SkipSpaceAfterWord(); Text(w); return; }
                switch (bare) {
                    case "par": case "newpage": case "clearpage": case "cleardoublepage": case "pagebreak": case "bigskip": case "medskip": case "smallskip": EndParagraph(); return;
                    case "newline": case "linebreak": case "break": if (!Inline) Writer.Break(); return;
                    case "vspace": case "hspace": case "vskip": case "hskip": Arg(); if (bare.StartsWith("h")) Text(" "); return;
                    case "today": Text(DateTime.Today.ToString(ctx.Chinese ? "yyyy年M月d日" : "MMMM d, yyyy", CultureInfo.InvariantCulture)); return;
                    case "(": { int e = s.IndexOf("\\)", i, StringComparison.Ordinal); if (e < 0) e = limit; InlineMath(s.Substring(i, e - i)); i = Math.Min(limit, e + 2); return; }
                    case "[": { int e = s.IndexOf("\\]", i, StringComparison.Ordinal); if (e < 0) e = limit; Display(s.Substring(i, e - i), false); i = Math.Min(limit, e + 2); return; }
                    case "ensuremath": InlineMath(Arg()); return;
                    case "part": case "chapter": case "section": case "subsection": case "subsubsection": case "paragraph": case "subparagraph": Section(bare, star); return;
                    case "maketitle": MakeTitle(); return;
                    case "title": case "author": case "date": case "thanks": case "keywords": case "address": case "affiliation": case "email": case "institute": Opt(); Arg(); return;
                    case "textbf": case "mathbf": Styled(InlineStyle.Bold); return;
                    case "textit": case "emph": case "textsl": case "mathit": Styled(InlineStyle.Italic); return;
                    case "texttt": case "mathtt": case "code": case "lstinline": case "path": Styled(InlineStyle.Code); return;
                    case "underline": case "uline": Styled(InlineStyle.Underline); return;
                    case "sout": case "st": case "xout": Styled(InlineStyle.Strike); return;
                    case "textsuperscript": Styled(InlineStyle.Super); return;
                    case "textsubscript": Styled(InlineStyle.Sub); return;
                    case "textsc": case "textsf": case "textrm": case "textup": case "textnormal": case "textmd": case "mbox": case "hbox": case "makebox": case "fbox": case "framebox":
                    case "text": case "mathrm": case "textcolor": case "colorbox": case "highlight": case "hl": case "uppercase": case "lowercase": case "MakeUppercase": case "MakeLowercase":
                        if (bare == "textcolor" || bare == "colorbox") Arg();
                        if (bare == "makebox" || bare == "framebox") { Opt(); Opt(); }
                        Styled(InlineStyle.None); return;
                    case "bfseries": case "bf": style |= InlineStyle.Bold; return;
                    case "itshape": case "em": case "it": case "slshape": case "sl": style |= InlineStyle.Italic; return;
                    case "ttfamily": case "tt": style |= InlineStyle.Code; return;
                    case "normalfont": case "rmfamily": case "upshape": case "mdseries": style = InlineStyle.None; return;
                    case "scshape": case "sc": case "sffamily": case "sf": case "rm": return;
                    case "verb": {
                        if (i >= s.Length) return;
                        char delim = s[i];
                        int e = s.IndexOf(delim, i + 1);
                        if (e < 0) e = limit;
                        Writer.Text(s.Substring(i + 1, e - i - 1), style | InlineStyle.Code, link);
                        i = Math.Min(limit, e + 1); return;
                    }
                    case "url": { string u = Arg(); var old = link; link = u; Writer.Text(u, style, u); link = old; return; }
                    case "href": { string u = Arg(); var old = link; link = u; Styled(InlineStyle.None); link = old; return; }
                    case "footnote": case "footnotetext": Footnote(); return;
                    case "footnotemark": return;
                    case "cite": case "citep": case "citet": case "parencite": case "textcite": case "autocite": Cite(); return;
                    case "ref": case "autoref": case "cref": case "Cref": case "pageref": case "nameref": Ref(false, bare); return;
                    case "eqref": Ref(true, bare); return;
                    case "label": { string key = Arg(); Label(key, ctx.LastNumber); return; }
                    case "caption": Caption(); return;
                    case "includegraphics": Picture(); return;
                    case "item": Item(); return;
                    case "begin": Begin(); return;
                    case "end": Arg(); return;
                    case "bibitem": { Opt(); string key = Arg(); BibItem(key); return; }
                    case "newtheorem": Arg(); Opt(); Arg(); Opt(); return;
                    case "usepackage": case "documentclass": case "RequirePackage": Opt(); Arg(); Opt(); return;
                    case "input": case "include": Arg(); return;
                }
                if (Ignore.Contains(bare)) {
                    // Their arguments are settings, not text.
                    if (bare == "setlength" || bare == "addtolength" || bare == "setcounter" || bare == "addtocounter" || bare == "definecolor") { Arg(); Arg(); if (bare == "definecolor") Arg(); }
                    else if (bare == "bibliography" || bare == "bibliographystyle" || bare == "addbibresource" || bare == "pagestyle" || bare == "thispagestyle" || bare == "pagenumbering"
                        || bare == "stepcounter" || bare == "refstepcounter" || bare == "linespread" || bare == "index" || bare == "nocite" || bare == "usetikzlibrary" || bare == "hypersetup"
                        || bare == "captionsetup" || bare == "lstset" || bare == "color" || bare == "pagecolor" || bare == "geometry" || bare == "newgeometry" || bare == "cline" || bare == "cmidrule" || bare == "glossary") { Opt(); Arg(); }
                    else if (char.IsLetter(bare[0])) SkipSpaceAfterWord();
                    return;
                }
                // An unknown command: the text of its arguments is kept, so nothing written disappears.
                Opt();
                int start, end;
                if (ArgRange(out start, out end)) { i = start; Run(end); i = Math.Min(s.Length, end + 1); }
                else if (char.IsLetter(bare.Length > 0 ? bare[0] : ' ')) SkipSpaceAfterWord();
            }
            void SkipSpaceAfterWord() { while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++; }

            void Section(string kind, bool star) {
                Opt();
                string title = Arg();
                if (Inline) { Text(title); return; }
                EndParagraph();
                lists.Clear(); quote = 0;
                int level;
                string number = "";
                switch (kind) {
                    case "part": level = 1; break;
                    case "chapter": level = 1; if (!star) { ctx.Chapter++; ctx.Section = ctx.Subsection = ctx.Subsubsection = 0; ctx.Equation = ctx.Figure = ctx.Table = 0; number = ctx.L("第" + Chapters.HanNumber(ctx.Chapter) + "章", "Chapter " + ctx.Chapter); ctx.LastNumber = ctx.Chapter.ToString(CultureInfo.InvariantCulture); } break;
                    case "section": level = ctx.Chapters ? 2 : 1; if (!star) { ctx.Section++; ctx.Subsection = ctx.Subsubsection = 0; number = (ctx.Chapters ? ctx.Chapter + "." : "") + ctx.Section; ctx.LastNumber = number; } break;
                    case "subsection": level = ctx.Chapters ? 3 : 2; if (!star) { ctx.Subsection++; ctx.Subsubsection = 0; number = (ctx.Chapters ? ctx.Chapter + "." : "") + ctx.Section + "." + ctx.Subsection; ctx.LastNumber = number; } break;
                    case "subsubsection": level = ctx.Chapters ? 4 : 3; if (!star) { ctx.Subsubsection++; number = (ctx.Chapters ? ctx.Chapter + "." : "") + ctx.Section + "." + ctx.Subsection + "." + ctx.Subsubsection; ctx.LastNumber = number; } break;
                    default: level = 4; break;
                }
                if (kind == "paragraph" || kind == "subparagraph") {
                    // A run-in heading: bold, at the start of its paragraph.
                    var old = style; style |= InlineStyle.Bold;
                    var r = new Reader(ctx, title) { Inline = true }; r.Run();
                    foreach (var inline in r.Writer.Trimmed()) Writer.Text(inline.Text, inline.Style | InlineStyle.Bold, inline.Link);
                    style = old; Text("\u2003");
                    return;
                }
                var inner = new Reader(ctx, title) { Inline = true };
                inner.Run();
                var inlines = inner.Writer.Trimmed();
                if (number.Length > 0) inlines.Insert(0, new RichInline(number + (kind == "chapter" ? "\u2003" : "\u2002"), InlineStyle.None));
                var b = new RichBlock(BlockKind.Heading) { Level = level, Inlines = inlines };
                Writer.Add(b);
            }

            void MakeTitle() {
                if (Inline) return;
                EndParagraph();
                Action<string> line = tex => {
                    if (tex == null) return;
                    foreach (string part in Regex.Split(tex, "\\\\and\\b|\\\\\\\\")) {
                        var r = new Reader(ctx, Regex.Replace(part, "\\\\thanks\\{[^}]*\\}", "")) { Inline = true }; r.Run();
                        var inlines = r.Writer.Trimmed();
                        if (inlines.Count == 0) continue;
                        Writer.Add(new RichBlock(BlockKind.Caption) { Inlines = inlines, Centered = true });
                    }
                };
                line(ctx.Author);
                line(ctx.Date == null ? null : ctx.Date);
            }

            void Footnote() {
                Opt();
                string text = Arg();
                var r = new Reader(ctx, text) { Inline = true }; r.Run();
                notes.Add(r.Writer.Trimmed());
                Writer.Text(notes.Count.ToString(CultureInfo.InvariantCulture), (style & ~InlineStyle.Math) | InlineStyle.Super, null);
            }
            void Cite() {
                string note = Opt(); string second = Opt();
                if (second != null) note = second;
                var numbers = new List<string>();
                foreach (string raw in Arg().Split(',')) {
                    string key = raw.Trim();
                    if (key.Length == 0) continue;
                    int n = ctx.Bibliography.IndexOf(key) + 1;
                    if (n == 0) { if (!ctx.Citations.Contains(key)) ctx.Citations.Add(key); n = ctx.Bibliography.Count + ctx.Citations.IndexOf(key) + 1; }
                    numbers.Add(n.ToString(CultureInfo.InvariantCulture));
                }
                Text("[" + string.Join(", ", numbers) + (string.IsNullOrEmpty(note) ? "" : ", " + note) + "]");
            }
            void Ref(bool equation, string kind) {
                string key = Arg(), number;
                if (!ctx.Labels.TryGetValue(key, out number)) number = "?";
                if (kind == "pageref") number = "—";
                Text(equation ? "(" + number + ")" : number);
            }
            void BibItem(string key) {
                EndParagraph();
                if (!ctx.Bibliography.Contains(key)) ctx.Bibliography.Add(key);
                if (lists.Count > 0) {
                    var l = lists[lists.Count - 1];
                    l.Number = ctx.Bibliography.IndexOf(key) + 1; l.ItemOpen = true; l.FirstDone = false;
                }
            }

            void Caption() {
                Opt();
                string text = Arg();
                if (Inline) { Text(text); return; }
                EndParagraph();
                var r = new Reader(ctx, text) { Inline = true }; r.Run();
                var inlines = r.Writer.Trimmed();
                string label = figure ? ctx.L("图 ", "Figure ") + ctx.Figure : tableFloat ? ctx.L("表 ", "Table ") + ctx.Table : null;
                if (label != null) inlines.Insert(0, new RichInline(label + (ctx.Chinese ? "\u3000" : ": "), InlineStyle.Bold));
                Writer.Add(new RichBlock(BlockKind.Caption) { Inlines = inlines, Centered = true });
            }
            bool figure, tableFloat;

            static readonly string[] PictureTypes = { "", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".PNG", ".JPG", ".JPEG" };
            void Picture() {
                string options = Opt() ?? "";
                string file = Arg().Trim();
                if (Inline) return;
                EndParagraph();
                RichImage image = null;
                var images = Formats.LocalImages(ctx.Folder);
                foreach (string folder in new[] { "" }.Concat(ctx.GraphicsPaths)) {
                    foreach (string ext in PictureTypes) {
                        string candidate = Path.Combine(ctx.Folder, folder.Replace('/', Path.DirectorySeparatorChar), file.Replace('/', Path.DirectorySeparatorChar) + ext);
                        if (!File.Exists(candidate)) continue;
                        if (Formats.ImageType(ReadHead(candidate)) == null) continue;
                        image = images(candidate);
                        if (image != null) break;
                    }
                    if (image != null) break;
                }
                if (image == null) {
                    // PDF and EPS figures cannot be drawn without TeX: show where they go.
                    var b = new RichBlock(BlockKind.Paragraph) { Centered = true };
                    b.Inlines.Add(new RichInline("[" + ctx.L("图片：", "Figure: ") + Path.GetFileName(file) + "]", InlineStyle.Italic));
                    Writer.Add(b);
                    return;
                }
                var width = Regex.Match(options, "width\\s*=\\s*([0-9.]*)\\s*\\\\(textwidth|linewidth|columnwidth|hsize)");
                double fraction;
                if (width.Success) image.Fraction = width.Groups[1].Value.Length == 0 ? 1 : double.TryParse(width.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fraction) ? fraction : 0;
                var scale = Regex.Match(options, "scale\\s*=\\s*([0-9.]+)");
                if (scale.Success && double.TryParse(scale.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fraction)) image.Fraction = Math.Min(1, fraction);
                var pts = Regex.Match(options, "width\\s*=\\s*([0-9.]+)\\s*(cm|mm|in|pt|bp)");
                if (pts.Success && double.TryParse(pts.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fraction)) {
                    double inches = pts.Groups[2].Value == "cm" ? fraction / 2.54 : pts.Groups[2].Value == "mm" ? fraction / 25.4 : pts.Groups[2].Value == "in" ? fraction : fraction / 72.27;
                    image.Width = inches * 96;
                }
                image.Alt = Path.GetFileNameWithoutExtension(file);
                Writer.Add(new RichBlock(BlockKind.Image) { Image = image });
            }
            static byte[] ReadHead(string path) {
                try { using (var f = File.OpenRead(path)) { var b = new byte[16]; int n = f.Read(b, 0, 16); return n < 16 ? b.Take(n).ToArray() : b; } }
                catch (IOException) { return null; }
            }

            void Item() {
                string term = Opt();
                if (Inline) { Text(" • "); return; }
                EndParagraph();
                if (lists.Count == 0) lists.Add(new ListState());
                var l = lists[lists.Count - 1];
                l.ItemOpen = true; l.FirstDone = false;
                if (l.Ordered && term == null) l.Number++;
                if (term != null) {
                    var r = new Reader(ctx, term) { Inline = true }; r.Run();
                    foreach (var inline in r.Writer.Trimmed()) Writer.Text(inline.Text, inline.Style | (l.Description ? InlineStyle.Bold : InlineStyle.None), inline.Link);
                    Text(l.Description ? "\u2003" : " ");
                }
                SkipAllSpace();
            }

            static readonly Regex MathEnvironment = new Regex("^(equation|align|alignat|gather|multline|flalign|eqnarray|displaymath|math|dmath)\\*?$", RegexOptions.CultureInvariant);
            static readonly Regex TheoremEnvironment = new Regex("^(theorem|lemma|corollary|proposition|definition|remark|example|exercise|problem|conjecture|claim|note|assumption|observation|fact|axiom|hypothesis|thm|lem|cor|prop|defn|rem|ex)\\*?$", RegexOptions.CultureInvariant);

            void Begin() {
                string name = Arg();
                int end = EndOf(name);
                string after = "\\end{" + name + "}";
                Action finish = () => { i = Math.Min(s.Length, end + after.Length); };
                if (MathEnvironment.IsMatch(name)) {
                    string body = s.Substring(i, Math.Max(0, end - i));
                    string env = name.TrimEnd('*');
                    bool numbered = !name.EndsWith("*") && env != "displaymath" && env != "math";
                    if (env == "align" || env == "alignat" || env == "flalign" || env == "eqnarray") { if (env == "alignat") body = Regex.Replace(body, "^\\s*\\{[^}]*\\}", ""); body = "\\begin{aligned}" + body + "\\end{aligned}"; }
                    else if (env == "gather" || env == "multline") body = "\\begin{gathered}" + body + "\\end{gathered}";
                    bool perRow = env == "align" || env == "alignat" || env == "flalign" || env == "eqnarray" || env == "gather";
                    if (env == "math") InlineMath(body); else Display(body, numbered, perRow);
                    finish(); return;
                }
                if (Inline) { Run(end); finish(); return; }
                switch (name) {
                    case "itemize": case "enumerate": case "description": case "compactitem": case "compactenum": case "asparaitem": case "inparaenum": case "thebibliography": {
                        EndParagraph();
                        bool bib = name == "thebibliography";
                        if (bib) {
                            Arg();
                            Writer.Add(new RichBlock(BlockKind.Heading) { Level = ctx.Chapters ? 1 : 1, Inlines = new List<RichInline> { new RichInline(ctx.L("参考文献", "References"), InlineStyle.None) } });
                        } else Opt();
                        lists.Add(new ListState { Ordered = name.Contains("enum") || bib, Description = name == "description" });
                        Run(end);
                        EndParagraph();
                        lists.RemoveAt(lists.Count - 1);
                        finish(); return;
                    }
                    case "quote": case "quotation": case "verse": case "abstract": {
                        EndParagraph();
                        if (name == "abstract") Writer.Add(new RichBlock(BlockKind.Caption) { Centered = true, Inlines = new List<RichInline> { new RichInline(ctx.L("摘　要", "Abstract"), InlineStyle.Bold) } });
                        quote++; Run(end); EndParagraph(); quote--;
                        finish(); return;
                    }
                    case "center": case "flushleft": case "flushright": case "minipage": case "titlepage": case "document": case "landscape": case "multicols": case "adjustbox": case "small": case "footnotesize": {
                        if (name == "minipage" || name == "multicols" || name == "adjustbox") { Opt(); Arg(); Opt(); }
                        EndParagraph();
                        bool was = center; if (name == "center") center = true;
                        Run(end); EndParagraph(); center = was;
                        finish(); return;
                    }
                    case "figure": case "figure*": case "wrapfigure": case "SCfigure": case "subfigure": {
                        Opt(); if (name == "wrapfigure") { Arg(); Opt(); }
                        if (name == "subfigure") Arg();
                        EndParagraph();
                        ctx.Figure++; ctx.LastNumber = ctx.Figure.ToString(CultureInfo.InvariantCulture);
                        bool was = figure, wasCenter = center; figure = true; center = true;
                        Run(end); EndParagraph();
                        figure = was; center = wasCenter;
                        finish(); return;
                    }
                    case "table": case "table*": case "wraptable": {
                        Opt();
                        EndParagraph();
                        ctx.Table++; ctx.LastNumber = ctx.Table.ToString(CultureInfo.InvariantCulture);
                        bool was = tableFloat, wasCenter = center; tableFloat = true; center = true;
                        Run(end); EndParagraph();
                        tableFloat = was; center = wasCenter;
                        finish(); return;
                    }
                    case "tabular": case "tabular*": case "tabularx": case "tabulary": case "longtable": case "array": case "supertabular": case "tblr": {
                        Opt(); if (name == "tabular*" || name == "tabularx" || name == "tabulary") Arg();
                        Arg();
                        Table(s.Substring(i, Math.Max(0, end - i)));
                        finish(); return;
                    }
                    case "verbatim": case "verbatim*": case "lstlisting": case "minted": case "Verbatim": case "BVerbatim": case "alltt": {
                        if (name == "minted") { Opt(); Arg(); } else if (name == "lstlisting" || name == "Verbatim") Opt();
                        EndParagraph();
                        string code = s.Substring(i, Math.Max(0, end - i)).Trim('\n').TrimEnd();
                        if (code.Length > 0) { var b = new RichBlock(BlockKind.Code); b.Inlines.Add(new RichInline(code, InlineStyle.None)); Writer.Add(b); }
                        finish(); return;
                    }
                    case "comment": finish(); return;
                    case "proof": {
                        string label = Opt();
                        EndParagraph();
                        Writer.Text((label != null ? Plain(ctx, label) : ctx.L("证明", "Proof")) + (ctx.Chinese ? "　" : ". "), InlineStyle.Italic | InlineStyle.Bold);
                        Run(end);
                        Text(" ∎");
                        EndParagraph();
                        finish(); return;
                    }
                }
                if (TheoremEnvironment.IsMatch(name)) {
                    string label = Opt();
                    EndParagraph();
                    ctx.Theorem++; ctx.LastNumber = ctx.Theorem.ToString(CultureInfo.InvariantCulture);
                    Writer.Text(TheoremName(name.TrimEnd('*')) + (name.EndsWith("*") ? "" : " " + ctx.Theorem) + (label != null ? (ctx.Chinese ? "（" + Plain(ctx, label) + "）" : " (" + Plain(ctx, label) + ")") : "") + (ctx.Chinese ? "　" : ". "), InlineStyle.Bold);
                    bool italic = Regex.IsMatch(name, "^(theorem|lemma|corollary|proposition|conjecture|claim|thm|lem|cor|prop)");
                    var old = style; if (italic && !ctx.Chinese) style |= InlineStyle.Italic;
                    Run(end); EndParagraph();
                    style = old;
                    finish(); return;
                }
                // Other environments: their contents are read as text.
                Opt();
                Run(end);
                finish();
            }
            string TheoremName(string env) {
                switch (env) {
                    case "theorem": case "thm": return ctx.L("定理", "Theorem");
                    case "lemma": case "lem": return ctx.L("引理", "Lemma");
                    case "corollary": case "cor": return ctx.L("推论", "Corollary");
                    case "proposition": case "prop": return ctx.L("命题", "Proposition");
                    case "definition": case "defn": return ctx.L("定义", "Definition");
                    case "remark": case "rem": return ctx.L("注", "Remark");
                    case "example": case "ex": return ctx.L("例", "Example");
                    case "exercise": return ctx.L("练习", "Exercise");
                    case "problem": return ctx.L("问题", "Problem");
                    case "conjecture": return ctx.L("猜想", "Conjecture");
                    case "claim": return ctx.L("断言", "Claim");
                    case "assumption": return ctx.L("假设", "Assumption");
                    case "axiom": return ctx.L("公理", "Axiom");
                }
                return char.ToUpperInvariant(env[0]) + env.Substring(1);
            }

            void Table(string body) {
                EndParagraph();
                var rows = new List<List<List<RichInline>>>();
                bool header = false;
                // Rows end at \\ (not inside braces); cells at & (likewise).
                var rowTexts = Split(body, "\\\\");
                for (int r = 0; r < rowTexts.Count; r++) {
                    string row = rowTexts[r];
                    bool ruleAfter = r + 1 < rowTexts.Count && Regex.IsMatch(rowTexts[r + 1], "^\\s*(\\[[^\\]]*\\])?\\s*\\\\(hline|midrule|cmidrule|toprule)");
                    row = Regex.Replace(row, "^\\s*\\[[^\\]]*\\]", "");
                    row = Regex.Replace(row, "\\\\(hline|toprule|midrule|bottomrule|endhead|endfirsthead|endfoot|endlastfoot)|\\\\(cline|cmidrule)(\\([^)]*\\))?\\{[^}]*\\}", "");
                    if (row.Trim().Length == 0) continue;
                    var cells = new List<List<RichInline>>();
                    foreach (string cell in Split(row, "&")) {
                        string c = Regex.Replace(cell, "\\\\multicolumn\\{[^}]*\\}\\{[^}]*\\}", "").Replace("\\multirow", "\\relax");
                        c = Regex.Replace(c, "\\\\relax\\{[^}]*\\}\\{[^}]*\\}", "");
                        var reader = new Reader(ctx, c) { Inline = true }; reader.Run();
                        cells.Add(reader.Writer.Trimmed());
                    }
                    if (rows.Count == 0 && ruleAfter) header = true;
                    rows.Add(cells);
                }
                if (rows.Count == 0) return;
                if (header) foreach (var cell in rows[0]) foreach (var r in cell) r.Style |= InlineStyle.Bold;
                Writer.Add(new RichBlock(BlockKind.Table) { Rows = rows, HeaderRow = header });
            }
            static List<string> Split(string text, string separator) {
                var parts = new List<string>();
                int depth = 0, start = 0;
                for (int k = 0; k < text.Length; k++) {
                    char c = text[k];
                    if (c == '\\' && string.CompareOrdinal(text, k, separator, 0, separator.Length) != 0) { k++; continue; }
                    if (c == '{') depth++;
                    else if (c == '}') depth--;
                    else if (depth == 0 && string.CompareOrdinal(text, k, separator, 0, separator.Length) == 0) {
                        // An escaped & (\&) is text.
                        if (separator == "&" && k > 0 && text[k - 1] == '\\') continue;
                        parts.Add(text.Substring(start, k - start)); k += separator.Length - 1; start = k + 1;
                    }
                }
                parts.Add(text.Substring(start));
                return parts;
            }
        }
    }
}
