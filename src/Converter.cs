using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WRead {
    // One chapter in the converter's preview list. Renaming it renames the chapter that will be written.
    public sealed class ChapterRow : INotifyPropertyChanged {
        readonly TextChapter chapter;
        public ChapterRow(TextChapter c, int index) { chapter = c; Index = index; }
        public event PropertyChangedEventHandler PropertyChanged;
        public int Index { get; private set; }
        public string Number { get { return (Index + 1).ToString("000"); } }
        public string Title {
            get { return chapter.Heading; }
            set {
                string v = (value ?? "").Trim();
                // An empty title is not kept; the old one comes back.
                if (v.Length > 0 && v != chapter.Heading) { chapter.Heading = v; chapter.Detected = true; }
                if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Title"));
            }
        }
        public string Size { get { return chapter.Body.Length == 0 ? Lang.L("标题页", "Title page") : Reader.Characters(chapter.Body.Length); } }
        public bool First { get { return Index == 0; } }
        public bool Empty { get { return chapter.Body.Length == 0; } }
    }

    // The format converter: TXT, EPUB and PDF to one another, with EasyPub's ways of finding chapters.
    public partial class Reader {
        Conversion conversion;
        string coverPicture, lastOutput;
        int splitVersion, loadVersion;
        bool converting, syncingConvert;
        readonly DispatcherTimer splitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };

        ConvertSettings Conv {
            get {
                if (pref.Converter == null) pref.Converter = new ConvertSettings();
                if (pref.Converter.Rule == null) pref.Converter.Rule = new ChapterRule();
                return pref.Converter;
            }
        }
        public bool ConverterOpen { get { return UI<Grid>("ConvertOverlay").Visibility == Visibility.Visible; } }
        public Conversion CurrentConversion { get { return conversion; } }
        public bool Converting { get { return converting; } }
        public string ConvertStatusText { get { return UI<TextBlock>("ConvertStatus").Text; } }
        public string LastOutput { get { return lastOutput; } }

        public static string Characters(long n) {
            if (Lang.English) return n.ToString("N0", CultureInfo.InvariantCulture) + " chars";
            return n < 10000 ? n + " 字" : (n / 10000.0).ToString("0.#", CultureInfo.InvariantCulture) + " 万字";
        }
        static string FileSize(long bytes) {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
            return (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }

        void WireConverter() {
            Click("ConvertOpen", () => { if (ConverterOpen) CloseConverter(); else OpenConverter(null); });
            Click("ConvertClose", CloseConverter);
            Click("ConvertPick", PickSource);
            Click("ConvertStart", StartConvert);
            Click("ConvertReveal", () => {
                if (lastOutput != null && File.Exists(lastOutput)) Process.Start("explorer.exe", "/select,\"" + lastOutput + "\"");
            });
            Click("ConvertFolder", ChooseFolder);
            Click("ConvertFolderReset", () => { Conv.Folder = ""; ConverterOptions(); SaveSoon(); });
            UI<Grid>("DropZone").MouseLeftButtonUp += delegate { PickSource(); };
            var overlay = UI<Grid>("ConvertOverlay");
            overlay.DragOver += (s, e) => {
                bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
                e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
                DropHighlight(files); e.Handled = true;
            };
            overlay.DragLeave += delegate { DropHighlight(false); };
            // A file dropped on the converter is converted, not opened for reading.
            overlay.Drop += (s, e) => {
                DropHighlight(false);
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length > 0) LoadSource(paths[0]);
                e.Handled = true;
            };
            Action<string, Action<string>> field = (name, set) => {
                var box = UI<TextBox>(name);
                box.TextChanged += delegate { if (!syncingConvert) { set(box.Text); QueueSplit(); } };
            };
            field("RuleExtra", v => Conv.Rule.Extra = v.Trim());
            field("RulePatternBox", v => Conv.Rule.Pattern = v.Trim());
            field("RuleParts", v => { int n; Conv.Rule.Parts = int.TryParse(v.Trim(), out n) ? n : 0; });
            field("MergeShort", v => { int n; Conv.MinChapter = int.TryParse(v.Trim(), out n) && n > 0 ? n : 0; });
            Action<string, Action<bool>> check = (name, set) => {
                var box = UI<CheckBox>(name);
                box.Click += delegate { set(box.IsChecked == true); SaveSoon(); };
            };
            check("RuleLeading", v => { Conv.Rule.LeadingSpace = v; ConverterOptions(); Resplit(); });
            check("ConvertIndent", v => Conv.Indent = v);
            check("ConvertBlank", v => Conv.RemoveBlankLines = v);
            check("ConvertOpenAfter", v => Conv.OpenAfter = v);
            splitTimer.Tick += delegate { splitTimer.Stop(); Resplit(); };
            var chapters = UI<ListBox>("ChapterList");
            chapters.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) => {
                var b = e.OriginalSource as Button;
                var row = b == null ? null : b.Tag as ChapterRow;
                if (row != null) MergeChapter(row.Index);
            }));
            // Enter keeps the new title and leaves the box.
            chapters.PreviewKeyDown += (s, e) => {
                var box = e.OriginalSource as TextBox;
                if (box == null || e.Key != Key.Enter) return;
                var binding = box.GetBindingExpression(TextBox.TextProperty);
                if (binding != null) binding.UpdateSource();
                var item = ItemsControl.ContainerFromElement(chapters, box) as ListBoxItem;
                if (item != null) item.Focus(); else Keyboard.ClearFocus();
                e.Handled = true;
            };
            WheelByDistance(chapters);
        }

        void DropHighlight(bool on) {
            var frame = UI<Rectangle>("DropFrame");
            frame.SetResourceReference(Shape.StrokeProperty, on ? "Accent" : "Line");
            frame.StrokeThickness = on ? 2.2 : 1.6;
            UI<Grid>("DropZone").SetResourceReference(Panel.BackgroundProperty, on ? "Tint" : "Paper");
        }

        public void OpenConverter(string path) {
            if (string.IsNullOrWhiteSpace(path)) path = null;
            var overlay = UI<Grid>("ConvertOverlay");
            if (overlay.Visibility != Visibility.Visible) {
                Selection.Clear();
                overlay.Visibility = Visibility.Visible;
                overlay.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
                UpdateTimer();
            }
            UI<Button>("ConvertOpen").SetResourceReference(Control.BackgroundProperty, "Well");
            FillConverterFields(); ConverterOptions(); ShowSource();
            if (conversion != null) RefreshChapters(false);
            // With no file given, convert the book being read, unless the converter already holds it.
            if (path == null && book != null && !book.IsSample && File.Exists(book.Key) && !converting
                && (conversion == null || !string.Equals(conversion.Source, book.Key, StringComparison.OrdinalIgnoreCase))) path = book.Key;
            if (path != null) LoadSource(path);
        }
        public void CloseConverter() {
            splitTimer.Stop();
            UI<Grid>("ConvertOverlay").Visibility = Visibility.Collapsed;
            UI<Button>("ConvertOpen").Background = Brushes.Transparent;
            Keyboard.ClearFocus();
            UpdateTimer(); SaveSoon();
        }

        void FillConverterFields() {
            syncingConvert = true;
            var c = Conv; var r = c.Rule;
            UI<TextBox>("RuleExtra").Text = r.Extra ?? "";
            UI<TextBox>("RulePatternBox").Text = r.Pattern ?? "";
            UI<TextBox>("RuleParts").Text = r.Parts.ToString(CultureInfo.InvariantCulture);
            UI<TextBox>("MergeShort").Text = c.MinChapter.ToString(CultureInfo.InvariantCulture);
            UI<CheckBox>("RuleLeading").IsChecked = r.LeadingSpace;
            UI<CheckBox>("ConvertIndent").IsChecked = c.Indent;
            UI<CheckBox>("ConvertBlank").IsChecked = c.RemoveBlankLines;
            UI<CheckBox>("ConvertOpenAfter").IsChecked = c.OpenAfter;
            syncingConvert = false;
        }

        // A segmented control: the chosen part sits raised on the well, like the contents and bookmarks tabs.
        void Segments(string host, string[] names, int selected, Action<int> select) {
            var panel = UI<UniformGrid>(host); panel.Children.Clear();
            for (int i = 0; i < names.Length; i++) {
                int n = i;
                var b = new Button { Content = names[i], FontSize = 12.5, Padding = new Thickness(4, 7, 4, 7) };
                if (n == selected) {
                    b.SetResourceReference(Control.BackgroundProperty, "Surface");
                    b.SetResourceReference(Control.ForegroundProperty, "Accent");
                    b.FontWeight = FontWeights.SemiBold;
                } else { b.Background = Brushes.Transparent; b.SetResourceReference(Control.ForegroundProperty, "Ink"); }
                b.Click += delegate { select(n); };
                panel.Children.Add(b);
            }
        }
        // A row of choices with an outline, filled when chosen.
        void Choices(string host, string[] names, int selected, Action<int> select) {
            var panel = UI<UniformGrid>(host); panel.Children.Clear();
            for (int i = 0; i < names.Length; i++) {
                int n = i; bool on = n == selected;
                var b = new Button { Content = names[i], FontSize = 12, Padding = new Thickness(2, 6, 2, 6), Margin = new Thickness(1.5, 0, 1.5, 3) };
                b.SetResourceReference(Control.BackgroundProperty, on ? "Tint" : "Surface");
                b.SetResourceReference(Control.ForegroundProperty, on ? "Accent" : "Ink");
                b.SetResourceReference(Control.BorderBrushProperty, on ? "Accent" : "Line");
                b.Click += delegate { select(n); };
                panel.Children.Add(b);
            }
        }
        // Small buttons that put a ready-made expression into a box.
        void Presets(string host, string target, string[] labels, string[] values) {
            var panel = UI<WrapPanel>(host); panel.Children.Clear();
            for (int i = 0; i < labels.Length; i++) {
                string value = values[i];
                var b = new Button { Content = labels[i], FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 4), ToolTip = value.Length > 0 ? value : null };
                b.SetResourceReference(Control.BorderBrushProperty, "Line");
                b.SetResourceReference(Control.ForegroundProperty, "Muted");
                b.Click += delegate { UI<TextBox>(target).Text = value; };
                panel.Children.Add(b);
            }
        }

        // Everything in the converter that depends on the choices: option rows, which rule's settings show, hints.
        void ConverterOptions() {
            var c = Conv; var r = c.Rule;
            Action changed = () => { ConverterOptions(); Resplit(); SaveSoon(); };
            Segments("RuleModes", new[] { L("自动识别", "Auto"), L("简易规则", "Simple"), L("正则表达式", "Regex"), L("按长度均分", "Parts") },
                (int)r.Mode, n => { r.Mode = (ChapterMode)n; changed(); });
            Choices("RulePrefixes", new[] { "第", "卷", L("第或卷", "Either") }, Array.IndexOf(ChapterRule.Prefixes, r.Prefix), n => { r.Prefix = ChapterRule.Prefixes[n]; changed(); });
            Choices("RuleNumbers", new[] { L("混合", "Mixed"), L("汉字", "Chinese"), L("阿拉伯", "0–9") }, r.Numbers, n => { r.Numbers = n; changed(); });
            Choices("RuleSuffixes", new[] { "章", "回", "卷", "节", "集", "部", L("任一", "Any") }, Array.IndexOf(ChapterRule.Suffixes, r.Suffix), n => { r.Suffix = ChapterRule.Suffixes[n]; changed(); });
            Presets("RuleExtraPresets", "RuleExtra", new[] { L("序言 · 后记 · 尾声", "Preface, epilogue…"), L("前言 · 自序 · 附录", "Foreword, appendix"), L("清空", "Clear") },
                new[] { ChapterRule.Extras[0], ChapterRule.Extras[1], "" });
            Presets("RulePatternPresets", "RulePatternBox", new[] { L("第…章 / 回 / 卷", "第…章 / 回 / 卷"), "Chapter N" }, ChapterRule.Patterns);
            Segments("OutputFormats", new[] { "EPUB", "TXT", "PDF" }, (int)c.Format, n => { c.Format = (BookFormat)n; ConverterOptions(); SaveSoon(); });
            Choices("CoverModes", new[] { L("用书名生成", "From title"), L("选择图片…", "Picture…"), L("不要封面", "None") }, c.Cover, n => {
                if (n == 1 && !PickCover()) return;
                c.Cover = n; ConverterOptions(); SaveSoon();
            });
            Choices("PdfFonts", new[] { L("宋体", "Serif"), L("黑体", "Sans"), L("楷体", "Kai") }, c.PdfFont, n => { c.PdfFont = n; ConverterOptions(); SaveSoon(); });

            UI<TextBlock>("RuleAuto").Visibility = r.Mode == ChapterMode.Auto ? Visibility.Visible : Visibility.Collapsed;
            UI<StackPanel>("RuleSimple").Visibility = r.Mode == ChapterMode.Simple ? Visibility.Visible : Visibility.Collapsed;
            UI<StackPanel>("RulePattern").Visibility = r.Mode == ChapterMode.Pattern ? Visibility.Visible : Visibility.Collapsed;
            UI<StackPanel>("RuleLength").Visibility = r.Mode == ChapterMode.Length ? Visibility.Visible : Visibility.Collapsed;
            UI<TextBlock>("RuleSimplePattern").Text = L("等同于 ", "Same as ") + r.SimplePattern;
            UI<TextBlock>("RuleLengthHint").Text = conversion == null || r.Parts < 1 ? L("按字数平均切分，在行尾断开，章名为“第一部分”“第二部分”……", "Cut into parts of equal length at line ends, named 第一部分, 第二部分 and so on.")
                : L("每份约 ", "About ") + Characters(conversion.Characters / Math.Max(1, r.Parts)) + L("，在行尾断开", " each, cut at line ends");
            UI<StackPanel>("CoverRow").Visibility = c.Format == BookFormat.Epub ? Visibility.Visible : Visibility.Collapsed;
            UI<StackPanel>("FontRow").Visibility = c.Format == BookFormat.Pdf ? Visibility.Visible : Visibility.Collapsed;
            UI<TextBlock>("CoverFile").Text = c.Cover == 1 && coverPicture != null ? System.IO.Path.GetFileName(coverPicture)
                : c.Cover == 0 ? L("深色封面，印上书名和作者", "A dark cover with the title and author") : "";
            if (c.Format == BookFormat.Pdf) {
                var font = PdfFontChoice.Find(c.PdfFont);
                UI<TextBlock>("PdfFontFile").Text = font == null ? L("没有找到可嵌入的中文字体", "No Chinese font that can be embedded was found")
                    : L("嵌入 ", "Embeds ") + System.IO.Path.GetFileName(font.Path) + L("（只含用到的字，文字可搜索、复制）", " (only the characters used; text can be searched and copied)");
            }
            UI<TextBlock>("ConvertFolderText").Text = string.IsNullOrEmpty(c.Folder) ? L("与源文件相同的文件夹", "The source file's folder") : c.Folder;
            UI<Button>("ConvertFolderReset").Visibility = string.IsNullOrEmpty(c.Folder) ? Visibility.Collapsed : Visibility.Visible;
            UpdateConvertButton();
        }

        void ShowSource() {
            bool has = conversion != null;
            UI<Grid>("DropZone").Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            UI<DockPanel>("ChapterPreview").Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            UI<TextBlock>("SourceType").Text = has ? conversion.Type : "?";
            UI<Border>("SourceBadge").SetResourceReference(Border.BackgroundProperty, has ? "Accent" : "Muted");
            UI<TextBlock>("SourceName").Text = has ? System.IO.Path.GetFileName(conversion.Source) : L("还没有选择文件", "No file chosen");
            UI<TextBlock>("SourceMeta").Text = has ? FileSize(conversion.Bytes) + "  ·  " + System.IO.Path.GetDirectoryName(conversion.Source)
                : L("把文件拖到右边，或点“选择文件”", "Drop a file on the right, or choose one");
            UI<Button>("ConvertPick").Content = has ? L("更换", "Change") : L("选择文件", "Choose file");
            if (has) UI<Border>("SourceCard").ToolTip = conversion.Source;
        }

        void Status(string text, int kind) {
            UI<TextBlock>("ConvertStatus").Text = text;
            var icon = UI<TextBlock>("ConvertStatusIcon");
            icon.Visibility = kind == 0 || text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            icon.Text = kind > 0 ? "\uE73E" : "\uE7BA";
            icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            UI<TextBlock>("ConvertStatus").SetResourceReference(TextBlock.ForegroundProperty, kind == 0 ? "Muted" : "Ink");
            UI<Button>("ConvertReveal").Visibility = kind > 0 && lastOutput != null ? Visibility.Visible : Visibility.Collapsed;
        }

        void UpdateConvertButton() {
            string[] names = { "EPUB", "TXT", "PDF" };
            bool ready = conversion != null && !converting && conversion.ChapterList != null && conversion.ChapterList.Count > 0 && Conv.Rule.Problem == null;
            UI<Button>("ConvertStart").IsEnabled = ready;
            UI<TextBlock>("ConvertStartText").Text = converting ? L("正在转换…", "Converting…") : L("转换为 ", "Convert to ") + names[(int)Conv.Format];
        }

        void PickSource() {
            var d = new OpenFileDialog { Title = L("选择要转换的书", "Choose a book to convert"),
                Filter = L("可转换的文件", "Books and documents") + "|" + Formats.Patterns(true) + "|TXT|*.txt|EPUB|*.epub|PDF|*.pdf|" + L("Word 文档", "Word") + "|*.docx;*.docm;*.dotx|Markdown / LaTeX|*.md;*.markdown;*.tex;*.latex" };
            d.InitialDirectory = conversion != null ? System.IO.Path.GetDirectoryName(conversion.Source) : DialogFolder;
            if (d.ShowDialog(Window) == true) LoadSource(d.FileName);
        }
        bool PickCover() {
            var d = new OpenFileDialog { Title = L("选择封面图片", "Choose a cover picture"), Filter = L("图片", "Pictures") + " (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png" };
            if (conversion != null) d.InitialDirectory = System.IO.Path.GetDirectoryName(conversion.Source);
            if (d.ShowDialog(Window) != true) return false;
            coverPicture = d.FileName;
            return true;
        }
        void ChooseFolder() {
            string start = !string.IsNullOrEmpty(Conv.Folder) ? Conv.Folder : conversion != null ? System.IO.Path.GetDirectoryName(conversion.Source) : DialogFolder;
            string folder = FolderPicker.Pick(new WindowInteropHelper(Window).Handle, L("选择保存转换结果的文件夹", "Choose where to save converted books"), start);
            if (folder == null) return;
            Conv.Folder = folder; ConverterOptions(); SaveSoon();
        }

        // Reads the file to convert, then finds its chapters.
        public void LoadSource(string path) { var task = OpenSource(path); }
        public async Task OpenSource(string path) {
            int version = ++loadVersion;
            lastOutput = null;
            Status(L("正在读取 ", "Reading ") + System.IO.Path.GetFileName(path) + "…", 0);
            Conversion c;
            try { c = await Conversion.Open(path); }
            catch (Exception ex) {
                if (version == loadVersion) Status(System.IO.Path.GetFileName(path) + "  ·  " + (ex is FileNotFoundException ? L("文件已移动或删除。", "The file has been moved or deleted.") : ex.Message), -1);
                return;
            }
            if (version != loadVersion) return;
            conversion = c;
            syncingConvert = true;
            UI<TextBox>("ConvertTitle").Text = c.Title;
            UI<TextBox>("ConvertAuthor").Text = c.Author;
            syncingConvert = false;
            // Converting a book into its own format is rarely meant, so the output switches to another one.
            var c2 = Conv;
            if ((c2.Format == BookFormat.Epub && c.Type == "EPUB") || (c2.Format == BookFormat.Txt && c.Type == "TXT") || (c2.Format == BookFormat.Pdf && c.Type == "PDF"))
                c2.Format = c.Type == "EPUB" ? BookFormat.Txt : BookFormat.Epub;
            ShowSource(); ConverterOptions(); Status("", 0);
            await ResplitAsync();
        }

        void QueueSplit() { splitTimer.Stop(); splitTimer.Start(); ConverterOptions(); }
        void Resplit() { var task = ResplitAsync(); }
        // Finds the chapters again with the current rule, in the background.
        public async Task ResplitAsync() {
            splitTimer.Stop();
            // Any split still running is out of date now.
            int version = ++splitVersion, min = Conv.MinChapter;
            var error = UI<TextBlock>("RuleError");
            var rule = Conv.Rule.Copy();
            string problem = rule.Problem;
            error.Text = problem ?? ""; error.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
            if (problem != null || conversion == null) { UI<Border>("ChapterBusy").Visibility = Visibility.Collapsed; UpdateConvertButton(); return; }
            var c = conversion;
            UI<Border>("ChapterBusy").Visibility = Visibility.Visible;
            List<TextChapter> list = null;
            string failure = null;
            try { list = await Task.Run(() => c.Split(rule, min)); }
            catch (Exception ex) { failure = ex.Message; }
            if (version != splitVersion || c != conversion) return;
            UI<Border>("ChapterBusy").Visibility = Visibility.Collapsed;
            if (failure != null) { error.Text = failure; error.Visibility = Visibility.Visible; UpdateConvertButton(); return; }
            c.SetChapters(list);
            RefreshChapters(true);
            ConverterOptions();
        }
        // True once the chapters for the current rule are in the list.
        public bool Splitting { get { return splitTimer.IsEnabled || UI<Border>("ChapterBusy").Visibility == Visibility.Visible; } }

        void RefreshChapters(bool top) {
            var list = UI<ListBox>("ChapterList");
            var scroller = Child<ScrollViewer>(list);
            double offset = scroller == null ? 0 : scroller.VerticalOffset;
            var chapters = conversion == null || conversion.ChapterList == null ? new List<TextChapter>() : conversion.ChapterList;
            list.ItemsSource = chapters.Select((ch, i) => new ChapterRow(ch, i)).ToList();
            if (scroller != null) {
                if (top) scroller.ScrollToTop();
                else { list.UpdateLayout(); scroller.ScrollToVerticalOffset(offset); }
            }
            UI<TextBlock>("ChapterSummary").Text = chapters.Count == 0 ? "" : L(chapters.Count + " 章  ·  ", chapters.Count + " chapters  ·  ") + Characters(conversion.Characters);
            UpdateConvertButton();
        }
        public IList<ChapterRow> ChapterRows { get { return (UI<ListBox>("ChapterList").ItemsSource as IList<ChapterRow>) ?? new List<ChapterRow>(); } }

        // Folds a chapter into the one before it, keeping the list where it was.
        public void MergeChapter(int index) {
            if (conversion == null || conversion.ChapterList == null) return;
            Chapters.Merge(conversion.ChapterList, index);
            RefreshChapters(false);
        }

        async void StartConvert() { await ConvertBook(); }
        // Writes the book in the chosen format. Returns the new file, or null when it failed.
        public async Task<string> ConvertBook() {
            var c = conversion;
            if (c == null || converting || c.ChapterList == null || c.ChapterList.Count == 0) return null;
            var s = Conv;
            string title = UI<TextBox>("ConvertTitle").Text.Trim(), author = UI<TextBox>("ConvertAuthor").Text.Trim();
            c.Title = title.Length > 0 ? title : System.IO.Path.GetFileNameWithoutExtension(c.Source);
            c.Author = author;
            if (!string.IsNullOrEmpty(s.Folder) && !Directory.Exists(s.Folder)) { Status(L("保存位置不存在：", "The save folder does not exist: ") + s.Folder, -1); return null; }
            var format = s.Format;
            string output = c.OutputPath(format, s.Folder);
            byte[] cover = null;
            if (format == BookFormat.Epub) {
                if (s.Cover == 0) cover = DrawCover(c.Title, c.Author);
                else if (s.Cover == 1 && coverPicture != null) { try { cover = File.ReadAllBytes(coverPicture); } catch (IOException) { } }
            }
            converting = true; lastOutput = null; UpdateConvertButton();
            Status(L("正在写入 ", "Writing ") + System.IO.Path.GetFileName(output) + "…", 0);
            var watch = Stopwatch.StartNew();
            int fontStyle = s.PdfFont;
            string failure = null;
            try {
                await Task.Run(() => {
                    var font = format == BookFormat.Pdf ? PdfFontChoice.Find(fontStyle) : null;
                    c.Save(output, format, s, cover, font);
                });
            } catch (Exception ex) { failure = ex.Message; }
            converting = false; UpdateConvertButton();
            if (failure != null) { Status(L("转换失败：", "Conversion failed: ") + failure, -1); return null; }
            lastOutput = output;
            string pages = format == BookFormat.Pdf ? PdfBook.LastPageCount + L(" 页 · ", " pages · ") : "";
            Status(L("已保存 ", "Saved ") + System.IO.Path.GetFileName(output) + "   " + c.ChapterList.Count + L(" 章 · ", " chapters · ") + pages
                + FileSize(new FileInfo(output).Length) + " · " + watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + L(" 秒", " s"), 1);
            SaveSoon();
            if (s.OpenAfter) { CloseConverter(); await Load(output); }
            return output;
        }

        // The cover drawn from the title: the WRead wine red with a fine cream frame, the title set large and the author below.
        public static byte[] DrawCover(string title, string author) {
            const double W = 600, H = 800;
            var cream = Color.FromRgb(0xFD, 0xF3, 0xE0);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x7E, 0x2A, 0x35), Color.FromRgb(0x47, 0x14, 0x1B), 90), null, new Rect(0, 0, W, H));
                dc.DrawRectangle(new RadialGradientBrush(Color.FromArgb(0x30, 0xFF, 0xF4, 0xE0), Color.FromArgb(0, 0xFF, 0xF4, 0xE0)) { Center = new Point(.5, .36), GradientOrigin = new Point(.5, .36), RadiusX = .7, RadiusY = .45 }, null, new Rect(0, 0, W, H));
                var line = new SolidColorBrush(Color.FromArgb(0x88, cream.R, cream.G, cream.B));
                dc.DrawRectangle(null, new Pen(line, 1.2), new Rect(30, 30, W - 60, H - 60));
                dc.DrawRectangle(null, new Pen(line, .6), new Rect(38, 38, W - 76, H - 76));
                var serif = new Typeface(new FontFamily(SerifFonts), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                var regular = new Typeface(new FontFamily(SerifFonts), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                double size = title.Length <= 5 ? 66 : title.Length <= 8 ? 56 : title.Length <= 14 ? 46 : 38;
                var t = new FormattedText(title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, serif, size, new SolidColorBrush(cream), 1.0) {
                    MaxTextWidth = W - 160, TextAlignment = TextAlignment.Center, MaxLineCount = 4, Trimming = TextTrimming.CharacterEllipsis, LineHeight = size * 1.3 };
                double y = H * .38 - t.Height / 2;
                dc.DrawText(t, new Point(80, y));
                y += t.Height + 34;
                var rule = new Pen(new SolidColorBrush(cream), 1.4);
                dc.DrawLine(rule, new Point(W / 2 - 26, y), new Point(W / 2 + 26, y));
                dc.DrawEllipse(new SolidColorBrush(cream), null, new Point(W / 2, y), 2.6, 2.6);
                if (!string.IsNullOrEmpty(author)) {
                    var a = new FormattedText(author, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, regular, 25, new SolidColorBrush(Color.FromArgb(0xD8, cream.R, cream.G, cream.B)), 1.0) {
                        MaxTextWidth = W - 160, TextAlignment = TextAlignment.Center, MaxLineCount = 2, Trimming = TextTrimming.CharacterEllipsis };
                    dc.DrawText(a, new Point(80, y + 26));
                }
            }
            var bitmap = new RenderTargetBitmap(1200, 1600, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var ms = new MemoryStream()) { png.Save(ms); return ms.ToArray(); }
        }
    }

    // The Windows folder picker (IFileOpenDialog with FOS_PICKFOLDERS); WPF on .NET Framework has none of its own.
    static class FolderPicker {
        public static string Pick(IntPtr owner, string title, string start) {
            var dialog = (IFileOpenDialog)new FileOpenDialogCom();
            try {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x20 | 0x40);
                dialog.SetTitle(title);
                IShellItem folder;
                if (!string.IsNullOrEmpty(start) && Directory.Exists(start) && SHCreateItemFromParsingName(start, IntPtr.Zero, typeof(IShellItem).GUID, out folder) == 0) dialog.SetFolder(folder);
                if (dialog.Show(owner) != 0) return null;
                IShellItem result;
                dialog.GetResult(out result);
                string path;
                result.GetDisplayName(0x80058000, out path);
                return path;
            } catch (COMException) { return null; }
            finally { Marshal.ReleaseComObject(dialog); }
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem item);
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialogCom { }
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr sink, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid riid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }
    }
}
