using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WRead {
    // Formatted documents (Markdown, LaTeX, Word, HTML, EPUB, MOBI, FB2, RTF, ODT) are read into blocks:
    // paragraphs, headings, lists, quotes, code, tables, pictures and formulas, each holding styled text.
    // A page's plain text, used for search and copying, is the text of its paragraphs joined by "\n":
    // every text block is one paragraph, a table one paragraph per cell, pictures and rules none.
    // A "\n" inside a paragraph is a line break.
    [Flags]
    public enum InlineStyle { None = 0, Bold = 1, Italic = 2, Code = 4, Strike = 8, Underline = 16, Super = 32, Sub = 64, Math = 128, Small = 256 }

    public sealed class RichInline {
        public string Text;
        public InlineStyle Style;
        public string Link;
        public RichInline(string text, InlineStyle style) { Text = text; Style = style; }
    }

    public enum BlockKind { Paragraph, Heading, Quote, Code, Item, Image, Rule, Table, Math, Caption, Note }

    public sealed class RichImage {
        public byte[] Data;
        // Reads the picture when it is first shown, so a book full of pictures does not load them all at once.
        public Func<byte[]> Loader;
        public string Alt;
        // Width as a share of the text column (0 to 1), as LaTeX's width=0.5\textwidth gives it, or 0.
        public double Fraction;
        // The picture's bytes. Pictures with a loader are read again each time, not kept, so memory stays low.
        public byte[] Bytes {
            get {
                if (Data != null || Loader == null) return Data;
                try { return Loader(); } catch (Exception) { return null; }
            }
        }
        // Size the document asks for, in pixels at 96 dpi, or 0 when it does not say.
        public double Width, Height;
    }

    public sealed class RichBlock {
        public BlockKind Kind;
        public List<RichInline> Inlines = new List<RichInline>();
        // Heading level (1 is the largest), or the depth of a list item or quote (0 is the outermost).
        public int Level;
        // List items: numbered or bulleted, and the number. Continued: the rest of an item split across pages.
        public bool Ordered, Continued, Centered;
        public int Number;
        public RichImage Image;
        // Table cells, row by row; the first row is a header row when HeaderRow is set.
        public List<List<List<RichInline>>> Rows;
        public bool HeaderRow;
        // An equation number shown at the right of a formula, such as "(3)".
        public string Tag;

        public RichBlock(BlockKind kind) { Kind = kind; }
        public string Text { get { return Join(Inlines); } }
        public static string Join(IEnumerable<RichInline> inlines) { return string.Concat(inlines.Select(i => i.Text)); }
        public bool HasText { get { return Kind != BlockKind.Image && Kind != BlockKind.Rule; } }
        // The paragraphs this block adds to the page's text.
        public IEnumerable<string> Paragraphs() {
            if (Kind == BlockKind.Image || Kind == BlockKind.Rule) yield break;
            if (Kind == BlockKind.Table) { foreach (var row in Rows) foreach (var cell in row) yield return Join(cell); yield break; }
            yield return Text;
        }
        // Rough size on the page, to fill pages evenly: a Chinese character counts 1, a narrower Latin letter 1/2.
        public int Units {
            get {
                switch (Kind) {
                    case BlockKind.Image: return 450;
                    case BlockKind.Rule: return 20;
                    case BlockKind.Table: return Paragraphs().Sum(p => Width(p)) + 30 * Rows.Count;
                    case BlockKind.Math: return 60 + Text.Length;
                    case BlockKind.Heading: return 60 + Width(Text);
                    default: return Width(Text);
                }
            }
        }
        static int Width(string s) {
            int wide = 0;
            foreach (char c in s) if (BlockWriter.Wide(c)) wide++;
            return wide + (s.Length - wide + 1) / 2;
        }
    }

    public sealed class RichChapter {
        public string Heading;
        public List<RichBlock> Blocks = new List<RichBlock>();
        // False for text before the first heading, which is titled after the book.
        public bool Detected = true;
    }

    public sealed class RichDocument {
        public string Title, Author;
        public List<RichChapter> Chapters = new List<RichChapter>();
    }

    // Collects styled text into blocks while a document is read: text is added with the style in force,
    // and EndBlock turns what has been collected into a block of the given kind.
    public sealed class BlockWriter {
        public readonly List<RichBlock> Blocks = new List<RichBlock>();
        readonly List<RichInline> pending = new List<RichInline>();
        // Keep white space as it is (code), instead of folding runs of spaces and line ends into one space.
        public bool Preserve;

        public bool Empty { get { return pending.All(i => i.Text.Trim().Length == 0); } }
        public void Text(string text, InlineStyle style, string link) {
            if (string.IsNullOrEmpty(text)) return;
            if (!Preserve) text = Fold(text);
            if (text.Length == 0) return;
            var last = pending.Count > 0 ? pending[pending.Count - 1] : null;
            if (last != null && last.Style == style && last.Link == link) last.Text += text;
            else { var r = new RichInline(text, style); r.Link = link; pending.Add(r); }
        }
        public void Text(string text, InlineStyle style) { Text(text, style, null); }
        public void Break() { var r = new RichInline("\n", InlineStyle.None); pending.Add(r); }

        // Runs of white space become one space; a line end between Chinese characters disappears, as in print.
        static string Fold(string s) {
            var b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                if (c == '\u00A0' || c == '\u3000') { b.Append(c); continue; }
                if (!char.IsWhiteSpace(c)) { b.Append(c); continue; }
                bool newline = false;
                int j = i;
                while (j < s.Length && char.IsWhiteSpace(s[j]) && s[j] != '\u00A0' && s[j] != '\u3000') { if (s[j] == '\n' || s[j] == '\r') newline = true; j++; }
                char before = b.Length > 0 ? b[b.Length - 1] : ' ', after = j < s.Length ? s[j] : ' ';
                if (!(newline && Wide(before) && Wide(after))) b.Append(' ');
                i = j - 1;
            }
            return b.ToString();
        }
        public static bool Wide(char c) { return c >= 0x2E80 && c <= 0x9FFF || c >= 0xF900 && c <= 0xFAFF || c >= 0xFF00 && c <= 0xFFEF || c >= 0x3000 && c <= 0x303F; }

        // Ends the paragraph being collected. Empty paragraphs are dropped.
        public RichBlock EndBlock(BlockKind kind, int level) {
            var inlines = Trimmed();
            if (inlines.Count == 0) return null;
            var b = new RichBlock(kind) { Level = level, Inlines = inlines };
            Blocks.Add(b);
            return b;
        }
        // The collected text without leading and trailing white space, and with no line breaks at its ends.
        public List<RichInline> Trimmed() {
            var list = pending.Where(i => i.Text.Length > 0).ToList();
            pending.Clear();
            if (Preserve) {
                while (list.Count > 0 && list[list.Count - 1].Text.Trim('\n', '\r').Length == 0) list.RemoveAt(list.Count - 1);
                if (list.Count > 0) list[list.Count - 1].Text = list[list.Count - 1].Text.TrimEnd('\n', '\r', ' ', '\t');
                while (list.Count > 0 && list[0].Text.Trim('\n', '\r').Length == 0) list.RemoveAt(0);
                if (list.Count > 0) list[0].Text = list[0].Text.TrimStart('\n', '\r');
                return list.Where(i => i.Text.Length > 0).ToList();
            }
            while (list.Count > 0 && list[0].Text.Trim().Length == 0) list.RemoveAt(0);
            while (list.Count > 0 && list[list.Count - 1].Text.Trim().Length == 0) list.RemoveAt(list.Count - 1);
            if (list.Count == 0) return list;
            list[0].Text = list[0].Text.TrimStart(' ', '\t', '\n', '\r');
            list[list.Count - 1].Text = list[list.Count - 1].Text.TrimEnd(' ', '\t', '\n', '\r');
            // No space at a line break's sides.
            for (int i = 0; i < list.Count; i++) {
                if (list[i].Text != "\n") continue;
                if (i > 0) list[i - 1].Text = list[i - 1].Text.TrimEnd(' ');
                if (i + 1 < list.Count) list[i + 1].Text = list[i + 1].Text.TrimStart(' ');
            }
            return list.Where(i => i.Text.Length > 0).ToList();
        }
        public void Add(RichBlock block) { if (block != null) Blocks.Add(block); }
    }

    public static class RichText {
        // A page's plain text, for search, copying and conversion.
        public static string Plain(IEnumerable<RichBlock> blocks) { return string.Join("\n", blocks.SelectMany(b => b.Paragraphs())); }

        // Splits blocks into chapters at their headings: the largest level that occurs more than once.
        // A single largest heading at the very top is the document's title. Without headings, short
        // paragraphs that read as chapter titles (第十二章, Chapter 3, 后记 …) are used, as for TXT.
        public static List<RichChapter> Cut(List<RichBlock> blocks, string title, out string documentTitle) {
            documentTitle = null;
            blocks = blocks.ToList();
            int first = blocks.FindIndex(b => b.Kind == BlockKind.Heading);
            var levels = blocks.Where(b => b.Kind == BlockKind.Heading).GroupBy(b => b.Level).ToDictionary(g => g.Key, g => g.Count());
            if (first >= 0 && levels.Count > 0) {
                int top = levels.Keys.Min();
                bool before = blocks.Take(first).Any(b => b.Kind != BlockKind.Image && b.Text.Trim().Length > 40);
                if (blocks[first].Level == top && levels[top] == 1 && !before && blocks.Count(b => b.Kind == BlockKind.Heading) > 1) {
                    documentTitle = blocks[first].Text.Trim();
                    blocks.RemoveAt(first);
                    levels.Remove(top);
                }
            }
            int split = -1;
            foreach (int level in levels.Keys.OrderBy(l => l)) if (levels[level] >= 2) { split = level; break; }
            if (split < 0 && levels.Count > 0) split = levels.Keys.Min();
            if (split < 0) {
                // No headings: chapter titles written as ordinary short paragraphs.
                var found = blocks.Where(b => b.Kind == BlockKind.Paragraph && b.Text.Length <= 60 && b.Text.IndexOf('\n') < 0 && Chapters.Heading(b.Text) != null).ToList();
                if (found.Count >= 2) {
                    foreach (var b in found) { b.Kind = BlockKind.Heading; b.Level = 1; }
                    split = 1;
                }
            }
            var chapters = new List<RichChapter>();
            var current = new RichChapter { Heading = documentTitle ?? title, Detected = false };
            foreach (var b in blocks) {
                if (b.Kind == BlockKind.Heading && split >= 0 && b.Level <= split) {
                    if (current.Blocks.Count > 0 || current.Detected) chapters.Add(current);
                    string heading = b.Text.Replace('\n', ' ').Trim();
                    current = new RichChapter { Heading = heading.Length > 0 ? heading : title };
                    continue;
                }
                if (b.Kind == BlockKind.Heading && split >= 0) b.Level = Math.Max(1, b.Level - split);
                current.Blocks.Add(b);
            }
            if (current.Blocks.Count > 0 || current.Detected) chapters.Add(current);
            return chapters;
        }

        // Splits a paragraph longer than the limit at sentence ends, so pages fill evenly.
        public static IEnumerable<RichBlock> Pieces(RichBlock b, int limit) {
            bool splittable = b.Kind == BlockKind.Paragraph || b.Kind == BlockKind.Quote || b.Kind == BlockKind.Item || b.Kind == BlockKind.Code || b.Kind == BlockKind.Note;
            string text = b.Text;
            if (!splittable || text.Length <= limit) { yield return b; yield break; }
            int start = 0;
            bool first = true;
            while (start < text.Length) {
                int end = Math.Min(text.Length, start + limit);
                if (end < text.Length) {
                    string marks = b.Kind == BlockKind.Code ? "\n" : "。！？.!?\n";
                    int cut = text.LastIndexOfAny(marks.ToCharArray(), end - 1, end - start);
                    if (cut > start + limit / 2) end = cut + 1;
                    else if (b.Kind != BlockKind.Code) { int space = text.LastIndexOf(' ', end - 1, end - start); if (space > start + limit / 2) end = space + 1; }
                    if (char.IsHighSurrogate(text[end - 1])) end--;
                }
                var piece = new RichBlock(b.Kind) { Level = b.Level, Ordered = b.Ordered, Number = b.Number, Centered = b.Centered, Continued = !first || b.Continued };
                piece.Inlines = Slice(b.Inlines, start, end);
                if (b.Kind != BlockKind.Code) TrimEnds(piece.Inlines);
                if (piece.Inlines.Count > 0) yield return piece;
                first = false;
                start = end;
            }
        }
        static void TrimEnds(List<RichInline> list) {
            if (list.Count == 0) return;
            list[0].Text = list[0].Text.TrimStart(' ', '\n');
            list[list.Count - 1].Text = list[list.Count - 1].Text.TrimEnd(' ', '\n');
            list.RemoveAll(i => i.Text.Length == 0);
        }
        // Characters start to end of the inlines, keeping their styles.
        public static List<RichInline> Slice(List<RichInline> inlines, int start, int end) {
            var result = new List<RichInline>();
            int at = 0;
            foreach (var i in inlines) {
                int s = Math.Max(start, at), e = Math.Min(end, at + i.Text.Length);
                if (e > s) { var r = new RichInline(i.Text.Substring(s - at, e - s), i.Style); r.Link = i.Link; result.Add(r); }
                at += i.Text.Length;
            }
            return result;
        }
    }
}
