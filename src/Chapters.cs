using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WRead {
    public class TextChapter {
        public string Heading, Body;
        // False for the text before the first heading, which is titled after the book.
        public bool Detected;
        // The formatted content when the chapter comes from a formatted document (Word, Markdown…), otherwise null.
        public List<RichBlock> Blocks;
    }

    // Finds chapter headings in plain text.
    //  - Headings that need no context: 第十二章, 第 3 回, 第一部分, 卷三, 上卷, Chapter 12, Part IV, Book One,
    //    and named sections such as 序章, 楔子, 番外一, 后记, Prologue, Epilogue.
    //  - Bare numbering (一、 / 001 标题 / （三） / IV) also appears in ordinary lists, so it only counts when
    //    one numbering style runs in order through the book with real text between the numbers.
    // Decorations such as 【】, ===, ★ and full-width indentation are removed from the heading.
    // A run of three or more headings with no text between them is a table of contents and becomes one page.
    public static partial class Chapters {
        const int MaxHeading = 70, MaxShort = 40, MaxGlued = 30, MinChapterGap = 100;
        const RegexOptions Fast = RegexOptions.Compiled | RegexOptions.CultureInvariant;
        const RegexOptions FastNoCase = Fast | RegexOptions.IgnoreCase;
        const string Num = "[0-9０-９零〇○一二三四五六七八九十百千万两壹贰叁肆伍陆柒捌玖拾佰仟萬兩貳參廿卅卌]+";
        const string SmallHan = "[零〇○一二三四五六七八九十百千两]{1,6}";
        const string Words = "(?:(?:twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety)(?:[-\\s]?(?:one|two|three|four|five|six|seven|eight|nine))?"
            + "|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen"
            + "|one|two|three|four|five|six|seven|eight|nine|(?:one\\s+)?hundred)";
        const string Ornament = "[\\s#=*~_+★☆◆◇■□▲△▼▽●◎※·•\\-—–]+";
        // Characters that may stand between a heading's number and its title.
        const string Separators = ":：.．、,，-—–_·•|｜/\\~～】]〕〗」』》）)【[〔〖「『《（(";
        static readonly char[] SentenceMarks = "，,！!？?；;…：:".ToCharArray();
        static readonly char[] CloseBrackets = { '】', ']', '〕', '〗' };
        static readonly string[] HanDigits = { "零〇○", "一壹", "二两贰兩貳", "三叁參", "四肆", "五伍", "六陆", "七柒", "八捌", "九玖" };

        static readonly Regex Ornaments = new Regex("^" + Ornament + "|" + Ornament + "$", Fast);
        static readonly Regex Spaces = new Regex("\\s+", Fast);
        static readonly Regex Ordinal = new Regex("^第\\s*" + Num + "\\s*(?:部分|章|节|節|回|卷|部|集|篇|幕|话|話|折|册|冊|季)(?<rest>.*)$", Fast);
        static readonly Regex Volume = new Regex("^(?:卷\\s*(?:" + Num + "|之\\s*" + Num + "|首|末|终|終)|[上中下](?:卷|部|篇|册|冊))(?<rest>.*)$", Fast);
        static readonly Regex Named = new Regex("^(?:序章|序言|序幕|序曲|序篇|自序|代序|后序|後序|楔子|引子|引言|前言|题记|題記|开篇|開篇|卷首语|卷首語"
            + "|尾声|尾聲|终章|終章|后记|後記|结语|結語|番外篇|番外|外传|外傳|附录|附錄|完本感言|写在前面|寫在前面|作者的话|作者的話|目\\s?[录錄]|序|跋)"
            + "(?:" + Num + ")?(?<rest>.*)$", Fast);
        static readonly Regex English = new Regex("^(?:chapter|chap\\.?|ch\\.|part|book|volume|vol\\.|section|episode|act|scene)"
            + "(?:\\s*\\d+|\\s+(?<roman>[ivxlcdm]+)|\\s+" + Words + ")(?![a-z0-9])(?<rest>.*)$", FastNoCase);
        static readonly Regex EnglishNamed = new Regex("^(?:prologue|epilogue|preface|foreword|introduction|afterword|interlude|appendix"
            + "|acknowledge?ments|dedication|postscript|table of contents|contents|author['’]s note)(?![a-z])(?<rest>.*)$", FastNoCase);
        static readonly Regex Contents = new Regex("^(?:目\\s?[录錄]|(?:table of )?contents)$", FastNoCase);
        static readonly Regex HanList = new Regex("^(?<n>" + SmallHan + ")(?:(?<sep>[、.．:：])|(?<sep>\\s)|$)", Fast);
        static readonly Regex ParenList = new Regex("^[（(](?<n>" + SmallHan + "|[0-9０-９]{1,4})[)）]", Fast);
        static readonly Regex DigitList = new Regex("^(?:(?<n>[0-9０-９]{1,4})(?<sep>[、.．:：]|\\s)\\s*(?![0-9０-９])\\S|(?<n>0[0-9]{2,3})$)", Fast);
        static readonly Regex RomanList = new Regex("^(?<n>[IVXLCDM]{1,8})(?:(?<sep>\\.)|(?<sep>\\s)\\s*(?=[A-Z])|$)", Fast);
        static readonly Regex Roman = new Regex("^M{0,4}(?:CM|CD|D?C{0,3})(?:XC|XL|L?X{0,3})(?:IX|IV|V?I{0,3})$", FastNoCase);

        class Candidate { public int Number, Position; public string Style, Text; }

        // The cleaned heading if the line is a heading on its own, otherwise null.
        // Bare numbering is not included because it depends on the rest of the book.
        public static string Heading(string line) {
            string s = Clean(line);
            return IsHeading(s) ? s : null;
        }

        public static List<TextChapter> Split(string text, string title) {
            // Keep only heading offsets. Splitting every line and joining each
            // chapter again used several extra copies of large TXT documents.
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var heads = new SortedDictionary<int,string>();
            var candidates = new List<Candidate>();
            for (int start = 0; start < text.Length;) {
                int end = text.IndexOf('\n', start);
                if (end < 0) end = text.Length;
                int length = end - start;
                if (length > 0 && length <= MaxHeading * 3 && text.IndexOf('。', start, length) < 0) {
                    string clean = Clean(text.Substring(start, length));
                    int number; string style;
                    if (IsHeading(clean)) heads[start] = clean;
                    else if (TryNumbered(clean, out number, out style))
                        candidates.Add(new Candidate { Number = number, Position = start, Style = style, Text = clean });
                }
                start = end + 1;
            }
            var numbered = PickNumbering(candidates);
            if (numbered != null && numbered.Count > heads.Count)
                foreach (var c in numbered) heads[c.Position] = c.Text;

            var chunks = new List<TextChapter>();
            string heading = title;
            int bodyStart = 0;
            foreach (var head in heads) {
                AddChapter(chunks, heading, text, bodyStart, head.Key);
                heading = head.Value;
                int newline = text.IndexOf('\n', head.Key);
                bodyStart = newline < 0 ? text.Length : newline + 1;
            }
            AddChapter(chunks, heading, text, bodyStart, text.Length);
            return Tidy(chunks);
        }

        static void AddChapter(List<TextChapter> chapters, string heading, string text, int start, int end) {
            bool detected = start > 0;
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            if (detected || start < end)
                chapters.Add(new TextChapter { Heading = heading, Body = text.Substring(start, end - start), Detected = detected });
        }

        static List<TextChapter> Tidy(List<TextChapter> chunks) {
            var result = new List<TextChapter>();
            for (int i = 0; i < chunks.Count;) {
                if (!chunks[i].Detected || chunks[i].Body.Length > 0) { result.Add(chunks[i++]); continue; }
                int end = i;
                while (end < chunks.Count && chunks[end].Detected && chunks[end].Body.Length == 0) end++;
                if (end - i >= 3) {
                    bool named = Contents.IsMatch(chunks[i].Heading);
                    int first = named ? i + 1 : i;
                    result.Add(new TextChapter {
                        Heading = named ? chunks[i].Heading : "目录", Detected = true,
                        Body = string.Join("\n", chunks.Skip(first).Take(end - first).Select(c => c.Heading))
                    });
                } else {
                    for (int k = i; k < end; k++) {
                        // A heading repeated on the next line, or one at the very end, adds nothing.
                        // Otherwise it is kept as a title page, such as a volume title before its first chapter.
                        if (k + 1 < chunks.Count && !Same(chunks[k].Heading, chunks[k + 1].Heading)) result.Add(chunks[k]);
                    }
                }
                i = end;
            }
            return result;
        }

        static bool Same(string a, string b) { return Spaces.Replace(a, "") == Spaces.Replace(b, ""); }

        static string Clean(string line) {
            string s = Ornaments.Replace(line.Replace("\uFEFF", "").Replace("\u200B", ""), "");
            if (s.Length > 0 && "【[〔〖".IndexOf(s[0]) >= 0) {
                int close = s.IndexOfAny(CloseBrackets);
                s = close > 0 ? s.Substring(1, close - 1) + " " + s.Substring(close + 1) : s.Substring(1);
                s = Ornaments.Replace(s, "");
            }
            return Spaces.Replace(s, " ");
        }

        // Sentences are not headings: no full stop, and no clause left hanging at the end.
        static bool Plausible(string s, int max) {
            if (s.Length == 0 || s.Length > max || s.IndexOf('。') >= 0) return false;
            return "，,；;、".IndexOf(s[s.Length - 1]) < 0;
        }

        static bool IsHeading(string s) {
            if (!Plausible(s, MaxHeading)) return false;
            Match m = Ordinal.Match(s);
            if (m.Success) return ChineseTitle(m.Groups["rest"].Value, true);
            m = Volume.Match(s);
            if (m.Success) return ChineseTitle(m.Groups["rest"].Value, false);
            m = Named.Match(s);
            if (m.Success) {
                string rest = m.Groups["rest"].Value;
                return s.Length <= MaxShort && (rest.StartsWith("之") || ChineseTitle(rest, false));
            }
            if (!char.IsUpper(s[0])) return false;
            m = English.Match(s);
            if (m.Success) {
                string roman = m.Groups["roman"].Value;
                if (roman.Length > 0 && !Roman.IsMatch(roman)) return false;
                // Lower-case Roman numerals are only usual after "chapter"; "Part mix" is not a heading.
                if (roman != roman.ToUpperInvariant() && !s.StartsWith("ch", StringComparison.OrdinalIgnoreCase)) return false;
                return EnglishTitle(m.Groups["rest"].Value);
            }
            m = EnglishNamed.Match(s);
            return m.Success && EnglishTitle(m.Groups["rest"].Value);
        }

        static bool ChineseTitle(string rest, bool allowGlued) {
            if (rest.Length == 0 || char.IsWhiteSpace(rest[0]) || Separators.IndexOf(rest[0]) >= 0) return true;
            // "第一章天色" has no separator; accept it only when the rest reads like a short title.
            return allowGlued && rest.Length <= MaxGlued && rest.IndexOfAny(SentenceMarks) < 0;
        }

        static bool EnglishTitle(string rest) {
            string t = rest.TrimStart();
            if (t.Length == 0 || ":.-–—(".IndexOf(t[0]) >= 0) return true;
            if (t.Length == rest.Length) return false;
            // "Chapter 3 The Storm" is a heading; "Part of the plan" and "Book I was reading" are prose.
            char c = t[0];
            return char.IsUpper(c) || char.IsDigit(c) || c >= '\u2E80' || "\"'“‘".IndexOf(c) >= 0;
        }

        static bool TryNumbered(string s, out int number, out string style) {
            number = 0; style = null;
            if (!Plausible(s, MaxShort)) return false;
            Match m = HanList.Match(s);
            if (m.Success) { number = ParseHan(m.Groups["n"].Value); style = "一" + SeparatorStyle(m.Groups["sep"].Value); return true; }
            m = ParenList.Match(s);
            if (m.Success) {
                string n = m.Groups["n"].Value;
                bool digits = char.IsDigit(n[0]);
                number = digits ? ParseDigits(n) : ParseHan(n); style = digits ? "(1)" : "(一)"; return true;
            }
            m = DigitList.Match(s);
            if (m.Success) { number = ParseDigits(m.Groups["n"].Value); style = "1" + SeparatorStyle(m.Groups["sep"].Value); return true; }
            m = RomanList.Match(s);
            if (m.Success && Roman.IsMatch(m.Groups["n"].Value)) {
                number = ParseRoman(m.Groups["n"].Value); style = "I" + SeparatorStyle(m.Groups["sep"].Value); return true;
            }
            return false;
        }

        static string SeparatorStyle(string sep) {
            if (sep.Length == 0) return "";
            if (char.IsWhiteSpace(sep[0])) return " ";
            return sep == "．" ? "." : sep == "：" ? ":" : sep;
        }

        // Chooses the numbering style that best reads as chapters, or null when none does.
        static List<Candidate> PickNumbering(List<Candidate> candidates) {
            List<Candidate> best = null;
            foreach (var group in candidates.GroupBy(c => c.Style)) {
                var list = group.ToList();
                if (list.Count < 3 || (best != null && list.Count <= best.Count)) continue;
                int moves = list.Count - 1, steps = 0, drops = 0;
                var gaps = new List<long>();
                for (int i = 1; i < list.Count; i++) {
                    if (list[i].Number == list[i - 1].Number + 1) steps++;
                    else if (list[i].Number <= list[i - 1].Number) drops++;
                    gaps.Add(list[i].Position - list[i - 1].Position);
                }
                gaps.Sort();
                // Mostly counting up by one (a few restarts for new volumes), with real text in between.
                if (drops * 10 > moves || steps * 2 < moves || gaps[gaps.Count / 2] < MinChapterGap) continue;
                best = list;
            }
            return best;
        }

        static int HanDigit(char c) {
            for (int i = 0; i < HanDigits.Length; i++) if (HanDigits[i].IndexOf(c) >= 0) return i;
            return -1;
        }

        static int ParseHan(string s) {
            int total = 0, section = 0, digit = 0;
            bool units = s.IndexOfAny("十拾百佰千仟万萬廿卅卌".ToCharArray()) >= 0;
            foreach (char c in s) {
                int d = HanDigit(c);
                if (d >= 0) { digit = units ? d : digit * 10 + d; continue; }
                int lead = digit == 0 ? 1 : digit;
                switch (c) {
                    case '十': case '拾': section += lead * 10; break;
                    case '百': case '佰': section += lead * 100; break;
                    case '千': case '仟': section += lead * 1000; break;
                    case '廿': section += 20; break;
                    case '卅': section += 30; break;
                    case '卌': section += 40; break;
                    case '万': case '萬': total += (section + digit == 0 ? 1 : section + digit) * 10000; section = 0; break;
                }
                digit = 0;
            }
            return total + section + digit;
        }

        static int ParseDigits(string s) {
            int v = 0;
            foreach (char c in s) v = v * 10 + (c >= '０' ? c - '０' : c - '0');
            return v;
        }

        static int ParseRoman(string s) {
            int total = 0;
            for (int i = 0; i < s.Length; i++) {
                int v = RomanValue(s[i]);
                total += i + 1 < s.Length && v < RomanValue(s[i + 1]) ? -v : v;
            }
            return total;
        }

        static int RomanValue(char c) {
            switch (char.ToUpperInvariant(c)) {
                case 'I': return 1; case 'V': return 5; case 'X': return 10; case 'L': return 50;
                case 'C': return 100; case 'D': return 500; default: return 1000;
            }
        }
    }
}
