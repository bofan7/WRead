using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace WRead {
    public partial class Preferences {
        public int UiScale = 100;
    }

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
        // Places to go back and forward to (Alt+← / Alt+→), as in the Windows app.
        public readonly Stack<ReadingPlace> Back = new Stack<ReadingPlace>(), Forward = new Stack<ReadingPlace>();
    }
    // A reading position: the page and how far down it the top of the reading area was (0 to 1).
    sealed class ReadingPlace { public int Page; public double Offset; }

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
        Border navGrip;
        const double NavMin = 160, NavMax = 520, NavHide = 100;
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
            if (!(pref.NavWidth >= NavMin && pref.NavWidth <= NavMax)) pref.NavWidth = 0;
            pref.FontSize = Math.Max(13, Math.Min(30, pref.FontSize));
            if (!(pref.LineHeight >= 1.35 && pref.LineHeight <= 2.4)) pref.LineHeight = 1.85;
            Array.Resize(ref pref.PaperColors, 3); Array.Resize(ref pref.TextColors, 3);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Timer = new ReadingTimer(pref, () => DateTime.Now, () => watch.Elapsed);

            Title = "WRead"; Width = 1240; Height = 820; MinWidth = 720; MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FitToScreen();
            FontFamily = new FontFamily(Fonts.Interface);
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("Logo.png")) {
                var ms = new MemoryStream(); s.CopyTo(ms); ms.Position = 0;
                Icon = new WindowIcon(ms);
            }
            pal = Palette.For(pref);
            pref.UiScale = Math.Clamp(pref.UiScale, 80, 150);
            interfaceHost.Child = Build();
            Content = interfaceHost;
            ApplyUiScale();
            Panels();
            Restyle();

            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, (s, e) => { e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None; });
            AddHandler(DragDrop.DropEvent, (s, e) => { var items = e.Data.GetFiles(); if (items != null) OpenStorageItems(items); });
            AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            AddHandler(PointerMovedEvent, (s, e) => { if (!IgnoreRealPointer) PointerAt(e.GetPosition(this).Y); }, RoutingStrategies.Tunnel, true);
            // The mouse's side buttons go back and forward, as in a browser.
            AddHandler(PointerPressedEvent, (s, e) => {
                var props = e.GetCurrentPoint(this).Properties;
                if (props.IsXButton1Pressed) { Travel(true); e.Handled = true; }
                else if (props.IsXButton2Pressed) { Travel(false); e.Handled = true; }
            }, RoutingStrategies.Tunnel);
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

            // The welcome tab must not overwrite the saved session while books are loading.
            OpenTab(Book.Sample(), true, persist: false);
            // Reopen last time's tabs, then any files given on start (from Finder or the command line).
            var restore = new List<string>();
            if (pref.Remember) restore.AddRange((pref.Tabs ?? new List<string>()).Where(File.Exists));
            Opened += async delegate {
                StyleCaption(this);
                await Restore(restore);
                await Open(files.Where(File.Exists));
            };
        }

        // The window, title bar included, fits the screen's working area. At 150 % on a 1920 × 1200 screen the
        // working area is 752 high; a fixed 820 put the title bar, and its close button, above the top of the screen.
        void FitToScreen() {
            var screen = Screens?.Primary;
            if (screen == null) return;
            double scale = screen.Scaling > 0 ? screen.Scaling : 1;
            const double frame = 40; // title bar and borders
            double w = screen.WorkingArea.Width / scale, h = screen.WorkingArea.Height / scale;
            Width = Math.Max(MinWidth, Math.Min(Width, w * .94));
            Height = Math.Max(MinHeight, Math.Min(Height, h * .94 - frame));
        }
        public bool FitsScreen {
            get {
                var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
                if (screen == null) return true;
                var outer = new PixelRect(Position, PixelSize.FromSize(FrameSize ?? ClientSize, screen.Scaling));
                return outer.Y >= screen.WorkingArea.Y && outer.Bottom <= screen.WorkingArea.Bottom + 2 && outer.Right <= screen.WorkingArea.Right + 2;
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
            base.OnPropertyChanged(change);
            if (change.Property == WindowStateProperty) UpdateTimer();
            if (change.Property == BoundsProperty && navGrip != null) Panels();
        }

        // ---------- Layout ----------
        readonly LayoutTransformControl interfaceHost = new LayoutTransformControl();
        readonly LayoutTransformControl pageHostScale = new LayoutTransformControl();
        double UiFactor => pref.UiScale / 100.0;
        double UiWidth => (Bounds.Width > 0 ? Bounds.Width : Width) / UiFactor;
        Button uiSize;
        bool preferSettings;

        Control ScaledDialog(Control content) => new LayoutTransformControl {
            Child = content, LayoutTransform = new ScaleTransform(UiFactor, UiFactor)
        };

        void ApplyUiScale() {
            // Keep the viewport in physical window units so document zoom, selection and scrolling
            // use the same coordinates at every interface size.
            interfaceHost.LayoutTransform = new ScaleTransform(UiFactor, UiFactor);
            pageHostScale.LayoutTransform = new ScaleTransform(1 / UiFactor, 1 / UiFactor);
            uiSize.Content = pref.UiScale + "%";
        }

        public void SetUiScale(int percent) {
            pref.UiScale = Math.Clamp(percent, 80, 150);
            ApplyUiScale();
            preferSettings = settingsPanel.IsVisible;
            Panels();
            SaveSoon();
        }

        ContextMenu ReaderMenu() {
            var menu = new ContextMenu();
            menu.Opening += delegate {
                foreach (var item in menu.Items.OfType<MenuItem>()) item.FontSize = 14 * UiFactor;
            };
            return menu;
        }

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
            navGrip = BuildNavGrip();
            Grid.SetColumnSpan(navGrip, 2);
            body.Children.Add(navGrip);
            root.Children.Add(body);
            relabel.Add(() => {
                topBar.Background = B(pal.Surface); topBar.BorderBrush = B(pal.Line);
                statusBar.Background = B(pal.Surface); statusBar.BorderBrush = B(pal.Line);
                Background = B(pal.Surface);
            });
            rootDock = root;
            // Full screen moves the top bar here, over the page, where it shows while the pointer is at the top edge.
            chromeLayer = new Grid();
            var layers = new Grid();
            layers.Children.Add(root); layers.Children.Add(chromeLayer);
            return layers;
        }
        DockPanel rootDock;
        Grid chromeLayer;

        Control BuildTopBar() {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("Logo.png"))
                left.Children.Add(new Image { Source = new Bitmap(s), Width = 34, Height = 34 });
            var name = new TextBlock { Text = "WRead", FontFamily = new FontFamily("Georgia"), FontSize = 21, FontWeight = FontWeight.Bold, Margin = new Thickness(10, 0, 14, 1), VerticalAlignment = VerticalAlignment.Center };
            relabel.Add(() => name.Foreground = B(pal.Ink));
            left.Children.Add(name);
            left.Children.Add(Rule(0, 0)); ((Border)left.Children[left.Children.Count - 1]).Width = 1; ((Border)left.Children[left.Children.Count - 1]).Height = 20;
            left.Children.Add(Glyph(Icons.Menu, () => { navOpen = !navPanel.IsVisible; preferSettings = false; Panels(); }, "NavTip"));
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
            right.Children.Add(Flat(Label("Convert"), () => { _ = OpenConverter(); }, "ConvertTip"));
            topBar.SizeChanged += delegate {
                name.IsVisible = topBar.Bounds.Width >= 850;
                foreach (var button in right.Children.OfType<Button>())
                    if (button.Content is StackPanel row && row.Children.Count == 2)
                        row.Children[1].IsVisible = topBar.Bounds.Width >= 1050;
            };
            right.Children.Add(Flat(IconText(Icons.Settings, "Settings"), () => {
                settingsOpen = !settingsPanel.IsVisible;
                preferSettings = settingsOpen;
                Panels();
            }, "SettingsTip"));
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
            navList.SelectionChanged += (s, e) => { var item = navList.SelectedItem as NavItem; if (!updatingNav && item != null) JumpTo(item.Page); };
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

            var uiRow = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            var uiButtons = new StackPanel { Orientation = Orientation.Horizontal };
            uiButtons.Children.Add(Glyph(Icons.Minus, () => SetUiScale(pref.UiScale - 10), "Smaller", 11));
            uiSize = Flat("", () => SetUiScale(100), "Reset");
            uiSize.FontSize = 12;
            uiSize.Padding = new Thickness(3, 4);
            uiSize.MinWidth = 44;
            uiButtons.Children.Add(uiSize);
            uiButtons.Children.Add(Glyph(Icons.Plus, () => SetUiScale(pref.UiScale + 10), "Larger", 11));
            DockPanel.SetDock(uiButtons, Dock.Right);
            uiRow.Children.Add(uiButtons);
            var uiLabel = Plain("", 13, true);
            relabel.Add(() => uiLabel.Text = Text.L("界面字号", "UI size"));
            uiRow.Children.Add(uiLabel);
            s.Children.Add(uiRow);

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
            s.Children.Add(Options(() => new[] { Text.L("连续", "Scroll"), Text.L("单页", "Single"), Text.L("双页", "Spread") }, () => pref.Layout, n => { pref.Layout = n; if (n != 0) StopScrolling(); autoCheck.IsEnabled = n == 0; Render(); SaveSoon(); }));
            s.Children.Add(BuildAutoScroll());
            s.Children.Add(Rule());
            s.Children.Add(Section("Font"));
            s.Children.Add(BuildFontChoices());
            var sizeRow = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
            var sizeControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var sizeValue = Plain("", 13); relabel.Add(() => sizeValue.Text = pref.FontSize.ToString());
            sizeControls.Children.Add(Glyph(Icons.Minus, () => SetFontSize(pref.FontSize - 1), "Smaller", 11));
            sizeControls.Children.Add(sizeValue);
            sizeControls.Children.Add(Glyph(Icons.Plus, () => SetFontSize(pref.FontSize + 1), "Larger", 11));
            DockPanel.SetDock(sizeControls, Dock.Right); sizeRow.Children.Add(sizeControls);
            sizeRow.Children.Add(Label("Size", 13, true));
            s.Children.Add(sizeRow);
            var spacingLabel = Section("Spacing"); spacingLabel.Margin = new Thickness(0, 14, 0, 8);
            s.Children.Add(spacingLabel);
            double[] heights = { 1.5, 1.85, 2.2 };
            s.Children.Add(Options(() => new[] { Text.L("紧凑", "Tight"), Text.L("标准", "Normal"), Text.L("宽松", "Loose") }, () => Array.IndexOf(heights, pref.LineHeight), n => { pref.LineHeight = heights[n]; Render(); SaveSoon(); }));
            s.Children.Add(BuildTextLayout());
            s.Children.Add(Rule());
            s.Children.Add(Check("Remember", () => pref.Remember, v => { pref.Remember = v; SaveSoon(); }));
            s.Children.Add(Check("CountTime", () => pref.CountTime, v => { Timer.Flush(); pref.CountTime = v; ShowReadingTime(); SaveSoon(); }));
            s.Children.Add(Check("RestReminder", () => pref.RestReminder, v => { pref.RestReminder = v; SaveSoon(); }));
            panel.Child = new ScrollViewer { Content = s, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            return panel;
        }
        TextBlock Section(string key) { var t = Label(key, 12, true); t.Margin = new Thickness(0, 0, 0, 9); return t; }

        // ---------- Body font: the three built-in fonts, fonts the reader imported, and the import button ----------
        Action refreshFonts;
        Button OptionButton(string label, bool on, Action click) {
            var b = new Button {
                Content = label, FontSize = 12, Margin = new Thickness(1.5, 0), Padding = new Thickness(3, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                Background = B(on ? pal.Tint : pal.Surface), Foreground = B(on ? pal.Accent : pal.Ink), BorderBrush = B(on ? pal.Accent : pal.Line)
            };
            b.Click += (s, e) => click();
            return b;
        }
        Control BuildFontChoices() {
            var panel = new StackPanel();
            refreshFonts = () => {
                panel.Children.Clear();
                bool own = Fonts.UsesImported(pref);
                int chosen = own ? -1 : pref.Kai ? 2 : pref.Serif ? 0 : 1;
                var grid = new UniformGrid { Rows = 1 };
                var labels = Fonts.Labels();
                for (int i = 0; i < labels.Length; i++) {
                    int n = i;
                    grid.Children.Add(OptionButton(labels[i], n == chosen, () => { pref.BodyFamily = null; pref.Kai = n == 2; if (n < 2) pref.Serif = n == 0; FontChanged(); }));
                }
                panel.Children.Add(grid);
                // Imported fonts, one per row, each with a button to remove it.
                // These rows are made again on every change, so they take their colours directly: the helpers that
                // follow theme changes (Glyph, Flat, Plain) would add a new follower each time and draw nothing until then.
                foreach (var family in AppFonts.Imported) {
                    string f = family;
                    var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                    var cross = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(Icons.Close), Stroke = B(pal.Ink), StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round };
                    var crossBox = new Canvas { Width = 24, Height = 24 }; crossBox.Children.Add(cross);
                    var remove = new Button {
                        Content = new Viewbox { Child = crossBox, Width = 10, Height = 10 }, Padding = new Thickness(8), Margin = new Thickness(2, 0, 0, 0),
                        Background = Brushes.Transparent, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, CornerRadius = new CornerRadius(5),
                        VerticalAlignment = VerticalAlignment.Stretch, Cursor = new Cursor(StandardCursorType.Hand)
                    };
                    remove.Click += (s, e) => RemoveImportedFont(f);
                    ToolTip.SetTip(remove, Text.L("移除这个字体", "Remove this font"));
                    DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
                    var pick = OptionButton(f, own && pref.BodyFamily == f, () => { pref.BodyFamily = f; FontChanged(); });
                    pick.FontFamily = SystemFaces.Family(f);
                    pick.HorizontalContentAlignment = HorizontalAlignment.Left; pick.Padding = new Thickness(10, 6);
                    row.Children.Add(pick);
                    panel.Children.Add(row);
                }
                var import = OptionButton(Text.L("导入字体…", "Import font…"), false, PickFontFiles);
                import.Margin = new Thickness(1.5, 6, 1.5, 0);
                ToolTip.SetTip(import, Text.L("导入 TTF、OTF 或 TTC 字体，用作正文字体", "Import a TTF, OTF or TTC font for body text"));
                panel.Children.Add(import);
            };
            relabel.Add(() => refreshFonts());
            return panel;
        }
        void FontChanged() { refreshFonts(); Render(); SaveSoon(); }
        async void PickFontFiles() {
            var options = new FilePickerOpenOptions {
                Title = Text.L("导入字体", "Import font"), AllowMultiple = true,
                FileTypeFilter = new[] { new FilePickerFileType(Text.L("字体文件", "Font files")) { Patterns = new[] { "*.ttf", "*.otf", "*.ttc" }, AppleUniformTypeIdentifiers = new[] { "public.truetype-ttf-font", "public.opentype-font", "public.font" } } }
            };
            var picked = await StorageProvider.OpenFilePickerAsync(options);
            foreach (var path in picked.Select(f => f.TryGetLocalPath()).Where(p => p != null)) {
                try { ImportFont(path); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                    await Message(Text.L("无法导入字体", "Cannot import the font"), Path.GetFileName(path) + "\n\n" + ex.Message);
                }
            }
        }
        // Copies a font into WRead's fonts and makes it the body font. Returns its family name.
        public string ImportFont(string path) {
            string family = AppFonts.Import(path);
            pref.BodyFamily = family;
            FontChanged();
            return family;
        }
        public void RemoveImportedFont(string family) {
            AppFonts.Remove(family);
            if (string.Equals(pref.BodyFamily, family, StringComparison.OrdinalIgnoreCase)) pref.BodyFamily = null;
            FontChanged();
        }
        public IList<string> ImportedFonts { get { return AppFonts.Imported; } }
        public string BodyFonts { get { return Fonts.Body(pref); } }
        static string Hex(string value) {
            string h = (value ?? "").Trim().TrimStart('#');
            return h.Length == 6 && h.All(Uri.IsHexDigit) ? "#" + h.ToUpperInvariant() : null;
        }

        Border BuildNavGrip() {
            // Keep the grip in the body so it can still capture the pointer when the sidebar collapses.
            var grip = new Border {
                Name = "NavGrip", Width = 10, HorizontalAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeWestEast)
            };
            IPointer drag = null;
            double offset = 0, previousWidth = 0;
            grip.PointerPressed += (s, e) => {
                if (drag != null || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
                offset = e.GetPosition(body).X - (navPanel.IsVisible ? navPanel.Bounds.Width : 0);
                previousWidth = pref.NavWidth;
                drag = e.Pointer;
                drag.Capture(grip);
                e.Handled = true;
            };
            grip.PointerMoved += (s, e) => {
                if (drag != e.Pointer) return;
                double width = e.GetPosition(body).X - offset;
                navOpen = width >= NavHide;
                preferSettings = false;
                pref.NavWidth = navOpen ? Math.Clamp(width, NavMin, NavLimit(body.Bounds.Width)) : previousWidth;
                Panels();
                e.Handled = true;
            };
            grip.PointerReleased += (s, e) => {
                if (drag != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
                drag.Capture(null);
                e.Handled = true;
            };
            grip.PointerCaptureLost += (s, e) => {
                if (drag != e.Pointer) return;
                drag = null;
                SaveSoon();
            };
            return grip;
        }

        double NavLimit(double width) {
            double settings = settingsOpen && width >= 980 ? 236 : 0;
            return Math.Clamp(width - settings - 360, NavMin, NavMax);
        }

        // Shows or hides the side panels; narrow windows keep only one of them.
        void Panels() {
            double w = UiWidth;
            bool left = navOpen && !fullScreen, right = settingsOpen && !fullScreen;
            if (w < 980 && left && right) { left = !preferSettings; right = preferSettings; }
            double preferred = pref.NavWidth > 0 ? pref.NavWidth : (w < 860 ? 190 : 220);
            double navWidth = left ? Math.Min(preferred, NavLimit(w)) : 0;
            body.ColumnDefinitions[0].Width = new GridLength(navWidth);
            navGrip.Margin = new Thickness(Math.Max(0, navWidth - navGrip.Width / 2), 0, 0, 0);
            navGrip.IsVisible = !fullScreen;
            body.ColumnDefinitions[2].Width = new GridLength(right ? (w < 860 ? 210 : 236) : 0);
            navPanel.IsVisible = left; settingsPanel.IsVisible = right;
            statusBar.IsVisible = !fullScreen;
            Immersive();
            // The search bar moves down out of the way of that button.
            if (searchBar != null) searchBar.Margin = new Thickness(0, fullScreen ? 54 : 10, 24, 16);
            QueueRender();
        }
        WindowState beforeFullScreen;
        public void ToggleFullScreen() {
            // Capture before the native resize can clamp the scroll offset.
            resizePlace ??= CurrentPlace();
            if (!fullScreen) beforeFullScreen = WindowState;
            fullScreen = !fullScreen;
            WindowState = fullScreen ? WindowState.FullScreen : beforeFullScreen;
            Panels();
        }
        public bool IsFullScreen { get { return fullScreen; } }
        public bool ExitFullScreenShown { get { return exitFullButton != null && exitFullButton.IsVisible; } }
        // The self-test moves a pretend pointer; the real one, wherever it is, is then ignored.
        public bool IgnoreRealPointer;
        public bool TopBarShown { get { return topBar.IsVisible; } }
        public bool PageBarShown { get { return toolbar.IsVisible; } }

        // ---------- Immersive full screen ----------
        // As in the Windows app: full screen hides the top bar, the page bar and the status bar. Moving the pointer to
        // the top or bottom edge brings the top bar or the page bar back over the page, and moving away hides it again.
        bool topShown, bottomShown;
        void Immersive() {
            if (topBar == null || toolbar == null || chromeLayer == null) return;
            var topParent = topBar.Parent as Panel;
            var wanted = fullScreen ? (Panel)chromeLayer : rootDock;
            if (topParent != wanted) {
                topParent?.Children.Remove(topBar);
                if (fullScreen) { topBar.VerticalAlignment = VerticalAlignment.Top; chromeLayer.Children.Add(topBar); }
                else { topBar.VerticalAlignment = VerticalAlignment.Stretch; rootDock.Children.Insert(0, topBar); }
            }
            // The page bar lies over the bottom of the page instead of taking a row of its own.
            Grid.SetRow(toolbar, fullScreen ? 0 : 1);
            toolbar.VerticalAlignment = fullScreen ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
            if (!fullScreen) topShown = bottomShown = false;
            topBar.IsVisible = !fullScreen || topShown;
            toolbar.IsVisible = !fullScreen || bottomShown;
            if (exitFullButton != null) exitFullButton.IsVisible = fullScreen && !topShown;
        }
        // Where the pointer is in the window, by height; also called by the self-test.
        public void PointerAt(double y) {
            if (!fullScreen || restOpen) return;
            double h = Bounds.Height;
            bool top = y <= 10 || (topShown && y <= topBar.Bounds.Height * UiFactor);
            bool bottom = y >= h - 10 || (bottomShown && y >= h - toolbar.Bounds.Height * UiFactor) || (pageEntry != null && pageEntry.IsFocused);
            if (top == topShown && bottom == bottomShown) return;
            topShown = top; bottomShown = bottom;
            Immersive();
        }
        public void ClickExitFullScreen() { exitFullButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); }
        // Full screen hides the title bar with its close button, so the corner has one of its own.
        Button exitFullButton;
        Control BuildExitFullScreen() {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            row.Children.Add(IconShape(Icons.Close, 12, () => pal.Ink));
            var label = Plain("", 12); relabel.Add(() => label.Text = Text.L("退出全屏  Esc", "Exit full screen  Esc"));
            row.Children.Add(label);
            exitFullButton = Flat(row, ToggleFullScreen);
            exitFullButton.IsVisible = false; exitFullButton.Opacity = .55;
            exitFullButton.HorizontalAlignment = HorizontalAlignment.Right; exitFullButton.VerticalAlignment = VerticalAlignment.Top;
            exitFullButton.Margin = new Thickness(0, 10, 14, 0);
            exitFullButton.PointerEntered += delegate { exitFullButton.Opacity = 1; };
            exitFullButton.PointerExited += delegate { exitFullButton.Opacity = .55; };
            relabel.Add(() => { exitFullButton.Background = B(pal.Surface); exitFullButton.BorderBrush = B(pal.Line); });
            return exitFullButton;
        }

        // Applies the theme to everything built so far.
        void Restyle() {
            pal = Palette.For(pref);
            // The native title bar follows the window's variant: dark on dark paper, so no white bar above the page.
            RequestedThemeVariant = pal.Dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
            if (IsVisible) StyleCaption(this);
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

        async Task PasteOpen() {
            if (Clipboard == null) return;
            string[] paths;
            try {
                var files = await Clipboard.TryGetFilesAsync();
                paths = files == null || !files.Any()
                    ? (await Clipboard.TryGetTextAsync() ?? "").Split('\r', '\n').Select(line => line.Trim().Trim('"')).ToArray()
                    : files.Select(file => file.TryGetLocalPath()).ToArray();
            } catch (System.Runtime.InteropServices.ExternalException) { return; }
            await Open(paths.Where(File.Exists));
        }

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
                try { OpenTab(await Book.Open(p), false, persist: false); } catch { }
                if (request != openVersion) return;
            }
            var recent = pref.Recent.Select(h => h.Path).ToList();
            var show = tabs.Where(t => !t.Book.IsSample).OrderBy(t => { int i = recent.FindIndex(p => string.Equals(p, t.Book.Key, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; }).FirstOrDefault();
            if (show != null) Activate(show);
        }
        void OpenTab(Book next, bool show, bool persist = true) {
            var open = tabs.FirstOrDefault(t => string.Equals(t.Book.Key, next.Key, StringComparison.OrdinalIgnoreCase));
            if (open == null) {
                // The sample book is a welcome page: the first real document takes its place.
                if (!next.IsSample && tabs.Count == 1 && tabs[0].Book.IsSample) RemoveTab(tabs[0]);
                open = new DocTab { Book = next };
                open.Header = TabHeader(open);
                tabs.Add(open); tabStrip.Children.Add(open.Header);
                if (persist) SaveTabs();
            }
            if (show || tab == null) Activate(open); else StyleTabs();
        }
        void Activate(DocTab next) {
            if (tab != null && tabs.Contains(tab)) tab.Page = page;
            LeaveStyle();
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
            SaveTabs();
            if (closing == tab) { tab = null; Activate(tabs[Math.Min(i, tabs.Count - 1)]); } else StyleTabs();
        }
        void RemoveTab(DocTab t) { tabs.Remove(t); tabStrip.Children.Remove(t.Header); }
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
            EnterStyle();
            if (tab != null && tab.Book == book && tab.Page >= 0) page = Math.Max(0, Math.Min(book.Count - 1, tab.Page));
            else page = pref.Remember ? Math.Max(0, Math.Min(book.Count - 1, record.Page)) : 0;
            marks = false;
            record.Marks.RemoveAll(n => n < 0 || n >= book.Count);
            record.Notes.RemoveAll(note => !record.Marks.Contains(note.Page));
            Title = book.Title + " · WRead";
            sideTitle.Text = book.Title;
            cover.Child = new TextBlock { Text = book.IsSample ? "WRead" : book.Type, Foreground = Brushes.White, FontFamily = new FontFamily("Georgia"), FontSize = book.IsSample ? 10 : 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            ClearSearch(false);
            UpdateTimer();
            // The settings panel shows this book's layout when it has its own.
            RefreshSettings();
            BuildNavList(); Render(); UpdateStatus(); ShowWordCount(); SaveSoon();
            if (SearchOpen) RunSearch(false);
        }
        string TypeLabel { get { return book.IsSample ? Text.L("示例读本", "Sample") : book.Type; } }
        static string PageName(int n) { return Text.L("第 " + (n + 1) + " 页", "Page " + (n + 1)); }

        void RecentMenu() {
            var menu = ReaderMenu();
            var library = new MenuItem { Header = Text.L("本地书架", "Library") };
            library.Click += delegate { Shelf(); };
            menu.Items.Add(library);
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

        async void Shelf() {
            StopScrolling();
            string prompt = Text.L("搜索书名或路径", "Search title or path");
            var search = new TextBox { Watermark = prompt, Margin = new Thickness(0, 0, 0, 8) };
            Avalonia.Automation.AutomationProperties.SetName(search, prompt);
            var list = new ListBox { Background = B(pal.Surface), Foreground = B(pal.Ink) };
            var panel = new DockPanel { Margin = new Thickness(14) };
            DockPanel.SetDock(search, Dock.Top);
            panel.Children.Add(search);
            panel.Children.Add(list);
            var dialog = new Window {
                Title = Text.L("本地书架", "Library"), Width = 480 * UiFactor, Height = 390 * UiFactor, Content = ScaledDialog(panel),
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = B(pal.Surface),
                RequestedThemeVariant = RequestedThemeVariant, FontFamily = FontFamily, ShowInTaskbar = false
            };
            ApplyPaletteResources(dialog.Resources);
            void Filter() {
                list.Items.Clear();
                foreach (var entry in pref.Recent) {
                    if (entry.Path == "@field-notes" || !(entry.Title + " " + entry.Path).Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase)) continue;
                    var row = new ListBoxItem { Content = entry.Title + "   ·   " + (entry.Page + 1), Tag = entry.Path };
                    ToolTip.SetTip(row, entry.Path);
                    row.DoubleTapped += delegate { dialog.Close(entry.Path); };
                    list.Items.Add(row);
                }
                if (list.Items.Count > 0) list.SelectedIndex = 0;
            }
            Filter();
            search.TextChanged += delegate { Filter(); };
            dialog.Opened += delegate { search.Focus(); };
            dialog.AddHandler(KeyDownEvent, (s, e) => {
                if (e.Key == Key.Escape) dialog.Close();
                else if (e.Key == Key.Enter && list.SelectedItem is ListBoxItem item) dialog.Close(item.Tag);
                else if (e.Key == Key.Down && search.IsFocused) list.Focus();
                else return;
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            string path = await dialog.ShowDialog<string>(this);
            if (path != null) await Load(path);
        }

        async Task Message(string title, string text) {
            var dialog = new Window { Title = title, Width = 420, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = B(pal.Surface) };
            var ok = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(18, 6) };
            ok.Click += delegate { dialog.Close(); };
            var stack = new StackPanel { Margin = new Thickness(22) };
            stack.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = B(pal.Ink) });
            stack.Children.Add(ok);
            dialog.Width *= UiFactor;
            dialog.Content = ScaledDialog(stack);
            await dialog.ShowDialog(this);
        }

        // ---------- Contents and bookmarks ----------
        bool updatingNav;
        void BuildNavList() {
            if (book == null) return;
            updatingNav = true;
            var items = new List<NavItem>();
            if (marks) foreach (int n in record.Marks.OrderBy(x => x)) items.Add(new NavItem { Page = n, Number = (n + 1).ToString(), Label = BookmarkLabel(n) });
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
            if (!record.Marks.Remove(page)) AddBookmark();
            else record.Notes.RemoveAll(note => note.Page == page);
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
            try { SavePreferences(); } catch (Exception ex) { if (status != null) status.Text = Text.L("阅读记录保存失败 · ", "Could not save reading progress · ") + ex.Message; }
        }

        // ---------- Keys ----------
        void OnKey(object sender, KeyEventArgs e) {
            // ⌘ on macOS, Ctrl elsewhere.
            bool command = e.KeyModifiers == KeyModifiers.Meta || e.KeyModifiers == KeyModifiers.Control;
            bool commandShift = e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift) || e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);
            var focused = FocusManager?.GetFocusedElement() as TextBox;
            bool typing = focused != null && !focused.IsReadOnly;
            if (e.Key == Key.Escape && restOpen) CloseRest(true);
            else if (e.Key == Key.Escape && AutoScrolling) StopScrolling();
            else if (e.Key == Key.Escape && SearchOpen) CloseSearch();
            else if (e.Key == Key.Escape && selActive) ClearSelection();
            else if (e.Key == Key.Escape && fullScreen) ToggleFullScreen();
            else if ((command || commandShift) && e.Key == Key.Tab) NextTab(commandShift ? -1 : 1);
            else if (command && (e.Key == Key.W || e.Key == Key.F4)) CloseTab(CurrentTab);
            else if (command && e.Key == Key.F) OpenSearch();
            else if (e.Key == Key.F3 && (e.KeyModifiers & ~KeyModifiers.Shift) == 0) {
                if (SearchOpen) FindNext(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
                else OpenSearch();
            }
            else if (command && e.Key == Key.G) FindNext(1);
            else if (commandShift && e.Key == Key.G) FindNext(-1);
            else if (command && e.Key == Key.O) PickFiles();
            else if (command && e.Key == Key.V && !typing) _ = PasteOpen();
            else if (command && e.Key == Key.L) Shelf();
            else if (commandShift && e.Key == Key.D) EditNote();
            else if (command && e.Key == Key.D) ToggleMark();
            else if (command && e.Key == Key.C && !typing && selActive) _ = CopySelection();
            else if (command && e.Key == Key.A && !typing && book != null) SelectPage(page);
            else if (command && (e.Key == Key.OemPlus || e.Key == Key.Add)) ChangeZoom(10);
            else if (command && (e.Key == Key.OemMinus || e.Key == Key.Subtract)) ChangeZoom(-10);
            else if (command && (e.Key == Key.D0 || e.Key == Key.NumPad0)) SetZoom(0);
            else if (e.Key == Key.F11 || (e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Control) && e.Key == Key.F)) ToggleFullScreen();
            // Arrow keys, Home and End move through the search results while the list has the cursor.
            else if (e.Key == Key.F8) ToggleScroll();
            else if ((e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Left) || (command && e.Key == Key.OemOpenBrackets)) Travel(true);
            else if ((e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Right) || (command && e.Key == Key.OemCloseBrackets)) Travel(false);
            else if (typing || ResultsFocused) return;
            else if (e.Key == Key.Escape && settingsOpen) { settingsOpen = false; Panels(); }
            else if (pref.Layout == 0 && (e.Key == Key.PageDown || e.Key == Key.PageUp || e.Key == Key.Up || e.Key == Key.Down)) {
                double distance = e.Key == Key.Up || e.Key == Key.Down ? 48 : viewer.Viewport.Height * .9;
                ScrollBy(e.Key == Key.Up || e.Key == Key.PageUp ? -distance : distance);
            }
            else if (e.Key == Key.Right || (pref.Layout != 0 && e.Key == Key.PageDown)) Go(page + Step);
            else if (e.Key == Key.Left || (pref.Layout != 0 && e.Key == Key.PageUp)) Go(page - Step);
            else if (e.Key == Key.Home) Go(0);
            else if (e.Key == Key.End) Go(book.Count - 1);
            else return;
            e.Handled = true;
        }
    }
}
