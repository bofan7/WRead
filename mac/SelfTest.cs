using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace WRead {
    // Runs the app's main features against generated books and saves screenshots.
    // The macOS build runs this on the packaged app: WRead.app/Contents/MacOS/WRead --self-test <folder>
    static class SelfTest {
        static int failed;
        static StreamWriter log;
        static void Check(bool ok, string name) {
            string line = (ok ? "PASS " : "FAIL ") + name;
            Console.WriteLine(line); log.WriteLine(line); log.Flush();
            if (!ok) failed++;
        }
        static async Task Wait(int ms) { await Task.Delay(ms); Dispatcher.UIThread.RunJobs(); }
        static async Task Until(Func<bool> done, int ms = 4000) {
            var w = System.Diagnostics.Stopwatch.StartNew();
            while (!done() && w.ElapsedMilliseconds < ms) await Wait(40);
        }
        static void Shot(Window window, string folder, string name) {
            double s = window.RenderScaling;
            var size = new PixelSize((int)(window.Bounds.Width * s), (int)(window.Bounds.Height * s));
            using (var bitmap = new RenderTargetBitmap(size, new Vector(96 * s, 96 * s))) {
                bitmap.Render(window);
                bitmap.Save(Path.Combine(folder, name + ".png"));
            }
        }

        public static async Task<int> Run(MainWindow w, string folder, string[] files) {
            Directory.CreateDirectory(folder);
            log = new StreamWriter(Path.Combine(folder, "self-test.log"), false, new UTF8Encoding(false));
            try {
                Check(true, "WRead " + typeof(SelfTest).Assembly.GetName().Version + " on " + System.Runtime.InteropServices.RuntimeInformation.OSDescription + " " + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
                // Which fonts were chosen on macOS; each must be installed and give a regular-weight face for Chinese text.
                if (OperatingSystem.IsMacOS()) foreach (var family in new[] { Fonts.Serif, Fonts.Sans, Fonts.Kai, Fonts.Interface }) {
                    string first = family.Split(',')[0].Trim();
                    Avalonia.Media.IGlyphTypeface face;
                    bool found = Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(new Avalonia.Media.Typeface(first, Avalonia.Media.FontStyle.Normal, Avalonia.Media.FontWeight.Normal), out face);
                    ushort glyph = 0;
                    bool chinese = found && face.TryGetGlyph('银', out glyph) && glyph != 0;
                    Check(found && chinese && (int)face.Weight <= 450, "font " + family + " -> " + (found ? face.FamilyName + " " + face.Weight : "missing") + (chinese ? ", has Chinese" : ", no Chinese"));
                }
                Check(true, "KaiTi installed: " + Fonts.HasKai);
                string books = Path.Combine(folder, "books");
                var paths = files.Length > 0 ? files : Fixtures(books);
                await Wait(300);
                Check(w.TabCount == 1 && w.CurrentBook.IsSample, "starts with the sample book");
                Shot(w, folder, "mac-sample");

                await w.Open(paths);
                await Wait(400);
                Check(w.TabCount == paths.Length, "each document opens in its own tab: " + string.Join(" | ", w.TabTitles));
                // Chapters
                w.ActivateTab(0); await Wait(300);
                Check(w.CurrentBook.Pages.Count >= 3 && w.ContentsCount >= 3, "chapters found in the TXT book: " + w.ContentsCount);
                await Until(() => w.WordCountText.EndsWith("字"), 3000);
                Check(w.WordCountText == Book.WordsLabel(w.CurrentBook.WordCount()) && w.CurrentBook.WordCount() > 0, "word count in the bottom bar: " + w.WordCountText);
                w.Go(2); await Wait(300);
                Check(w.CurrentPage == 2, "go to a page");
                Shot(w, folder, "mac-reading");
                // Search: the matches are listed by chapter under the box, and the page stays put until one is chosen.
                w.OpenSearch(); w.SearchText = "银杏"; await w.Search(false); await Wait(300);
                Check(w.SearchOpen && w.ResultsShown && w.Results.Count == 24 && w.Results.Count(r => r.Chapter != null) == 4 && w.CurrentPage == 2
                    && w.SearchCountText == Text.L("24 个结果", "24 results"), "search lists the matches by chapter without moving: " + w.SearchCountText + ", page " + (w.CurrentPage + 1));
                Shot(w, folder, "mac-search");
                w.ShowResult(18); await Wait(300);
                Check(w.CurrentPage == 3 && !w.ResultsShown && w.SearchCountText == "19 / 24" && w.MarkedBlocks > 0, "choosing a result goes to it and marks the matches: " + w.SearchCountText + ", page " + (w.CurrentPage + 1));
                w.CloseSearch(); await Wait(100);
                Check(w.MarkedBlocks == 0 && w.Results.Count == 0, "closing search clears the marks and the list");
                // EPUB and PDF
                w.ActivateTab(1); await Wait(300);
                Check(w.CurrentBook.Type == "EPUB" && w.CurrentBook.Title == "测试书" && w.CurrentBook.Count == 2, "EPUB opens with its title and chapters");
                w.ActivateTab(2); await Wait(200);
                Check(w.CurrentBook.IsPdf && w.CurrentBook.Count == 2, "PDF opens: " + w.CurrentBook.Count + " pages");
                var bitmap = await w.CurrentBook.RenderPdf(0, 300, Avalonia.Media.Colors.Black, Avalonia.Media.Colors.White, false);
                Check(bitmap.PixelSize.Width == 300 && Math.Abs(bitmap.PixelSize.Height / 300.0 - 1.4) < .02, "PDFium draws a page: " + bitmap.PixelSize);
                await Wait(600);
                Shot(w, folder, "mac-pdf");
                // Themes, language and the rest reminder
                w.ActivateTab(0); await Wait(200);
                w.Settings.Theme = 2; w.SetLanguage(false); await Wait(300);
                Shot(w, folder, "mac-night");
                w.SetLanguage(true); await Wait(300);
                Check(w.English, "switches to English");
                Shot(w, folder, "mac-english");
                w.SetLanguage(false); w.Settings.Theme = 0; w.SetLanguage(false); await Wait(200);
                w.Timer.SinceBreak = MainWindow.RestEvery; w.ShowRest(); await Wait(500);
                Check(w.RestOpen && w.RestStage == "intro", "eye-rest reminder opens");
                // Off-screen captures mishandle the blur behind the card, so take this one without it.
                w.BlurBehindRest(false); await Wait(100);
                Shot(w, folder, "mac-rest");
                w.BlurBehindRest(true);
                // Time to take a real screen capture as well, when debugging how the reminder is drawn.
                if (Environment.GetEnvironmentVariable("WREAD_SELFTEST_PAUSE") == "1") await Wait(4000);
                MainWindow.RestSeconds = 1; w.StartRest(); await Until(() => w.RestStage == "done", 3000);
                Check(w.RestStage == "done" && w.Timer.SinceBreak == TimeSpan.Zero, "rest countdown finishes");
                w.CloseRest(true); await Wait(300);
                Check(!w.RestOpen, "reminder closes");
                // Tabs
                w.CloseTab(2); await Wait(100);
                Check(w.TabCount == paths.Length - 1, "closing a tab");
                // GBK, the usual encoding of Chinese TXT downloads
                string gbk = Path.Combine(books, "gbk.txt");
                File.WriteAllText(gbk, "第一章 天色\n" + string.Concat(Enumerable.Repeat("银杏树旁的风。", 30)) + "\n第二章 雨后\n正文", Encoding.GetEncoding(936));
                var gbkBook = await Book.Open(gbk);
                Check(gbkBook.Pages.Count == 2 && gbkBook.Pages[0].Heading == "第一章 天色" && gbkBook.Pages[1].Heading == "第二章 雨后", "GBK text file opens with its chapters");
                var conversion = await Conversion.Open(paths[0]);
                var settings = new ConvertSettings();
                conversion.Cut(settings.Rule, 0);
                foreach (var format in new[] { BookFormat.Epub, BookFormat.Txt, BookFormat.Pdf }) {
                    var output = Path.Combine(books, "roundtrip" + Conversion.Extension(format));
                    var font = format == BookFormat.Pdf ? PdfFontChoice.Find(0) : null;
                    if (format == BookFormat.Pdf && font == null) {
                        Check(false, "PDF export needs an embeddable font");
                        continue;
                    }
                    conversion.Save(output, format, settings, null, font);
                    var reopened = await Book.Open(output);
                    Check(reopened.Count > 0 && (reopened.IsPdf || reopened.Find("银杏", 1).Count > 0),
                        "export and reopen " + format);
                }
                Check(ReadingTimer.Format(TimeSpan.FromMinutes(65)) == "1 小时 05 分", "reading time format");
            } catch (Exception ex) {
                Check(false, "unexpected error: " + ex);
            }
            Console.WriteLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            log.WriteLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            log.Dispose();
            return failed == 0 ? 0 : 1;
        }

        // A TXT book with chapters, a small EPUB and a two-page PDF.
        static string[] Fixtures(string dir) {
            Directory.CreateDirectory(dir);
            var txt = new StringBuilder();
            string[] names = { "第一章 秋天的折扇", "第二章 香樟与清风", "第三章 竹影穿过窗台", "第四章 雨后的石阶" };
            foreach (var n in names) {
                txt.Append(n).Append('\n');
                for (int i = 0; i < 6; i++) txt.Append("捡起一枚银杏叶，迎着天光看，细脉从叶柄处分开，向扇缘延伸。叶面没有一条醒目的主脉，只有许多条细线，一路分岔，一路向外生长。\n\n");
            }
            string txtPath = Path.Combine(dir, "草木手记.txt");
            File.WriteAllText(txtPath, txt.ToString(), new UTF8Encoding(false));
            string epubPath = Path.Combine(dir, "book.epub");
            if (File.Exists(epubPath)) File.Delete(epubPath);
            using (var zip = ZipFile.Open(epubPath, ZipArchiveMode.Create)) {
                Action<string, string> add = (p, x) => { using (var o = new StreamWriter(zip.CreateEntry(p).Open(), new UTF8Encoding(false))) o.Write(x); };
                add("META-INF/container.xml", "<container><rootfile full-path='OPS/book.opf'/></container>");
                add("OPS/book.opf", "<package><metadata><title>测试书</title></metadata><manifest><item id='a' href='a.xhtml' media-type='application/xhtml+xml'/><item id='b' href='b.xhtml' media-type='application/xhtml+xml'/></manifest><spine><itemref idref='a'/><itemref idref='b'/></spine></package>");
                add("OPS/a.xhtml", "<html><body><h1>第一章</h1><p>第一段文字</p></body></html>");
                add("OPS/b.xhtml", "<html><body><h1>第二章</h1><p>第二段文字</p></body></html>");
            }
            var pdf = new StringBuilder("%PDF-1.4\n");
            string draw = "0.43 0.13 0.17 rg 30 30 160 210 re f";
            string[] blocks = { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 420] /Contents 5 0 R /Resources << >> >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 300] /Contents 5 0 R /Resources << >> >>",
                "<< /Length " + draw.Length + " >>\nstream\n" + draw + "\nendstream" };
            var offsets = new StringBuilder("0000000000 65535 f \n");
            for (int i = 0; i < blocks.Length; i++) { offsets.Append(pdf.Length.ToString("D10") + " 00000 n \n"); pdf.Append((i + 1) + " 0 obj\n" + blocks[i] + "\nendobj\n"); }
            int pos = pdf.Length; pdf.Append("xref\n0 6\n" + offsets + "trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + pos + "\n%%EOF");
            string pdfPath = Path.Combine(dir, "plates.pdf");
            File.WriteAllText(pdfPath, pdf.ToString(), Encoding.ASCII);
            return new[] { txtPath, epubPath, pdfPath };
        }
    }
}
