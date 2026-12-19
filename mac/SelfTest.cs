using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace WRead {
    // Real mouse input on Windows, for checking a drag end to end (WREAD_SELFTEST_MOUSE=1).
    static class RealMouse {
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
        const uint LeftDown = 0x2, LeftUp = 0x4;
        public static void Drag(int x1, int y1, int x2, int y2) {
            SetCursorPos(x1, y1); System.Threading.Thread.Sleep(60);
            mouse_event(LeftDown, 0, 0, 0, IntPtr.Zero); System.Threading.Thread.Sleep(60);
            for (int i = 1; i <= 10; i++) { SetCursorPos(x1 + (x2 - x1) * i / 10, y1 + (y2 - y1) * i / 10); System.Threading.Thread.Sleep(25); Dispatcher.UIThread.RunJobs(); }
            mouse_event(LeftUp, 0, 0, 0, IntPtr.Zero); System.Threading.Thread.Sleep(60);
            Dispatcher.UIThread.RunJobs();
        }
    }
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
        // Dark pixels of the window as drawn on screen (Windows only; -1 elsewhere): a measure of text being drawn.
        static long InkOnScreen(MainWindow w) {
            if (!OperatingSystem.IsWindows()) return -1;
            var hwnd = w.TryGetPlatformHandle().Handle;
            var topLeft = w.PointToScreen(new Point(0, 0)); var size = PixelSize.FromSize(w.ClientSize, w.RenderScaling);
            var px = ScreenGrab.Capture(hwnd, topLeft.X, topLeft.Y, size.Width, size.Height);
            long dark = 0;
            for (int i = 0; i + 2 < px.Length; i += 4) if (px[i] + px[i + 1] + px[i + 2] < 3 * 110) dark++;
            return dark;
        }
        static async Task Wait(int ms) { await Task.Delay(ms); Dispatcher.UIThread.RunJobs(); }
        static async Task CheckNavDrag(MainWindow w) {
            var grip = w.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NavGrip");
            Point Center() => grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, w).Value;
            var start = Center();
            Check(w.InputHitTest(start) == grip, "chapter divider receives pointer input");
            using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            var down = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            grip.RaiseEvent(new PointerPressedEventArgs(grip, pointer, w, start, 0, down, KeyModifiers.None));
            async Task Move(double x) {
                grip.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, grip, pointer, w,
                    new Point(x, start.Y), 1, down, KeyModifiers.None));
                await Wait(60);
            }
            await Move(300);
            Check(pointer.Captured == grip && Math.Abs(Center().X - 300) < 2, "drag widens chapter sidebar");
            await Move(50);
            Check(Center().X < 10 && pointer.Captured == grip, "collapsed sidebar retains drag");
            await Move(start.X);
            var up = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
            grip.RaiseEvent(new PointerReleasedEventArgs(grip, pointer, w, start, 2, up, KeyModifiers.None, MouseButton.Left));
            Check(pointer.Captured == null && Math.Abs(Center().X - start.X) < 2, "drag restores sidebar and releases capture");
        }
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
            // --self-test <folder> --search-jump <book> <starting page> <query>
            if (files.Length == 4 && files[0] == "--search-jump" && int.TryParse(files[2], out int startPage)) {
                await w.Load(files[1]);
                w.Settings.FontSize = 17;
                w.SetZoom(170);
                await Wait(500);
                var hit = w.CurrentBook.Find(files[3], 1).First();
                for (int i = 0; i < 3; i++) {
                    w.Go(startPage - 1); await Wait(700);
                    w.OpenSearch(); w.SearchText = files[3]; await w.Search(false); await Wait(350);
                    Check(w.CurrentPage == startPage - 1 && w.ResultsShown, $"from page {startPage}, target {hit.Page+1}, results {w.Results.Count}");
                    w.ShowResult(0);
                    await Wait(1000);
                    Check(w.CurrentMatchVisible && w.CurrentPage == hit.Page, $"at {w.PagesOnScreen}, page {w.CurrentPage+1}, visible {w.CurrentMatchVisible}");
                    w.CloseSearch();
                }
                log.Close();
                return failed;
            }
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
                Check(new[] { "LXGW ZhiSong CL", "Source Han Serif CN", "LXGW WenKai" }.All(AppFonts.Has),
                    "all three bundled Chinese font families are available");
                Check(true, "KaiTi installed: " + Fonts.HasKai);
                Check(true, "font buttons: " + string.Join(" / ", Fonts.Labels()) + "; installed: " + string.Join(", ", Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name).Where(n => n.Contains("Source") || n.Contains("Noto") || n.Contains("yyb"))));
                string books = Path.Combine(folder, "books");
                var paths = files.Length > 0 ? files : Fixtures(books);
                await Wait(300);
                Check(w.TabCount == 1 && w.CurrentBook.IsSample, "starts with the sample book");
                var session = Path.Combine(folder, "session-" + Guid.NewGuid().ToString("N"));
                var sessionWindow = new MainWindow(Preferences.Read(session), Array.Empty<string>());
                sessionWindow.Show();
                await sessionWindow.Open(paths.Take(2));
                var lastBook = sessionWindow.CurrentBook.Key;
                sessionWindow.Close();
                var restoredWindow = new MainWindow(Preferences.Read(session), Array.Empty<string>());
                restoredWindow.Show();
                for (int i = 0; i < 100 && restoredWindow.CurrentBook.Key != lastBook; i++) await Wait(50);
                Check(restoredWindow.TabCount == Math.Min(2, paths.Length) && restoredWindow.CurrentBook.Key == lastBook,
                    "reopen saved tabs and resume the last active book");
                restoredWindow.Close();
                // Fonts built into the exe have their licences unpacked next to them.
                var licenses = Directory.Exists(AppFonts.LicenseFolder) ? Directory.GetFiles(AppFonts.LicenseFolder).Select(Path.GetFileName).ToList() : new List<string>();
                Check(!AppFonts.Embedded.Any() || (licenses.Contains("README.md") && licenses.Count >= 4),
                    "bundled fonts: " + string.Join(", ", AppFonts.Embedded) + "; licences: " + string.Join(", ", licenses));
                Check(w.FitsScreen, "the window and its title bar fit the screen: " + w.Position + " " + w.FrameSize);
                await CheckNavDrag(w);
                int bodySize = w.Settings.FontSize, zoom = w.Settings.Zoom;
                w.SetZoom(100);
                w.SetUiScale(120);
                await Wait(850);
                var percent = w.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (b.Content as string) == "120%");
                var sampleText = w.GetVisualDescendants().OfType<PageText>().First();
                double ScaleOf(Control c) => c.TranslatePoint(new Point(0,100), w).Value.Y - c.TranslatePoint(default, w).Value.Y;
                Check(percent != null && Math.Abs(ScaleOf(percent)-120)<.1 && Math.Abs(ScaleOf(sampleText)-100)<.1
                    && w.Settings.FontSize == bodySize && w.Settings.Zoom == 100, "UI size scales controls independently from page zoom");
                Check(Preferences.Read(w.Settings.DirectoryPath).UiScale == 120, "saved UI size");
                Shot(w, folder, "mac-ui-size");
                if (percent != null) percent.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                else w.SetUiScale(100);
                await Wait(250);
                Check(w.Settings.UiScale == 100, "reset UI size");
                w.SetZoom(zoom);
                // A runner's pointer at the top edge reveals the toolbar and hides the corner button.
                w.IgnoreRealPointer = true;
                w.ToggleFullScreen(); await Wait(500);
                w.PointerAt(w.Bounds.Height / 2);
                Check(w.IsFullScreen && w.ExitFullScreenShown, "full screen shows an exit button in the corner");
                w.ClickExitFullScreen(); await Wait(500);
                Check(!w.IsFullScreen && !w.ExitFullScreenShown, "the exit button leaves full screen");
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
                // Back and forward: a jump from the contents remembers the place, also part-way down a page.
                w.ScrollBy(120); await Wait(300);
                int fromPage = w.CurrentPage; double fromOffset = w.PageOffset;
                w.ToggleFullScreen(); await Wait(600);
                Check(fromOffset > 0 && w.CurrentPage == fromPage && Math.Abs(w.PageOffset - fromOffset) < .005,
                    $"full screen keeps the reading position: {fromOffset:F4} -> {w.PageOffset:F4}");
                w.ScrollBy(90); await Wait(300);
                fromPage = w.CurrentPage; fromOffset = w.PageOffset;
                w.ClickExitFullScreen(); await Wait(600);
                Check(fromOffset > 0 && w.CurrentPage == fromPage && Math.Abs(w.PageOffset - fromOffset) < .005,
                    $"leaving full screen keeps the new reading position: {fromOffset:F4} -> {w.PageOffset:F4}");
                w.JumpTo(3); await Wait(400);
                Check(w.CurrentPage == 3 && w.CanTravel(true) && !w.CanTravel(false), "a jump can be gone back from");
                w.Travel(true); await Wait(500);
                Check(w.CurrentPage == fromPage && Math.Abs(w.PageOffset - fromOffset) < .05 && w.CanTravel(false),
                    "back returns to the same place on the page: page " + (w.CurrentPage + 1) + ", " + w.PageOffset.ToString("0.00") + " (was " + fromOffset.ToString("0.00") + ")");
                w.Travel(false); await Wait(400);
                Check(w.CurrentPage == 3 && !w.CanTravel(false), "forward goes to the jump again");
                // Bookmark notes: a bookmark keeps an excerpt of the page, the note editor saves a note, the bookmarks
                // list shows both, and removing the bookmark removes the note.
                w.Go(1); await Wait(300);
                w.ToggleMark();
                var mark = w.NoteFor(1);
                string pageText = w.CurrentBook.Pages[1].Body.Replace("\n", " ");
                Check(w.IsMarked(1) && mark != null && mark.Quote.Length > 10 && pageText.Contains(mark.Quote.TrimEnd('…').Substring(0, 10)), "a bookmark keeps an excerpt: " + (mark == null ? "none" : mark.Quote));
                w.EditNote(); await Wait(600);
                bool opened = w.NoteOpen;
                w.TypeNote("秋天再读一遍"); w.SaveNote(); await Wait(400);
                w.ShowBookmarks(true); await Wait(200);
                Check(opened && !w.NoteOpen && w.NoteFor(1).Text == "秋天再读一遍" && w.BookmarkLabels.Any(l => l.StartsWith("秋天再读一遍 · ")),
                    "the note editor saves a note shown in the bookmarks: " + string.Join(" | ", w.BookmarkLabels));
                w.EditNote(); await Wait(600); w.TypeNote("不保存"); w.CancelNote(); await Wait(300);
                Check(w.NoteFor(1).Text == "秋天再读一遍", "closing the editor without saving keeps the note");
                w.ToggleMark(); await Wait(200);
                Check(!w.IsMarked(1) && w.NoteFor(1) == null && w.BookmarkLabels.Count == 0, "removing the bookmark removes its note");
                w.ShowBookmarks(false);
                // Selecting across pages: from the second line of one page to the first line of the next, with the
                // chapter title between them; every block in the range shows it, and copying takes the book's text.
                w.Go(1); await Wait(400);
                var p1 = w.BodyPoint(1, 1); var p2 = w.BodyPoint(2, 1);
                // Scroll until the next page is on screen too.
                for (int i = 0; i < 12 && (p1 == null || p2 == null); i++) { w.ScrollBy(120); await Wait(250); p1 = w.BodyPoint(1, 1); p2 = w.BodyPoint(2, 1); }
                if (p1 != null && p2 != null) w.DragSelect(p1.Value, p2.Value);
                await Wait(200);
                string chosen = w.SelectedText;
                string title2 = w.CurrentBook.Pages[2].Heading;
                Check(w.SelectionActive && chosen.Contains("\n" + title2 + "\n") && w.SelectedBlocks >= 3,
                    "selection runs across pages and the chapter title: " + chosen.Length + " characters, " + w.SelectedBlocks + " blocks; pages on screen " + w.PagesOnScreen);
                await w.CopySelection(); await Wait(200);
                string pasted = await w.Clipboard.GetTextAsync();
                for (int i = 0; i < 5 && pasted != chosen; i++) { await Wait(200); pasted = await w.Clipboard.GetTextAsync(); }
                Check(pasted == chosen, "copy puts the selection on the clipboard");
                w.SelectPage(3); await Wait(100);
                Check(w.SelectedText == w.CurrentBook.Pages[3].Heading + "\n" + w.CurrentBook.Pages[3].Body, "select this page takes its title and text");
                w.ClearSelection(); await Wait(100);
                Check(!w.SelectionActive && w.SelectedBlocks == 0, "clearing the selection removes the highlight");
                // With WREAD_SELFTEST_MOUSE=1 on Windows, the same drag is made with the real mouse (it moves the pointer).
                if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("WREAD_SELFTEST_MOUSE") == "1" && p1 != null && p2 != null) {
                    w.ClearSelection(); w.Topmost = true; w.Activate(); await Wait(400);
                    // Both ends inside the reading area: the next page's second line, and a point on the page above it.
                    double viewHeight = w.BenchViewer.Viewport.Height;
                    var end = w.BodyPoint(2, 1).Value;
                    if (end.Y > viewHeight * .8 || end.Y < viewHeight * .5) { w.ScrollBy(end.Y - viewHeight * .65); await Wait(400); end = w.BodyPoint(2, 1).Value; }
                    var start = new Point(end.X + 40, end.Y - 260);
                    w.DragSelect(start, end);
                    string wanted = w.SelectedText;
                    w.ClearSelection(); await Wait(100);
                    var s1 = w.ScreenPoint(start); var s2 = w.ScreenPoint(end);
                    RealMouse.Drag(s1.X, s1.Y, s2.X, s2.Y);
                    await Wait(400);
                    // Screen pixels are whole numbers, so the ends can land a character or two away.
                    Check(wanted.Length > 20 && wanted.Contains("\n") && w.SelectedText.Contains("\n") && Math.Abs(w.SelectedText.Length - wanted.Length) <= 8,
                        "a real mouse drag selects across pages: " + w.SelectedText.Length + " of " + wanted.Length + " characters");
                    w.Select(new TextSpot(1, 0), new TextSpot(1, 0));
                    w.DragSelect(p1.Value, p2.Value);
                }
                // Text width and paragraph spacing; matches are still marked when each paragraph is a block of its own.
                w.Go(1); await Wait(300);
                string beforeWidth = w.PagesOnScreen;
                w.SetTextWidth(780); await Wait(600);
                // Changing the layout draws the pages again at the same place (it used to go back to the first page).
                Check(w.CurrentPage == 1 && w.BodyParts(1) > 0, "the page stays in view after a layout change: " + beforeWidth + " -> " + w.PagesOnScreen);
                Check(Math.Abs(w.PageWidth(1) - 780) < 1, "wide text width: " + w.PageWidth(1) + " (page " + (w.CurrentPage + 1) + ", pages on screen: " + w.PagesOnScreen + ")");
                w.SetParagraphGap(16); await Wait(400);
                int parts = w.BodyParts(1);
                w.OpenSearch(); w.SearchText = "银杏"; await w.Search(false); w.ShowResult(0); await Wait(400);
                Check(parts > 1 && w.MarkedBlocks > 0, "paragraph spacing makes a block per paragraph, still marked by search: " + parts + " blocks, " + w.MarkedBlocks + " marked");
                w.CloseSearch(); w.Travel(true); await Wait(200);
                w.SetParagraphGap(0); w.SetTextWidth(640); await Wait(300);
                Check(w.BodyParts(1) == 1 && Math.Abs(w.PageWidth(1) - 640) < 1, "back to one block and the normal width");
                // A layout for this book only: its font size stays with it while another book uses the general one.
                int general = w.Settings.FontSize;
                w.SetOwnStyle(true); w.SetFontSize(general + 6); await Wait(200);
                w.ActivateTab(1); await Wait(300);
                int other = w.Settings.FontSize;
                w.ActivateTab(0); await Wait(300);
                int back = w.Settings.FontSize;
                w.SetOwnStyle(false); await Wait(200);
                Check(other == general && back == general + 6 && w.Settings.FontSize == general && !w.OwnStyle,
                    "layout for this book: " + back + " here, " + other + " in another book, " + w.Settings.FontSize + " after turning it off");
                // Auto-scroll moves the page on its own and stops when asked.
                w.Go(0); await Wait(300);
                double top = w.ScrollTop; w.ScrollSpeed = 100; w.ToggleScroll(); await Wait(1200);
                double moved = w.ScrollTop - top;
                Check(w.AutoScrolling && moved > 40, "auto-scroll moves the page: " + Math.Round(moved) + " in 1.2 s (window active: " + w.IsActive + ")");
                w.ToggleScroll(); double stopped = w.ScrollTop; await Wait(500);
                Check(!w.AutoScrolling && Math.Abs(w.ScrollTop - stopped) < 1, "auto-scroll stops");
                // Immersive full screen: no bars until the pointer reaches the top or bottom edge.
                w.ToggleFullScreen(); await Wait(500);
                bool hidden = !w.TopBarShown && !w.PageBarShown;
                w.PointerAt(2); await Wait(200);
                bool topBack = w.TopBarShown && !w.ExitFullScreenShown;
                w.PointerAt(w.Bounds.Height / 2); await Wait(200);
                bool topGone = !w.TopBarShown && w.ExitFullScreenShown;
                w.PointerAt(w.Bounds.Height - 2); await Wait(200);
                bool bottomBack = w.PageBarShown;
                w.PointerAt(w.Bounds.Height / 2); await Wait(200);
                Check(hidden && topBack && topGone && bottomBack && !w.PageBarShown, "full screen bars show at the edges and hide again: " + hidden + topBack + topGone + bottomBack);
                w.ToggleFullScreen(); await Wait(500);
                Check(w.TopBarShown && w.PageBarShown && !w.IsFullScreen, "leaving full screen brings the bars back");
                w.Go(2); await Wait(300);
                // Search: the matches are listed by chapter under the box, and the page stays put until one is chosen.
                var leaf = w.CurrentBook.Pages[2];
                int startOfTerm = leaf.Heading.Length + 1 + leaf.Body.IndexOf("银杏", StringComparison.Ordinal);
                w.Select(new TextSpot(2, startOfTerm), new TextSpot(2, startOfTerm + 2));
                w.SearchText = "previous";
                w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F,
                    KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control });
                await Until(() => w.Results.Count == 24);
                Check(w.SearchText == "银杏", "Find uses the selected text");
                w.ClearSelection();
                Check(w.SearchOpen && w.ResultsShown && w.Results.Count == 24 && w.Results.Count(r => r.Chapter != null) == 4 && w.CurrentPage == 2
                    && w.SearchCountText == Text.L("24 个结果", "24 results"), "search lists the matches by chapter without moving: " + w.SearchCountText + ", page " + (w.CurrentPage + 1));
                Shot(w, folder, "mac-search");
                w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F3 });
                await Wait(200);
                Check(w.SearchCountText == "13 / 24", "F3 starts on the current page");
                w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F3, KeyModifiers = KeyModifiers.Shift });
                await Wait(200);
                Check(w.SearchCountText == "12 / 24", "Shift+F3 goes to the previous result");
                w.ShowResult(18); await Wait(300);
                Check(w.CurrentPage == 3 && !w.ResultsShown && w.SearchCountText == "19 / 24" && w.MarkedBlocks > 0, "choosing a result goes to it and marks the matches: " + w.SearchCountText + ", page " + (w.CurrentPage + 1));
                int beforeSearch = 2;
                foreach (int targetIndex in new[] { 1, 22, 7, 19, 13, 23 }) {
                    w.ShowResult(0);
                    w.ShowResult(targetIndex);
                    await Wait(350);
                    Check(w.CurrentPage == targetIndex / 6 && w.CurrentMatchVisible,
                        "rapid search jumps reveal the last requested match " + targetIndex + " on page " + (w.CurrentPage + 1));
                }
                w.CloseSearch(); await Wait(100);
                Check(w.MarkedBlocks == 0 && w.Results.Count == 0, "closing search clears the marks and the list");
                w.Travel(true); await Wait(400);
                Check(w.CurrentPage == beforeSearch, "back returns from the search result to where reading was: page " + (w.CurrentPage + 1));
                // Each character uses the first font of the list that has it, as on Windows: Latin and curly quotes
                // in the Latin font, Chinese in the Chinese one, instead of whatever font the system falls back to.
                var mixed = w.FontsUsed("他说：“Ginkgo 银杏。”");
                var listed = FontRuns.Names(Fonts.Body(w.Settings)).ToList();
                string han = mixed.FirstOrDefault(m => m.Key.Contains("银")).Value, latin = mixed.FirstOrDefault(m => m.Key.Contains("Ginkgo")).Value;
                Check(han != null && latin != null && listed.Contains(han) && listed.Contains(latin) && listed.IndexOf(latin) <= listed.IndexOf(han),
                    "body text keeps to the chosen font list: " + string.Join(", ", mixed.Select(m => m.Key + "=" + m.Value)));
                // Importing a font: it is copied into WRead's own folder, becomes the body font with the serif list
                // behind it, and can be removed again. A file that is not a font is refused with a reason.
                string sampleFont = new[] { @"C:\Windows\Fonts\simkai.ttf", "/System/Library/Fonts/Supplemental/Songti.ttc", "/System/Library/Fonts/STHeiti Light.ttc" }.FirstOrDefault(File.Exists);
                if (sampleFont != null) {
                    string copy = Path.Combine(folder, "导入 测试" + Path.GetExtension(sampleFont));
                    File.Copy(sampleFont, copy, true);
                    string family = w.ImportFont(copy); await Wait(400);
                    Shot(w, folder, "mac-font-import");
                    var drawn = w.FontsUsed("银杏叶");
                    Check(w.ImportedFonts.Contains(family) && w.BodyFonts.StartsWith(family + ",") && drawn.Values.All(v => v == family) && File.Exists(Path.Combine(AppFonts.ImportFolder, Path.GetFileName(copy))),
                        "imported font becomes the body font: " + family + " -> " + string.Join(", ", drawn.Select(d => d.Key + "=" + d.Value)));
                    File.Delete(copy);
                    Check(w.ImportFont(Path.Combine(AppFonts.ImportFolder, Path.GetFileName(copy))) == family && w.ImportedFonts.Count == 1, "importing the same font again adds nothing");
                    w.RemoveImportedFont(family); await Wait(200);
                    Check(w.ImportedFonts.Count == 0 && !w.BodyFonts.StartsWith(family + ","), "removing the imported font goes back to the chosen built-in font");
                }
                string notFont = Path.Combine(folder, "不是字体.ttf");
                File.WriteAllText(notFont, "plain text");
                string refused = null;
                try { w.ImportFont(notFont); } catch (InvalidDataException ex) { refused = ex.Message; }
                Check(refused != null && w.ImportedFonts.Count == 0, "a file that is not a font is refused: " + refused);
                // A line break after characters from a subset font with no space glyph (Source Han Serif SC Heavy) once
                // kept Avalonia's layout from ever finishing. Every body font must lay out such paragraphs quickly.
                string paragraphs = string.Concat(Enumerable.Repeat("钟声敲过三下，他顺着河岸慢慢点了点头……\n\n\u3000\u3000第1章 银河渡口 Ginkgo\n", 20));
                foreach (var choice in new[] { new Preferences { Serif = true }, new Preferences { Serif = false }, new Preferences { Kai = true } }) {
                    double ms = MainWindow.LayoutMs(Fonts.Body(choice), paragraphs);
                    Check(ms < 1500, "lays out paragraphs in " + FontRuns.Names(Fonts.Body(choice)).First() + ": " + Math.Round(ms) + " ms");
                }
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
                // The format converter: it finds the chapters by the rule, they are renamed and folded together by
                // hand in its list, and the edited chapters are what each format is written with.
                w.Settings.Converter = new ConvertSettings();
                w.Settings.Theme = 2; w.SetLanguage(false); await Wait(250);
                await w.OpenConverter(paths[0]); await Until(() => !w.Splitting, 4000);
                Check(w.ConverterWindow.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark
                    && w.ConverterWindow.Resources.ContainsKey("ButtonForegroundDisabled"),
                    "night converter uses dark controls and the reading palette");
                var splitFound = w.ConverterChapters;
                Check(w.ConverterOpen && splitFound.Count == 4 && splitFound[0] == "第一章 秋天的折扇", "the converter finds the chapters: " + string.Join(" | ", splitFound));
                w.SetChapterMode(ChapterMode.Length, 2); await w.ResplitAsync();
                Check(w.ConverterChapters.Count == 2, "the converter splits into equal parts: " + w.ConverterChapters.Count);
                w.SetChapterMode(ChapterMode.Auto); await w.ResplitAsync();
                w.RenameChapter(2, "第三章 改过的名字"); w.MergeChapter(1); await Wait(300);
                var edited = w.ConverterChapters;
                Check(edited.Count == 3 && edited[0] == "第一章 秋天的折扇" && edited[1] == "第三章 改过的名字" && edited[2] == "第四章 雨后的石阶",
                    "chapters renamed and folded together in the list: " + string.Join(" | ", edited));
                Shot(w.ConverterWindow, folder, "mac-converter");
                var cover = w.DrawCover("草木手记", "佚名");
                File.WriteAllBytes(Path.Combine(folder, "mac-cover.png"), cover);
                Check(cover.Length > 2000 && cover[1] == (byte)'P' && cover[2] == (byte)'N', "a cover is drawn from the title: " + cover.Length + " bytes");
                string converted = Path.Combine(books, "converted");
                if (Directory.Exists(converted)) Directory.Delete(converted, true);
                Directory.CreateDirectory(converted);
                foreach (var format in new[] { BookFormat.Epub, BookFormat.Txt, BookFormat.Pdf }) {
                    w.SetConvertFormat(format, converted, false); await Wait(100);
                    string made = await w.ConvertBook();
                    bool ok = made != null && File.Exists(made) && Path.GetDirectoryName(made) == converted;
                    string detail = made == null ? w.ConvertStatusText : Path.GetFileName(made);
                    if (ok && format == BookFormat.Epub) {
                        var epub = await Book.Open(made);
                        var heads = epub.Pages.Select(pg => pg.Heading).ToList();
                        ok = heads.Contains("第三章 改过的名字") && !heads.Contains("第二章 香樟与清风") && heads.Count(h => (h ?? "").StartsWith("第")) == 3;
                        detail += ": " + string.Join(" | ", heads);
                    } else if (ok && format == BookFormat.Txt) {
                        string all = File.ReadAllText(made);
                        ok = all.Contains("第三章 改过的名字") && !all.Contains("第三章 竹影穿过窗台") && all.Contains("第二章 香樟与清风");
                    } else if (ok) {
                        string all = string.Join("\n", await Book.PdfText(made));
                        ok = all.Contains("改过的名字") && !all.Contains("竹影穿过窗台");
                        detail += ", " + all.Length + " characters of text";
                    }
                    Check(ok, "the converter writes " + format + " with the edited chapters: " + detail + " (" + w.ConvertStatusText + ")");
                }
                w.CloseConverter(); await Wait(300);
                w.Settings.Theme = 0; w.SetLanguage(false); await Wait(250);
                Check(!w.ConverterOpen, "the converter closes");
                Check(ReadingTimer.Format(TimeSpan.FromMinutes(65)) == "1 小时 05 分", "reading time format");

                // PDF text: the exported PDF has real text, which is searched, marked and selected over the drawn page.
                string pdfOut = Path.Combine(books, "roundtrip.pdf");
                foreach (var input in new[] { pdfOut, Path.Combine(books, "roundtrip.epub") }) {
                    var source = await Conversion.Open(input);
                    source.Cut(settings.Rule, 0);
                    foreach (var outputFormat in new[] { BookFormat.Txt, BookFormat.Epub, BookFormat.Pdf }) {
                        if (Path.GetExtension(input) == Conversion.Extension(outputFormat)) continue;
                        var output = Path.Combine(books, "from-" + Path.GetExtension(input).TrimStart('.') + Conversion.Extension(outputFormat));
                        source.Save(output, outputFormat, settings, null, outputFormat == BookFormat.Pdf ? PdfFontChoice.Find(0) : null);
                        var convertedBook = await Book.Open(output);
                        if (convertedBook.IsPdf) await convertedBook.PdfTextRead;
                        Check(convertedBook.Find("银杏", 1).Count > 0, Path.GetExtension(input) + " to " + outputFormat + " preserves Chinese text");
                    }
                }
                if (File.Exists(pdfOut)) {
                    await w.Open(new[] { pdfOut }); await Wait(600);
                    await w.CurrentBook.PdfTextRead; await Wait(600);
                    // The book may open where an earlier run left it; the check is made on the first page.
                    w.Go(0); await Wait(600);
                    Check(w.CurrentBook.IsPdf && w.CurrentBook.PdfHasText && w.PdfTextShown(0), "PDF text is read and laid over the page: " + w.PageParts(0) + " (" + w.CurrentBook.Title + ", pdf " + w.CurrentBook.IsPdf + ", text " + w.CurrentBook.PdfHasText + ", page " + (w.CurrentPage + 1) + ", tabs " + w.TabCount + ", active " + w.IsActive + ")");
                    // The cover contains only the title. Select a word on a page of the actual chapter.
                    var target = w.CurrentBook.Find("银杏", 1).Single();
                    w.Go(target.Page); await Wait(500);
                    w.Select(new TextSpot(target.Page, target.Start), new TextSpot(target.Page, target.Start + 2));
                    Check(w.SelectedText == "银杏", "PDF selection uses the chapter text");
                    int beforeFind = w.CurrentPage;
                    w.SearchText = "previous";
                    w.OpenSearch(); await Until(() => w.Results.Count > 0);
                    Check(w.SearchText == "银杏" && w.ResultsShown && w.CurrentPage == beforeFind, "PDF Find lists the selected text without jumping");
                    w.ClearSelection();
                    int pdfHits = w.Results.Count;
                    w.ShowResult(0); await Wait(500);
                    Check(pdfHits > 0 && w.SearchCountText.StartsWith("1 / "), "PDF search finds the text: " + w.SearchCountText);
                    w.CloseSearch(); await Wait(200);
                    w.SelectPage(w.CurrentPage); await Wait(200);
                    Check(w.SelectedText.Contains("银杏"), "PDF text can be selected and copied: " + w.SelectedText.Length + " characters");
                    w.ClearSelection();
                }

                // Formatted pages: a Markdown file with a heading, emphasis, inline and display formulas, a list,
                // a table and a picture, drawn as such; search marks inside the table, and selection covers the page.
                string md = Path.Combine(books, "排版.md");
                string png = Path.Combine(books, "dot.png");
                using (var dot = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(40, 24), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul)) dot.Save(png);
                File.WriteAllText(md, "# 银杏笔记\n\n叶子是**扇形**的，面积约为 $S=\\frac{1}{2}r^2\\theta$。\n\n- 第一条\n- 第二条\n\n| 部位 | 颜色 |\n|---|---|\n| 叶 | 金黄 |\n\n$$\\sum_{i=1}^{n} i = \\frac{n(n+1)}{2}$$\n\n![小图](dot.png)\n\n结尾的段落。\n", new UTF8Encoding(false));
                await w.Open(new[] { md }); await Wait(800);
                w.Go(0); await Wait(500);
                string layoutParts = w.PageParts(0);
                Check(layoutParts.Contains("formulas 2") && layoutParts.Contains("pictures 1") && layoutParts.Contains("tables 1") && !layoutParts.StartsWith("blocks 0") && !layoutParts.StartsWith("blocks 1,"),
                    "formatted page has its formulas, picture and table: " + layoutParts);
                w.OpenSearch(); w.SearchText = "金黄"; await w.Search(false); w.ShowResult(0); await Wait(400);
                Check(w.Results.Count == 1 && w.MarkedBlocks == 1, "search marks text in a table cell: " + w.Results.Count + " result, " + w.MarkedBlocks + " marked");
                w.CloseSearch(); await Wait(300);
                long inkBefore = InkOnScreen(w);
                w.SelectPage(0); await Wait(200);
                Check(w.SelectedText == w.CurrentBook.Pages[0].Heading + "\n" + w.CurrentBook.Pages[0].Body || w.SelectedText == w.CurrentBook.Pages[0].Body,
                    "selecting a formatted page takes its text, formulas as TeX: " + w.SelectedText.Replace("\n", " / "));
                w.ClearSelection();
                await Wait(300);
                // Clearing a selection once left a block of runs drawing no text (see PageText); the page keeps its ink.
                long inkAfter = InkOnScreen(w);
                if (inkBefore >= 0) Check(inkAfter > inkBefore * .9, "the page's text is still drawn after the selection is cleared: " + inkAfter + " dark pixels, " + inkBefore + " before");
                Shot(w, folder, "mac-formatted");
                string tex = Path.Combine(books, "公式.tex");
                File.WriteAllText(tex, @"\documentclass{article}
\begin{document}
\section{测试}
行内公式 $a^2+b^2=c^2$。
\[\frac{1}{2}+\sqrt{x}\]
\end{document}");
                await w.Open(new[] { tex });
                await Until(() => w.PageParts(0).Contains("formulas 2"));
                Check(w.CurrentBook.Key == tex && w.PageParts(0).Contains("formulas 2"), "standalone LaTeX renders inline and display math");
                Shot(w, folder, "mac-latex");
                var shortcut = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
                w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.L, KeyModifiers = shortcut });
                await Until(() => w.OwnedWindows.Count > 0);
                var library = w.OwnedWindows.Single();
                library.GetVisualDescendants().OfType<TextBox>().Single().Text = "草木手记.txt";
                await Wait(250);
                var shelf = library.GetVisualDescendants().OfType<ListBox>().Single();
                Check(shelf.Items.Count == 1 && (string)((ListBoxItem)shelf.SelectedItem).Tag == paths[0], "library filters recent books by file name");
                library.Close();
                await Wait(250);
                if (OperatingSystem.IsWindows()) {
                    await w.Clipboard.SetTextAsync("\"" + paths[0] + "\"");
                    w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.V, KeyModifiers = shortcut });
                    await Until(() => w.CurrentBook.Key == paths[0]);
                    Check(w.CurrentBook.Key == paths[0], "Ctrl+V opens a quoted file path");
                }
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
