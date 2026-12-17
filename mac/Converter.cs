using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace WRead {
    // The format converter, as in the Windows app (src/Converter.cs): pick how chapters are found, check and edit them
    // in the list (rename, fold into the one before), choose EPUB, TXT or PDF and where to save, then convert.
    // The choices are kept in Preferences.Converter, shared with the Windows app.
    public partial class MainWindow {
        Window converter;
        Conversion conversion;
        string coverPicture;
        bool converting, splitBusy;
        int splitVersion;
        readonly DispatcherTimer splitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        StackPanel convertOptions;
        ItemsControl chapterList;
        TextBlock chapterSummary, convertStatus, ruleError, sourceName;
        TextBox titleBox, authorBox;
        Button convertButton;
        ConvertSettings Conv { get { return pref.Converter ?? (pref.Converter = new ConvertSettings()); } }
        public bool ConverterOpen { get { return converter != null && converter.IsVisible; } }
        public Window ConverterWindow { get { return converter; } }

        // Opens the converter with a document (the one being read when none is given).
        public async Task OpenConverter(string path = null) {
            if (path == null && book != null && !book.IsSample) path = book.Key;
            if (converter == null) BuildConverter();
            if (!converter.IsVisible) converter.Show(this);
            converter.Activate();
            if (path != null) await LoadConversion(path);
        }
        public void CloseConverter() { if (converter != null) converter.Close(); }

        void BuildConverter() {
            splitTimer.Tick -= SplitTick; splitTimer.Tick += SplitTick;
            var w = new Window {
                Title = Text.L("格式转换", "Convert"), Width = 1000, Height = 680, MinWidth = 760, MinHeight = 480,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = B(pal.Surface), FontFamily = FontFamily, ShowInTaskbar = false,
                RequestedThemeVariant = RequestedThemeVariant
            };
            // The palette's control colours: without them a disabled button, text boxes and check boxes keep Fluent's light-theme colours at night.
            ApplyPaletteResources(w.Resources);
            w.Opened += delegate { StyleCaption(w); };
            // At most the screen's working area, as for the main window.
            var screen = Screens?.Primary;
            if (screen != null) { w.Height = Math.Min(w.Height, screen.WorkingArea.Height / screen.Scaling * .9 - 40); w.Width = Math.Min(w.Width, screen.WorkingArea.Width / screen.Scaling * .94); }
            var root = new DockPanel { Margin = new Thickness(20, 16) };

            // Source file
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            var pick = Small(Text.L("选择文件…", "Choose file…"), async () => {
                var files = await w.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Text.L("选择要转换的文档", "Choose a document to convert"), FileTypeFilter = new[] { new FilePickerFileType(Text.L("文档", "Documents")) { Patterns = Formats.Patterns(true).Split(';') } } });
                var p = files.Select(f => f.TryGetLocalPath()).FirstOrDefault(x => x != null);
                if (p != null) await LoadConversion(p);
            });
            DockPanel.SetDock(pick, Dock.Right); head.Children.Add(pick);
            sourceName = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = B(pal.Ink), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Text = Text.L("把文档拖到这里，或选择文件", "Drop a document here, or choose a file") };
            head.Children.Add(sourceName);
            DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

            // Status and the convert button
            var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            convertButton = new Button { Padding = new Thickness(18, 8), Background = B(pal.Accent), Foreground = B(pal.Surface), FontWeight = FontWeight.SemiBold, CornerRadius = new CornerRadius(5), IsEnabled = false };
            convertButton.Click += async delegate { await ConvertBook(); };
            DockPanel.SetDock(convertButton, Dock.Right); foot.Children.Add(convertButton);
            convertStatus = new TextBlock { Foreground = B(pal.Muted), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
            foot.Children.Add(convertStatus);
            DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);

            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("400,20,*") };
            // Room on the right for the scroll bar, which is drawn over the content.
            convertOptions = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            columns.Children.Add(new ScrollViewer { Content = convertOptions, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            var right = new DockPanel();
            chapterSummary = new TextBlock { Foreground = B(pal.Muted), FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(chapterSummary, Dock.Top); right.Children.Add(chapterSummary);
            chapterList = new ItemsControl { ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel>(() => new VirtualizingStackPanel()) };
            right.Children.Add(new Border { Child = new ScrollViewer { Content = chapterList, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, BorderBrush = B(pal.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Background = B(pal.Paper) });
            Grid.SetColumn(right, 2); columns.Children.Add(right);
            root.Children.Add(columns);
            w.Content = root;

            DragDrop.SetAllowDrop(w, true);
            w.AddHandler(DragDrop.DragOverEvent, (s, e) => { e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None; });
            w.AddHandler(DragDrop.DropEvent, async (s, e) => {
                var p = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(x => x != null);
                if (p != null) await LoadConversion(p);
            });
            w.KeyDown += (s, e) => {
                if (e.Key == Key.Escape) { w.Close(); e.Handled = true; }
                if (e.Key == Key.O && (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta)) {
                    pick.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    e.Handled = true;
                }
            };
            w.Closed += delegate { converter = null; splitTimer.Stop(); SaveSoon(); };
            converter = w;
            BuildOptions();
        }

        // ---------- Small controls in the converter's colours ----------
        Button Small(string label, Action click) {
            var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(5), Background = B(pal.Well), Foreground = B(pal.Ink), BorderBrush = B(pal.Line), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
            b.Click += delegate { click(); };
            return b;
        }
        Button Small(string label, Func<Task> click) { var b = Small(label, () => { }); b.Click += async delegate { await click(); }; return b; }
        TextBlock Heading(string zh, string en) { return new TextBlock { Text = Text.L(zh, en), FontSize = 12, Foreground = B(pal.Muted), Margin = new Thickness(0, 14, 0, 6) }; }
        Control Choices(string[] names, int selected, Action<int> choose) {
            var g = new UniformGrid { Rows = 1 };
            for (int i = 0; i < names.Length; i++) {
                int n = i; bool on = n == selected;
                var b = new Button {
                    Content = names[i], FontSize = 12, Margin = new Thickness(1.5, 0), Padding = new Thickness(3, 6), HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                    Background = B(on ? pal.Tint : pal.Surface), Foreground = B(on ? pal.Accent : pal.Ink), BorderBrush = B(on ? pal.Accent : pal.Line)
                };
                b.Click += delegate { choose(n); };
                g.Children.Add(b);
            }
            return g;
        }
        TextBox Field(string text, Action<string> changed, string watermark = null) {
            var t = new TextBox { Text = text, FontSize = 13, Padding = new Thickness(7, 5), Watermark = watermark };
            // Avalonia raises TextChanged later, also for the text set here; only a real edit counts, or every
            // rebuild of the options would find the chapters again and lose the edits made in the list.
            string last = text ?? "";
            t.TextChanged += delegate { string now = t.Text ?? ""; if (now == last) return; last = now; changed(now); };
            return t;
        }
        CheckBox Toggle(string zh, string en, bool value, Action<bool> set) {
            var c = new CheckBox { Content = Text.L(zh, en), IsChecked = value, Foreground = B(pal.Ink), Margin = new Thickness(0, 4) };
            c.IsCheckedChanged += delegate { set(c.IsChecked == true); };
            return c;
        }

        // The options column, built again when a choice changes what is shown.
        void BuildOptions() {
            var c = Conv; var r = c.Rule;
            var p = convertOptions;
            p.Children.Clear();
            p.Children.Add(Heading("书名", "Title"));
            titleBox = Field(conversion?.Title ?? "", v => { }); p.Children.Add(titleBox);
            p.Children.Add(Heading("作者", "Author"));
            authorBox = Field(conversion?.Author ?? "", v => { }); p.Children.Add(authorBox);

            p.Children.Add(Heading("章节规则", "Chapters"));
            p.Children.Add(Choices(new[] { Text.L("自动识别", "Auto"), Text.L("简易规则", "Simple"), Text.L("正则表达式", "Regex"), Text.L("按长度均分", "Parts") }, (int)r.Mode, n => { r.Mode = (ChapterMode)n; RuleChanged(true); }));
            if (r.Mode == ChapterMode.Simple) {
                p.Children.Add(Heading("开头", "Starts with"));
                p.Children.Add(Choices(new[] { "第", "卷", Text.L("第或卷", "Either") }, Array.IndexOf(ChapterRule.Prefixes, r.Prefix), n => { r.Prefix = ChapterRule.Prefixes[n]; RuleChanged(true); }));
                p.Children.Add(Heading("数字", "Numbers"));
                p.Children.Add(Choices(new[] { Text.L("混合", "Mixed"), Text.L("汉字", "Chinese"), Text.L("阿拉伯", "0–9") }, r.Numbers, n => { r.Numbers = n; RuleChanged(true); }));
                p.Children.Add(Heading("结尾", "Ends with"));
                p.Children.Add(Choices(new[] { "章", "回", "卷", "节", "集", "部", Text.L("任一", "Any") }, Array.IndexOf(ChapterRule.Suffixes, r.Suffix), n => { r.Suffix = ChapterRule.Suffixes[n]; RuleChanged(true); }));
                p.Children.Add(Toggle("标题前可以有空格", "Allow spaces before the title", r.LeadingSpace, v => { r.LeadingSpace = v; RuleChanged(false); }));
                p.Children.Add(Heading("另外作为章节的行（正则表达式，可留空）", "Also chapters (regular expression, optional)"));
                p.Children.Add(Field(r.Extra, v => { r.Extra = v; RuleChanged(false); }, ChapterRule.Extras[0]));
            } else if (r.Mode == ChapterMode.Pattern) {
                p.Children.Add(Heading("每行与之匹配的作为章节标题", "Lines that match are chapter titles"));
                p.Children.Add(Field(r.Pattern, v => { r.Pattern = v; RuleChanged(false); }));
                var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
                for (int i = 0; i < ChapterRule.Patterns.Length; i++) { int n = i; presets.Children.Add(Small(Text.L("预设 ", "Preset ") + (i + 1), () => { r.Pattern = ChapterRule.Patterns[n]; RuleChanged(true); })); }
                p.Children.Add(presets);
            } else if (r.Mode == ChapterMode.Length) {
                p.Children.Add(Heading("均分为几份", "Number of parts"));
                p.Children.Add(Field(r.Parts.ToString(CultureInfo.InvariantCulture), v => { int n; r.Parts = int.TryParse(v.Trim(), out n) ? n : 0; RuleChanged(false); }));
            }
            p.Children.Add(Heading("把少于这么多字的章节并入上一章（0 为不合并）", "Fold chapters shorter than this into the one before (0: never)"));
            p.Children.Add(Field(c.MinChapter.ToString(CultureInfo.InvariantCulture), v => { int n; c.MinChapter = int.TryParse(v.Trim(), out n) && n > 0 ? n : 0; RuleChanged(false); }));
            ruleError = new TextBlock { Foreground = B(pal.Accent), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), IsVisible = false };
            p.Children.Add(ruleError);

            p.Children.Add(Heading("输出格式", "Format"));
            p.Children.Add(Choices(new[] { "EPUB", "TXT", "PDF" }, (int)c.Format, n => { c.Format = (BookFormat)n; BuildOptions(); SaveSoon(); }));
            p.Children.Add(Toggle("段首缩进两字", "Indent paragraphs", c.Indent, v => { c.Indent = v; SaveSoon(); }));
            p.Children.Add(Toggle("删除空行", "Remove blank lines", c.RemoveBlankLines, v => { c.RemoveBlankLines = v; SaveSoon(); }));
            if (c.Format == BookFormat.Epub) {
                p.Children.Add(Heading("封面", "Cover"));
                p.Children.Add(Choices(new[] { Text.L("用书名生成", "From title"), Text.L("选择图片…", "Picture…"), Text.L("不要封面", "None") }, c.Cover, async n => {
                    if (n == 1) {
                        var files = await converter.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Text.L("选择封面图片", "Choose a cover picture"), FileTypeFilter = new[] { FilePickerFileTypes.ImageAll } });
                        var f = files.Select(x => x.TryGetLocalPath()).FirstOrDefault(x => x != null);
                        if (f == null) return;
                        coverPicture = f;
                    }
                    c.Cover = n; BuildOptions(); SaveSoon();
                }));
                p.Children.Add(new TextBlock { FontSize = 12, Foreground = B(pal.Muted), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
                    Text = c.Cover == 0 ? Text.L("深色封面，印上书名和作者", "A dark cover with the title and author") : c.Cover == 1 ? (coverPicture == null ? Text.L("还没有选择图片", "No picture chosen yet") : Path.GetFileName(coverPicture)) : "" });
            }
            if (c.Format == BookFormat.Pdf) {
                p.Children.Add(Heading("嵌入字体", "Embedded font"));
                p.Children.Add(Choices(new[] { Text.L("宋体", "Serif"), Text.L("黑体", "Sans"), Text.L("楷体", "Kai") }, c.PdfFont, n => { c.PdfFont = n; BuildOptions(); SaveSoon(); }));
                var font = PdfFontChoice.Find(c.PdfFont);
                p.Children.Add(new TextBlock { FontSize = 12, Foreground = B(pal.Muted), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
                    Text = font == null ? Text.L("没有找到可嵌入的中文字体", "No Chinese font that can be embedded was found") : font.Name + Text.L("（只嵌入用到的字）", " (only the characters used)") });
            }
            p.Children.Add(Heading("保存位置", "Save to"));
            var folderRow = new DockPanel();
            var change = Small(Text.L("更改…", "Change…"), async () => {
                var picked = await converter.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Text.L("选择保存转换结果的文件夹", "Choose where to save converted books") });
                var f = picked.Select(x => x.TryGetLocalPath()).FirstOrDefault(x => x != null);
                if (f != null) { c.Folder = f; BuildOptions(); SaveSoon(); }
            });
            DockPanel.SetDock(change, Dock.Right); folderRow.Children.Add(change);
            if (!string.IsNullOrEmpty(c.Folder)) { var reset = Small(Text.L("恢复", "Reset"), () => { c.Folder = ""; BuildOptions(); SaveSoon(); }); reset.Margin = new Thickness(0, 0, 6, 0); DockPanel.SetDock(reset, Dock.Right); folderRow.Children.Add(reset); }
            folderRow.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(c.Folder) ? Text.L("与源文件相同的文件夹", "The source file's folder") : c.Folder, FontSize = 12, Foreground = B(pal.Ink), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) });
            p.Children.Add(folderRow);
            p.Children.Add(Toggle("完成后在 WRead 中打开", "Open in WRead when done", c.OpenAfter, v => { c.OpenAfter = v; SaveSoon(); }));
            UpdateConvertButton();
        }

        // ---------- Chapters ----------
        async Task LoadConversion(string path) {
            convertStatus.Text = Text.L("正在读取 ", "Reading ") + Path.GetFileName(path) + "…";
            try { conversion = await Conversion.Open(path); }
            catch (Exception ex) { conversion = null; convertStatus.Text = Text.L("无法读取：", "Cannot read: ") + ex.Message; RefreshChapters(); return; }
            sourceName.Text = Path.GetFileName(path);
            convertStatus.Text = "";
            BuildOptions();
            await ResplitAsync();
        }
        void RuleChanged(bool rebuild) { if (rebuild) BuildOptions(); splitTimer.Stop(); splitTimer.Start(); SaveSoon(); }
        void SplitTick(object sender, EventArgs e) { _ = ResplitAsync(); }
        // Finds the chapters again with the current rule, in the background; an older split still running is dropped.
        public async Task ResplitAsync() {
            splitTimer.Stop();
            int version = ++splitVersion, min = Conv.MinChapter;
            var rule = Conv.Rule.Copy();
            string problem = rule.Problem;
            ruleError.Text = problem ?? ""; ruleError.IsVisible = problem != null;
            if (problem != null || conversion == null) { splitBusy = false; UpdateConvertButton(); return; }
            var c = conversion;
            chapterSummary.Text = Text.L("正在分章…", "Finding chapters…");
            List<TextChapter> list = null; string failure = null;
            splitBusy = true;
            try { list = await Task.Run(() => c.Split(rule, min)); } catch (Exception ex) { failure = ex.Message; }
            if (version != splitVersion || c != conversion) return;
            splitBusy = false;
            if (failure != null) { ruleError.Text = failure; ruleError.IsVisible = true; UpdateConvertButton(); return; }
            c.SetChapters(list);
            RefreshChapters();
        }
        void RefreshChapters() {
            var chapters = conversion == null || conversion.ChapterList == null ? new List<TextChapter>() : conversion.ChapterList;
            chapterList.ItemsSource = null;
            chapterList.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<int>((i, _) => ChapterRow(i), false);
            chapterList.ItemsSource = Enumerable.Range(0, chapters.Count).ToList();
            chapterSummary.Text = chapters.Count == 0 ? "" : Text.L(chapters.Count + " 章  ·  ", chapters.Count + " chapters  ·  ") + Book.WordsLabel(conversion.Characters);
            UpdateConvertButton();
        }
        // A chapter in the list: its number, its title (edited in place) and length, and a button to fold it into the one before.
        Control ChapterRow(int i) {
            var chapters = conversion.ChapterList;
            if (i >= chapters.Count) return new Border();
            var ch = chapters[i];
            var row = new DockPanel { Margin = new Thickness(4, 2) };
            var number = new TextBlock { Text = (i + 1).ToString("000"), FontFamily = new FontFamily("Menlo, Consolas"), FontSize = 11, Foreground = B(pal.Muted), Width = 34, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(number, Dock.Left); row.Children.Add(number);
            if (i > 0) {
                var merge = Small(Text.L("并入上一章", "Into previous"), () => MergeChapter(i));
                merge.Padding = new Thickness(6, 3); merge.FontSize = 11; merge.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(merge, Dock.Right); row.Children.Add(merge);
            }
            var size = new TextBlock { Text = Book.WordsLabel(ch.Body.Length), FontSize = 11, Foreground = B(pal.Muted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(size, Dock.Right); row.Children.Add(size);
            var name = new TextBox { Text = ch.Heading, FontSize = 13, Padding = new Thickness(6, 3), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
            ToolTip.SetTip(name, Text.L("点击改名", "Click to rename"));
            name.TextChanged += delegate { ch.Heading = name.Text ?? ""; };
            row.Children.Add(name);
            return row;
        }
        public void MergeChapter(int index) {
            if (conversion == null || conversion.ChapterList == null || index <= 0 || index >= conversion.ChapterList.Count) return;
            Chapters.Merge(conversion.ChapterList, index);
            RefreshChapters();
        }
        public void RenameChapter(int index, string heading) {
            if (conversion == null || conversion.ChapterList == null || index < 0 || index >= conversion.ChapterList.Count) return;
            conversion.ChapterList[index].Heading = heading;
            RefreshChapters();
        }
        public IList<string> ConverterChapters { get { return conversion == null || conversion.ChapterList == null ? new List<string>() : conversion.ChapterList.Select(c => c.Heading).ToList(); } }
        public bool Splitting { get { return splitTimer.IsEnabled || splitBusy; } }
        public void SetChapterMode(ChapterMode mode, int parts = 0) { Conv.Rule.Mode = mode; if (parts > 0) Conv.Rule.Parts = parts; BuildOptions(); }
        public void SetConvertFormat(BookFormat format, string folder, bool openAfter) { Conv.Format = format; Conv.Folder = folder ?? ""; Conv.OpenAfter = openAfter; BuildOptions(); }
        public string ConvertStatusText { get { return convertStatus?.Text ?? ""; } }

        void UpdateConvertButton() {
            if (convertButton == null) return;
            convertButton.Content = Text.L("转换为 ", "Convert to ") + Conv.Format.ToString().ToUpperInvariant();
            convertButton.IsEnabled = conversion != null && !converting && conversion.ChapterList != null && conversion.ChapterList.Count > 0 && Conv.Rule.Problem == null;
        }

        // Writes the book in the chosen format next to the source (or in the chosen folder). Returns the new file, or null.
        public async Task<string> ConvertBook() {
            var c = conversion; var s = Conv;
            if (c == null || converting || c.ChapterList == null || c.ChapterList.Count == 0) return null;
            string title = (titleBox.Text ?? "").Trim(), author = (authorBox.Text ?? "").Trim();
            c.Title = title.Length > 0 ? title : Path.GetFileNameWithoutExtension(c.Source);
            c.Author = author;
            if (!string.IsNullOrEmpty(s.Folder) && !Directory.Exists(s.Folder)) { convertStatus.Text = Text.L("保存位置不存在：", "The save folder does not exist: ") + s.Folder; return null; }
            var format = s.Format;
            string output = c.OutputPath(format, s.Folder);
            byte[] cover = null;
            if (format == BookFormat.Epub) {
                if (s.Cover == 0) cover = DrawCover(c.Title, c.Author);
                else if (s.Cover == 1 && coverPicture != null) { try { cover = File.ReadAllBytes(coverPicture); } catch (IOException) { } }
            }
            converting = true; UpdateConvertButton();
            convertStatus.Text = Text.L("正在写入 ", "Writing ") + Path.GetFileName(output) + "…";
            var watch = Stopwatch.StartNew();
            int fontStyle = s.PdfFont;
            string failure = null;
            try {
                await Task.Run(() => {
                    var font = format == BookFormat.Pdf ? PdfFontChoice.Find(fontStyle) : null;
                    if (format == BookFormat.Pdf && font == null) throw new IOException(Text.L("找不到可嵌入的中文字体。", "No Chinese font that can be embedded was found."));
                    c.Save(output, format, s, cover, font);
                });
            } catch (Exception ex) { failure = ex.Message; }
            converting = false; UpdateConvertButton();
            if (failure != null) { convertStatus.Text = Text.L("转换失败：", "Conversion failed: ") + failure; return null; }
            convertStatus.Text = Text.L("已保存 ", "Saved ") + Path.GetFileName(output) + "   " + c.ChapterList.Count + Text.L(" 章 · ", " chapters · ")
                + (new FileInfo(output).Length / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB · " + watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + Text.L(" 秒", " s");
            SaveSoon();
            if (s.OpenAfter) { CloseConverter(); await Load(output); }
            return output;
        }

        // The cover drawn from the title: WRead's wine red with a fine cream frame, the title large and the author below.
        public byte[] DrawCover(string title, string author) {
            const int W = 600, H = 800;
            var cream = Color.FromRgb(0xFD, 0xF3, 0xE0);
            var fonts = Fonts.Body(pref);
            var page = new Canvas { Width = W, Height = H, Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.FromRgb(0x7E, 0x2A, 0x35), 0), new GradientStop(Color.FromRgb(0x47, 0x14, 0x1B), 1) } } };
            var frame = new Border { Width = W - 64, Height = H - 64, BorderBrush = new SolidColorBrush(cream, .55), BorderThickness = new Thickness(1.2) };
            Canvas.SetLeft(frame, 32); Canvas.SetTop(frame, 32); page.Children.Add(frame);
            var stack = new StackPanel { Width = W - 140 };
            stack.Children.Add(new TextBlock { Text = title, FontFamily = FontRuns.Primary(fonts), FontSize = title.Length > 12 ? 44 : 58, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(cream), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            stack.Children.Add(new Border { Width = 44, Height = 1, Background = new SolidColorBrush(cream, .7), Margin = new Thickness(0, 26, 0, 22) });
            if (!string.IsNullOrEmpty(author)) stack.Children.Add(new TextBlock { Text = author, FontFamily = FontRuns.Primary(fonts), FontSize = 24, Foreground = new SolidColorBrush(cream, .85), TextAlignment = TextAlignment.Center });
            stack.Measure(new Size(W - 140, H));
            Canvas.SetLeft(stack, 70); Canvas.SetTop(stack, Math.Max(80, H * .4 - stack.DesiredSize.Height / 2));
            page.Children.Add(stack);
            page.Measure(new Size(W, H)); page.Arrange(new Rect(0, 0, W, H));
            using (var bitmap = new RenderTargetBitmap(new PixelSize(W, H), new Vector(96, 96)))
            using (var ms = new MemoryStream()) {
                bitmap.Render(page);
                bitmap.Save(ms);
                return ms.ToArray();
            }
        }
    }
}
