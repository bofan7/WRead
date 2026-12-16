using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace WRead {
    public sealed class NavItem {
        public int Page { get; set; }
        public string Number { get; set; }
        public string Label { get; set; }
    }
    // An open document, where it was being read, and its header in the tab bar.
    sealed class DocTab {
        public Book Book;
        public int Page = -1;
        public Border Header;
    }

    // WRead's main window for macOS. It follows the Windows app's layout and behaviour:
    // tabs across the top, contents on the left, the reading area, and reading settings on the right.
    public partial class MainWindow : Window {
        readonly Preferences pref;
        Book book;
        History record;
        int page, openVersion;
        bool marks, navOpen = true, settingsOpen = true, fullScreen;
        readonly List<DocTab> tabs = new List<DocTab>();
        DocTab tab;
        public readonly ReadingTimer Timer;
        readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        int unsavedSeconds;

        // Parts of the window that change after it is built.
        StackPanel tabStrip;
        Border topBar, statusBar, navPanel, settingsPanel;
        Grid body;
        ListBox navList;
        TextBlock sideTitle, bookMeta, status, readingTime, meterText, noMarks, pageTotal;
        TextBox pageEntry;
        Button langButton, contentsTab, marksTab, backButton, nextButton, markButton, zoomButton;
        Border cover;

        public MainWindow(Preferences preferences, string[] files) {
            pref = preferences;
            Lang.English = pref.Language == "en";
            pref.Theme = Math.Max(0, Math.Min(2, pref.Theme));
            pref.Layout = Math.Max(0, Math.Min(2, pref.Layout));
            pref.FontSize = Math.Max(13, Math.Min(30, pref.FontSize));
            if (!(pref.LineHeight >= 1.35 && pref.LineHeight <= 2.4)) pref.LineHeight = 1.85;
            Array.Resize(ref pref.PaperColors, 3); Array.Resize(ref pref.TextColors, 3);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Timer = new ReadingTimer(pref, () => DateTime.Now, () => watch.Elapsed);

            Title = "WRead"; Width = 1240; Height = 820; MinWidth = 720; MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily(Fonts.Interface);
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("Logo.png")) {
                var ms = new MemoryStream(); s.CopyTo(ms); ms.Position = 0;
                Icon = new WindowIcon(ms);
            }
            pal = Palette.For(pref);
            Content = Build();
            Restyle();

            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, (s, e) => { e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None; });
            AddHandler(DragDrop.DropEvent, (s, e) => { var items = e.Data.GetFiles(); if (items != null) OpenStorageItems(items); });
            AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            Activated += delegate { UpdateTimer(); };
            Deactivated += delegate { UpdateTimer(); };
            saveTimer.Tick += delegate { saveTimer.Stop(); Save(); };
            clock.Tick += delegate {
                Timer.Flush(); ShowReadingTime();
                if (pref.RestReminder && !restOpen && Timer.Running && Timer.SinceBreak >= RestEvery) ShowRest();
                if (Timer.Running && ++unsavedSeconds >= 30) { unsavedSeconds = 0; SaveSoon(); }
            };
            clock.Start();
            Closed += delegate { Timer.Update(false); clock.Stop(); Save(); };

            OpenTab(Book.Sample(), true);
            // Reopen last time's tabs, then any files given on start (from Finder or the command line).
            var restore = new List<string>();
            if (pref.Remember) restore.AddRange((pref.Tabs ?? new List<string>()).Where(File.Exists));
            Opened += async delegate {
                await Restore(restore);
                await Open(files.Where(File.Exists));
            };
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
            base.OnPropertyChanged(change);
            if (change.Property == WindowStateProperty) UpdateTimer();
            if (change.Property == BoundsProperty && body != null) QueueRender();
        }

        // ---------- Layout ----------
        Control Build() {
            var root = new DockPanel();
            topBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 0), Height = 58 };
            DockPanel.SetDock(topBar, Dock.Top);
            topBar.Child = BuildTopBar();
            root.Children.Add(topBar);

            statusBar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(18, 0), Height = 30 };
            DockPanel.SetDock(statusBar, Dock.Bottom);
            statusBar.Child = BuildStatusBar();
            root.Children.Add(statusBar);

            body = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*,236") };
            navPanel = BuildNav(); Grid.SetColumn(navPanel, 0);
            var reading = BuildReading(); Grid.SetColumn(reading, 1);
            settingsPanel = BuildSettings(); Grid.SetColumn(settingsPanel, 2);
            body.Children.Add(navPanel); body.Children.Add(reading); body.Children.Add(settingsPanel);
            root.Children.Add(body);
            relabel.Add(() => {
                topBar.Background = B(pal.Surface); topBar.BorderBrush = B(pal.Line);
                statusBar.Background = B(pal.Surface); statusBar.BorderBrush = B(pal.Line);
                Background = B(pal.Surface);
            });
            return root;
        }

        Control BuildTopBar() {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("Logo.png"))
                left.Children.Add(new Image { Source = new Bitmap(s), Width = 34, Height = 34 });
            var name = new TextBlock { Text = "WRead", FontFamily = new FontFamily("Georgia"), FontSize = 21, FontWeight = FontWeight.Bold, Margin = new Thickness(10, 0, 14, 1), VerticalAlignment = VerticalAlignment.Center };
            relabel.Add(() => name.Foreground = B(pal.Ink));
            left.Children.Add(name);
            left.Children.Add(Rule(0, 0)); ((Border)left.Children[left.Children.Count - 1]).Width = 1; ((Border)left.Children[left.Children.Count - 1]).Height = 20;
            left.Children.Add(Glyph(Icons.Menu, () => { navOpen = !navOpen; Panels(); }, "NavTip"));
            g.Children.Add(left);

            tabStrip = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var tabScroll = new ScrollViewer { Content = tabStrip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(10, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(tabScroll, 1); g.Children.Add(tabScroll);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
            // Text-only language switch, showing the language it switches to.
            langButton = Flat("EN", () => SetLanguage(!Lang.English), "LangTip");
            langButton.FontWeight = FontWeight.SemiBold; langButton.MinWidth = 40;
            relabel.Add(() => langButton.Content = Lang.English ? "中" : "EN");
            right.Children.Add(langButton);
            var open = Flat(IconText(Icons.Open, "Open"), PickFiles, "OpenTip");
            relabel.Add(() => { open.Background = B(pal.Tint); open.Foreground = B(pal.Accent); });
            right.Children.Add(open);
            Button convert = null;
            convert = Flat(Label("Convert"), () => ExportMenu(convert), "ConvertTip");
            right.Children.Add(convert);
            SizeChanged += delegate {
                name.IsVisible = Bounds.Width >= 850;
                foreach (var button in right.Children.OfType<Button>())
                    if (button.Content is StackPanel row && row.Children.Count == 2)
                        row.Children[1].IsVisible = Bounds.Width >= 1050;
            };
            right.Children.Add(Flat(IconText(Icons.Settings, "Settings"), () => { settingsOpen = !settingsOpen; Panels(); }, "SettingsTip"));
            right.Children.Add(Flat(IconText(Icons.Full, "Full"), ToggleFullScreen, "FullTip"));
            Grid.SetColumn(right, 2); g.Children.Add(right);
            return g;
        }
        Control IconText(string path, string key) {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            p.Children.Add(IconShape(path, 16, () => key == "Open" ? pal.Accent : pal.Ink));
            var t = Label(key); if (key == "Open") relabel.Add(() => t.Foreground = B(pal.Accent));
            p.Children.Add(t);
            return p;
        }

        Control BuildStatusBar() {
            var d = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 12 };
            readingTime = Plain("", 11, true); Tip(readingTime, "TimeTip");
            meterText = Plain("", 11, true);
            zoomButton = Flat("", ZoomMenu, "ZoomPercentTip"); zoomButton.FontSize = 11; zoomButton.Padding = new Thickness(6, 2);
            right.Children.Add(readingTime); right.Children.Add(meterText); right.Children.Add(zoomButton);
            DockPanel.SetDock(right, Dock.Right);
            d.Children.Add(right);
            // The book's word count, then the format and chapter, as on Windows.
            wordsPart = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
            wordCount = Plain("", 11, true); wordCount.TextWrapping = TextWrapping.NoWrap; Tip(wordCount, "WordsTip");
            var rule = new Border { Width = 1, Height = 14, Margin = new Thickness(12, 0), VerticalAlignment = VerticalAlignment.Center };
            relabel.Add(() => rule.Background = B(pal.Line));
            wordsPart.Children.Add(wordCount); wordsPart.Children.Add(rule);
            DockPanel.SetDock(wordsPart, Dock.Left);
            d.Children.Add(wordsPart);
            status = Plain("", 11, true); status.TextWrapping = TextWrapping.NoWrap; status.TextTrimming = TextTrimming.CharacterEllipsis;
            d.Children.Add(status);
            return d;
        }
        StackPanel wordsPart;
        TextBlock wordCount;
        public string WordCountText { get { return wordCount == null || !wordsPart.IsVisible ? "" : wordCount.Text ?? ""; } }
        // Counted in the background, once per book, and shown when done. PDF pages have no text on macOS, so a PDF shows none.
        void ShowWordCount() {
            var current = book;
            if (current == null || wordCount == null) return;
            wordCount.Text = Text.L("统计字数…", "Counting words…"); wordsPart.IsVisible = true;
            Task.Run(() => current.WordCount()).ContinueWith(t => {
                int n = t.Status == TaskStatus.RanToCompletion ? t.Result : 0;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => {
                    if (current != book) return;
                    wordsPart.IsVisible = n > 0;
                    wordCount.Text = Book.WordsLabel(n);
                });
            });
        }

        Border BuildNav() {
            var panel = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(16, 22, 16, 12) };
            relabel.Add(() => { panel.Background = B(pal.Surface); panel.BorderBrush = B(pal.Line); });
            var dock = new DockPanel();
            var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top);
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("48,*"), Margin = new Thickness(2, 0, 0, 20) };
            cover = new Border { Width = 44, Height = 59, CornerRadius = new CornerRadius(1, 3, 3, 1), HorizontalAlignment = HorizontalAlignment.Left, Background = B(Color.Parse("#6F212B")) };
            head.Children.Add(cover);
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            sideTitle = Plain("", 15); sideTitle.FontWeight = FontWeight.SemiBold; sideTitle.MaxHeight = 44; sideTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            bookMeta = Plain("", 11, true); bookMeta.Margin = new Thickness(0, 4, 0, 0);
            titles.Children.Add(sideTitle); titles.Children.Add(bookMeta);
            Grid.SetColumn(titles, 1); head.Children.Add(titles);
            top.Children.Add(head);
            var tabsBox = new Border { Padding = new Thickness(3), CornerRadius = new CornerRadius(6) };
            relabel.Add(() => tabsBox.Background = B(pal.Well));
            var two = new UniformGrid { Rows = 1 };
            contentsTab = Flat(Label("Contents", 12), () => { marks = false; BuildNavList(); });
            marksTab = Flat(Label("Bookmarks", 12), () => { marks = true; BuildNavList(); });
            contentsTab.HorizontalAlignment = marksTab.HorizontalAlignment = HorizontalAlignment.Stretch;
            contentsTab.Padding = marksTab.Padding = new Thickness(4, 6);
            two.Children.Add(contentsTab); two.Children.Add(marksTab);
            tabsBox.Child = two; top.Children.Add(tabsBox);
            dock.Children.Add(top);

            var bottom = new StackPanel(); DockPanel.SetDock(bottom, Dock.Bottom);
            bottom.Children.Add(Rule(10, 10));
            var recentButton = Flat(IconText(Icons.Recent, "Recent"), RecentMenu);
            recentButton.HorizontalAlignment = HorizontalAlignment.Stretch; recentButton.HorizontalContentAlignment = HorizontalAlignment.Left;
            bottom.Children.Add(recentButton);
            dock.Children.Add(bottom);

            var listArea = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            navList = new ListBox { Background = Brushes.Transparent };
            navList.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<NavItem>((item, _) => {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*") };
                var num = new TextBlock { FontFamily = new FontFamily("Menlo, Consolas"), FontSize = 11, Opacity = .75, VerticalAlignment = VerticalAlignment.Center };
                num.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding("Number"));
                var label = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                label.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding("Label"));
                Grid.SetColumn(label, 1);
                row.Children.Add(num); row.Children.Add(label);
                return row;
            }, true);
            navList.SelectionChanged += (s, e) => { var item = navList.SelectedItem as NavItem; if (!updatingNav && item != null) Go(item.Page); };
            noMarks = Label("NoMarks", 12, true); noMarks.HorizontalAlignment = HorizontalAlignment.Center; noMarks.VerticalAlignment = VerticalAlignment.Top; noMarks.Margin = new Thickness(0, 30, 0, 0);
            listArea.Children.Add(navList); listArea.Children.Add(noMarks);
            dock.Children.Add(listArea);
            panel.Child = dock;
            return panel;
        }

        Border BuildSettings() {
            var panel = new Border { BorderThickness = new Thickness(1, 0, 0, 0) };
            relabel.Add(() => { panel.Background = B(pal.Surface); panel.BorderBrush = B(pal.Line); });
            var s = new StackPanel { Margin = new Thickness(18, 18, 18, 16) };
            var headRow = new DockPanel { Margin = new Thickness(0, 0, 0, 20) };
            var close = Glyph(Icons.Close, () => { settingsOpen = false; Panels(); }, "HideSettings", 12);
            DockPanel.SetDock(close, Dock.Right); headRow.Children.Add(close);
            var head = Label("Settings", 17); head.FontWeight = FontWeight.SemiBold; headRow.Children.Add(head);
            s.Children.Add(headRow);

            s.Children.Add(Section("Theme"));
            s.Children.Add(Options(() => new[] { Text.L("日间", "Day"), Text.L("暖纸", "Sepia"), Text.L("夜间", "Night") }, () => pref.Theme, n => { pref.Theme = n; Restyle(); SaveSoon(); }));
            var colors = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Margin = new Thickness(0, 12, 0, 0) };
            var paperBox = new TextBox { FontSize = 12, Padding = new Thickness(6, 4) };
            var inkBox = new TextBox { FontSize = 12, Padding = new Thickness(6, 4) };
            relabel.Add(() => { paperBox.Text = HexOf(pal.Paper); inkBox.Text = HexOf(pal.PageInk); });
            var paperCol = new StackPanel(); paperCol.Children.Add(Label("Paper", 12)); paperCol.Children.Add(paperBox);
            var inkCol = new StackPanel(); inkCol.Children.Add(Label("Ink", 12)); inkCol.Children.Add(inkBox);
            Grid.SetColumn(inkCol, 2); colors.Children.Add(paperCol); colors.Children.Add(inkCol);
            s.Children.Add(colors);
            var colorError = Label("ColorError", 11, true); colorError.IsVisible = false; colorError.TextWrapping = TextWrapping.Wrap;
            var colorButtons = new UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 0) };
            var reset = Flat(Label("Reset", 12), () => { pref.PaperColors[pref.Theme] = null; pref.TextColors[pref.Theme] = null; colorError.IsVisible = false; Restyle(); SaveSoon(); });
            var apply = Flat(Label("Apply", 12), () => {
                Color paperColor, inkColor;
                if (!Color.TryParse(Hex(paperBox.Text), out paperColor) || !Color.TryParse(Hex(inkBox.Text), out inkColor)) { colorError.IsVisible = true; return; }
                colorError.IsVisible = false;
                pref.PaperColors[pref.Theme] = Hex(paperBox.Text); pref.TextColors[pref.Theme] = Hex(inkBox.Text); Restyle(); SaveSoon();
            });
            relabel.Add(() => apply.Background = B(pal.Tint));
            reset.HorizontalAlignment = apply.HorizontalAlignment = HorizontalAlignment.Stretch;
            colorButtons.Children.Add(reset); colorButtons.Children.Add(apply);
            s.Children.Add(colorButtons); s.Children.Add(colorError);
            s.Children.Add(Rule());
            s.Children.Add(Section("Layout"));
            s.Children.Add(Options(() => new[] { Text.L("连续", "Scroll"), Text.L("单页", "Single"), Text.L("双页", "Spread") }, () => pref.Layout, n => { pref.Layout = n; Render(); SaveSoon(); }));
            s.Children.Add(Rule());
            s.Children.Add(Section("Font"));
            s.Children.Add(Options(() => new[] { Text.L("宋体", "Serif"), Text.L("黑体", "Sans"), Text.L("楷体", "Kai") }, () => pref.Kai ? 2 : pref.Serif ? 0 : 1, n => { pref.Kai = n == 2; if (n < 2) pref.Serif = n == 0; Render(); SaveSoon(); }));
            var sizeRow = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
            var sizeControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var sizeValue = Plain("", 13); relabel.Add(() => sizeValue.Text = pref.FontSize.ToString());
            sizeControls.Children.Add(Glyph(Icons.Minus, () => { pref.FontSize = Math.Max(13, pref.FontSize - 1); sizeValue.Text = pref.FontSize.ToString(); Render(); SaveSoon(); }, "Smaller", 11));
            sizeControls.Children.Add(sizeValue);
            sizeControls.Children.Add(Glyph(Icons.Plus, () => { pref.FontSize = Math.Min(30, pref.FontSize + 1); sizeValue.Text = pref.FontSize.ToString(); Render(); SaveSoon(); }, "Larger", 11));
            DockPanel.SetDock(sizeControls, Dock.Right); sizeRow.Children.Add(sizeControls);
            sizeRow.Children.Add(Label("Size", 13, true));
            s.Children.Add(sizeRow);
            var spacingLabel = Section("Spacing"); spacingLabel.Margin = new Thickness(0, 14, 0, 8);
            s.Children.Add(spacingLabel);
            double[] heights = { 1.5, 1.85, 2.2 };
            s.Children.Add(Options(() => new[] { Text.L("紧凑", "Tight"), Text.L("标准", "Normal"), Text.L("宽松", "Loose") }, () => Array.IndexOf(heights, pref.LineHeight), n => { pref.LineHeight = heights[n]; Render(); SaveSoon(); }));
            s.Children.Add(Rule());
            s.Children.Add(Check("Remember", () => pref.Remember, v => { pref.Remember = v; SaveSoon(); }));
            s.Children.Add(Check("CountTime", () => pref.CountTime, v => { Timer.Flush(); pref.CountTime = v; ShowReadingTime(); SaveSoon(); }));
            s.Children.Add(Check("RestReminder", () => pref.RestReminder, v => { pref.RestReminder = v; SaveSoon(); }));
            panel.Child = new ScrollViewer { Content = s, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            return panel;
        }
        TextBlock Section(string key) { var t = Label(key, 12, true); t.Margin = new Thickness(0, 0, 0, 9); return t; }
        static string Hex(string value) {
            string h = (value ?? "").Trim().TrimStart('#');
            return h.Length == 6 && h.All(Uri.IsHexDigit) ? "#" + h.ToUpperInvariant() : null;
        }

        // Shows or hides the side panels; narrow windows keep only one of them.
        void Panels() {
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            if (w < 980 && navOpen && settingsOpen) settingsOpen = false;
            bool left = navOpen && !fullScreen, right = settingsOpen && !fullScreen;
            body.ColumnDefinitions[0].Width = new GridLength(left ? (w < 860 ? 190 : 220) : 0);
            body.ColumnDefinitions[2].Width = new GridLength(right ? (w < 860 ? 210 : 236) : 0);
            navPanel.IsVisible = left; settingsPanel.IsVisible = right;
            topBar.IsVisible = statusBar.IsVisible = !fullScreen;
            QueueRender();
        }
        void ToggleFullScreen() {
            fullScreen = !fullScreen;
            WindowState = fullScreen ? WindowState.FullScreen : WindowState.Normal;
            Panels();
        }

        // Applies the theme to everything built so far.
        void Restyle() {
            pal = Palette.For(pref);
            // The native title bar follows the window's variant: dark on dark paper, so no white bar above the page.
            RequestedThemeVariant = pal.Dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
            ApplyPaletteResources(); ApplyListStyles();
            foreach (var a in relabel.ToList()) a();
            StyleTabs(); StyleNavTabs(); UpdateStatus(); ShowReadingTime(); RestStyle(); SearchStyle();
            Render();
        }
        public void SetLanguage(bool english) {
            pref.Language = english ? "en" : "zh";
            Lang.English = english;
            Restyle(); BuildNavList(); SearchStatus(); ShowWordCount(); SaveSoon();
        }
        public bool English { get { return Lang.English; } }
        public Preferences Settings { get { return pref; } }
        public Book CurrentBook { get { return book; } }
        public int CurrentPage { get { return page; } }

        // ---------- Documents and tabs ----------
        public int TabCount { get { return tabs.Count; } }
        public int CurrentTab { get { return tabs.IndexOf(tab); } }
        public IEnumerable<string> TabTitles { get { return tabs.Select(t => t.Book.Title); } }

        void ExportMenu(Button button) {
            if (book == null || book.IsSample) { PickFiles(); return; }
            var source = book.Key;
            var menu = new ContextMenu();
            foreach (var format in new[] { BookFormat.Epub, BookFormat.Txt, BookFormat.Pdf }) {
                var item = new MenuItem { Header = format.ToString().ToUpperInvariant() };
                item.Click += async delegate { await ExportBook(source, format); };
                menu.Items.Add(item);
            }
            menu.Open(button);
        }
        async Task ExportBook(string source, BookFormat format) {
            try {
                var settings = new ConvertSettings();
                var conversion = await Conversion.Open(source);
                var suggested = conversion.OutputPath(format, Path.GetDirectoryName(source));
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                    Title = Text.L("格式转换", "Convert"), SuggestedFileName = Path.GetFileName(suggested),
                    DefaultExtension = Conversion.Extension(format).TrimStart('.'), ShowOverwritePrompt = true
                });
                if (file == null) return;
                string target = file.TryGetLocalPath();
                if (target == null || Path.GetFullPath(target).Equals(source, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetExtension(target).Equals(Conversion.Extension(format), StringComparison.OrdinalIgnoreCase))
                    throw new IOException(Text.L("请另选对应格式的输出文件。", "Choose a different file with the selected extension."));
                await Task.Run(() => {
                    var font = format == BookFormat.Pdf ? PdfFontChoice.Find(0) : null;
                    if (format == BookFormat.Pdf && font == null)
                        throw new IOException(Text.L("找不到可嵌入的字体。", "No embeddable font found."));
                    conversion.Cut(settings.Rule, 0);
                    conversion.Save(target, format, settings, null, font);
                });
                status.Text = Text.L("已保存 ", "Saved ") + target;
            } catch (Exception ex) { await Message(Text.L("转换失败", "Conversion failed"), ex.Message); }
        }

        async void PickFiles() {
            var options = new FilePickerOpenOptions {
                Title = Text.L("打开文档", "Open documents"), AllowMultiple = true,
                FileTypeFilter = new[] { new FilePickerFileType(Text.L("阅读文档", "Documents")) { Patterns = Formats.Patterns(true).Split(';'), AppleUniformTypeIdentifiers = new[] { "public.data" } } }
            };
            // Start in the folder of the document being read, or the last one opened.
            string folder = new[] { book == null ? null : book.Key }.Concat(pref.Recent.Select(h => h.Path))
                .Where(p => p != null && !p.StartsWith("@")).Select(p => { try { return Path.GetDirectoryName(p); } catch { return null; } })
                .FirstOrDefault(d => d != null && Directory.Exists(d));
            if (folder != null) options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(folder);
            var picked = await StorageProvider.OpenFilePickerAsync(options);
            await Open(picked.Select(f => f.TryGetLocalPath()).Where(p => p != null));
        }
        public async void OpenStorageItems(IEnumerable<IStorageItem> items) {
            await Open(items.Select(i => i.TryGetLocalPath()).Where(p => p != null && File.Exists(p)).ToList());
        }
        public async Task Open(IEnumerable<string> paths) { foreach (var p in paths.ToList()) await Load(p); }

        public async Task<bool> Load(string path) {
            string key; try { key = Path.GetFullPath(path); } catch { key = path; }
            var open = tabs.FirstOrDefault(t => string.Equals(t.Book.Key, key, StringComparison.OrdinalIgnoreCase));
            if (open != null) { ++openVersion; Activate(open); return true; }
            int request = ++openVersion;
            status.Text = Text.L("正在打开 ", "Opening ") + Path.GetFileName(path) + "…";
            try {
                var next = await Book.Open(path);
                OpenTab(next, request == openVersion);
                if (request != openVersion) UpdateStatus();
                return true;
            } catch (Exception ex) {
                UpdateStatus();
                string reason = ex is FileNotFoundException ? Text.L("文件已移动或删除，请重新选择。", "The file has been moved or deleted. Please choose it again.") : ex.Message;
                await Message(Text.L("无法打开文档", "Cannot open the document"), Path.GetFileName(path) + "\n\n" + reason);
                return false;
            }
        }
        async Task Restore(IList<string> paths) {
            int request = ++openVersion;
            foreach (var p in paths) {
                try { OpenTab(await Book.Open(p), false); } catch { }
                if (request != openVersion) return;
            }
            var recent = pref.Recent.Select(h => h.Path).ToList();
            var show = tabs.Where(t => !t.Book.IsSample).OrderBy(t => { int i = recent.FindIndex(p => string.Equals(p, t.Book.Key, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; }).FirstOrDefault();
            if (show != null) Activate(show);
        }
        void OpenTab(Book next, bool show) {
            var open = tabs.FirstOrDefault(t => string.Equals(t.Book.Key, next.Key, StringComparison.OrdinalIgnoreCase));
            if (open == null) {
                // The sample book is a welcome page: the first real document takes its place.
                if (!next.IsSample && tabs.Count == 1 && tabs[0].Book.IsSample) RemoveTab(tabs[0]);
                open = new DocTab { Book = next };
                open.Header = TabHeader(open);
                tabs.Add(open); tabStrip.Children.Add(open.Header);
                SaveTabs();
            }
            if (show || tab == null) Activate(open); else StyleTabs();
        }
        void Activate(DocTab next) {
            if (tab != null && tabs.Contains(tab)) tab.Page = page;
            tab = next;
            SetBook(next.Book);
            StyleTabs();
            next.Header.BringIntoView();
        }
        public void ActivateTab(int i) { if (i >= 0 && i < tabs.Count) { ++openVersion; Activate(tabs[i]); } }
        public void NextTab(int d) { if (tabs.Count > 1) ActivateTab((CurrentTab + d + tabs.Count) % tabs.Count); }
        public void CloseTab(int i) {
            if (i < 0 || i >= tabs.Count) return;
            var closing = tabs[i];
            if (tabs.Count == 1) { if (closing.Book.IsSample) return; RemoveTab(closing); tab = null; OpenTab(Book.Sample(), true); return; }
            RemoveTab(closing);
            if (closing == tab) { tab = null; Activate(tabs[Math.Min(i, tabs.Count - 1)]); } else StyleTabs();
        }
        void RemoveTab(DocTab t) { tabs.Remove(t); tabStrip.Children.Remove(t.Header); SaveTabs(); }
        void SaveTabs() { pref.Tabs = tabs.Where(t => !t.Book.IsSample).Select(t => t.Book.Key).ToList(); SaveSoon(); }
        Border TabHeader(DocTab t) {
            var title = new TextBlock { Text = t.Book.Title, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            var close = Glyph(Icons.Close, () => CloseTab(tabs.IndexOf(t)), null, 9);
            close.Padding = new Thickness(4); close.Margin = new Thickness(6, 0, -4, 0);
            var row = new DockPanel(); DockPanel.SetDock(close, Dock.Right);
            row.Children.Add(close); row.Children.Add(title);
            var header = new Border { Child = row, Padding = new Thickness(11, 4, 8, 4), Margin = new Thickness(0, 0, 4, 0), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand) };
            ToolTip.SetTip(header, t.Book.IsSample ? t.Book.Title : t.Book.Key);
            header.PointerReleased += (s, e) => {
                if (e.InitialPressMouseButton == MouseButton.Middle) CloseTab(tabs.IndexOf(t));
                else if (e.InitialPressMouseButton == MouseButton.Left && t != tab && tabs.Contains(t)) ActivateTab(tabs.IndexOf(t));
            };
            header.PointerEntered += delegate { StyleTabs(); }; header.PointerExited += delegate { StyleTabs(); };
            return header;
        }
        void StyleTabs() {
            foreach (var t in tabs) {
                bool active = t == tab, hover = t.Header.IsPointerOver;
                t.Header.Background = B(active ? pal.Tint : hover ? pal.Well : pal.Surface);
                t.Header.BorderBrush = B(active ? pal.Accent : pal.Surface);
                var row = (DockPanel)t.Header.Child;
                row.Children.OfType<TextBlock>().First().Foreground = B(active ? pal.Accent : pal.Ink);
                var close = row.Children.OfType<Button>().First();
                close.Opacity = active || hover ? 1 : .45;
                ToolTip.SetTip(close, Text.L("关闭 (⌘W)", "Close (⌘W)"));
            }
        }

        void SetBook(Book next) {
            book = next;
            record = pref.Recent.FirstOrDefault(h => string.Equals(h.Path, book.Key, StringComparison.OrdinalIgnoreCase));
            if (record != null) pref.Recent.Remove(record); else record = new History { Path = book.Key };
            record.Title = book.Title; pref.Recent.Insert(0, record);
            if (tab != null && tab.Book == book && tab.Page >= 0) page = Math.Max(0, Math.Min(book.Count - 1, tab.Page));
            else page = pref.Remember ? Math.Max(0, Math.Min(book.Count - 1, record.Page)) : 0;
            marks = false;
            record.Marks.RemoveAll(n => n < 0 || n >= book.Count);
            Title = book.Title + " · WRead";
            sideTitle.Text = book.Title;
            cover.Child = new TextBlock { Text = book.IsSample ? "WRead" : book.Type, Foreground = Brushes.White, FontFamily = new FontFamily("Georgia"), FontSize = book.IsSample ? 10 : 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            ClearSearch(false);
            UpdateTimer();
            BuildNavList(); Render(); UpdateStatus(); ShowWordCount(); SaveSoon();
            if (SearchOpen) RunSearch(false);
        }
        string TypeLabel { get { return book.IsSample ? Text.L("示例读本", "Sample") : book.Type; } }
        static string PageName(int n) { return Text.L("第 " + (n + 1) + " 页", "Page " + (n + 1)); }

        void RecentMenu() {
            var menu = new ContextMenu();
            foreach (var h in pref.Recent.Where(x => x.Path != "@field-notes").Take(15)) {
                string p = h.Path;
                var item = new MenuItem { Header = h.Title }; ToolTip.SetTip(item, p);
                item.Click += async delegate { await Load(p); };
                menu.Items.Add(item);
            }
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            var sample = new MenuItem { Header = Text.L("草木观察手记（示例读本）", "Field notes on plants (sample book)") };
            sample.Click += delegate { ++openVersion; OpenTab(Book.Sample(), true); };
            menu.Items.Add(sample);
            menu.Open(navPanel);
        }

        async Task Message(string title, string text) {
            var dialog = new Window { Title = title, Width = 420, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = B(pal.Surface) };
            var ok = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(18, 6) };
            ok.Click += delegate { dialog.Close(); };
            var stack = new StackPanel { Margin = new Thickness(22) };
            stack.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = B(pal.Ink) });
            stack.Children.Add(ok);
            dialog.Content = stack;
            await dialog.ShowDialog(this);
        }

        // ---------- Contents and bookmarks ----------
        bool updatingNav;
        void BuildNavList() {
            if (book == null) return;
            updatingNav = true;
            var items = new List<NavItem>();
            if (marks) foreach (int n in record.Marks.OrderBy(x => x)) items.Add(new NavItem { Page = n, Number = (n + 1).ToString(), Label = book.IsPdf ? PageName(n) : book.Pages[n].Heading });
            else for (int n = 0; n < book.Count; n++) {
                if (!book.IsPdf && !book.Pages[n].StartsChapter) continue;
                items.Add(new NavItem { Page = n, Number = (items.Count + 1).ToString("00"), Label = book.IsPdf ? PageName(n) : book.Pages[n].Heading });
            }
            navList.ItemsSource = items;
            noMarks.IsVisible = marks && items.Count == 0;
            StyleNavTabs();
            updatingNav = false; SyncNav();
        }
        void StyleNavTabs() {
            if (contentsTab == null) return;
            contentsTab.Background = !marks ? B(pal.Surface) : Brushes.Transparent;
            marksTab.Background = marks ? B(pal.Surface) : Brushes.Transparent;
        }
        void SyncNav() {
            var items = navList.ItemsSource as List<NavItem>;
            if (items == null) return;
            updatingNav = true;
            var item = marks ? items.FirstOrDefault(x => x.Page == page) : items.LastOrDefault(x => x.Page <= page);
            navList.SelectedItem = item;
            if (item != null) navList.ScrollIntoView(item);
            updatingNav = false;
        }
        public void ToggleMark() {
            if (!record.Marks.Remove(page)) record.Marks.Add(page);
            if (marks) BuildNavList();
            UpdateStatus(); SaveSoon();
        }
        public int ContentsCount { get { return (navList.ItemsSource as List<NavItem> ?? new List<NavItem>()).Count; } }

        // ---------- Status, saving, timer ----------
        void UpdateStatus() {
            if (book == null || status == null) return;
            status.Text = TypeLabel + "   /   " + (book.IsPdf ? PageName(page) : book.Pages[page].Heading);
            bookMeta.Text = TypeLabel + "  ·  " + book.Count + Text.L(" 页", " pages");
            if (pageEntry != null) { pageEntry.Text = (page + 1).ToString(); pageTotal.Text = "/ " + book.Count; }
            if (backButton != null) { backButton.IsEnabled = page > 0; nextButton.IsEnabled = page + Step < book.Count; }
            if (markButton != null) markButton.Background = record.Marks.Contains(page) ? B(pal.Tint) : Brushes.Transparent;
            double progress = Math.Min(1, (page + 1.0) / Math.Max(1, book.Count));
            meterText.Text = Text.L("阅读进度  ", "Progress  ") + progress.ToString("P0", System.Globalization.CultureInfo.InvariantCulture);
            zoomButton.Content = ZoomLabel;
        }
        void ShowReadingTime() {
            if (readingTime == null) return;
            readingTime.IsVisible = pref.CountTime;
            if (pref.CountTime) readingTime.Text = Text.L("今日阅读  ", "Today  ") + ReadingTimer.Format(Timer.Today);
        }
        public bool ShouldCountTime { get { return book != null && !book.IsSample && !restOpen && IsActive && WindowState != WindowState.Minimized; } }
        void UpdateTimer() { Timer.Update(ShouldCountTime); ShowReadingTime(); }
        void SaveSoon() { saveTimer.Stop(); saveTimer.Start(); }
        void Save() {
            if (record != null && pref.Remember) record.Page = page;
            try { pref.Save(); } catch (Exception ex) { if (status != null) status.Text = Text.L("阅读记录保存失败 · ", "Could not save reading progress · ") + ex.Message; }
        }

        // ---------- Keys ----------
        void OnKey(object sender, KeyEventArgs e) {
            // ⌘ on macOS, Ctrl elsewhere.
            bool command = e.KeyModifiers == KeyModifiers.Meta || e.KeyModifiers == KeyModifiers.Control;
            bool commandShift = e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift) || e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);
            var focused = FocusManager?.GetFocusedElement() as TextBox;
            bool typing = focused != null && !focused.IsReadOnly;
            if (e.Key == Key.Escape && restOpen) CloseRest(true);
            else if (e.Key == Key.Escape && SearchOpen) CloseSearch();
            else if (e.Key == Key.Escape && fullScreen) ToggleFullScreen();
            else if ((command || commandShift) && e.Key == Key.Tab) NextTab(commandShift ? -1 : 1);
            else if (command && e.Key == Key.W) CloseTab(CurrentTab);
            else if (command && e.Key == Key.F) OpenSearch();
            else if (command && e.Key == Key.G) FindNext(1);
            else if (commandShift && e.Key == Key.G) FindNext(-1);
            else if (command && e.Key == Key.O) PickFiles();
            else if (command && e.Key == Key.D) ToggleMark();
            else if (command && (e.Key == Key.OemPlus || e.Key == Key.Add)) ChangeZoom(10);
            else if (command && (e.Key == Key.OemMinus || e.Key == Key.Subtract)) ChangeZoom(-10);
            else if (command && (e.Key == Key.D0 || e.Key == Key.NumPad0)) SetZoom(0);
            else if (e.Key == Key.F11 || (e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Control) && e.Key == Key.F)) ToggleFullScreen();
            // Arrow keys, Home and End move through the search results while the list has the cursor.
            else if (typing || ResultsFocused) return;
            else if (e.Key == Key.Right || (pref.Layout != 0 && e.Key == Key.PageDown)) Go(page + Step);
            else if (e.Key == Key.Left || (pref.Layout != 0 && e.Key == Key.PageUp)) Go(page - Step);
            else if (e.Key == Key.Home) Go(0);
            else if (e.Key == Key.End) Go(book.Count - 1);
            else return;
            e.Handled = true;
        }
    }
}
