using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace WRead {
    public enum BookFormat { Epub, Txt, Pdf }

    // The converter's choices, kept with the settings.
    public sealed class ConvertSettings {
        public ChapterRule Rule = new ChapterRule();
        // Chapters with less text than this are folded into the one before; 0 keeps them all.
        public int MinChapter;
        public BookFormat Format = BookFormat.Epub;
        // Paragraphs start indented by two characters.
        public bool Indent = true;
        // Blank lines between paragraphs are dropped.
        public bool RemoveBlankLines = true;
        // Where converted books go; empty for the source file's folder.
        public string Folder = "";
        public bool OpenAfter = true;
        // EPUB cover: 0 drawn from the title and author, 1 a chosen picture, 2 none.
        public int Cover;
        // PDF body font: 0 serif (SimSun), 1 sans (YaHei), 2 KaiTi.
        public int PdfFont;
    }

    // A book being converted: its text, the chapters it is cut into, and its title and author.
    public sealed class Conversion {
        public string Source { get; private set; }
        public string Type { get; private set; }
        public string Title, Author;
        // The text that chapter rules cut. For an EPUB it is made from its chapters when a rule needs it.
        string text;
        // An EPUB's own chapters, used when the rule is automatic.
        List<TextChapter> own;
        public List<TextChapter> ChapterList { get; private set; }
        public int Characters { get { return ChapterList == null ? 0 : ChapterList.Sum(c => c.Body.Length); } }

        public static async Task<Conversion> Open(string path) {
            var c = new Conversion { Source = Path.GetFullPath(path), Type = Path.GetExtension(path).TrimStart('.').ToUpperInvariant() };
            string name = Path.GetFileNameWithoutExtension(path), author;
            c.Title = TitleFromName(name, out author);
            c.Author = author ?? "";
            switch (Formats.Kind(c.Type)) {
                case "text": c.text = await Task.Run(() => Book.ReadAllText(path)); break;
                case "code": case "rich": {
                    // Formatted documents keep their own chapters and formatting; a chapter rule can still cut their text.
                    bool code = Formats.Kind(c.Type) == "code";
                    var doc = await Task.Run(() => code ? Formats.Code(path) : Formats.Read(path));
                    c.own = doc.Chapters.Select(ch => new TextChapter { Heading = ch.Heading, Blocks = ch.Blocks, Body = RichText.Plain(ch.Blocks), Detected = ch.Detected }).ToList();
                    if (!string.IsNullOrEmpty(doc.Title)) c.Title = doc.Title;
                    if (!string.IsNullOrEmpty(doc.Author)) c.Author = doc.Author;
                    if (c.own.Count == 0 || c.own.All(x => x.Body.Trim().Length == 0 && x.Blocks.All(b => b.Kind != BlockKind.Image)))
                        throw new InvalidDataException(Lang.L("这个文件里没有文字。", "This file has no text."));
                    break;
                }
                case "pdf": {
                    var pages = await Book.PdfText(path);
                    c.text = await Task.Run(() => Unwrap(pages));
                    if (c.text.Trim().Length == 0) throw new InvalidDataException(Lang.L("这个 PDF 没有文字层（多为扫描件或图片），无法转换。", "This PDF has no text (it is probably scanned pages or pictures), so it cannot be converted."));
                    break;
                }
                default: throw new InvalidDataException(Formats.Unsupported(path));
            }
            if (c.Author.Length == 0 && c.text != null) c.Author = AuthorInText(c.text) ?? "";
            return c;
        }

        // The chapters the rule gives, without changing ChapterList, so it can run in the background.
        // The automatic rule keeps an EPUB's own chapters.
        public List<TextChapter> Split(ChapterRule rule, int minChapter) {
            List<TextChapter> list;
            if (own != null && (rule == null || rule.Mode == ChapterMode.Auto))
                list = own.Select(x => new TextChapter { Heading = x.Heading, Body = x.Body, Detected = x.Detected, Blocks = x.Blocks }).ToList();
            else {
                string all = text ?? (text = string.Join("\n", own.Select(x => x.Heading + "\n" + x.Body)));
                list = Chapters.Split(all, Title, rule);
            }
            Chapters.MergeShort(list, minChapter);
            return list;
        }
        public void Cut(ChapterRule rule, int minChapter) { ChapterList = Split(rule, minChapter); }
        public void SetChapters(List<TextChapter> list) { ChapterList = list; }
        public long Bytes { get { try { return new FileInfo(Source).Length; } catch (IOException) { return 0; } } }

        public static string Extension(BookFormat format) { return format == BookFormat.Txt ? ".txt" : format == BookFormat.Pdf ? ".pdf" : ".epub"; }
        // folder\Title.ext, numbered when that file exists or is the source itself.
        public string OutputPath(BookFormat format, string folder) {
            if (string.IsNullOrEmpty(folder)) folder = Path.GetDirectoryName(Source);
            string name = SafeName(Title.Length > 0 ? Title : Path.GetFileNameWithoutExtension(Source));
            string path = Path.Combine(folder, name + Extension(format));
            for (int n = 2; File.Exists(path) || string.Equals(path, Source, StringComparison.OrdinalIgnoreCase); n++)
                path = Path.Combine(folder, name + " (" + n + ")" + Extension(format));
            return path;
        }
        static string SafeName(string name) {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.');
            return name.Length == 0 ? "book" : name.Length > 120 ? name.Substring(0, 120) : name;
        }

        // Writes the book. The cover is a PNG image for EPUB, or null for none.
        // The cover may be a PNG or JPEG image.
        public void Save(string path, BookFormat format, ConvertSettings settings, byte[] cover, PdfFontChoice font) {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
            try {
                if (format == BookFormat.Txt) WriteTxt(temp, settings);
                else if (format == BookFormat.Epub) WriteEpub(temp, settings, cover);
                else PdfBook.Write(temp, Title, Author, ChapterList, settings.Indent, settings.RemoveBlankLines, font);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        // A chapter's paragraphs without their indentation. Kept blank lines come back as empty strings, one per gap.
        public static List<string> Paragraphs(string body, bool removeBlankLines) {
            var result = new List<string>();
            foreach (string raw in body.Replace("\r", "").Split('\n')) {
                string p = raw.Trim().Trim('\u3000', '\u00A0').Trim();
                if (p.Length > 0) result.Add(p);
                else if (!removeBlankLines && result.Count > 0 && result[result.Count - 1].Length > 0) result.Add("");
            }
            while (result.Count > 0 && result[result.Count - 1].Length == 0) result.RemoveAt(result.Count - 1);
            return result;
        }

        void WriteTxt(string path, ConvertSettings s) {
            var w = new StringBuilder();
            string nl = "\r\n";
            w.Append(Title).Append(nl);
            if (Author.Length > 0) w.Append(Lang.L("作者：", "Author: ")).Append(Author).Append(nl);
            foreach (var c in ChapterList) {
                w.Append(nl);
                // The text before the first heading is titled after the book, which is already at the top.
                if (c.Detected) w.Append(c.Heading).Append(nl);
                var paragraphs = Paragraphs(c.Body, s.RemoveBlankLines);
                if (c.Detected && paragraphs.Count > 0) w.Append(nl);
                foreach (string p in paragraphs)
                    w.Append(p.Length > 0 && s.Indent ? "\u3000\u3000" : "").Append(p).Append(nl);
            }
            File.WriteAllText(path, w.ToString(), new UTF8Encoding(true));
        }

        // ---------- EPUB ----------
        static string X(string s) { return SecurityElement.Escape(s ?? "") ?? ""; }
        string Language { get { return Regex.IsMatch(Title + (ChapterList.Count > 0 ? ChapterList[0].Body.Substring(0, Math.Min(400, ChapterList[0].Body.Length)) : ""), "[\u4e00-\u9fff]") ? "zh" : "en"; } }

        void WriteEpub(string path, ConvertSettings s, byte[] cover) {
            string lang = Language, id = "urn:uuid:" + Guid.NewGuid().ToString();
            string modified = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string contentsName = lang == "zh" ? "目录" : "Contents";
            // Entries go straight into the file as they are made, so a book full of pictures is never all in memory.
            using (var zip = new ZipWriter(path)) {
            // The mimetype entry must come first and be stored uncompressed, so readers can recognise the file.
            zip.Add("mimetype", Encoding.ASCII.GetBytes("application/epub+zip"), false);
            Action<string, string> add = (name, content) => zip.Add(name, new UTF8Encoding(false).GetBytes(content), true);
            var media = new Media(zip);
            add("META-INF/container.xml", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">\n"
                + "  <rootfiles><rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles>\n</container>\n");
            add("OEBPS/style.css", EpubCss(s.Indent));

            var manifest = new StringBuilder();
            var spine = new StringBuilder();
            manifest.Append("    <item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>\n");
            manifest.Append("    <item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>\n");
            manifest.Append("    <item id=\"css\" href=\"style.css\" media-type=\"text/css\"/>\n");
            if (cover != null) {
                bool jpeg = cover.Length > 2 && cover[0] == 0xFF && cover[1] == 0xD8;
                string image = jpeg ? "cover.jpg" : "cover.png";
                zip.Add("OEBPS/" + image, cover, false);
                manifest.Append("    <item id=\"cover-image\" href=\"" + image + "\" media-type=\"" + (jpeg ? "image/jpeg" : "image/png") + "\" properties=\"cover-image\"/>\n");
                add("OEBPS/cover.xhtml", Page(lang, X(Title), "cover",
                    "  <div class=\"cover\"><img src=\"" + image + "\" alt=\"" + X(Title) + "\"/></div>\n", ""));
            } else {
                add("OEBPS/cover.xhtml", Page(lang, X(Title), "title-page",
                    "  <div class=\"title-page\">\n    <h1>" + X(Title) + "</h1>\n    <div class=\"rule\"></div>\n"
                    + (Author.Length > 0 ? "    <p class=\"author\">" + X(Author) + "</p>\n" : "") + "  </div>\n", ""));
            }
            manifest.Append("    <item id=\"cover\" href=\"cover.xhtml\" media-type=\"application/xhtml+xml\"/>\n");
            spine.Append("    <itemref idref=\"cover\"/>\n    <itemref idref=\"nav\"/>\n");

            var nav = new StringBuilder();
            var ncx = new StringBuilder();
            for (int i = 0; i < ChapterList.Count; i++) {
                var c = ChapterList[i];
                string file = "c" + (i + 1).ToString("0000") + ".xhtml";
                var body = new StringBuilder();
                body.Append("  <section epub:type=\"chapter\">\n    <h2>").Append(X(c.Heading)).Append("</h2>\n");
                if (c.Blocks != null) Xhtml.Blocks(body, c.Blocks, media);
                else foreach (string p in Paragraphs(c.Body, s.RemoveBlankLines))
                    body.Append(p.Length == 0 ? "    <p class=\"gap\">\u00A0</p>\n" : "    <p>" + X(p) + "</p>\n");
                body.Append("  </section>\n");
                add("OEBPS/text/" + file, Page(lang, X(c.Heading), null, body.ToString(), "../"));
                manifest.Append("    <item id=\"c").Append(i + 1).Append("\" href=\"text/").Append(file).Append("\" media-type=\"application/xhtml+xml\"/>\n");
                spine.Append("    <itemref idref=\"c").Append(i + 1).Append("\"/>\n");
                nav.Append("      <li><a href=\"text/").Append(file).Append("\">").Append(X(c.Heading)).Append("</a></li>\n");
                ncx.Append("    <navPoint id=\"p").Append(i + 1).Append("\" playOrder=\"").Append(i + 1).Append("\"><navLabel><text>")
                    .Append(X(c.Heading)).Append("</text></navLabel><content src=\"text/").Append(file).Append("\"/></navPoint>\n");
            }
            add("OEBPS/nav.xhtml", Page(lang, contentsName, null,
                "  <nav epub:type=\"toc\" id=\"toc\">\n    <h1>" + contentsName + "</h1>\n    <ol>\n" + nav + "    </ol>\n  </nav>\n", ""));
            add("OEBPS/toc.ncx", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" version=\"2005-1\">\n"
                + "  <head><meta name=\"dtb:uid\" content=\"" + id + "\"/><meta name=\"dtb:depth\" content=\"1\"/>"
                + "<meta name=\"dtb:totalPageCount\" content=\"0\"/><meta name=\"dtb:maxPageNumber\" content=\"0\"/></head>\n"
                + "  <docTitle><text>" + X(Title) + "</text></docTitle>\n  <navMap>\n" + ncx + "  </navMap>\n</ncx>\n");
            add("OEBPS/content.opf", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
                + "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"bookid\" xml:lang=\"" + lang + "\">\n"
                + "  <metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">\n"
                + "    <dc:identifier id=\"bookid\">" + id + "</dc:identifier>\n"
                + "    <dc:title>" + X(Title) + "</dc:title>\n"
                + (Author.Length > 0 ? "    <dc:creator>" + X(Author) + "</dc:creator>\n" : "")
                + "    <dc:language>" + lang + "</dc:language>\n"
                + "    <meta property=\"dcterms:modified\">" + modified + "</meta>\n"
                + (cover != null ? "    <meta name=\"cover\" content=\"cover-image\"/>\n" : "")
                + "    <meta name=\"generator\" content=\"WRead\"/>\n"
                + "  </metadata>\n  <manifest>\n" + manifest + media.Manifest + "  </manifest>\n  <spine toc=\"ncx\">\n" + spine + "  </spine>\n"
                + "  <guide><reference type=\"cover\" title=\"" + X(Title) + "\" href=\"cover.xhtml\"/></guide>\n</package>\n");
            }
        }

        static string Page(string lang, string title, string bodyClass, string body, string up) {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!DOCTYPE html>\n"
                + "<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\" xml:lang=\"" + lang + "\" lang=\"" + lang + "\">\n"
                + "<head>\n  <meta charset=\"utf-8\"/>\n  <title>" + title + "</title>\n  <link rel=\"stylesheet\" type=\"text/css\" href=\"" + up + "style.css\"/>\n</head>\n"
                + "<body" + (bodyClass == null ? "" : " class=\"" + bodyClass + "\"") + ">\n" + body + "</body>\n</html>\n";
        }

        // Quiet book typography: justified text, a two-character indent, and chapter titles set off by a thin rule.
        // Colours are left to the reading app, so its day and night themes both work.
        static string EpubCss(bool indent) {
            return "@charset \"utf-8\";\n"
                + "body { margin: 0; padding: 0 3%; line-height: 1.85; text-align: justify; widows: 2; orphans: 2; }\n"
                + "h1, h2 { font-weight: bold; text-align: left; line-height: 1.45; page-break-after: avoid; break-after: avoid; }\n"
                + "h2 { margin: 2.2em 0 1.6em; font-size: 1.3em; padding-bottom: .5em; border-bottom: 1px solid rgba(128, 128, 128, .35); }\n"
                + (indent ? "p { margin: 0 0 .5em; text-indent: 2em; }\n" : "p { margin: 0 0 .9em; text-indent: 0; }\n")
                + "p.gap { margin: 0; text-indent: 0; }\n"
                + ".cover { margin: 0; padding: 0; text-align: center; }\n"
                + ".cover div, div.cover { height: 100%; text-align: center; }\n"
                + ".cover img { max-width: 100%; max-height: 100%; }\n"
                + ".title-page div.title-page { margin-top: 32%; text-align: center; }\n"
                + ".title-page h1 { text-align: center; font-size: 1.9em; margin: 0 0 .8em; letter-spacing: .08em; }\n"
                + ".title-page .rule { width: 3em; margin: 0 auto 1em; border-top: 2px solid rgba(128, 128, 128, .5); }\n"
                + ".title-page p.author { text-align: center; text-indent: 0; font-size: 1.05em; opacity: .75; }\n"
                + "nav h1 { font-size: 1.4em; margin: 1.5em 0 1em; }\n"
                + "nav ol { list-style: none; margin: 0; padding: 0; }\n"
                + "nav li { margin: 0; padding: .45em 0; border-bottom: 1px solid rgba(128, 128, 128, .2); }\n"
                + "nav a { text-decoration: none; color: inherit; }\n"
                // Formatted documents: headings inside chapters, lists, quotes, code, tables, pictures and formulas.
                + "h3 { font-size: 1.12em; margin: 1.6em 0 .7em; } h4, h5, h6 { font-size: 1em; margin: 1.3em 0 .5em; }\n"
                + "p.center, h3.center, h4.center { text-align: center; text-indent: 0; } p.cont { text-indent: 0; }\n"
                + "p.caption { text-align: center; text-indent: 0; font-size: .88em; opacity: .8; margin: .2em 0 1.2em; }\n"
                + "p.note { text-indent: 0; font-size: .85em; opacity: .85; }\n"
                + "blockquote { margin: .8em 0 .8em 1.2em; padding-left: .9em; border-left: 3px solid rgba(128, 128, 128, .4); }\n"
                + "blockquote p { text-indent: 0; }\n"
                + "pre { white-space: pre-wrap; font-size: .82em; line-height: 1.55; padding: .7em .9em; border: 1px solid rgba(128, 128, 128, .3); border-radius: 4px; }\n"
                + "code { font-family: monospace; font-size: .9em; }\n"
                + "ul, ol { margin: .4em 0 .8em; padding-left: 1.8em; } li { margin: .2em 0; } li p { text-indent: 0; margin: .3em 0; }\n"
                + "table { border-collapse: collapse; margin: .6em auto 1.2em; font-size: .9em; }\n"
                + "th, td { border-bottom: 1px solid rgba(128, 128, 128, .35); padding: .35em .6em; text-align: left; vertical-align: top; }\n"
                + "div.pic { text-align: center; margin: .8em 0; text-indent: 0; } div.pic img { max-width: 100%; }\n"
                + "div.math, p.math { text-align: center; text-indent: 0; margin: .8em 0; position: relative; } span.tag { float: right; }\n"
                + "img.imath { display: inline; } img.dmath { max-width: 100%; }\n";
        }

        // ---------- Titles and authors ----------
        static readonly Regex AuthorLine = new Regex("^[\\s\u3000]*(?:作者|作\\s*者|著|文)[：:]\\s*(?<a>[^\\s，,。]{1,20})\\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        // 《书名》作者：某某, 书名 作者:某某, 书名_某某 and similar download names.
        public static string TitleFromName(string name, out string author) {
            author = null;
            string s = name.Trim();
            var m = Regex.Match(s, "^(?<t>.+?)[\\s_\\-—]*(?:作者|著者|作\\s*者)[：:_\\s]*(?<a>[^\\s（(\\[【]+)");
            if (m.Success) { author = m.Groups["a"].Value.Trim(); s = m.Groups["t"].Value; }
            m = Regex.Match(s, "《(?<t>[^》]+)》");
            if (m.Success) s = m.Groups["t"].Value;
            s = Regex.Replace(s, "[（(\\[【](?:全本|完结|完本|精校|校对|全集|TXT|txt|epub|EPUB)[^）)\\]】]*[）)\\]】]", "").Trim();
            return s.Length > 0 ? s : name;
        }
        static string AuthorInText(string text) {
            var m = AuthorLine.Match(text.Length > 3000 ? text.Substring(0, 3000) : text);
            return m.Success ? m.Groups["a"].Value : null;
        }

        // ---------- Text from PDF pages ----------
        static readonly Regex PageNumber = new Regex("^[\\s\\-—–·•]*(?:第\\s*)?[0-9０-９]{1,5}(?:\\s*页)?(?:\\s*/\\s*[0-9]{1,5})?[\\s\\-—–·•]*$|^(?:page|p\\.)\\s*[0-9]{1,5}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ContentsTitle = new Regex("^(?:目\\s?[录錄]|(?:table of )?contents)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // A contents entry: a title, dot leaders and a page number, in either order.
        static readonly Regex ContentsEntry = new Regex("[.．·…‥・]{5,}\\s*[0-9０-９]*\\s*$|^\\S.{0,60}?\\s[0-9０-９]{1,5}\\s*[.．·…‥・]{5,}", RegexOptions.CultureInvariant);
        const string ParagraphEnds = "。！？!?…”」』\"）)";

        // PDF text has a line break at the end of every printed line. Joins the lines back into paragraphs,
        // and drops page numbers and the running headers that repeat at the top or bottom of pages.
        public static string Unwrap(IList<string> pages) {
            var pageLines = pages.Select(p => p.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd()).ToList()).ToList();
            // A short line that starts or ends many pages is a running header or footer.
            var edges = new Dictionary<string, int>();
            foreach (var lines in pageLines) {
                var edge = lines.Where(l => l.Trim().Length > 0).ToList();
                foreach (var l in edge.Take(1).Concat(edge.Skip(Math.Max(1, edge.Count - 1)))) {
                    string key = Regex.Replace(l.Trim(), "[0-9０-９]+", "#");
                    int n; edges.TryGetValue(key, out n); edges[key] = n + 1;
                }
            }
            // Headers are short labels such as the book or chapter title, never part of a sentence.
            var running = new HashSet<string>(edges.Where(e => pages.Count >= 4 && e.Value * 3 >= pages.Count && e.Key.Length <= 40
                && e.Key.IndexOfAny("。，！？；,;!?“”\"".ToCharArray()) < 0).Select(e => e.Key));
            var all = new List<string>();
            foreach (var lines in pageLines)
                foreach (var l in lines) {
                    string t = l.Trim();
                    if (PageNumber.IsMatch(t) && t.Length > 0) continue;
                    if (t.Length > 0 && running.Contains(Regex.Replace(t, "[0-9０-９]+", "#"))) continue;
                    // The book's own contents pages: the chapters are found again from the text.
                    if (t.Length > 0 && (ContentsEntry.IsMatch(t) || ContentsTitle.IsMatch(t))) continue;
                    all.Add(l);
                }
            var lengths = all.Select(l => l.Trim().Length).Where(n => n > 0).OrderBy(n => n).ToList();
            int full = lengths.Count == 0 ? 0 : lengths[(int)(lengths.Count * .8)];
            var result = new StringBuilder();
            var paragraph = new StringBuilder();
            string lastHeading = null;
            Action end = () => { if (paragraph.Length > 0) { result.Append(paragraph).Append('\n'); paragraph.Clear(); } };
            for (int i = 0; i < all.Count; i++) {
                string raw = all[i], t = raw.Trim();
                if (t.Length == 0) { end(); continue; }
                string heading = Chapters.Heading(t);
                if (heading != null) {
                    end();
                    // The same chapter title again at the top of the next pages is a running header.
                    if (heading != lastHeading) result.Append(t).Append('\n');
                    lastHeading = heading;
                    continue;
                }
                bool indented = raw.StartsWith("\u3000") || raw.StartsWith("  ");
                if (indented) end();
                if (paragraph.Length > 0) {
                    char last = paragraph[paragraph.Length - 1];
                    if (last == '-' && char.IsLetter(t[0]) && paragraph.Length > 1 && char.IsLetter(paragraph[paragraph.Length - 2])) paragraph.Length--;
                    else if (last < 0x2E80 && t[0] < 0x2E80) paragraph.Append(' ');
                }
                paragraph.Append(t);
                // A line that stops short of the full width ends its paragraph: well short whatever it ends with
                // (such as "内容简介"), a little short after the end of a sentence.
                if (full > 0 && t.Length < full * .6) end();
                else if (ParagraphEnds.IndexOf(t[t.Length - 1]) >= 0 && (full == 0 || t.Length < full * .9)) end();
            }
            end();
            return result.ToString();
        }
    }

    // Writes a ZIP file with stored or deflated entries and UTF-8 names: just what EPUB needs.
    sealed class ZipWriter : IDisposable {
        readonly Stream output;
        readonly MemoryStream directory = new MemoryStream();
        int count;
        readonly uint time;
        static uint[] crcTable;

        public ZipWriter(string path) {
            output = File.Create(path);
            var now = DateTime.Now;
            time = (uint)((now.Year - 1980) << 25 | now.Month << 21 | now.Day << 16 | now.Hour << 11 | now.Minute << 5 | now.Second / 2);
        }
        public void Add(string name, byte[] data, bool compress) {
            byte[] packed = data;
            if (compress) {
                using (var ms = new MemoryStream()) {
                    using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true)) d.Write(data, 0, data.Length);
                    packed = ms.ToArray();
                }
            }
            uint crc = Crc(data);
            byte[] fileName = Encoding.UTF8.GetBytes(name);
            long offset = output.Position;
            ushort method = (ushort)(compress ? 8 : 0);
            var w = new BinaryWriter(output);
            w.Write(0x04034b50u); w.Write((ushort)20); w.Write((ushort)0x0800); w.Write(method); w.Write(time);
            w.Write(crc); w.Write((uint)packed.Length); w.Write((uint)data.Length); w.Write((ushort)fileName.Length); w.Write((ushort)0);
            w.Write(fileName); w.Write(packed); w.Flush();
            var c = new BinaryWriter(directory);
            c.Write(0x02014b50u); c.Write((ushort)20); c.Write((ushort)20); c.Write((ushort)0x0800); c.Write(method); c.Write(time);
            c.Write(crc); c.Write((uint)packed.Length); c.Write((uint)data.Length); c.Write((ushort)fileName.Length);
            c.Write((ushort)0); c.Write((ushort)0); c.Write((ushort)0); c.Write((ushort)0); c.Write(0u); c.Write((uint)offset);
            c.Write(fileName); c.Flush();
            count++;
        }
        public void Dispose() {
            long start = output.Position;
            directory.Position = 0; directory.CopyTo(output);
            var w = new BinaryWriter(output);
            w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)count); w.Write((ushort)count);
            w.Write((uint)directory.Length); w.Write((uint)start); w.Write((ushort)0); w.Flush();
            output.Dispose();
        }
        public static uint Crc(byte[] data) {
            if (crcTable == null) {
                var table = new uint[256];
                for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; table[i] = c; }
                crcTable = table;
            }
            uint crc = 0xFFFFFFFF;
            foreach (byte b in data) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFF;
        }
    }
}
