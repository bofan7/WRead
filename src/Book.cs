using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;

namespace WRead {
    public class LeafPage {
        public string Heading, Body;
        public bool StartsChapter;
        // Formatted content (Markdown, Word, EPUB and so on), or null for plain text. Body is then its plain text (RichText.Plain).
        public List<RichBlock> Blocks;
        public LeafPage(string heading, string body, bool first = true) { Heading = heading; Body = body; StartsChapter = first; }
        public LeafPage(string heading, List<RichBlock> blocks, bool first) { Heading = heading; Blocks = blocks; Body = RichText.Plain(blocks); StartsChapter = first; }
    }
    public struct SearchHit {
        public int Page, Start;
        public bool InHeading;
    }
    // A match as the search results list shows it: the sentence around it, split at the match.
    // Chapter is set on the first match of each chapter, for the heading above it.
    public sealed class SearchResult {
        public SearchHit Hit;
        public string Chapter { get; set; }
        public string Before { get; set; }
        public string Match { get; set; }
        public string After { get; set; }
    }
    // A document: its pages of text, or a PDF. PDF loading and rendering are per platform (PdfWindows.cs, and the macOS app).
    public partial class Book {
        public string Key, Title, Type;
        public List<LeafPage> Pages = new List<LeafPage>();
        public int Count { get { return IsPdf ? PdfPageCount : Pages.Count; } }
        public bool IsSample { get { return Key == "@field-notes"; } }
        public static Book Sample() {
            var book = new Book { Key = "@field-notes", Title = "草木观察手记", Type = "示例读本" };
            book.Pages.Add(new LeafPage("银杏，一枚秋天的折扇", "捡起一枚银杏叶，迎着天光看，细脉从叶柄处分开，向扇缘延伸。叶面没有一条醒目的主脉，只有许多条细线，一路分岔，一路向外生长。\n\n同一棵树上的叶子也有各自的轮廓。有的扇缘平缓，有的中央深深凹下，仿佛两片小小的翅膀。将两枚叶柄对齐，这些微小的差别便清晰起来。"));
            book.Pages.Add(new LeafPage("香樟与一阵清风", "午后的风沿街角拐进来，香樟的叶子一齐翻了个面。先看叶背，再看叶面，光泽和颜色的差别，比远望树冠时更分明。\n\n我在台阶边拾起一枚落叶，沿着叶柄向上找，在叶片下部能看见几条清晰的脉络。把它放在薄纸下面，用铅笔侧锋轻扫，纸上慢慢浮起另一枚叶子。\n\n回家翻开手记，纸页里夹着轻微的香气。那阵风早已走远，留下的轮廓却还在。"));
            book.Pages.Add(new LeafPage("竹影穿过窗台", "窗边的竹子不时碰到玻璃。抬眼去看，只是一丛寻常的绿；摊开纸，才发现每一节竹秆都给影子划下了停顿。\n\n我描下一条枝，又描下另一条。光线缓缓移动，最先描好的叶尖已经偏到铅笔线外。于是我留下两道轮廓，在旁边写下相隔的时间。\n\n原来一页观察记录也可以记住风。"));
            book.Pages.Add(new LeafPage("雨后，石阶上的苔", "雨水退去后，背阴的石阶还亮着一层绿。蹲下来，原本平滑的一片颜色变成高低不一的细小枝叶。\n\n我沿石缝画了一条线，把有水和将干的两处分别涂上颜色。手记里的绿色从来不够用，一支铅笔反而能记下更多层次。\n\n离开时我绕开那一级台阶，让这片小小的风景留在原处。"));
            return book;
        }
        // Words in the whole book, counted as Word does: each Chinese (or Japanese or Korean) character is one,
        // each run of letters or digits is one, and punctuation and spaces count for nothing. Chapter titles count once.
        // Worked out once; a PDF's pages must have their text first (PdfTextRead on Windows).
        int words = -1;
        public int WordCount() {
            if (words < 0) {
                long n = 0;
                foreach (var p in Pages) { if (p.StartsChapter) n += CountWords(p.Heading); n += CountWords(p.Body); }
                words = (int)Math.Min(int.MaxValue, n);
            }
            return words;
        }
        // For the bottom bar: 3,456 字 or 12.3 万字 (1,234 万字 for very long books); 123,456 words in English.
        public static string WordsLabel(int n) {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            if (Lang.English) return n.ToString("N0", c) + (n == 1 ? " word" : " words");
            if (n < 10000) return n.ToString("N0", c) + " 字";
            double wan = n / 10000.0;
            return (wan < 1000 ? wan.ToString("0.#", c) : Math.Round(wan).ToString("N0", c)) + " 万字";
        }
        public static int CountWords(string text) {
            if (string.IsNullOrEmpty(text)) return 0;
            int n = 0;
            bool inWord = false;
            for (int i = 0; i < text.Length; i++) {
                char c = text[i];
                bool wide = (c >= 0x3400 && c <= 0x9FFF) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF);
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) {
                    int code = char.ConvertToUtf32(c, text[i + 1]); i++;
                    // Rare characters (CJK extensions B and later) are written as two UTF-16 units.
                    if (code >= 0x20000 && code <= 0x3FFFF) { n++; inWord = false; continue; }
                    if (!inWord) n++; inWord = true; continue;
                }
                if (wide) { n++; inWord = false; }
                else if (char.IsLetterOrDigit(c)) { if (!inWord) n++; inWord = true; }
                // An apostrophe or hyphen between letters keeps a word together: don't, well-known.
                else if ((c == '\'' || c == '\u2019' || c == '-') && inWord && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1])) { }
                else inWord = false;
            }
            return n;
        }
        public static async Task<Book> Open(string path) {
            var book = new Book { Key = Path.GetFullPath(path), Title = Path.GetFileNameWithoutExtension(path), Type = Path.GetExtension(path).TrimStart('.').ToUpperInvariant() };
            switch (Formats.Kind(book.Type)) {
                case "pdf": await book.OpenPdf(book.Key); break;
                case "text": await Task.Run(() => book.ReadText(path)); break;
                case "code": await Task.Run(() => book.AddRich(Formats.Code(path))); break;
                case "rich": await Task.Run(() => book.AddRich(Formats.Read(path))); break;
                default: throw new InvalidDataException(Formats.Unsupported(path));
            }
            if (book.Count == 0) throw new InvalidDataException(Lang.L("文档中没有可阅读的页面或文字。", "The document has no pages or text to read."));
            return book;
        }
        // A TXT file's text: UTF-8 (with or without BOM), UTF-16 with BOM, otherwise GBK.
        public static string ReadAllText(string path) {
            if (new FileInfo(path).Length > 40L * 1024 * 1024) throw new InvalidDataException(Lang.L("TXT 文件超过 40 MB。", "The TXT file is larger than 40 MB."));
            byte[] bytes = File.ReadAllBytes(path);
            try {
                using (var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true)) return reader.ReadToEnd();
            } catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(bytes); }
        }
        void ReadText(string path) {
            string content = ReadAllText(path);
            foreach (var chapter in Chapters.Split(content, Title)) {
                // A heading with no text of its own (such as a volume title) still gets a page and a contents entry.
                if (chapter.Body.Length == 0) Pages.Add(new LeafPage(chapter.Heading, ""));
                else AddText(chapter.Heading, chapter.Body);
            }
        }
        void AddText(string heading, string text) {
            text = text.Replace("\r", "").Trim();
            bool first = true;
            for (int offset = 0; offset < text.Length;) {
                int end = Math.Min(text.Length, offset + 1100);
                if (end < text.Length) {
                    int line = text.LastIndexOfAny(new char[] { '\n', '。', '！', '？', '.', ' ' }, end - 1, end - offset);
                    if (line > offset + 540) end = line + 1;
                    if (char.IsHighSurrogate(text[end - 1])) --end;
                }
                Pages.Add(new LeafPage(heading, text.Substring(offset, end - offset).Trim(), first));
                first = false; offset = end;
            }
        }
        // Page size for formatted text, in RichBlock.Units: about as much as a plain text page holds.
        const int RichPage = 1100;
        void AddRich(RichDocument doc) {
            if (!string.IsNullOrEmpty(doc.Title)) Title = doc.Title;
            foreach (var chapter in doc.Chapters) AddRich(chapter);
        }
        // Lays a chapter out on pages. Long paragraphs are split at sentence ends; a heading never ends a page.
        void AddRich(RichChapter chapter) {
            var page = new List<RichBlock>();
            int units = 0;
            bool first = true;
            foreach (var block in chapter.Blocks)
                foreach (var piece in RichText.Pieces(block, 1000)) {
                    int u = Math.Max(1, piece.Units);
                    if (page.Count > 0 && units + u > RichPage) {
                        var carry = new List<RichBlock>();
                        while (page.Count > 1 && page[page.Count - 1].Kind == BlockKind.Heading) { carry.Insert(0, page[page.Count - 1]); page.RemoveAt(page.Count - 1); }
                        Pages.Add(new LeafPage(chapter.Heading, page, first));
                        first = false;
                        page = carry; units = carry.Sum(b => b.Units);
                    }
                    page.Add(piece); units += u;
                }
            if (page.Count > 0 || first) Pages.Add(new LeafPage(chapter.Heading, page, first));
        }
        // Case-insensitive matches in reading order: a page's chapter title (shown on its first page) before its text.
        // A PDF's pages have the text read from the file (PdfText.cs), and no titles.
        public List<SearchHit> Find(string query, int max) {
            var hits = new List<SearchHit>();
            if (string.IsNullOrEmpty(query)) return hits;
            for (int n = 0; n < Pages.Count && hits.Count < max; n++) {
                if (Pages[n].StartsChapter) Scan(hits, n, true, Pages[n].Heading, query, max);
                Scan(hits, n, false, Pages[n].Body, query, max);
            }
            return hits;
        }
        static void Scan(List<SearchHit> hits, int page, bool heading, string text, string query, int max) {
            for (int i = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); i >= 0 && hits.Count < max;
                 i = text.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase))
                hits.Add(new SearchHit { Page = page, Start = i, InHeading = heading });
        }
        // Most characters shown before and after a match when its sentence is longer.
        public const int SnippetBefore = 36, SnippetAfter = 80;
        const string SentenceEnds = "\n。！？!?", Closers = "”’」』）)】\"'";
        static bool Ends(string text, int i) {
            char c = text[i];
            return SentenceEnds.IndexOf(c) >= 0 || (c == '.' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])));
        }
        // The results list for Find's matches, in the same order, so result i is hit i.
        public List<SearchResult> Results(List<SearchHit> hits, int length) {
            var results = new List<SearchResult>(hits.Count);
            int chapter = -1;
            foreach (var hit in hits) {
                int first = hit.Page;
                // PDF matches are grouped by page.
                if (!IsPdf) while (first > 0 && !Pages[first].StartsChapter) first--;
                var result = Snippet(hit, length);
                if (first != chapter) { result.Chapter = IsPdf ? Lang.L("第 " + (first + 1) + " 页", "Page " + (first + 1)) : Pages[first].Heading; chapter = first; }
                results.Add(result);
            }
            return results;
        }
        // The sentence holding a match, cut short with "…" where it runs past the limits.
        public SearchResult Snippet(SearchHit hit, int length) {
            string text = hit.InHeading ? Pages[hit.Page].Heading : Pages[hit.Page].Body;
            int s = Math.Min(hit.Start, text.Length), e = Math.Min(text.Length, s + length);
            int from = s;
            while (from > 0 && s - from < SnippetBefore && !Ends(text, from - 1)) from--;
            bool cutStart = from > 0 && !Ends(text, from - 1);
            if (cutStart && char.IsLowSurrogate(text[from])) from++;
            // A closing quote straight after the previous sentence's full stop belongs to that sentence.
            if (!cutStart && from > 0 && text[from - 1] != '\n') while (from < s && Closers.IndexOf(text[from]) >= 0) from++;
            while (from < s && char.IsWhiteSpace(text[from])) from++;
            int to = e;
            while (to < text.Length && to - e < SnippetAfter && !Ends(text, to)) to++;
            bool cutEnd = false;
            if (to < text.Length && text[to] != '\n' && Ends(text, to)) {
                // Keep the full stop, any marks after it (such as "？！") and closing quotes.
                to++;
                while (to < text.Length && text[to] != '\n' && SentenceEnds.IndexOf(text[to]) >= 0) to++;
                while (to < text.Length && Closers.IndexOf(text[to]) >= 0) to++;
            } else if (to < text.Length && text[to] != '\n') {
                cutEnd = true;
                if (to > e && char.IsLowSurrogate(text[to])) to--;
            }
            return new SearchResult {
                Hit = hit,
                Before = (cutStart ? "…" : "") + text.Substring(from, s - from),
                Match = text.Substring(s, e - s),
                After = text.Substring(e, to - e).TrimEnd() + (cutEnd ? "…" : "")
            };
        }
    }
    public class History {
        public string Path; public string Title; public int Page; public double Offset; public List<int> Marks = new List<int>();
    }
    public class Preferences {
        public string[] PaperColors = new string[3], TextColors = new string[3];
        public int Theme, Zoom, FontSize = 18, Layout;
        public bool Serif = true, Remember = true;
        public double LineHeight = 1.85;
        public double NavWidth; // 0 = default width for the window size
        public List<History> Recent = new List<History>();
        public List<string> Tabs = new List<string>(); // open documents, in tab order
        public string ReadingDay; // yyyy-MM-dd of the reading day, which starts at 2:00
        public double ReadingSeconds; // time read on that day
        public bool RestReminder = true; // remind to rest the eyes every 30 minutes of reading
        public bool CountTime = true; // count and show today's reading time
        public bool Kai; // body text in KaiTi; overrides Serif
        public string BodyFamily; // a body font chosen from the installed ones; overrides Serif and Kai while installed
        public string Language = "zh"; // interface language: "zh" (default) or "en"
        public ConvertSettings Converter = new ConvertSettings(); // the format converter's last choices
        static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        [XmlIgnore] public string DirectoryPath = Path.Combine(AppData, "WRead");
        // Settings from before the app was renamed from LeafReader. Read once; saving writes to the new folder.
        public static string LegacyDirectory = Path.Combine(AppData, "LeafReader");
        public static Preferences Read(string directory = null, string legacy = null) {
            var defaults = new Preferences();
            if (directory != null) defaults.DirectoryPath = directory;
            if (directory == null) legacy = LegacyDirectory;
            string file = Path.Combine(defaults.DirectoryPath, "reader.xml");
            if (legacy != null && !File.Exists(file)) file = Path.Combine(legacy, "reader.xml");
            try {
                using (var f = File.OpenRead(file)) {
                    var loaded = (Preferences)new XmlSerializer(typeof(Preferences)).Deserialize(f);
                    loaded.DirectoryPath = defaults.DirectoryPath;
                    return loaded;
                }
            } catch { return defaults; }
        }
        public void Save() {
            Directory.CreateDirectory(DirectoryPath);
            string filePath = Path.Combine(DirectoryPath, "reader.xml");
            var tmp = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
            try {
                using (var f = File.Create(tmp)) new XmlSerializer(typeof(Preferences)).Serialize(f, this);
                if (File.Exists(filePath)) File.Replace(tmp, filePath, null); else File.Move(tmp, filePath);
            } finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
