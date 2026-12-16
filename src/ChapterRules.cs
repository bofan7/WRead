using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WRead {
    // Auto is WRead's own heading detection; the others are the ways EasyPub cuts a TXT file.
    public enum ChapterMode { Auto, Simple, Pattern, Length }

    // How a text is cut into chapters. Saved with the settings, so fields are public.
    public sealed class ChapterRule {
        public ChapterMode Mode;
        // Simple rule: what comes before the number, which digits it uses, and the word after it, as in 第十二章.
        // Prefix and Suffix are regular-expression pieces, so "[第卷]" means either character.
        public string Prefix = "第";
        public int Numbers;
        public string Suffix = "[章回卷节集部]";
        // Headings may start after spaces or full-width indentation.
        public bool LeadingSpace = true;
        // Another expression for headings the simple rule cannot describe, such as 序言 or 后记. Empty for none.
        public string Extra = "";
        // Pattern: a regular expression that a heading line matches.
        public string Pattern = Patterns[0];
        // Length: the number of equal parts.
        public int Parts = 10;

        public static readonly string[] Prefixes = { "第", "卷", "[第卷]" };
        public static readonly string[] Suffixes = { "章", "回", "卷", "节", "集", "部", "[章回卷节集部]" };
        // The number styles of the simple rule: mixed, Chinese only, Arabic only.
        static readonly string[] NumberClasses = {
            "[0-9０-９零〇○一二三四五六七八九十百千万两]+", "[零〇○一二三四五六七八九十百千万两]+", "[0-9０-９]+" };
        // EasyPub's preset expressions.
        public static readonly string[] Patterns = { @"^\s*[第卷][0123456789一二三四五六七八九十零〇百千两]*[章回部节集卷].*", @"^\s*Chapter\s*[0123456789]*" };
        public static readonly string[] Extras = { @"^\s*(简介|序言|序[1-9]|序曲|后记|尾声)", @"^\s*(前言|自序|附录)" };

        public ChapterRule Copy() { return (ChapterRule)MemberwiseClone(); }

        // The regular expression the simple rule stands for.
        public string SimplePattern {
            get {
                return "^" + (LeadingSpace ? "[\\s\u3000]*" : "") + "(?:" + (Prefix ?? "") + ")\\s*"
                    + NumberClasses[Math.Max(0, Math.Min(NumberClasses.Length - 1, Numbers))] + "\\s*(?:" + (Suffix ?? "") + ")";
            }
        }
        // Why the rule cannot be used, or null when it can.
        public string Problem {
            get {
                if (Mode == ChapterMode.Length) return Parts >= 1 && Parts <= 9999 ? null : Lang.L("份数应在 1 到 9999 之间。", "Use 1 to 9999 parts.");
                if (Mode == ChapterMode.Simple) return Check(SimplePattern) ?? (string.IsNullOrEmpty(Extra) ? null : Check(Extra));
                if (Mode == ChapterMode.Pattern) return string.IsNullOrEmpty(Pattern) ? Lang.L("请输入正则表达式。", "Enter a regular expression.") : Check(Pattern);
                return null;
            }
        }
        static string Check(string pattern) {
            try { new Regex(pattern); return null; } catch (ArgumentException ex) { return Lang.L("表达式有误：", "The expression is not valid: ") + ex.Message; }
        }
    }

    public static partial class Chapters {
        // Lines longer than this are body text whatever a rule says.
        const int MaxRuleLine = 100;
        static readonly TimeSpan RuleTimeout = TimeSpan.FromSeconds(2);

        // Cuts the text by the rule. Auto uses WRead's own detection.
        public static List<TextChapter> Split(string text, string title, ChapterRule rule) {
            if (rule == null || rule.Mode == ChapterMode.Auto) return Split(text, title);
            string problem = rule.Problem;
            if (problem != null) throw new ArgumentException(problem);
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (rule.Mode == ChapterMode.Length) return SplitLength(lines, title, rule.Parts);
            var options = RegexOptions.CultureInvariant;
            var main = new Regex(rule.Mode == ChapterMode.Simple ? rule.SimplePattern : rule.Pattern, options, RuleTimeout);
            var extra = rule.Mode == ChapterMode.Simple && !string.IsNullOrEmpty(rule.Extra) ? new Regex(rule.Extra, options, RuleTimeout) : null;
            var chunks = new List<TextChapter>();
            string heading = title;
            bool detected = false;
            var body = new StringBuilder();
            foreach (string line in lines) {
                string s = line.Replace("\uFEFF", "");
                bool head = false;
                if (s.Trim().Length > 0 && s.Length <= MaxRuleLine) {
                    try { head = main.IsMatch(s) || (extra != null && extra.IsMatch(s)); }
                    catch (RegexMatchTimeoutException) { throw new ArgumentException(Lang.L("表达式太复杂，匹配超时。", "The expression is too slow to match.")); }
                }
                if (!head) { body.Append(line).Append('\n'); continue; }
                Flush(chunks, heading, body, detected);
                string cleaned = Clean(s);
                heading = cleaned.Length > 0 ? cleaned : s.Trim(); detected = true;
            }
            Flush(chunks, heading, body, detected);
            return Tidy(chunks);
        }

        static void Flush(List<TextChapter> chunks, string heading, StringBuilder body, bool detected) {
            string text = body.ToString().Trim();
            body.Clear();
            if (detected || text.Length > 0) chunks.Add(new TextChapter { Heading = heading, Body = text, Detected = detected });
        }

        // Equal parts by length, cut at line ends and named 第一部分, 第二部分, …; one part keeps the book title.
        static List<TextChapter> SplitLength(string[] lines, string title, int parts) {
            long total = lines.Sum(l => (long)l.Length + 1);
            var result = new List<TextChapter>();
            var body = new StringBuilder();
            long done = 0;
            for (int i = 0; i < lines.Length; i++) {
                body.Append(lines[i]).Append('\n');
                done += lines[i].Length + 1;
                bool cut = result.Count < parts - 1 && done * parts >= total * (result.Count + 1);
                if (cut || i == lines.Length - 1) {
                    string text = body.ToString().Trim();
                    body.Clear();
                    if (text.Length == 0) continue;
                    result.Add(new TextChapter { Heading = parts == 1 ? title : "第" + HanNumber(result.Count + 1) + "部分", Body = text, Detected = parts > 1 });
                }
            }
            return result;
        }

        // 1 → 一, 12 → 十二, 105 → 一百零五, up to 9999.
        public static string HanNumber(int n) {
            const string digits = "零一二三四五六七八九";
            if (n <= 0 || n > 9999) return n.ToString();
            if (n < 10) return digits[n].ToString();
            if (n < 20) return "十" + (n % 10 == 0 ? "" : digits[n % 10].ToString());
            var s = new StringBuilder();
            int[] units = { 1000, 100, 10, 1 };
            string names = "千百十";
            bool zero = false;
            for (int i = 0; i < units.Length; i++) {
                int d = n / units[i] % 10;
                if (d == 0) { if (s.Length > 0) zero = true; continue; }
                if (zero) { s.Append('零'); zero = false; }
                s.Append(digits[d]);
                if (i < 3) s.Append(names[i]);
            }
            return s.ToString();
        }

        // Folds chapter `index` into the one before: its heading becomes a line of text again.
        public static void Merge(List<TextChapter> chapters, int index) {
            if (index <= 0 || index >= chapters.Count) return;
            var before = chapters[index - 1];
            var c = chapters[index];
            before.Body = (before.Body + "\n" + c.Heading + "\n" + c.Body).Trim();
            // Formatted chapters stay formatted, with the merged chapter's title as a heading inside.
            if (before.Blocks != null && c.Blocks != null) {
                var heading = new RichBlock(BlockKind.Heading) { Level = 2 };
                heading.Inlines.Add(new RichInline(c.Heading, InlineStyle.None));
                before.Blocks = before.Blocks.Concat(new[] { heading }).Concat(c.Blocks).ToList();
            } else before.Blocks = null;
            chapters.RemoveAt(index);
        }

        // Folds chapters with fewer characters of text than minimum into the chapter before them.
        // Title pages (a heading with no text, such as a volume title) are kept.
        public static int MergeShort(List<TextChapter> chapters, int minimum) {
            if (minimum <= 0) return 0;
            int merged = 0;
            for (int i = chapters.Count - 1; i >= 1; i--) {
                int length = chapters[i].Body.Length;
                if (length > 0 && length < minimum) { Merge(chapters, i); merged++; }
            }
            return merged;
        }
    }
}
