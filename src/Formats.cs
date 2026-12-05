using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WRead {
    // Which file types WRead opens, and readers for the formatted ones.
    public static class Formats {
        // Shown as plain text with chapter detection, like TXT.
        static readonly string[] TextTypes = { "txt", "text", "rst", "adoc", "asciidoc", "org", "srt", "ass", "ssa", "vtt", "lrc", "nfo" };
        // Shown as code: monospaced, white space kept, no chapters.
        static readonly string[] CodeTypes = { "json", "xml", "yaml", "yml", "ini", "cfg", "conf", "toml", "csv", "tsv", "log", "properties", "env",
            "c", "h", "cpp", "hpp", "cc", "cxx", "cs", "java", "kt", "kts", "py", "js", "mjs", "ts", "jsx", "tsx", "go", "rs", "rb", "php", "sh", "bash", "zsh",
            "bat", "cmd", "ps1", "psm1", "sql", "css", "scss", "sass", "less", "lua", "swift", "m", "mm", "r", "pl", "vue", "svelte", "dart", "scala", "hs",
            "ex", "exs", "clj", "vb", "fs", "asm", "diff", "patch", "gradle", "cmake", "proto", "graphql", "tf", "dockerfile", "makefile", "csproj", "sln" };
        // Formatted documents, rendered with headings, lists, tables, pictures and formulas.
        static readonly string[] RichTypes = { "epub", "md", "markdown", "mdown", "mkd", "mkdn", "html", "htm", "xhtml", "tex", "latex", "ltx",
            "docx", "docm", "dotx", "odt", "rtf", "fb2", "mobi", "azw", "azw3", "prc" };

        public static string Kind(string extension) {
            string e = (extension ?? "").TrimStart('.').ToLowerInvariant();
            if (e == "pdf") return "pdf";
            if (TextTypes.Contains(e)) return "text";
            if (CodeTypes.Contains(e)) return "code";
            if (RichTypes.Contains(e)) return "rich";
            return null;
        }
        public static bool Supported(string path) { return Kind(Path.GetExtension(path)) != null; }
        // For open dialogs: "*.pdf;*.epub;…".
        public static string Patterns(bool withCode) {
            var all = new[] { "pdf" }.Concat(RichTypes).Concat(TextTypes);
            if (withCode) all = all.Concat(CodeTypes);
            return string.Join(";", all.Select(e => "*." + e));
        }
        public static IEnumerable<string> Extensions(bool withCode) {
            var all = new[] { "pdf" }.Concat(RichTypes).Concat(TextTypes);
            return withCode ? all.Concat(CodeTypes) : all;
        }
        // Why a file cannot be opened, for types people often try.
        public static string Unsupported(string path) {
            string e = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            if (e == "doc" || e == "wps") return Lang.L("旧版 Word 文档（.doc / .wps）无法直接打开，请在 Word 或 WPS 中另存为 .docx。", "Old Word documents (.doc) cannot be opened. Save them as .docx in Word first.");
            if (e == "pages") return Lang.L("Pages 文稿请先导出为 .docx 或 .epub。", "Export Pages documents as .docx or .epub first.");
            if (e == "chm") return Lang.L("暂不支持 CHM 帮助文件。", "CHM help files are not supported.");
            if (e == "djvu") return Lang.L("暂不支持 DjVu 文件。", "DjVu files are not supported.");
            return Lang.L("不支持这种文件。可以打开 PDF、EPUB、MOBI、TXT、Markdown、LaTeX、Word (.docx)、ODT、RTF、HTML、FB2 和常见的代码与文本文件。",
                "This kind of file is not supported. WRead opens PDF, EPUB, MOBI, TXT, Markdown, LaTeX, Word (.docx), ODT, RTF, HTML, FB2 and common code and text files.");
        }

        public static RichDocument Read(string path) {
            string e = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            switch (e) {
                case "epub": return Epub(path);
                case "html": case "htm": case "xhtml": return HtmlFile(path);
                case "md": case "markdown": case "mdown": case "mkd": case "mkdn": return Markdown.Read(path);
                case "tex": case "latex": case "ltx": return Latex.Read(path);
                case "docx": case "docm": case "dotx": return Docx.Read(path);
                case "odt": return Odt.Read(path);
                case "rtf": return Rtf.Read(path);
                case "fb2": return Fb2.Read(path);
                case "mobi": case "azw": case "azw3": case "prc": return Mobi.Read(path);
            }
            throw new InvalidDataException(Unsupported(path));
        }

        // A source file shown as code: one chapter titled after the file.
        public static RichDocument Code(string path) {
            string text = Book.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
            var doc = new RichDocument { Title = Path.GetFileName(path) };
            var chapter = new RichChapter { Heading = Path.GetFileName(path), Detected = false };
            var block = new RichBlock(BlockKind.Code);
            block.Inlines.Add(new RichInline(text.TrimEnd('\n'), InlineStyle.None));
            if (text.Trim().Length > 0) chapter.Blocks.Add(block);
            doc.Chapters.Add(chapter);
            return doc;
        }

        // ---------- Pictures ----------
        // data: URIs, as Markdown and HTML embed small pictures.
        public static byte[] DataUri(string src) {
            if (!src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
            int comma = src.IndexOf(',');
            if (comma < 0 || src.Substring(0, comma).IndexOf(";base64", StringComparison.OrdinalIgnoreCase) < 0) return null;
            try { return Convert.FromBase64String(src.Substring(comma + 1).Trim()); } catch (FormatException) { return null; }
        }
        const long MaxPicture = 40L * 1024 * 1024;
        // Pictures next to a document on disk. Web addresses are not fetched: reading stays offline.
        public static Func<string, RichImage> LocalImages(string folder) {
            return src => {
                if (string.IsNullOrEmpty(src)) return null;
                byte[] inline = DataUri(src);
                if (inline != null) return new RichImage { Data = inline };
                if (Regex.IsMatch(src, "^[a-zA-Z][a-zA-Z0-9+.-]*://") && !src.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
                string p = src;
                int cut = p.IndexOfAny(new[] { '?', '#' });
                if (cut >= 0) p = p.Substring(0, cut);
                try {
                    if (p.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) p = new Uri(p).LocalPath;
                    p = Uri.UnescapeDataString(p).Replace('/', Path.DirectorySeparatorChar);
                    string full = Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(folder, p));
                    if (!File.Exists(full) || new FileInfo(full).Length > MaxPicture) return null;
                    return new RichImage { Loader = () => File.ReadAllBytes(full) };
                } catch (Exception) { return null; }
            };
        }
        // The kind of picture from its first bytes, for EPUB output.
        public static string ImageType(byte[] b) {
            if (b == null || b.Length < 4) return null;
            if (b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G') return "png";
            if (b[0] == 0xFF && b[1] == 0xD8) return "jpeg";
            if (b[0] == 'G' && b[1] == 'I' && b[2] == 'F') return "gif";
            if (b[0] == 'B' && b[1] == 'M') return "bmp";
            if (b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "webp";
            return null;
        }

        // ---------- Text with an unknown encoding ----------
        // UTF-8 (with or without BOM), UTF-16 with BOM, the charset a page declares, or else GBK.
        public static string Decode(byte[] bytes, string declared) {
            if (bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF)
                || bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                using (var r = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true)) return r.ReadToEnd();
            if (!string.IsNullOrEmpty(declared) && !declared.StartsWith("utf-8", StringComparison.OrdinalIgnoreCase)) {
                try { return Encoding.GetEncoding(declared).GetString(bytes); } catch (ArgumentException) { }
            }
            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(bytes); }
        }
        static string DeclaredCharset(byte[] bytes) {
            string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
            var m = Regex.Match(head, "<meta[^>]+charset\\s*=\\s*[\"']?([A-Za-z0-9_-]+)", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(head, "<\\?xml[^>]+encoding\\s*=\\s*[\"']([A-Za-z0-9_-]+)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        // ---------- HTML ----------
        static RichDocument HtmlFile(string path) {
            if (new FileInfo(path).Length > 40L * 1024 * 1024) throw new InvalidDataException(Lang.L("文件超过 40 MB。", "The file is larger than 40 MB."));
            byte[] bytes = File.ReadAllBytes(path);
            var root = Html.Parse(Decode(bytes, DeclaredCharset(bytes)));
            var blocks = Html.ToBlocks(root, LocalImages(Path.GetDirectoryName(Path.GetFullPath(path))));
            string name = Path.GetFileNameWithoutExtension(path), title;
            var doc = new RichDocument { Title = Html.Title(root), Author = Html.Meta(root, "author") };
            doc.Chapters = RichText.Cut(blocks, doc.Title ?? name, out title);
            if (doc.Title == null) doc.Title = title;
            return doc;
        }

        // ---------- EPUB ----------
        static XDocument Xml(ZipArchive zip, string name) {
            var entry = Entry(zip, name);
            if (entry == null) return null;
            using (var s = entry.Open())
            using (var x = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 12000000 }))
                return XDocument.Load(x);
        }
        static ZipArchiveEntry Entry(ZipArchive zip, string name) {
            return zip.GetEntry(name) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase));
        }
        // A path inside the book, relative to the file that refers to it.
        static string Resolve(string from, string href) {
            int cut = href.IndexOfAny(new[] { '#', '?' });
            if (cut >= 0) href = href.Substring(0, cut);
            if (href.Length == 0) return from;
            try { return Uri.UnescapeDataString(new Uri(new Uri("https://book.local/" + from), href).AbsolutePath.Substring(1)); }
            catch (UriFormatException) { return href; }
        }
        static string Attr(XElement e, string name) {
            var a = e.Attributes().FirstOrDefault(x => x.Name.LocalName == name);
            return a == null ? "" : a.Value;
        }
        static string Text(ZipArchiveEntry entry) {
            using (var s = entry.Open()) using (var ms = new MemoryStream()) {
                s.CopyTo(ms);
                byte[] b = ms.ToArray();
                return Decode(b, DeclaredCharset(b));
            }
        }

        public static RichDocument Epub(string path) {
            var doc = new RichDocument();
            string full = Path.GetFullPath(path);
            using (var zip = ZipFile.OpenRead(path)) {
                var container = Xml(zip, "META-INF/container.xml");
                var rootfile = container == null ? null : container.Descendants().FirstOrDefault(x => x.Name.LocalName == "rootfile");
                if (rootfile == null) throw new InvalidDataException(Lang.L("无法找到 EPUB 的书籍目录。", "Cannot find the EPUB's table of contents."));
                string package = Attr(rootfile, "full-path");
                var opf = Xml(zip, package);
                if (opf == null) throw new InvalidDataException(Lang.L("EPUB 缺少内容文件。", "The EPUB is missing its package file."));
                var title = opf.Descendants().FirstOrDefault(x => x.Name.LocalName == "title");
                if (title != null && title.Value.Trim().Length > 0) doc.Title = title.Value.Trim();
                var creator = opf.Descendants().FirstOrDefault(x => x.Name.LocalName == "creator");
                if (creator != null && creator.Value.Trim().Length > 0) doc.Author = creator.Value.Trim();
                var items = new Dictionary<string, XElement>();
                foreach (var item in opf.Descendants().Where(x => x.Name.LocalName == "item")) items[Attr(item, "id")] = item;
                var labels = TocLabels(zip, package, opf, items);
                long total = 0;
                foreach (var itemref in opf.Descendants().Where(x => x.Name.LocalName == "itemref")) {
                    XElement item;
                    if (!items.TryGetValue(Attr(itemref, "idref"), out item)) continue;
                    string type = Attr(item, "media-type");
                    if (!type.Contains("html") && !type.Contains("xml")) continue;
                    string name = Resolve(package, Attr(item, "href"));
                    var entry = Entry(zip, name);
                    if (entry == null) continue;
                    total += entry.Length;
                    if (total > 96L * 1024 * 1024) throw new InvalidDataException(Lang.L("EPUB 的正文超过 96 MB。", "The EPUB text is larger than 96 MB."));
                    var root = Html.Parse(Text(entry));
                    string chapterFile = name;
                    var blocks = Html.ToBlocks(root, src => {
                        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) { var d = DataUri(src); return d == null ? null : new RichImage { Data = d }; }
                        string target = Resolve(chapterFile, src);
                        var e = Entry(zip, target);
                        if (e == null || e.Length > MaxPicture) return null;
                        string entryName = e.FullName;
                        return new RichImage { Loader = () => {
                            using (var z = ZipFile.OpenRead(full)) {
                                var x = Entry(z, entryName);
                                using (var s = x.Open()) using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
                            }
                        } };
                    });
                    if (blocks.Count == 0) continue;
                    string label;
                    labels.TryGetValue(name, out label);
                    var firstHeading = blocks.FirstOrDefault(b => b.Kind == BlockKind.Heading);
                    string heading = !string.IsNullOrEmpty(label) ? label
                        : firstHeading != null && blocks.IndexOf(firstHeading) <= 2 ? firstHeading.Text.Replace('\n', ' ').Trim()
                        : blocks.All(b => b.Kind == BlockKind.Image) ? (doc.Chapters.Count == 0 ? Lang.L("封面", "Cover") : Lang.L("插图", "Picture"))
                        : Html.Title(root) ?? Path.GetFileNameWithoutExtension(name);
                    // The chapter title is shown above the page, so the same title at the top of the text is dropped.
                    if (firstHeading != null && blocks.IndexOf(firstHeading) <= 2 && Same(firstHeading.Text, heading)) blocks.Remove(firstHeading);
                    var levels = blocks.Where(b => b.Kind == BlockKind.Heading).Select(b => b.Level).ToList();
                    if (levels.Count > 0) { int min = levels.Min(); foreach (var b in blocks.Where(b => b.Kind == BlockKind.Heading)) b.Level = Math.Min(4, b.Level - min + 1); }
                    doc.Chapters.Add(new RichChapter { Heading = heading.Length > 0 ? heading : Path.GetFileNameWithoutExtension(name), Blocks = blocks });
                }
            }
            return doc;
        }
        static bool Same(string a, string b) { return Regex.Replace(a ?? "", "\\s+", "") == Regex.Replace(b ?? "", "\\s+", ""); }

        // Chapter titles from the book's own table of contents (EPUB 3 nav, or the EPUB 2 NCX), by file.
        static Dictionary<string, string> TocLabels(ZipArchive zip, string package, XDocument opf, Dictionary<string, XElement> items) {
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try {
                var nav = items.Values.FirstOrDefault(i => (" " + Attr(i, "properties") + " ").Contains(" nav "));
                if (nav != null) {
                    string navName = Resolve(package, Attr(nav, "href"));
                    var entry = Entry(zip, navName);
                    if (entry != null) {
                        var root = Html.Parse(Text(entry));
                        var toc = root.Descendants().FirstOrDefault(d => d.Name == "nav" && (d.Attr("type") ?? "").Contains("toc")) ?? root.Descendants().FirstOrDefault(d => d.Name == "nav");
                        if (toc != null) foreach (var a in toc.Descendants().Where(d => d.Name == "a" && d.Attr("href") != null)) {
                            string file = Resolve(navName, a.Attr("href")), text = Regex.Replace(a.InnerText, "\\s+", " ").Trim();
                            if (text.Length > 0 && !labels.ContainsKey(file)) labels[file] = text;
                        }
                    }
                }
                if (labels.Count == 0) {
                    var spine = opf.Descendants().FirstOrDefault(x => x.Name.LocalName == "spine");
                    XElement ncxItem = null;
                    if (spine != null && Attr(spine, "toc").Length > 0) items.TryGetValue(Attr(spine, "toc"), out ncxItem);
                    if (ncxItem == null) ncxItem = items.Values.FirstOrDefault(i => Attr(i, "media-type").Contains("dtbncx"));
                    if (ncxItem != null) {
                        string ncxName = Resolve(package, Attr(ncxItem, "href"));
                        var ncx = Xml(zip, ncxName);
                        if (ncx != null) foreach (var point in ncx.Descendants().Where(x => x.Name.LocalName == "navPoint")) {
                            var text = point.Elements().FirstOrDefault(x => x.Name.LocalName == "navLabel");
                            var content = point.Elements().FirstOrDefault(x => x.Name.LocalName == "content");
                            if (text == null || content == null) continue;
                            string file = Resolve(ncxName, Attr(content, "src")), label = Regex.Replace(text.Value, "\\s+", " ").Trim();
                            if (label.Length > 0 && !labels.ContainsKey(file)) labels[file] = label;
                        }
                    }
                }
            } catch (Exception) { }
            return labels;
        }
    }
}
