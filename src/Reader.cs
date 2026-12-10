using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WRead {
    public class NavItem {
        public int Page { get; set; }
        public string Number { get; set; }
        public string Label { get; set; }
    }
    // An open document: its book, where it was being read, and its header in the tab bar.
    sealed class DocTab {
        public Book Book;
        public int Page = -1; // -1 until first shown; then the position to return to
        public double Offset;
        public Border Header;
    }
    public partial class Reader {
        public readonly Window Window;
        readonly Preferences pref;
        Book book;
        History record;
        int page, renderVersion, openVersion;
        PageStrip strip;
        double pageOffset;
        readonly SemaphoreSlim renderSlots = new SemaphoreSlim(2);
        bool marks, updating, navOpen = true, settingsOpen = true;
        readonly DispatcherTimer resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        readonly DispatcherTimer wheelTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        double wheelTarget;
        public const int MinZoom = 25, MaxZoom = 400;
        int zoomWheel;
        bool fullScreen, restoreNav, restoreSettings, syncingSlider;
        // Navigation width limits while dragging its edge; narrower than NavHide hides the panel.
        public const double NavMin = 160, NavMax = 520, NavHide = 100;
        double navDragStart;
        // Contents list scroll per wheel line, in pixels. One mouse notch (3 lines by default) moves just over one entry.
        public const double NavWheelLine = 16;
        WindowState restoreState;
        double hCentre=-1;
        // Search: matches for searchedQuery in searchedBook, and the one shown (-1 until one is chosen).
        // results lists the same matches for the list under the search box; resultsOpen is whether that list is wanted.
        public const int MaxHits = 9999;
        List<SearchHit> hits = new List<SearchHit>();
        List<SearchResult> results = new List<SearchResult>();
        bool resultsOpen;
        int hitIndex = -1, searchVersion;
        string searchedQuery;
        Book searchedBook;
        readonly DispatcherTimer searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        readonly List<DocTab> tabs = new List<DocTab>();
        DocTab tab;
        public int TabCount { get { return tabs.Count; } }
        public int TabIndex { get { return tabs.IndexOf(tab); } }
        public IEnumerable<string> TabTitles { get { return tabs.Select(t=>t.Book.Title); } }
        public readonly ReadingTimer Timer;
        public readonly PageSelection Selection;
        // Copies the selection across pages. Clipboard managers can hold the clipboard for a moment, so retry briefly.
        public void CopySelection() {
            string text=Selection.Text;
            if(text.Length==0) return;
            for(int i=0;i<10;i++) {
                try { Clipboard.SetDataObject(text,true); return; }
                catch(System.Runtime.InteropServices.COMException) { System.Threading.Thread.Sleep(30); }
            }
        }
        readonly DispatcherTimer clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        int unsavedSeconds;
        // Eye-rest reminder: after RestEvery of reading, suggest looking away for RestSeconds.
        public static readonly TimeSpan RestEvery = TimeSpan.FromMinutes(30), RestSnooze = TimeSpan.FromMinutes(5);
        public static int RestSeconds = 20;
        readonly DispatcherTimer restTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        readonly System.Diagnostics.Stopwatch restWatch = new System.Diagnostics.Stopwatch();
        bool restOpen;
        public bool RestOpen { get { return restOpen; } }
        public string RestStage { get; private set; } // "intro", "countdown" or "done"
        public bool IsFullScreen { get { return fullScreen; } }
        // The current theme's colours: the reader's paper and text, and the window worked out from them (ThemeColors.cs).
        ThemeColors colors;
        static string[] ThemeNames { get { return new[]{ L("日间","Day"),L("暖纸","Sepia"),L("夜间","Night") }; } }
        static readonly string[] chapterNumbers = { "一", "二", "三", "四" };

        public Reader(Preferences preferences) {
            pref = preferences;
            using (var s = typeof(Reader).Assembly.GetManifestResourceStream("Window.xaml")) Window = (Window)XamlReader.Load(s);
            using (var s = typeof(Reader).Assembly.GetManifestResourceStream("Logo.png")) {
                var logo = new BitmapImage(); logo.BeginInit(); logo.StreamSource = s; logo.CacheOption = BitmapCacheOption.OnLoad; logo.EndInit(); logo.Freeze();
                UI<Image>("AppLogo").Source = logo;
            }
            Window.Width = Math.Min(Window.Width, SystemParameters.WorkArea.Width);
            Window.Height = Math.Min(Window.Height, SystemParameters.WorkArea.Height);
            navOpen = Window.Width >= 840; settingsOpen = Window.Width >= 1050;
            pref.Theme = Clamp(pref.Theme,0,2); pref.Layout = Clamp(pref.Layout,0,2);
            pref.FontSize = Clamp(pref.FontSize,13,30);
            if (pref.Zoom < -2 || pref.Zoom > 0) pref.Zoom = Clamp(pref.Zoom,MinZoom,MaxZoom);
            if (!(pref.LineHeight >= 1.35 && pref.LineHeight <= 2.4)) pref.LineHeight = 1.85;
            if (!(pref.NavWidth >= NavMin && pref.NavWidth <= NavMax)) pref.NavWidth = 0;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            Timer=new ReadingTimer(pref,()=>DateTime.Now,()=>watch.Elapsed);
            Selection=new PageSelection(UI<StackPanel>("Pages"),UI<ScrollViewer>("Viewport"),()=>book,
                ()=>LivePages().Where(p=>p.Tag is int).SelectMany(Surfaces).ToList(),()=>Brush("Accent"));
            // Ctrl+C copies a selection that spans pages; the focused page box alone would only have its own part.
            CommandManager.AddPreviewCanExecuteHandler(Window,(s,e)=>{
                if(e.Command==ApplicationCommands.Copy && Selection.Active) { e.CanExecute=true; e.Handled=true; }
            });
            CommandManager.AddPreviewExecutedHandler(Window,(s,e)=>{
                if(e.Command==ApplicationCommands.Copy && Selection.Active) { CopySelection(); e.Handled=true; }
                else if(e.Command==ApplicationCommands.SelectAll) Selection.Clear();
            });
            RichView.Formula=MathElement.Create; Media.Formula=MathElement.Picture;
            // The title bar exists once the window has a handle.
            Window.SourceInitialized+=delegate { StyleTitleBar(); };
            ApplyLanguage(); ApplyPalette(); Wire(); OpenTab(Book.Sample(),true);
        }
        public T UI<T>(string name) where T : class { return (T)Window.FindName(name); }
        static string L(string zh,string en) { return Lang.L(zh,en); }
        public bool English { get { return Lang.English; } }
        string TypeLabel { get { return book.IsSample?L("示例读本","Sample"):book.Type; } }
        static string PageName(int n) { return L("第 "+(n+1)+" 页","Page "+(n+1)); }
        // Sets the interface text for the chosen language; Window.xaml picks it up through the T.* resources.
        void ApplyLanguage() {
            Lang.English=pref.Language=="en";
            foreach(var row in UiText.All) Window.Resources["T."+row[0]]=Lang.English?row[2]:row[1];
            UI<Button>("LangToggle").Content=Lang.English?"中":"EN";
        }
        public void SetLanguage(bool english) {
            pref.Language=english?"en":"zh";
            ApplyLanguage();
            // Text built in code is redrawn: options, status, contents, tabs, search and the rest reminder.
            UI<TextBlock>("BookMeta").Text=TypeLabel+"  ·  "+book.Count+L(" 页"," pages");
            ShowWordCount();
            UpdateView(); BuildNav(); StyleTabs(); SearchStatus(); ShowReadingTime(); FullScreenText();
            if(ConverterOpen) { ConverterOptions(); ShowSource(); RefreshChapters(false); }
            if(restOpen) {
                SetRestStage(RestStage);
                int minutes=Math.Max(1,(int)Math.Round(Timer.SinceBreak.TotalMinutes));
                UI<TextBlock>("RestMessage").Text=L("你已经连续阅读了 "+minutes+" 分钟。","You have been reading for "+minutes+" minutes.");
                UI<Button>("RestStart").Content=L("开始休息 "+RestSeconds+" 秒","Rest for "+RestSeconds+" s");
            }
            SaveSoon();
        }
        static int Clamp(int n,int min,int max) { return Math.Max(min,Math.Min(n,max)); }
        Brush Brush(string key) { return (Brush)Window.Resources[key]; }
        static Brush ColorBrush(string value) { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)); }
        static string Hex(string value) {
            string hex=(value??"").Trim();
            if(hex.StartsWith("#"))hex=hex.Substring(1);
            return hex.Length==6 && hex.All(Uri.IsHexDigit)?"#"+hex.ToUpperInvariant():null;
        }
        void SetColors(bool reset) {
            string paper=Hex(UI<TextBox>("PaperHex").Text), ink=Hex(UI<TextBox>("InkHex").Text);
            if(!reset && (paper==null || ink==null)) {
                UI<TextBlock>("ColorError").Visibility=Visibility.Visible;return;
            }
            pref.PaperColors[pref.Theme]=reset?null:paper;
            pref.TextColors[pref.Theme]=reset?null:ink;
            // The window's colours follow the paper, so redraw what a theme change redraws.
            ApplyPalette();Panels();BuildNav();UpdateView();
        }
        void ApplyPalette() {
            Array.Resize(ref pref.PaperColors,3);Array.Resize(ref pref.TextColors,3);
            // Bars, panels, borders, accent and interface text follow the paper; the page keeps the reader's colours.
            colors=ThemeColors.For(pref.Theme,pref.PaperColors[pref.Theme],pref.TextColors[pref.Theme]);
            for (int i = 0; i < ThemeColors.Keys.Length; ++i) Window.Resources[ThemeColors.Keys[i]] = ColorBrush(colors.Values[i]);
            Window.Resources["PageInk"]=ColorBrush(colors.PageInk);
            UI<TextBox>("PaperHex").Text=colors.Paper;UI<TextBox>("InkHex").Text=colors.PageInk;
            UI<TextBlock>("ColorError").Visibility=Visibility.Collapsed;
            StyleTitleBar();
        }
        // The window's title bar in the theme's colours, so it joins the top bar instead of standing out in white.
        // Windows 11 takes the exact colours; Windows 10 only switches between light and dark, so dark paper gets a dark bar.
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
        const int DarkMode=20, DarkModeOld=19, BorderColor=34, CaptionColor=35, CaptionText=36;
        static int ColorRef(string hex) { var c=(Color)ColorConverter.ConvertFromString(hex); return c.B<<16|c.G<<8|c.R; }
        public int[] TitleBarColors { get; private set; }
        void StyleTitleBar() {
            var hwnd=new System.Windows.Interop.WindowInteropHelper(Window).Handle;
            if(hwnd==IntPtr.Zero) return;
            int dark=colors.Dark?1:0, caption=ColorRef(colors.Surface), text=ColorRef(colors.Ink), border=ColorRef(colors.Line);
            // Older builds of Windows 10 know only the earlier number; unknown attributes are refused harmlessly.
            int mode=DwmSetWindowAttribute(hwnd,DarkMode,ref dark,4);
            if(mode!=0) mode=DwmSetWindowAttribute(hwnd,DarkModeOld,ref dark,4);
            int colour=DwmSetWindowAttribute(hwnd,CaptionColor,ref caption,4);
            DwmSetWindowAttribute(hwnd,CaptionText,ref text,4);
            DwmSetWindowAttribute(hwnd,BorderColor,ref border,4);
            // The colours asked for, and whether Windows took the dark mode (0) and the caption colour (0).
            TitleBarColors=new[]{caption,text,dark,mode,colour};
        }
        void Click(string name, Action action) { UI<Button>(name).Click += delegate { action(); }; }
        void Wire() {
            Click("ApplyColors",()=>SetColors(false));Click("ResetColors",()=>SetColors(true));
            foreach(string field in new[]{"PaperHex","InkHex"}) UI<TextBox>(field).KeyDown+=(s,e)=>{
                if(e.Key==Key.Enter){SetColors(false);e.Handled=true;}
            };
            Click("Open", PickFile); Click("Recent", RecentMenu); Click("SettingsToggle", () => SetPanel(false,!settingsOpen));
            Click("CloseSettings", () => SetPanel(false,false)); Click("NavToggle", () => SetPanel(true,!navOpen));
            var splitter=UI<Thumb>("NavSplitter");
            splitter.DragStarted += delegate { navDragStart=pref.NavWidth; };
            splitter.DragDelta += delegate { ResizeNav(Mouse.GetPosition(UI<Grid>("Body")).X); };
            splitter.DragCompleted += delegate { EndNavResize(); };
            Click("ContentsTab", () => { marks=false; BuildNav(); }); Click("MarksTab", () => { marks=true; BuildNav(); });
            Click("Back", () => Go(page-Step)); Click("Next", () => Go(page+Step)); Click("Mark", ToggleMark);
            Click("ZoomIn", () => ChangeZoom(10)); Click("ZoomOut", () => ChangeZoom(-10));
            Click("ZoomMenu", () => ZoomOptions("ZoomMenu")); Click("ZoomPercent", () => ZoomOptions("ZoomPercent"));
            Click("FullScreen", ToggleFullScreen); Click("FullScreenBar", ToggleFullScreen);
            WireConverter();
            Click("LangToggle", () => SetLanguage(!Lang.English));
            UI<Slider>("ZoomSlider").ValueChanged += (s,e) => {
                if (syncingSlider) return;
                int z = SliderToZoom(e.NewValue);
                if (z != pref.Zoom) SetZoom(z, true);
            };
            UI<Slider>("ZoomSlider").LostMouseCapture += delegate { QueueRender(); };
            Click("MoreFonts", FontMenu);
            Click("FontDown", () => { pref.FontSize=Clamp(pref.FontSize-1,13,30); UpdateView(); });
            Click("FontUp", () => { pref.FontSize=Clamp(pref.FontSize+1,13,30); UpdateView(); });
            var remember=UI<CheckBox>("Remember"); remember.IsChecked=pref.Remember;
            remember.Click += delegate {
                pref.Remember=remember.IsChecked==true;
                if (!pref.Remember) foreach (var h in pref.Recent) {h.Page=0; h.Offset=0;}
                else {record.Page=page;record.Offset=pageOffset;}
                SaveSoon();
            };
            var searchBox=UI<TextBox>("SearchBox");
            // Matches are listed once typing pauses. The page stays where it is until a result is chosen.
            searchBox.TextChanged += delegate { ShowResults(true); searchTimer.Stop(); searchTimer.Start(); };
            searchTimer.Tick += delegate { RunSearch(false); };
            searchBox.PreviewKeyDown += (s,e) => {
                if(e.Key==Key.Enter) {
                    if(searchTimer.IsEnabled || searchedQuery!=searchBox.Text || searchedBook!=book) RunSearch(false);
                    ShowResults(true); e.Handled=true;
                }
                else if(e.Key==Key.Down && results.Count>0) { FocusResults(); e.Handled=true; }
            };
            // Clicking back into the box shows the list again.
            searchBox.GotKeyboardFocus += delegate { ShowResults(true); };
            searchBox.PreviewMouseDown += delegate { ShowResults(true); };
            Click("SearchPrev", () => FindNext(-1)); Click("SearchNext", () => FindNext(1)); Click("SearchClose", CloseSearch);
            var resultList=UI<ListBox>("SearchResults");
            resultList.PreviewMouseLeftButtonUp += (s,e) => {
                var item=ResultItem(e.OriginalSource as DependencyObject);
                if(item!=null) ShowResult(resultList.ItemContainerGenerator.IndexFromContainer(item));
            };
            resultList.PreviewKeyDown += (s,e) => {
                if(e.Key==Key.Enter && resultList.SelectedIndex>=0) { ShowResult(resultList.SelectedIndex); e.Handled=true; }
                else if(e.Key==Key.Up && resultList.SelectedIndex<=0) { searchBox.Focus(); e.Handled=true; }
            };
            UI<ListBox>("Navigation").SelectionChanged += delegate {
                var selected=UI<ListBox>("Navigation").SelectedItem as NavItem;
                if (!updating && selected!=null) Go(selected.Page);
            };
            WheelByDistance(UI<ListBox>("Navigation")); WheelByDistance(resultList);
            UI<TextBox>("PageEntry").KeyDown += (s,e) => {
                if (e.Key == Key.Enter) {
                    int val; if (int.TryParse(UI<TextBox>("PageEntry").Text,out val)) Go(Clamp(val,1,book.Count)-1);
                    UI<TextBox>("PageEntry").Text=(page+1).ToString(); Keyboard.ClearFocus(); e.Handled=true;
                }
            };
            Window.PreviewKeyDown += Keys;
            Window.DragOver += (s,e) => { e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None; e.Handled=true; };
            Window.Drop += async (s,e) => { var paths=e.Data.GetData(DataFormats.FileDrop) as string[]; if(paths!=null) await Open(paths); };
            // The wheel scrolls the tab bar sideways.
            UI<ScrollViewer>("TabScroll").PreviewMouseWheel += (s,e) => {
                var v=(ScrollViewer)s; v.ScrollToHorizontalOffset(v.HorizontalOffset-e.Delta/120.0*60); e.Handled=true;
            };
            resizeTimer.Tick += delegate { resizeTimer.Stop(); Render(); };
            saveTimer.Tick += delegate { saveTimer.Stop(); Save(); };
            Window.SizeChanged += (s,e) => { if (e.WidthChanged) Panels(); QueueRender(); };
            UI<ScrollViewer>("Viewport").SizeChanged += delegate { QueueRender(); };
            var viewport=UI<ScrollViewer>("Viewport");
            // A tooltip closes when the mouse moves; scrolling moves the page under a still pointer instead, so it is closed here.
            viewport.ScrollChanged += (s,e) => {
                if(e.VerticalChange!=0 || e.HorizontalChange!=0) ClosePageTips();
                if(hCentre>=0 && (e.ExtentWidthChange!=0 || e.ViewportWidthChange!=0)) {
                    double c=hCentre; hCentre=-1;
                    if(viewport.ScrollableWidth>0) viewport.ScrollToHorizontalOffset(Math.Max(0,Math.Min(viewport.ScrollableWidth,c*viewport.ExtentWidth-viewport.ViewportWidth/2)));
                }
                if(strip!=null && e.VerticalChange!=0) strip.Scrolled();
            };
            viewport.PreviewMouseWheel += (s,e) => {
                if(Keyboard.Modifiers==ModifierKeys.Control) {
                    // Ctrl + wheel (and touchpad pinch) zooms in 10% steps, as in Word.
                    // Touchpads send small deltas, so accumulate them into whole notches.
                    zoomWheel+=e.Delta;
                    int notches=zoomWheel/120;
                    if(notches!=0) {zoomWheel-=notches*120; ChangeZoom(notches*10,true);}
                    e.Handled=true; return;
                }
                if(Keyboard.Modifiers==ModifierKeys.Shift) {
                    viewport.ScrollToHorizontalOffset(viewport.HorizontalOffset-e.Delta/120.0*48);
                    e.Handled=true; return;
                }
                if(Keyboard.Modifiers!=ModifierKeys.None || pref.Layout!=0)return;
                int lines=SystemParameters.WheelScrollLines;
                double step=lines<0?viewport.ViewportHeight*.9:lines*18;
                double origin=wheelTimer.IsEnabled?wheelTarget:viewport.VerticalOffset;
                wheelTarget=Math.Max(0,Math.Min(viewport.ScrollableHeight,origin-step*e.Delta/120.0));
                if(SystemParameters.ClientAreaAnimation)wheelTimer.Start();else viewport.ScrollToVerticalOffset(wheelTarget);
                e.Handled=true;
            };
            wheelTimer.Tick+=delegate {
                double remaining=wheelTarget-viewport.VerticalOffset;
                if(Math.Abs(remaining)<2){wheelTimer.Stop();viewport.ScrollToVerticalOffset(wheelTarget);}
                else viewport.ScrollToVerticalOffset(viewport.VerticalOffset+remaining*.35);
            };
            // Clicking the page puts the search results away, like any drop-down list.
            viewport.PreviewMouseDown+=delegate {wheelTimer.Stop(); ShowResults(false);};
            viewport.PreviewTouchDown+=delegate {wheelTimer.Stop(); ShowResults(false);};
            // Reading time runs only while a document is open and the window is in front.
            Window.Activated += delegate { UpdateTimer(); };
            Window.Deactivated += delegate { UpdateTimer(); };
            Window.StateChanged += delegate { UpdateTimer(); };
            Click("RestStart", StartRest); Click("RestLater", SnoozeRest);
            Click("RestClose", () => CloseRest(true)); Click("RestDone", () => CloseRest(true));
            restTimer.Tick += delegate { TickRest(); };
            var countCheck=UI<CheckBox>("CountTime"); countCheck.IsChecked=pref.CountTime;
            countCheck.Click += delegate { Timer.Flush(); pref.CountTime=countCheck.IsChecked==true; ShowReadingTime(); SaveSoon(); };
            var restCheck=UI<CheckBox>("RestReminder"); restCheck.IsChecked=pref.RestReminder;
            restCheck.Click += delegate { pref.RestReminder=restCheck.IsChecked==true; SaveSoon(); };
            clockTimer.Tick += delegate {
                Timer.Flush(); ShowReadingTime();
                if(pref.RestReminder && !restOpen && Timer.Running && Timer.SinceBreak>=RestEvery) ShowRest();
                // Save every half minute of reading so a crash loses little.
                if(Timer.Running && ++unsavedSeconds>=30) { unsavedSeconds=0; SaveSoon(); }
            };
            clockTimer.Start();
            Window.Closed += delegate { Timer.Update(false); clockTimer.Stop(); restTimer.Stop(); wheelTimer.Stop();saveTimer.Stop(); resizeTimer.Stop(); ++renderVersion; Save(); };
        }
        void Keys(object sender, KeyEventArgs e) {
            wheelTimer.Stop();
            bool control = Keyboard.Modifiers == ModifierKeys.Control;
            var input=Keyboard.FocusedElement as TextBox;
            bool controlShift = Keyboard.Modifiers == (ModifierKeys.Control|ModifierKeys.Shift);
            // The converter keeps the keys for its own boxes and lists; Esc closes it and Ctrl+O chooses the book to convert.
            if (ConverterOpen) {
                if (e.Key==Key.Escape) { CloseConverter(); e.Handled=true; }
                else if (control && e.Key==Key.O) { PickSource(); e.Handled=true; }
                return;
            }
            // Copying a selection made across pages, or on a PDF page, which has no text box to take Ctrl+C.
            bool editing=input!=null && !input.IsReadOnly;
            if (control && e.Key==Key.C && Selection.Active && !editing) { CopySelection(); e.Handled=true; return; }
            if (control && e.Key==Key.A && Keyboard.FocusedElement is PdfTextLayer) { SelectPdfPage((PdfTextLayer)Keyboard.FocusedElement); e.Handled=true; return; }
            if ((control || controlShift) && e.Key==Key.Tab) NextTab(controlShift?-1:1);
            else if (control && (e.Key==Key.W || e.Key==Key.F4)) CloseTab(TabIndex);
            else if (control && e.Key==Key.F) OpenSearch();
            else if (e.Key==Key.F3 && (Keyboard.Modifiers & ~ModifierKeys.Shift)==ModifierKeys.None) {
                if(SearchOpen) FindNext(Keyboard.Modifiers==ModifierKeys.Shift?-1:1); else OpenSearch();
            }
            // Esc closes the rest reminder, then the search bar, before it leaves full screen or closes settings.
            else if (e.Key==Key.Escape && restOpen) CloseRest(true);
            else if (e.Key==Key.Escape && SearchOpen) CloseSearch();
            else if (control && e.Key==Key.O) PickFile();
            // Editable boxes (search, page number, colors) keep Ctrl+V for pasting text.
            else if (control && e.Key==Key.V && !(input!=null && !input.IsReadOnly)) { OpenPasted(); }
            else if(control && e.Key==Key.D) ToggleMark();
            else if(control && (e.Key==Key.Add || e.Key==Key.OemPlus)) ChangeZoom(10);
            else if(control && (e.Key==Key.Subtract || e.Key==Key.OemMinus)) ChangeZoom(-10);
            else if(control && (e.Key==Key.D0 || e.Key==Key.NumPad0)) SetZoom(0);
            else if(e.Key==Key.F11) ToggleFullScreen();
            else if(e.Key==Key.Escape && fullScreen) ToggleFullScreen();
            // Editable boxes (page number, colors) keep their keys; read-only page text does not.
            else if (input!=null && !input.IsReadOnly) return;
            // Arrow keys, Home and End move through the search results while the list has the cursor.
            else if (UI<ListBox>("SearchResults").IsKeyboardFocusWithin) return;
            else if(pref.Layout==0 && (e.Key==Key.PageDown || e.Key==Key.PageUp || e.Key==Key.Down || e.Key==Key.Up)) {
                var v=UI<ScrollViewer>("Viewport");
                double distance=(e.Key==Key.PageDown || e.Key==Key.PageUp)?v.ViewportHeight*.9:48;
                v.ScrollToVerticalOffset(v.VerticalOffset+((e.Key==Key.Down || e.Key==Key.PageDown)?distance:-distance));
            }
            else if (e.Key==Key.Right || e.Key==Key.PageDown) Go(page+Step);
            else if (e.Key==Key.Left || e.Key==Key.PageUp) Go(page-Step);
            else if (e.Key==Key.Home) Go(0);
            else if (e.Key==Key.End) Go(book.Count-1);
            else if (e.Key==Key.Escape && settingsOpen) SetPanel(false,false);
            else return;
            e.Handled=true;
        }
        // WPF scrolls a list by a fixed amount per wheel event whatever its size, so a touchpad's many
        // small events race through the contents. Scroll in proportion to the wheel distance instead.
        static void WheelByDistance(ListBox list) {
            list.PreviewMouseWheel += (s,e) => {
                var scroller=list.Template.FindName("ScrollViewer",list) as ScrollViewer ?? Child<ScrollViewer>(list);
                if(scroller==null || Keyboard.Modifiers!=ModifierKeys.None) return;
                int lines=SystemParameters.WheelScrollLines;
                double step=lines<0?scroller.ViewportHeight*.9:lines*NavWheelLine;
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset-step*e.Delta/120.0);
                e.Handled=true;
            };
        }
        void SetPanel(bool nav, bool open) {
            if(nav) navOpen=open; else settingsOpen=open;
            if(open && (Window.ActualWidth>0?Window.ActualWidth:Window.Width) < 1000) { if(nav) settingsOpen=false; else navOpen=false; }
            Panels(); QueueRender();
        }
        double WindowWidth { get { return Window.ActualWidth>0?Window.ActualWidth:Window.Width; } }
        // Widest the navigation may grow while leaving room to read.
        double NavLimit(double w) { return Math.Max(NavMin,Math.Min(NavMax,w-(settingsOpen?(w<860?207:232):0)-360)); }
        public double NavWidth { get { return navOpen?UI<ColumnDefinition>("NavColumn").Width.Value:0; } }
        // Called while dragging the navigation edge; width is the pointer's distance from the window's left edge.
        public void ResizeNav(double width) {
            if(width<NavHide) {
                if(navOpen) {navOpen=false; Panels();}
                return;
            }
            pref.NavWidth=Math.Max(NavMin,Math.Min(NavLimit(WindowWidth),width));
            if(navOpen) Panels(); else SetPanel(true,true);
        }
        public void EndNavResize() {
            // Dragged closed: keep the earlier width for when the panel is shown again.
            if(!navOpen) pref.NavWidth=navDragStart;
            QueueRender(); SaveSoon();
        }
        void Panels() {
            double w=WindowWidth;
            if(w<1000 && settingsOpen && navOpen) navOpen=false;
            bool left=navOpen, right=settingsOpen;
            double navWidth=Math.Min(NavLimit(w),pref.NavWidth>0?pref.NavWidth:(w<860?180:219));
            UI<ColumnDefinition>("NavColumn").Width=new GridLength(left?navWidth:0);
            UI<ColumnDefinition>("SettingsColumn").Width=new GridLength(right?(w<860?207:232):0);
            UI<Thumb>("NavSplitter").Visibility=fullScreen?Visibility.Collapsed:Visibility.Visible;
            UI<Border>("Nav").Visibility=left?Visibility.Visible:Visibility.Collapsed;
            UI<Border>("Settings").Visibility=right?Visibility.Visible:Visibility.Collapsed;
            UI<Button>("SettingsToggle").Background=right?Brush("Well"):Brushes.Transparent;
        }
        public void ToggleFullScreen() {
            wheelTimer.Stop();
            fullScreen=!fullScreen;
            if(fullScreen) {
                restoreState=Window.WindowState; restoreNav=navOpen; restoreSettings=settingsOpen;
                navOpen=false; settingsOpen=false;
                Window.WindowStyle=WindowStyle.None; Window.ResizeMode=ResizeMode.NoResize;
                // Re-maximizing after the style change makes the window cover the taskbar.
                if(Window.WindowState==WindowState.Maximized) Window.WindowState=WindowState.Normal;
                Window.WindowState=WindowState.Maximized;
            } else {
                Window.WindowStyle=WindowStyle.SingleBorderWindow; Window.ResizeMode=ResizeMode.CanResize;
                Window.WindowState=restoreState==WindowState.Minimized?WindowState.Normal:restoreState;
                navOpen=restoreNav; settingsOpen=restoreSettings;
            }
            var chrome=fullScreen?Visibility.Collapsed:Visibility.Visible;
            UI<RowDefinition>("HeaderRow").Height=new GridLength(fullScreen?0:60);
            UI<RowDefinition>("StatusRow").Height=new GridLength(fullScreen?0:31);
            UI<Border>("TopBar").Visibility=chrome; UI<Border>("StatusBar").Visibility=chrome;
            UI<TextBlock>("FullScreenIcon").Text=fullScreen?"\uE73F":"\uE740";
            FullScreenText();
            Panels(); QueueRender();
        }
        void FullScreenText() {
            UI<Button>("FullScreenBar").ToolTip=fullScreen?L("退出全屏 (Esc / F11)","Leave full screen (Esc / F11)"):L("全屏阅读 (F11)","Full screen (F11)");
            AutomationProperties.SetName(UI<Button>("FullScreenBar"),fullScreen?L("退出全屏","Leave full screen"):L("全屏阅读","Full screen"));
        }
        void SaveSoon() { saveTimer.Stop(); saveTimer.Start(); }
        void Save() {
            try { pref.Save(); } catch (Exception ex) { UI<TextBlock>("Status").Text=L("阅读记录保存失败 · ","Could not save reading progress · ")+ex.Message; }
        }
        int Step { get { return pref.Layout==2?2:1; } }
        // The open dialog starts in the folder of the document being read, or the last one opened.
        public string DialogFolder { get {
            var paths=new[]{book==null?null:book.Key}.Concat(pref.Recent.Select(h=>h.Path));
            foreach(string p in paths) {
                if(p==null || p.StartsWith("@")) continue;
                try { string folder=Path.GetDirectoryName(p); if(Directory.Exists(folder)) return folder; } catch(Exception) {}
            }
            return null;
        } }
        void PickFile() {
            var d=new OpenFileDialog { Title=L("打开文档","Open documents"), Filter=L("阅读文档","Documents")+"|"+Formats.Patterns(false)
                +"|PDF|*.pdf|"+L("电子书","E-books")+" (EPUB, MOBI, FB2)|*.epub;*.mobi;*.azw;*.azw3;*.prc;*.fb2"
                +"|"+L("文档","Documents")+" (Word, ODT, RTF)|*.docx;*.docm;*.dotx;*.odt;*.rtf"
                +"|Markdown / LaTeX / HTML|*.md;*.markdown;*.mdown;*.mkd;*.mkdn;*.tex;*.latex;*.ltx;*.html;*.htm;*.xhtml"
                +"|"+L("文本","Text")+" (*.txt)|*.txt|"+L("所有支持的文件（含代码）","All supported, with code")+"|"+Formats.Patterns(true) };
            d.Multiselect=true; d.InitialDirectory=DialogFolder;
            if(d.ShowDialog(Window)==true) OpenFromUi(d.FileNames);
        }
        // Ctrl+V outside a text box: opens files copied in Explorer, or file paths copied as text
        // (one per line, with or without quotes, as Explorer's "Copy as path" gives them).
        public async Task<bool> PasteOpen() {
            var paths=new List<string>();
            try {
                if(Clipboard.ContainsFileDropList()) paths.AddRange(Clipboard.GetFileDropList().Cast<string>());
                else if(Clipboard.ContainsText())
                    paths.AddRange(Clipboard.GetText().Split('\r','\n').Select(s=>s.Trim().Trim('"').Trim()).Where(s=>s.Length>0 && s.Length<260));
            } catch(Exception) { return false; }
            paths=paths.Where(p=>{ try { return File.Exists(p); } catch(Exception) { return false; } }).ToList();
            if(paths.Count==0) return false;
            await Open(paths); return true;
        }
        async void OpenFromUi(params string[] paths) { await Open(paths); }
        async void OpenPasted() { await PasteOpen(); }
        // Opens each file in its own tab, in order. The last one that opens is shown.
        public async Task Open(IEnumerable<string> paths) {
            foreach(string path in paths.ToList()) await Load(path);
        }
        // Opens a document in a new tab, or switches to its tab when it is already open.
        public async Task<bool> Load(string path) {
            string key;
            try { key=Path.GetFullPath(path); } catch(Exception) { key=path; }
            var open=tabs.FirstOrDefault(t=>String.Equals(t.Book.Key,key,StringComparison.OrdinalIgnoreCase));
            if(open!=null) { ++openVersion; Activate(open); return true; }
            int request=++openVersion;
            UI<TextBlock>("Status").Text=L("正在打开 ","Opening ")+Path.GetFileName(path)+"…";
            try {
                var next=await Book.Open(path);
                // A file dropped while this one was loading is shown instead; this one still gets its tab.
                OpenTab(next,request==openVersion);
                if(request!=openVersion) UpdateStatus();
                return true;
            } catch(Exception ex) {
                UpdateStatus();
                string reason=ex is FileNotFoundException?L("文件已移动或删除，请重新选择。","The file has been moved or deleted. Please choose it again."):ex.Message;
                MessageBox.Show(Window,Path.GetFileName(path)+"\n\n"+reason,L("无法打开文档","Cannot open the document"),MessageBoxButton.OK,MessageBoxImage.Information); return false;
            }
        }
        // Reopens saved tabs in order without drawing each one, then shows the one read most recently.
        // Files that fail to open are skipped quietly.
        public async Task Restore(IList<string> paths) {
            int request=++openVersion;
            foreach(string path in paths) {
                try { var next=await Book.Open(path); OpenTab(next,false); } catch(Exception) {}
                if(request!=openVersion) return;
            }
            var recent=pref.Recent.Select(h=>h.Path).ToList();
            var show=tabs.Where(t=>!t.Book.IsSample).OrderBy(t=>{int i=recent.FindIndex(p=>String.Equals(p,t.Book.Key,StringComparison.OrdinalIgnoreCase));return i<0?int.MaxValue:i;}).FirstOrDefault();
            if(show!=null) Activate(show);
        }
        void OpenTab(Book next,bool show) {
            // The same file may have finished loading twice; keep one tab.
            var open=tabs.FirstOrDefault(t=>String.Equals(t.Book.Key,next.Key,StringComparison.OrdinalIgnoreCase));
            if(open==null) {
                // The sample book is a welcome page: the first real document takes its place.
                if(!next.IsSample && tabs.Count==1 && tabs[0].Book.IsSample) RemoveTab(tabs[0]);
                open=new DocTab {Book=next};
                open.Header=TabHeader(open);
                tabs.Add(open); UI<StackPanel>("Tabs").Children.Add(open.Header);
                SaveTabs();
            }
            if(show || tab==null) Activate(open); else StyleTabs();
        }
        void Activate(DocTab next) {
            if(tab!=null && tabs.Contains(tab)) { tab.Page=page; tab.Offset=pageOffset; }
            tab=next;
            SetBook(next.Book);
            StyleTabs();
            next.Header.BringIntoView();
        }
        public void ActivateTab(int index) { if(index>=0 && index<tabs.Count) { ++openVersion; Activate(tabs[index]); } }
        public void NextTab(int direction) {
            if(tabs.Count>1) ActivateTab((TabIndex+direction+tabs.Count)%tabs.Count);
        }
        // Closes a tab and shows its right-hand neighbour (or the left one at the end). Closing the last tab shows the sample book.
        public void CloseTab(int index) {
            if(index<0 || index>=tabs.Count) return;
            var closing=tabs[index];
            if(tabs.Count==1) { if(closing.Book.IsSample) return; RemoveTab(closing); tab=null; OpenTab(Book.Sample(),true); return; }
            RemoveTab(closing);
            if(closing==tab) { tab=null; Activate(tabs[Math.Min(index,tabs.Count-1)]); } else StyleTabs();
        }
        void RemoveTab(DocTab t) {
            tabs.Remove(t); UI<StackPanel>("Tabs").Children.Remove(t.Header); SaveTabs();
            RichView.ForgetPictures();
        }
        void SaveTabs() {
            pref.Tabs=tabs.Where(t=>!t.Book.IsSample).Select(t=>t.Book.Key).ToList(); SaveSoon();
        }
        Border TabHeader(DocTab t) {
            var title=new TextBlock {Text=t.Book.Title,MaxWidth=180,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
            var close=new Button {Padding=new Thickness(3),Margin=new Thickness(6,0,-4,0),ToolTip=L("关闭 (Ctrl+W)","Close (Ctrl+W)"),Focusable=false,
                Content=new TextBlock {Text="\uE711",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=9}};
            AutomationProperties.SetName(close,L("关闭 ","Close ")+t.Book.Title);
            close.Click+=delegate { CloseTab(tabs.IndexOf(t)); };
            var row=new DockPanel(); DockPanel.SetDock(close,Dock.Right);
            row.Children.Add(close); row.Children.Add(title);
            var header=new Border {Child=row,Padding=new Thickness(11,5,9,5),Margin=new Thickness(0,0,4,0),CornerRadius=new CornerRadius(5),
                BorderThickness=new Thickness(1),Cursor=Cursors.Hand,ToolTip=t.Book.IsSample?t.Book.Title:t.Book.Key};
            AutomationProperties.SetName(header,t.Book.Title);
            header.MouseLeftButtonUp+=(s,e)=>{ if(t!=tab && tabs.Contains(t)) ActivateTab(tabs.IndexOf(t)); };
            // Middle click closes, as in browsers and IDEs.
            header.MouseDown+=(s,e)=>{ if(e.ChangedButton==MouseButton.Middle) { CloseTab(tabs.IndexOf(t)); e.Handled=true; } };
            header.MouseEnter+=delegate { StyleTabs(); }; header.MouseLeave+=delegate { StyleTabs(); };
            return header;
        }
        // Colours follow the theme through resource references.
        void StyleTabs() {
            foreach(var t in tabs) {
                bool active=t==tab;
                var h=t.Header; var row=(DockPanel)h.Child;
                h.SetResourceReference(Border.BackgroundProperty,active?"Tint":h.IsMouseOver?"Well":"Surface");
                h.SetResourceReference(Border.BorderBrushProperty,active?"Accent":"Surface");
                row.Children.OfType<TextBlock>().First().SetResourceReference(TextBlock.ForegroundProperty,active?"Accent":"Ink");
                var close=row.Children.OfType<Button>().First();
                close.Opacity=active||h.IsMouseOver?1:.45; close.ToolTip=L("关闭 (Ctrl+W)","Close (Ctrl+W)");
                AutomationProperties.SetName(close,L("关闭 ","Close ")+t.Book.Title);
            }
        }
        void SetBook(Book nextBook) {
            wheelTimer.Stop();strip=null; book=nextBook;
            record=pref.Recent.FirstOrDefault(h=>String.Equals(h.Path,book.Key,StringComparison.OrdinalIgnoreCase));
            if(record!=null) pref.Recent.Remove(record); else record=new History { Path=book.Key };
            record.Title=book.Title; pref.Recent.Insert(0,record);
            if(tab!=null && tab.Book==book && tab.Page>=0) { page=Clamp(tab.Page,0,book.Count-1); pageOffset=tab.Offset; }
            else { page=pref.Remember?Clamp(record.Page,0,book.Count-1):0; pageOffset=pref.Remember?record.Offset:0; }
            marks=false;
            record.Marks.RemoveAll(n=>n<0 || n>=book.Count);
            Window.Title=book.Title+" · WRead";
            UI<TextBlock>("SideTitle").Text=book.Title;
            UI<TextBlock>("BookMeta").Text=TypeLabel+"  ·  "+book.Count+L(" 页"," pages");
            ShowWordCount();
            var cover=UI<Border>("Cover");
            cover.Child=book.IsSample?(UIElement)new Botany(true):new TextBlock { Text=book.Type, Foreground=Brushes.White,FontFamily=new FontFamily("Georgia"),FontSize=12,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center };
            if(pref.Layout!=0)UI<ScrollViewer>("Viewport").ScrollToTop();
            hits=new List<SearchHit>(); hitIndex=-1; searchedBook=null; SetResults(new List<SearchResult>());
            Selection.Clear();
            UpdateTimer();
            Panels(); BuildNav(); UpdateView();
            // List the matches in the new book, but stay at the restored reading position.
            if(SearchOpen) RunSearch(false);
        }
        // The sample book is not counted: only the user's own documents are.
        // Time in the converter is not reading time.
        public bool ShouldCountTime { get { return book!=null && !book.IsSample && !restOpen && !ConverterOpen && Window.IsActive && Window.WindowState!=WindowState.Minimized; } }
        public void ShowRest() {
            if(restOpen) return;
            restOpen=true; UpdateTimer();
            int minutes=Math.Max(1,(int)Math.Round(Timer.SinceBreak.TotalMinutes));
            UI<TextBlock>("RestMessage").Text=L("你已经连续阅读了 "+minutes+" 分钟。","You have been reading for "+minutes+" minutes.");
            UI<Button>("RestStart").Content=L("开始休息 "+RestSeconds+" 秒","Rest for "+RestSeconds+" s");
            SetRestStage("intro");
            var overlay=UI<Grid>("RestOverlay");
            overlay.Visibility=Visibility.Visible;
            // Fade in, grow the card slightly, and blur the page behind it.
            var ease=new CubicEase {EasingMode=EasingMode.EaseOut};
            overlay.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(220)));
            var scale=UI<ScaleTransform>("RestScale");
            foreach(var p in new[]{ScaleTransform.ScaleXProperty,ScaleTransform.ScaleYProperty})
                scale.BeginAnimation(p,new DoubleAnimation(.94,1,TimeSpan.FromMilliseconds(320)) {EasingFunction=ease});
            var blur=new BlurEffect {Radius=0,KernelType=KernelType.Gaussian};
            UI<ScrollViewer>("Viewport").Effect=blur;
            blur.BeginAnimation(BlurEffect.RadiusProperty,new DoubleAnimation(0,7,TimeSpan.FromMilliseconds(320)) {EasingFunction=ease});
            UI<Button>("RestStart").Focus();
        }
        void SetRestStage(string stage) {
            RestStage=stage;
            UI<StackPanel>("RestIntro").Visibility=stage=="intro"?Visibility.Visible:Visibility.Collapsed;
            UI<StackPanel>("RestCountdown").Visibility=stage=="intro"?Visibility.Collapsed:Visibility.Visible;
            bool done=stage=="done";
            UI<TextBlock>("RestTitle").Text=done?L("休息好了","All rested"):L("看向远处","Look into the distance");
            UI<TextBlock>("RestHint").Text=done?L("眼睛放松了，继续阅读吧。","Your eyes have had a break. Back to reading."):L("放松肩膀，慢慢眨眨眼。","Relax your shoulders and blink slowly.");
            UI<Button>("RestDone").Content=done?L("继续阅读","Keep reading"):L("跳过","Skip");
            if(done) {
                UI<Button>("RestDone").SetResourceReference(Control.BackgroundProperty,"Accent");
                UI<Button>("RestDone").SetResourceReference(Control.ForegroundProperty,"Surface");
            } else {
                UI<Button>("RestDone").Background=Brushes.Transparent;
                UI<Button>("RestDone").SetResourceReference(Control.ForegroundProperty,"Ink");
            }
            UI<TextBlock>("RestUnit").Visibility=done?Visibility.Collapsed:Visibility.Visible;
            UI<System.Windows.Shapes.Path>("RestCheck").Visibility=done?Visibility.Visible:Visibility.Collapsed;
        }
        public void StartRest() {
            SetRestStage("countdown");
            restWatch.Restart(); restTimer.Start(); TickRest();
            UI<Button>("RestDone").Focus();
        }
        void TickRest() {
            double left=RestSeconds-restWatch.Elapsed.TotalSeconds;
            if(left<=0) {
                restTimer.Stop(); Timer.SinceBreak=TimeSpan.Zero;
                SetRestStage("done");
                UI<TextBlock>("RestCount").Text=""; DrawRestArc(1);
                UI<Button>("RestDone").Focus();
                return;
            }
            UI<TextBlock>("RestCount").Text=((int)Math.Ceiling(left)).ToString();
            DrawRestArc(left/RestSeconds);
        }
        // The ring empties clockwise from the top as the rest runs down.
        void DrawRestArc(double fraction) {
            // Matches the track: a 5 px stroke drawn inside a 126 px circle centred in the 132 px box.
            const double c=66,r=60.5;
            var path=UI<System.Windows.Shapes.Path>("RestArc");
            if(fraction>=.9999) { path.Data=new EllipseGeometry(new Point(c,c),r,r); return; }
            double angle=2*Math.PI*fraction;
            var start=new Point(c,c-r);
            var end=new Point(c+r*Math.Sin(angle),c-r*Math.Cos(angle));
            var figure=new PathFigure {StartPoint=start};
            figure.Segments.Add(new ArcSegment(end,new Size(r,r),0,fraction>.5,SweepDirection.Clockwise,true));
            var g=new PathGeometry(); g.Figures.Add(figure); path.Data=g;
        }
        public void SnoozeRest() {
            Timer.SinceBreak=RestEvery-RestSnooze;
            CloseRest(false);
        }
        // Closing the reminder counts as having rested, so it does not return for another half hour.
        public void CloseRest(bool rested) {
            if(!restOpen) return;
            restTimer.Stop();
            if(rested) Timer.SinceBreak=TimeSpan.Zero;
            restOpen=false; UpdateTimer();
            var overlay=UI<Grid>("RestOverlay");
            var fade=new DoubleAnimation(0,TimeSpan.FromMilliseconds(160));
            fade.Completed+=delegate {
                if(restOpen) return;
                overlay.Visibility=Visibility.Collapsed;
                UI<ScrollViewer>("Viewport").Effect=null;
            };
            overlay.BeginAnimation(UIElement.OpacityProperty,fade);
            var blur=UI<ScrollViewer>("Viewport").Effect as BlurEffect;
            if(blur!=null) blur.BeginAnimation(BlurEffect.RadiusProperty,new DoubleAnimation(0,TimeSpan.FromMilliseconds(160)));
        }
        void UpdateTimer() { Timer.Update(ShouldCountTime); ShowReadingTime(); }
        void ShowReadingTime() {
            var shown=pref.CountTime?Visibility.Visible:Visibility.Collapsed;
            UI<TextBlock>("ReadingTime").Visibility=shown; UI<Border>("ReadingTimeRule").Visibility=shown;
            if(pref.CountTime) UI<TextBlock>("ReadingTime").Text=L("今日阅读  ","Today  ")+ReadingTimer.Format(Timer.Today);
        }
        public bool SearchOpen { get { return UI<Border>("SearchBar").Visibility==Visibility.Visible; } }
        public void OpenSearch() {
            UI<Border>("SearchBar").Visibility=Visibility.Visible;
            var box=UI<TextBox>("SearchBox");
            // Selected page text becomes the search term, as in Word and browsers.
            string chosen=null;
            var selected=Keyboard.FocusedElement as TextBox;
            var rich=Keyboard.FocusedElement as RichPage;
            if(Selection.Active) chosen=Selection.Text;
            else if(selected!=null && selected.IsReadOnly) chosen=selected.SelectedText;
            else if(rich!=null) chosen=rich.Selection.Text;
            if(chosen!=null && chosen.Trim().Length>0 && chosen.Length<=100 && chosen.IndexOf('\n')<0) box.Text=chosen.Trim();
            box.Focus(); box.SelectAll();
            if(searchedQuery!=box.Text || searchedBook!=book) RunSearch(false);
            ShowResults(true);
        }
        public void CloseSearch() {
            searchTimer.Stop(); ++searchVersion;
            hits=new List<SearchHit>(); hitIndex=-1; searchedQuery=null; searchedBook=null;
            SetResults(new List<SearchResult>());
            MarkPages();
            UI<Border>("SearchBar").Visibility=Visibility.Collapsed;
            Keyboard.ClearFocus();
        }
        // Finds the matches and lists them; jump also moves to the first one from the reading position (F3 before the list was ready).
        async void RunSearch(bool jump) {
            searchTimer.Stop();
            string query=UI<TextBox>("SearchBox").Text;
            var current=book;
            int version=++searchVersion;
            // The old list stays up while searching, so it does not flicker between keystrokes.
            hits=new List<SearchHit>(); hitIndex=-1; searchedQuery=query; searchedBook=current;
            MarkPages();
            var rows=new List<SearchResult>();
            if(query.Length>0) {
                UI<TextBlock>("SearchCount").Text=L("搜索中…","Searching…");
                // A PDF's text is read in the background after it opens; wait for all of it.
                if(current.Pdf!=null && !current.PdfTextRead.IsCompleted) {
                    UI<TextBlock>("SearchCount").Text=L("正在读取 PDF 文字…","Reading the PDF's text…");
                    await current.PdfTextRead;
                    if(version!=searchVersion) return;
                }
                var done=await Task.Run(()=>{ var found=current.Find(query,MaxHits); return Tuple.Create(found,current.Results(found,query.Length)); });
                if(version!=searchVersion) return;
                hits=done.Item1; rows=done.Item2;
            }
            SetResults(rows);
            SearchStatus();
            if(jump) FindNext(1); else MarkPages();
        }
        void SetResults(List<SearchResult> rows) {
            results=rows;
            var list=UI<ListBox>("SearchResults");
            list.ItemsSource=rows;
            var scroller=Child<ScrollViewer>(list);
            if(scroller!=null) scroller.ScrollToTop();
            ShowResults(resultsOpen);
        }
        // The list shows while it is wanted and has results; reopening it selects the match last shown.
        void ShowResults(bool open) {
            resultsOpen=open;
            var list=UI<ListBox>("SearchResults");
            bool show=open && SearchOpen && results.Count>0;
            list.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            if(!show) return;
            list.SelectedIndex=hitIndex<results.Count?hitIndex:-1;
            if(list.SelectedItem!=null) list.ScrollIntoView(list.SelectedItem);
        }
        public bool ResultsShown { get { return UI<ListBox>("SearchResults").Visibility==Visibility.Visible; } }
        public IList<SearchResult> Results { get { return results; } }
        // Moves the cursor from the search box into the list, at the match last shown or the first one.
        void FocusResults() {
            ShowResults(true);
            var list=UI<ListBox>("SearchResults");
            int i=Math.Max(0,list.SelectedIndex);
            list.SelectedIndex=i; list.ScrollIntoView(results[i]); list.UpdateLayout();
            var item=list.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
            if(item!=null) item.Focus();
        }
        static ListBoxItem ResultItem(DependencyObject d) {
            while(d!=null && !(d is ListBoxItem)) d=d is Visual?VisualTreeHelper.GetParent(d):LogicalTreeHelper.GetParent(d);
            return d as ListBoxItem;
        }
        // Moves to the next or previous match. The first move starts from the current reading position.
        public void FindNext(int direction) {
            if(searchedQuery!=UI<TextBox>("SearchBox").Text || searchedBook!=book) { RunSearch(true); return; }
            if(hits.Count==0) return;
            int next;
            if(hitIndex>=0) next=(hitIndex+direction+hits.Count)%hits.Count;
            else if(direction>0) { next=hits.FindIndex(h=>h.Page>=page); if(next<0) next=0; }
            else { next=hits.FindLastIndex(h=>h.Page<page); if(next<0) next=hits.Count-1; }
            ShowResult(next);
        }
        // Goes to match number index (a result clicked in the list, or the next one) and puts the list away.
        public void ShowResult(int index) {
            if(index<0 || index>=hits.Count) return;
            hitIndex=index;
            if(UI<ListBox>("SearchResults").IsKeyboardFocusWithin) Keyboard.ClearFocus();
            ShowResults(false); SearchStatus();
            var hit=hits[hitIndex];
            // Pages already on screen stay put; otherwise turn to the match's page.
            if(PageElement(hit.Page)==null || (pref.Layout!=0 && (hit.Page<page || hit.Page>=page+Step))) Go(hit.Page);
            Highlight(true);
        }
        void SearchStatus() {
            string query=UI<TextBox>("SearchBox").Text;
            // A scanned PDF has only pictures of its pages, so nothing to find.
            bool noText=book.Pdf!=null && book.PdfTextRead.IsCompleted && !book.PdfHasText;
            UI<TextBlock>("SearchCount").Text=query.Length==0?"":hits.Count==0 && noText?L("此 PDF 没有文字（可能是扫描件）","This PDF has no text (scanned?)"):hits.Count==0?L("无结果","No results")
                :(hitIndex<0?"":(hitIndex+1)+" / ")+hits.Count+(hits.Count>=MaxHits?"+":"")+(hitIndex<0?L(" 个结果"," results"):"");
            UI<Button>("SearchPrev").IsEnabled=UI<Button>("SearchNext").IsEnabled=hits.Count>0;
        }
        IEnumerable<FrameworkElement> LivePages() {
            return (strip!=null?strip.Children:UI<StackPanel>("Pages").Children).OfType<FrameworkElement>();
        }
        FrameworkElement PageElement(int n) {
            if(strip!=null) return strip.Live(n);
            return LivePages().FirstOrDefault(p=>p.Tag is int && (int)p.Tag==n);
        }
        // The title and body text boxes of a page on screen.
        static IEnumerable<TextBox> PageTexts(FrameworkElement page) {
            var paper=page as Border;
            var content=paper==null?null:paper.Child as StackPanel;
            return content==null?Enumerable.Empty<TextBox>():content.Children.OfType<TextBox>().Where(t=>t.Tag is string);
        }
        TextBox PageText(int n,bool heading) {
            return PageTexts(PageElement(n)).FirstOrDefault(t=>(string)t.Tag==(heading?"heading":"body"));
        }
        // Everything on a page that holds its text, for selecting across pages: text boxes, a formatted body, or a PDF page's text layer.
        static IEnumerable<FrameworkElement> Surfaces(FrameworkElement page) {
            var paper=page as Border;
            if(paper==null) return Enumerable.Empty<FrameworkElement>();
            var content=paper.Child as StackPanel;
            if(content!=null) return content.Children.OfType<FrameworkElement>().Where(t=>(t is TextBox && t.Tag is string) || t is RichPage);
            var grid=paper.Child as Grid;
            return grid==null?Enumerable.Empty<FrameworkElement>():grid.Children.OfType<PdfTextLayer>().Cast<FrameworkElement>();
        }
        static PdfTextLayer PdfBody(FrameworkElement page) {
            var paper=page as Border;
            var grid=paper==null?null:paper.Child as Grid;
            return grid==null?null:grid.Children.OfType<PdfTextLayer>().FirstOrDefault();
        }
        // Search matches on a PDF page; the current one is darker.
        void MarkPdf(PdfTextLayer layer,int n) {
            var starts=new List<int>(); int current=-1;
            if(searchedBook==book && searchedQuery!=null) {
                int lo=0,hi=hits.Count;
                while(lo<hi) { int mid=(lo+hi)/2; if(hits[mid].Page<n) lo=mid+1; else hi=mid; }
                for(int i=lo;i<hits.Count && hits[i].Page==n;i++) { starts.Add(hits[i].Start); if(i==hitIndex) current=hits[i].Start; }
            }
            layer.Mark(starts,searchedQuery==null?0:searchedQuery.Length,current,Brush("Accent"));
        }
        // Marks every match in one of a page's text boxes; the current match is darker.
        void Mark(TextBox box,int n) {
            bool heading=(string)box.Tag=="heading";
            var starts=new List<int>();
            int current=-1;
            if(searchedBook==book && searchedQuery!=null) {
                // Matches are in reading order, so find the page's first one by binary search.
                int lo=0,hi=hits.Count;
                while(lo<hi) { int mid=(lo+hi)/2; if(hits[mid].Page<n) lo=mid+1; else hi=mid; }
                for(int i=lo;i<hits.Count && hits[i].Page==n;i++) {
                    if(hits[i].InHeading!=heading) continue;
                    starts.Add(hits[i].Start);
                    if(i==hitIndex) current=hits[i].Start;
                }
            }
            MatchMarks.Set(box,starts,searchedQuery==null?0:searchedQuery.Length,current,Brush("Accent"));
        }
        // The formatted body of a page on screen, if it has one.
        static RichPage RichBody(FrameworkElement page) {
            var paper=page as Border;
            var content=paper==null?null:paper.Child as StackPanel;
            return content==null?null:content.Children.OfType<RichPage>().FirstOrDefault();
        }
        RichStyle RichLook() {
            return new RichStyle { Font=new FontFamily(BodyFont), Mono=new FontFamily("Consolas, Microsoft YaHei UI"), Size=pref.FontSize, LineHeight=pref.LineHeight,
                Column=640-84, Pixels=DevicePixels, Ink=Brush("PageInk"), Muted=Brush("Muted"), Accent=Brush("Accent"), Well=Brush("Well"), Line=Brush("Line"), Night=pref.Theme==2 };
        }
        double DevicePixels { get { var s=PresentationSource.FromVisual(Window); return s==null||s.CompositionTarget==null?1:s.CompositionTarget.TransformToDevice.M11; } }
        // Marks the matches in a formatted page body; the current one is darker.
        void MarkRich(RichPage rich,int n) {
            var all=new List<Rect>(); var now=new List<Rect>();
            if(searchedBook==book && searchedQuery!=null && rich.IsLoaded) {
                int lo=0,hi=hits.Count;
                while(lo<hi) { int mid=(lo+hi)/2; if(hits[mid].Page<n) lo=mid+1; else hi=mid; }
                for(int i=lo;i<hits.Count && hits[i].Page==n;i++) {
                    if(hits[i].InHeading) continue;
                    (i==hitIndex?now:all).AddRange(RichView.Rects(rich,hits[i].Start,searchedQuery.Length));
                }
            }
            RectMarks.Set(rich,all,now,Brush("Accent"));
        }
        void MarkPages() {
            foreach(var p in LivePages()) if(p.Tag is int) {
                foreach(var box in PageTexts(p)) Mark(box,(int)p.Tag);
                var rich=RichBody(p); if(rich!=null) MarkRich(rich,(int)p.Tag);
                var pdf=PdfBody(p); if(pdf!=null) MarkPdf(pdf,(int)p.Tag);
            }
        }
        // A match on a PDF page whose text layer is still being made: shown once it is (FillPdf).
        int pendingHit=-1;
        // Updates the marks on screen and, when asked, scrolls the current match into view.
        void Highlight(bool show) {
            MarkPages();
            pendingHit=-1;
            if(!show || hitIndex<0 || searchedQuery==null) return;
            var hit=hits[hitIndex];
            var rich=hit.InHeading?null:RichBody(PageElement(hit.Page));
            var pdf=book.Pdf==null?null:PdfBody(PageElement(hit.Page));
            if(book.Pdf!=null && pdf==null) { pendingHit=hitIndex; return; }
            FrameworkElement box=pdf!=null?pdf:rich!=null?(FrameworkElement)rich:PageText(hit.Page,hit.InHeading);
            if(box==null) return;
            wheelTimer.Stop();
            var viewer=UI<ScrollViewer>("Viewport");
            viewer.UpdateLayout();
            if(!box.IsDescendantOf(viewer)) return;
            Rect at;
            if(pdf!=null) { var rects=pdf.Rects(hit.Start,hit.Start+searchedQuery.Length); if(rects.Count==0) return; at=rects[0]; }
            else if(rich!=null) { var rects=RichView.Rects(rich,hit.Start,searchedQuery.Length); if(rects.Count==0) return; at=rects[0]; MarkRich(rich,hit.Page); }
            else at=((TextBox)box).GetRectFromCharacterIndex(hit.Start);
            if(at.IsEmpty) return;
            // Position relative to the visible area. Keep the match in the upper middle, clear of the search bar.
            at=box.TransformToAncestor(viewer).TransformBounds(at);
            double h=viewer.ViewportHeight;
            // Hidden under the search bar, which floats over the top of the reading area.
            var bar=UI<Border>("SearchBar");
            double clear=bar.IsVisible && bar.ActualHeight>0?bar.TranslatePoint(new Point(0,bar.ActualHeight),viewer).Y+8:0;
            if(at.Top<Math.Max(clear,0) || at.Bottom>h*.85) viewer.ScrollToVerticalOffset(viewer.VerticalOffset+at.Top-h*.35);
            if(at.Left<0 || at.Right>viewer.ViewportWidth) viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset+at.Left-viewer.ViewportWidth/2);
            viewer.UpdateLayout();
        }
        void RecentMenu() {
            var m=new ContextMenu();
            foreach(var h in pref.Recent.Where(x=>x.Path!="@field-notes").Take(15)) {
                string path=h.Path; AddMenu(m,h.Title,()=>OpenFromUi(path),path);
            }
            if(m.Items.Count>0) m.Items.Add(new Separator());
            AddMenu(m,L("草木观察手记（示例读本）","Field notes on plants (sample book)"),()=>{++openVersion; OpenTab(Book.Sample(),true);},null);
            ShowMenu(m,"Recent");
        }
        void AddMenu(ContextMenu m,string label,Action action,string tip) {
            var item=new MenuItem {Header=label,ToolTip=tip}; item.Click+=delegate {action();}; m.Items.Add(item);
        }
        void ShowMenu(ContextMenu m,string target) { m.PlacementTarget=UI<Button>(target); m.Placement=PlacementMode.Bottom; m.IsOpen=true; }
        void ZoomOptions(string target) {
            var m=new ContextMenu();
            AddMenu(m,L("自动 (Ctrl+0)","Automatic (Ctrl+0)"),()=>SetZoom(0),null);
            AddMenu(m,L("适合页宽","Fit width"),()=>SetZoom(-1),null); AddMenu(m,L("适合整页","Fit page"),()=>SetZoom(-2),null);
            m.Items.Add(new Separator());
            foreach(int z in new[]{50,75,100,125,150,200,300,400}) { int value=z; AddMenu(m,z+"%",()=>SetZoom(value),null); }
            ShowMenu(m,target);
        }
        double lastScale=1;
        public int ZoomPercent { get { return pref.Zoom>0?pref.Zoom:(int)Math.Round(lastScale*100); } }
        public void ChangeZoom(int delta) { ChangeZoom(delta,false); }
        void ChangeZoom(int delta,bool deferred) {
            // Step from the nearest multiple of 10, like Word, so 87% + 10% gives 90%.
            int current=ZoomPercent, next=delta>0?(current/10+delta/10)*10:((current+9)/10+delta/10)*10;
            SetZoom(Clamp(next,MinZoom,MaxZoom),deferred);
        }
        void SetZoom(int value) { SetZoom(value,false); }
        void SetZoom(int value,bool deferred) {
            pref.Zoom=value;
            if(!deferred) {UpdateView();return;}
            // Rapid wheel or slider input: update the readout now and redraw pages once input pauses.
            if(value>0)lastScale=value/100.0;
            UpdateStatus(); QueueRender(); SaveSoon();
        }
        // The slider puts 100% at its centre: 25–100% on the left half, 100–400% on the right.
        static int SliderToZoom(double v) {
            double z=v<=50?MinZoom+(100-MinZoom)*v/50:100+(MaxZoom-100)*(v-50)/50;
            int n=(int)Math.Round(z);
            return Math.Abs(n-100)<=3?100:Clamp(n,MinZoom,MaxZoom);
        }
        static double ZoomToSlider(int z) {
            return z<=100?50.0*(z-MinZoom)/(100-MinZoom):50+50.0*(z-100)/(MaxZoom-100);
        }
        void UpdateZoom() {
            int z=Clamp(ZoomPercent,MinZoom,MaxZoom);
            UI<Button>("ZoomPercent").Content=ZoomPercent+"%";
            UI<Button>("ZoomMenu").Content=pref.Zoom==0?L("自动","Auto"):pref.Zoom==-1?L("适合页宽","Fit width"):pref.Zoom==-2?L("适合整页","Fit page"):pref.Zoom+"%";
            UI<Button>("ZoomIn").IsEnabled=ZoomPercent<MaxZoom; UI<Button>("ZoomOut").IsEnabled=ZoomPercent>MinZoom;
            var slider=UI<Slider>("ZoomSlider");
            if(slider.IsMouseCaptureWithin)return;
            syncingSlider=true; slider.Value=ZoomToSlider(z); syncingSlider=false;
        }
        public void Go(int dest) {
            wheelTimer.Stop();
            int max=book.Count-1;
            // On an odd-numbered final spread the Next button stops at its last real page.
            int target=Clamp(dest,0,max);
            page=target; pageOffset=0;
            if(pref.Remember) {record.Page=page;record.Offset=0;}
            // SyncNav lays out the contents list, which can apply a pending scroll of the reading area
            // and make the page strip report the old page. Jump to the target, not to whatever page now says.
            SyncNav(); UpdateStatus(); SaveSoon();
            if(strip!=null && pref.Layout==0) {strip.Jump(target,0);return;}
            Render();
            if(pref.Layout==0)return;
            UI<ScrollViewer>("Viewport").ScrollToTop(); UI<ScrollViewer>("Viewport").ScrollToLeftEnd();
        }
        void ToggleMark() {
            if(!record.Marks.Remove(page)) record.Marks.Add(page);
            if(marks) BuildNav(); UpdateStatus(); SaveSoon();
        }
        void BuildNav() {
            updating=true;
            var items=new List<NavItem>();
            if(marks) {
                foreach(int n in record.Marks.OrderBy(x=>x)) items.Add(new NavItem {Page=n, Number=(n+1).ToString(),Label=book.Pdf!=null?PageName(n):book.Pages[n].Heading});
            } else {
                for(int n=0;n<book.Count;n++) {
                    if(book.Pdf==null && !book.Pages[n].StartsChapter) continue;
                    items.Add(new NavItem {Page=n, Number=(items.Count+1).ToString("00"), Label=book.Pdf!=null?PageName(n):book.Pages[n].Heading});
                }
            }
            UI<ListBox>("Navigation").ItemsSource=items;
            UI<TextBlock>("NoMarks").Visibility=marks && items.Count==0?Visibility.Visible:Visibility.Collapsed;
            UI<Button>("ContentsTab").Background=!marks?Brush("Surface"):Brushes.Transparent;
            UI<Button>("MarksTab").Background=marks?Brush("Surface"):Brushes.Transparent;
            updating=false; SyncNav();
        }
        // Closes the open tooltips of things on the pages: the book title in a page's header, a link, a picture.
        // Each open tooltip or menu has a small window of its own; the main window is skipped.
        void ClosePageTips() {
            var viewport=UI<ScrollViewer>("Viewport");
            foreach(var source in PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().ToList()) {
                var root=source.RootVisual;
                if(root==null || root==Window) continue;
                var tip=root as ToolTip ?? Child<ToolTip>(root);
                if(tip==null || !tip.IsOpen) continue;
                var owner=tip.PlacementTarget as Visual;
                if(owner==null || owner.IsDescendantOf(viewport)) tip.IsOpen=false;
            }
        }
        static T Child<T>(DependencyObject d) where T:DependencyObject {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(d);i++) {
                var c=VisualTreeHelper.GetChild(d,i);
                var found=c as T ?? Child<T>(c);
                if(found!=null) return found;
            }
            return null;
        }
        void SyncNav() {
            updating=true;
            var list=UI<ListBox>("Navigation");
            var items=(List<NavItem>)list.ItemsSource;
            var item=marks?items.FirstOrDefault(x=>x.Page==page):items.LastOrDefault(x=>x.Page<=page);
            list.SelectedItem=item; if(item!=null) list.ScrollIntoView(item);
            updating=false;
        }
        // The book's word count in the bottom bar. Counted in the background, once per book; a PDF's text is read first.
        // The first book is shown while the window is made, before the dispatcher runs, when an await would not
        // come back to this thread; so the result is handed to the window's dispatcher explicitly.
        void ShowWordCount() {
            var current=book;
            var part=UI<StackPanel>("WordsPart");
            // Until this book is counted, so the last book's count is not left showing.
            UI<TextBlock>("WordCount").Text=L("统计字数…","Counting words…"); part.Visibility=Visibility.Visible;
            Task.Run(()=>{
                if(current.Pdf!=null) current.PdfTextRead.Wait();
                return current.WordCount();
            }).ContinueWith(t=>{
                int n=t.Status==TaskStatus.RanToCompletion?t.Result:0;
                Window.Dispatcher.BeginInvoke(new Action(()=>{
                    if(current!=book) return;
                    // A scanned PDF has no text to count.
                    part.Visibility=n>0?Visibility.Visible:Visibility.Collapsed;
                    UI<TextBlock>("WordCount").Text=WordsLabel(n);
                }));
            });
        }
        public static string WordsLabel(int n) { return Book.WordsLabel(n); }
        void UpdateStatus() {
            UI<TextBox>("PageEntry").Text=(page+1).ToString(); UI<TextBlock>("Total").Text="/ "+book.Count;
            UI<Button>("Back").IsEnabled=page>0; UI<Button>("Next").IsEnabled=page+Step<book.Count;
            UpdateZoom();
            UI<Button>("Mark").Background=record.Marks.Contains(page)?Brush("Tint"):Brushes.Transparent;
            UI<TextBlock>("MarkIcon").Text=record.Marks.Contains(page)?"\uE735":"\uE734";
            UpdateMeter();
            UI<TextBlock>("Status").Text=TypeLabel+"   /   "+(book.Pdf!=null?PageName(page):book.Pages[page].Heading);
        }
        void UpdateMeter() {
            var v=UI<ScrollViewer>("Viewport");
            double progress=pref.Layout==0?(page+pageOffset)/book.Count:Math.Min(book.Count,page+Step)/(double)book.Count;
            if(pref.Layout==0 && v.ScrollableHeight>0 && v.VerticalOffset>=v.ScrollableHeight-1)progress=1;
            UI<TextBlock>("MeterText").Text=L("阅读进度  ","Progress  ")+progress.ToString("P0",CultureInfo.InvariantCulture);
            UI<Border>("Meter").Width=74*progress;
        }
        Button Option(string label,bool active,Action action) {
            var b=new Button {Content=label,FontSize=12,Margin=new Thickness(1.5,0,1.5,0),Padding=new Thickness(3,6,3,6),Background=active?Brush("Tint"):Brush("Surface"),Foreground=active?Brush("Accent"):Brush("Ink"),BorderBrush=active?Brush("Accent"):Brush("Line")};
            b.Click+=delegate {action();}; return b;
        }
        void SetOptions(string host,string[] names,int selected,Action<int> select) {
            var panel=UI<UniformGrid>(host); panel.Children.Clear();
            for(int i=0;i<names.Length;i++) { int n=i; panel.Children.Add(Option(names[n],n==selected,()=>select(n))); }
        }
        void Controls() {
            var panel=UI<UniformGrid>("Themes"); panel.Children.Clear();
            for(int i=0;i<3;i++) {
                int t=i;
                var b=Option(ThemeNames[i],pref.Theme==i,()=>{pref.Theme=t; ApplyPalette(); Panels(); BuildNav(); UpdateView();});
                var stack=new StackPanel();
                var preview=new Border { Background=ColorBrush(Hex(pref.PaperColors[i])??ThemeColors.Presets[i][8]),BorderBrush=ColorBrush("#A39593"),BorderThickness=new Thickness(.7),Width=35,Height=25,CornerRadius=new CornerRadius(3),Margin=new Thickness(0,1,0,5) };
                preview.Child=new TextBlock { Text="Aa", FontFamily=new FontFamily("Georgia"),FontSize=15,Foreground=ColorBrush(Hex(pref.TextColors[i])??ThemeColors.Presets[i][1]),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center };
                stack.Children.Add(preview);stack.Children.Add(new TextBlock {Text=ThemeNames[i],HorizontalAlignment=HorizontalAlignment.Center});
                b.Content=stack; AutomationProperties.SetName(b,ThemeNames[i]);panel.Children.Add(b);
            }
            SetOptions("Layouts",new[]{L("连续","Scroll"),L("单页","Single"),L("双页","Spread")},pref.Layout,n=>{
                pref.Layout=n; strip=null; pageOffset=0;
                if(n!=0) UI<ScrollViewer>("Viewport").ScrollToTop();
                UpdateView();
            });
            string chosen=ChosenFamily;
            SetOptions("Fonts",new[]{L("宋体","Serif"),L("黑体","Sans"),L("楷体","Kai")},chosen!=null?-1:pref.Kai?2:pref.Serif?0:1,n=>{pref.BodyFamily=null;pref.Kai=n==2;if(n<2)pref.Serif=n==0;UpdateView();});
            var more=UI<Button>("MoreFonts");
            string label=chosen==null?null:InstalledFonts().First(f=>f.Key==chosen).Value;
            more.Content=chosen==null?L("更多字体…","More fonts…"):L("字体：","Font: ")+label+"  ▾";
            more.SetResourceReference(Control.BackgroundProperty,chosen!=null?"Tint":"Surface");
            more.SetResourceReference(Control.ForegroundProperty,chosen!=null?"Accent":"Ink");
            more.SetResourceReference(Control.BorderBrushProperty,chosen!=null?"Accent":"Line");
            double[] heights={1.5,1.85,2.2};
            SetOptions("Spacing",new[]{L("紧凑","Tight"),L("标准","Normal"),L("宽松","Loose")},Array.IndexOf(heights,pref.LineHeight),n=>{pref.LineHeight=heights[n];UpdateView();});
            UI<TextBlock>("SizeValue").Text=pref.FontSize.ToString();
            UI<Button>("FontDown").IsEnabled=pref.FontSize>13;UI<Button>("FontUp").IsEnabled=pref.FontSize<30;
            UI<StackPanel>("TextSettings").Visibility=book.Pdf==null?Visibility.Visible:Visibility.Collapsed;
        }
        void UpdateView() { wheelTimer.Stop();Controls(); UpdateStatus(); Render(); SaveSoon(); }
        void QueueRender() { resizeTimer.Stop(); resizeTimer.Start(); }
        // WPF takes each character from the first font in the list that has it, so the first
        // family sets the Latin letters and the next ones set the Chinese characters.
        // Noto Serif SC is used when installed; other PCs fall back to SimSun.
        // Source Han Serif SC is left out: WPF picks its heavy face, so text turns bold.
        public const string SerifFonts="Georgia, Noto Serif SC, SimSun";
        public const string SansFonts="Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI";
        // The free LXGW WenKai fonts are used when installed: their strokes are heavier than KaiTi's, which is thin on
        // screen. The screen-reading builds first, then the regular ones; GB before the others, for mainland forms.
        // KaiTi ships with Chinese Windows; STKaiti comes with Office. Georgia sets the Latin letters, as for the serif option.
        public const string KaiFonts="Georgia, LXGW WenKai GB Screen, LXGW WenKai Screen, LXGW WenKai GB, LXGW WenKai, KaiTi, STKaiti, SimSun";
        // A font chosen in More fonts sets all the text, with SimSun for any character it lacks.
        string BodyFont { get { string f=ChosenFamily; return f!=null?f+", SimSun":pref.Kai?KaiFonts:pref.Serif?SerifFonts:SansFonts; } }
        // The font chosen in More fonts, while it is still installed.
        string ChosenFamily { get { string f=pref.BodyFamily; return f!=null && InstalledFonts().Any(x=>x.Key==f)?f:null; } }

        // Installed fonts that can set a whole book: every Chinese character in GBK, in a regular upright face.
        // Display fonts that have only the commonest characters are left out. Families that only repeat
        // another (the UI builds of YaHei and JhengHei, NSimSun) are left out too. Name to show, by family.
        static List<KeyValuePair<string,string>> installedFonts;
        static List<KeyValuePair<string,string>> InstalledFonts() {
            if(installedFonts!=null) return installedFonts;
            var gbk=System.Text.Encoding.GetEncoding(936);
            var chars=new List<int>();
            for(int hi=0x81;hi<=0xFE;hi++) for(int lo=0x40;lo<=0xFE;lo++) {
                if(lo==0x7F) continue;
                string s=gbk.GetString(new[]{(byte)hi,(byte)lo});
                if(s.Length==1 && s[0]>=0x4E00 && s[0]<=0x9FFF) chars.Add(s[0]);
            }
            var skip=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Microsoft YaHei UI","Microsoft JhengHei UI","NSimSun"};
            var found=new List<KeyValuePair<string,string>>();
            foreach(var family in Fonts.SystemFontFamilies) {
                if(skip.Contains(family.Source)) continue;
                var face=family.GetTypefaces().FirstOrDefault(t=>t.Weight==FontWeights.Normal && t.Style==FontStyles.Normal && t.Stretch==FontStretches.Normal);
                GlyphTypeface glyphs;
                try { if(face==null || !face.TryGetGlyphTypeface(out glyphs)) continue; } catch(Exception) { continue; }
                var map=glyphs.CharacterToGlyphMap;
                if(!map.ContainsKey('银') || chars.Count(c=>!map.ContainsKey(c))>chars.Count/100) continue;
                // The simplified Chinese name, else a traditional one (微軟正黑體 has only that), else the family name.
                string name=null;
                foreach(var lang in new[]{"zh-cn","zh-sg","zh-tw","zh-hk"}) if(family.FamilyNames.TryGetValue(XmlLanguage.GetLanguage(lang),out name)) break;
                if(name==null) name=family.Source;
                found.Add(new KeyValuePair<string,string>(family.Source,name));
            }
            installedFonts=found.OrderBy(f=>f.Value,StringComparer.Create(new CultureInfo("zh-CN"),false)).ToList();
            return installedFonts;
        }
        // The installed fonts, each shown in itself, with the chosen one ticked.
        void FontMenu() {
            var m=new ContextMenu();
            string chosen=ChosenFamily;
            foreach(var f in InstalledFonts()) {
                string family=f.Key;
                var item=new MenuItem {Header=new TextBlock {Text=f.Value,FontFamily=new FontFamily(family),FontSize=15},IsCheckable=true,IsChecked=family==chosen,ToolTip=family};
                item.Click+=delegate { pref.BodyFamily=family; UpdateView(); };
                m.Items.Add(item);
            }
            if(m.Items.Count==0) m.Items.Add(new MenuItem {Header=L("没有找到可用于正文的中文字体","No Chinese font for body text was found"),IsEnabled=false});
            ShowMenu(m,"MoreFonts");
        }
        TextBlock Text(string value,double size,string color,string font="Microsoft YaHei UI") {
            return new TextBlock {Text=value,FontFamily=new FontFamily(font),FontSize=size,Foreground=Brush(color),TextWrapping=TextWrapping.Wrap};
        }
        // Read-only text box: mouse selection, Ctrl+C / Ctrl+A and a right-click copy menu.
        TextBox Selectable(string value,double size,string color,string font) {
            var box=new TextBox {Style=(Style)Window.Resources["PageText"],Text=value,FontFamily=new FontFamily(font),FontSize=size,Foreground=Brush(color)};
            var menu=new ContextMenu {Style=(Style)Window.Resources["PageMenu"]};
            var copy=new MenuItem {Header=L("复制","Copy"),InputGestureText="Ctrl+C"}; copy.Click+=delegate { if(Selection.Active) CopySelection(); else box.Copy(); };
            var all=new MenuItem {Header=L("全选本页","Select this page"),InputGestureText="Ctrl+A"}; all.Click+=delegate {Selection.Clear();box.Focus();box.SelectAll();};
            menu.Items.Add(copy); menu.Items.Add(all);
            menu.Opened+=delegate {copy.IsEnabled=Selection.Active || box.SelectionLength>0;};
            box.ContextMenu=menu;
            // Focusing the box must not make the reading area jump to show the whole page.
            box.RequestBringIntoView+=(s,e)=>{e.Handled=true;};
            return box;
        }
        Border TextPage(int n) {
            var part=book.Pages[n];
            var content=new StackPanel();
            // The page number keeps its place; a long title is cut short instead of wrapping.
            var header=new DockPanel {LastChildFill=true};
            var folio=Text((n+1).ToString("00")+"  /  "+book.Count.ToString("00"),12,"Muted","Consolas");
            folio.TextWrapping=TextWrapping.NoWrap; folio.Margin=new Thickness(16,0,0,0);
            DockPanel.SetDock(folio,Dock.Right);header.Children.Add(folio);
            var series=Text(book.Title,12,"Muted"); series.FontWeight=FontWeights.Medium;
            series.TextWrapping=TextWrapping.NoWrap; series.TextTrimming=TextTrimming.CharacterEllipsis; series.ToolTip=book.Title;
            header.Children.Add(series);
            content.Children.Add(header); content.Children.Add(new Border {Background=Brush("Line"),Height=1,Margin=new Thickness(0,12,0,22)});
            if(book.IsSample) {
                var chapter=Text("第"+chapterNumbers[n]+"章",13,"Accent");chapter.FontWeight=FontWeights.DemiBold;content.Children.Add(chapter);
            }
            // A long chapter spans several pages; only its first page shows the chapter title.
            TextBox title=null;
            if(part.StartsChapter) {
                title=Selectable(part.Heading,book.IsSample?36:29,"PageInk",BodyFont); title.FontWeight=FontWeights.Bold;
                title.Margin=new Thickness(0,8,0,19); title.Tag="heading"; content.Children.Add(title);
            }
            if(book.IsSample && n==0) {
                content.Children.Add(new Border {Child=new Botany(false,pref.Theme==2),Height=173,ClipToBounds=true});
                var caption=Text("图 1   银杏叶片的扇形轮廓与分叉叶脉",11,"Muted"); caption.Margin=new Thickness(0,7,0,16);
                content.Children.Add(caption);
            }
            TextBox body=null;
            if(part.Blocks!=null) {
                // Formatted text (Markdown, Word, EPUB…): headings, lists, tables, pictures and formulas.
                var rich=RichView.Build(part.Blocks,RichLook()); rich.Tag="rich";
                rich.RequestBringIntoView+=(s,e)=>{e.Handled=true;};
                var menu=new ContextMenu {Style=(Style)Window.Resources["PageMenu"]};
                var copy=new MenuItem {Header=L("复制","Copy"),InputGestureText="Ctrl+C",Command=ApplicationCommands.Copy,CommandTarget=rich};
                var all=new MenuItem {Header=L("全选本页","Select this page"),InputGestureText="Ctrl+A"}; all.Click+=delegate {Selection.Clear();rich.Focus();rich.SelectAll();};
                menu.Items.Add(copy); menu.Items.Add(all); rich.ContextMenu=menu;
                content.Children.Add(rich);
                if(searchedQuery!=null) Window.Dispatcher.BeginInvoke(new Action(()=>MarkRich(rich,n)),DispatcherPriority.Loaded);
            } else {
                body=Selectable(part.Body,pref.FontSize,"PageInk",BodyFont); body.Tag="body";
                TextBlock.SetLineHeight(body,pref.FontSize*pref.LineHeight);TextBlock.SetLineStackingStrategy(body,LineStackingStrategy.BlockLineHeight);
                content.Children.Add(body);
            }
            // Pages are rebuilt on scroll, zoom and layout changes. Marks need the box on screen, so add them once it is.
            // A selection across pages is repainted the same way.
            if(searchedQuery!=null || Selection.Active) foreach(var box in content.Children.OfType<FrameworkElement>().Where(t=>t==title || t==body || t is RichPage).ToList()) {
                var target=box;
                Window.Dispatcher.BeginInvoke(new Action(()=>{
                    if(searchedQuery!=null && target is TextBox) Mark((TextBox)target,n);
                    if(Selection.Active) Selection.Mark(target);
                }),DispatcherPriority.Loaded);
            }
            var paper=new Border { Width=640,MinHeight=560,Padding=new Thickness(42,29,42,37),Child=content,VerticalAlignment=VerticalAlignment.Top,
                Background=Brush("Paper"),BorderBrush=Brush("Line"),BorderThickness=new Thickness(1) };
            return paper;
        }
        void Render() {
            if(book==null)return;
            var viewer=UI<ScrollViewer>("Viewport");
            double available=viewer.ActualWidth-52;
            if(available<100 || viewer.ActualHeight<80)return;
            int version=++renderVersion;
            // Keep the horizontal centre of view across zoom changes; content that fitted stays centred.
            // Applied in ScrollChanged once the new page width is laid out.
            hCentre=viewer.ExtentWidth>viewer.ViewportWidth?(viewer.HorizontalOffset+viewer.ViewportWidth/2)/viewer.ExtentWidth:.5;
            var host=UI<StackPanel>("Pages");
            int step=Step;
            double col=Math.Max(100,(available-(step-1)*12)/step);
            strip=null; host.Children.Clear();
            Func<int,FrameworkElement> make=n=>MakePage(n,col,viewer.ActualHeight,version);
            if(pref.Layout==0) {
                var current=new PageStrip(book.Count,col,viewer,make,(n,offset)=>{
                    bool changed=page!=n;
                    page=n;pageOffset=offset;
                    if(pref.Remember) {record.Page=n;record.Offset=offset;SaveSoon();}
                    if(changed) {SyncNav();UpdateStatus();} else UpdateMeter();
                });
                host.Children.Add(current);strip=current;
                current.Jump(page,pageOffset);
            } else {
                for(int n=page;n<Math.Min(page+step,book.Count);n++) {
                    var p=make(n);
                    if(n>page)p.Margin=new Thickness(12,0,0,0);
                    host.Children.Add(p);
                }
            }
            UpdateZoom();
        }
        // Selects all the text of a PDF page.
        void SelectPdfPage(PdfTextLayer layer) {
            TextSpot start;
            if(layer.Length>0 && PageSelection.SpotOf(layer,0,out start)) Selection.Select(start,new TextSpot(start.Page,start.Part,layer.Length));
        }
        ContextMenu PdfMenu(PdfTextLayer layer) {
            var menu=new ContextMenu {Style=(Style)Window.Resources["PageMenu"]};
            var copy=new MenuItem {Header=L("复制","Copy"),InputGestureText="Ctrl+C"}; copy.Click+=delegate { CopySelection(); };
            var all=new MenuItem {Header=L("全选本页","Select this page"),InputGestureText="Ctrl+A"}; all.Click+=delegate { SelectPdfPage(layer); };
            menu.Items.Add(copy); menu.Items.Add(all);
            menu.Opened+=delegate { copy.IsEnabled=Selection.Active; all.IsEnabled=layer.Length>0; };
            return menu;
        }
        FrameworkElement MakePage(int n,double column,double height,int version) {
            FrameworkElement paper;
            if(book.Pdf==null) paper=TextPage(n);
            else {
                double w,h;
                using(var source=book.Pdf.GetPage((uint)n)) {w=Math.Max(1,source.Size.Width);h=Math.Max(1,source.Size.Height);}
                var holder=new Border {Width=w,Height=h,Background=Brush("Paper"),VerticalAlignment=VerticalAlignment.Top,Child=new Grid()};
                double scale=Scale(w,h,column,height);
                var sourceVisual=PresentationSource.FromVisual(Window);
                double dpi=sourceVisual==null?1:sourceVisual.CompositionTarget.TransformToDevice.M11;
                var current=book;
                int theme=pref.Theme;
                int pixels=(int)Math.Ceiling(Math.Min(4096,w*scale*dpi));
                Window.Dispatcher.BeginInvoke(new Action(()=>FillPdf(holder,current,n,pixels,theme,version)),DispatcherPriority.Background);
                paper=holder;
            }
            paper.Tag=n;
            paper.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            double factor=Scale(paper.DesiredSize.Width,paper.DesiredSize.Height,column,height);
            if(n==page)lastScale=factor;
            paper.LayoutTransform=new ScaleTransform(factor,factor);
            return paper;
        }
        // Draws a PDF page: the picture of the page, recoloured for the theme except for its images, and over it
        // the page's text for selecting and searching. Both need the page's layout, read in the background.
        async void FillPdf(Border holder,Book current,int n,int pixels,int theme,int version) {
            var layout=await current.PdfLayout(n);
            if(version!=renderVersion || holder.Parent==null)return;
            await renderSlots.WaitAsync();
            try {
                if(version!=renderVersion || holder.Parent==null)return;
                var bitmap=await current.RenderPdf(n,pixels);
                if(version!=renderVersion || holder.Parent==null)return;
                var ink=((SolidColorBrush)Brush("PageInk")).Color;
                var paper=((SolidColorBrush)Brush("Paper")).Color;
                var tinted=await Task.Run(()=>TintPdf(bitmap,theme,ink,paper,layout.Pictures));
                if(version!=renderVersion || holder.Parent==null)return;
                var layer=new PdfTextLayer(layout) {Tag="body"};
                layer.ContextMenu=PdfMenu(layer);
                var grid=new Grid();
                grid.Children.Add(new Image {Source=tinted,Stretch=Stretch.Fill});
                grid.Children.Add(layer);
                holder.Child=grid;
                if(searchedQuery!=null) MarkPdf(layer,n);
                if(Selection.Active) Selection.Mark(layer);
                if(pendingHit>=0 && pendingHit==hitIndex && hitIndex<hits.Count && hits[hitIndex].Page==n) Highlight(true);
            } catch(Exception ex) {
                if(version==renderVersion)holder.Child=Text(L("此页无法显示。","This page cannot be shown. ")+ex.Message,14,"Ink");
            } finally {renderSlots.Release();}
        }
        double Scale(double w,double h,double col,double height) {
            if(pref.Zoom==-2)return Math.Max(.02,Math.Min(col/w,(height-42)/h));
            if(pref.Zoom==-1)return Math.Max(.02,col/w);
            if(pref.Zoom==0)return book.Pdf==null?Math.Min(1.1,col/w):col/w;
            return pref.Zoom/100.0;
        }
        static BitmapSource TintPdf(BitmapSource src,int theme,Color ink,Color paper,IList<PdfPicture> pictures) {
            // Map grayscale endpoints to the same ink and paper used for reflowable text.
            // The daytime filters retain colors in diagrams and photographs.
            byte[] inks={ink.B,ink.G,ink.R},papers={paper.B,paper.G,paper.R};
            var lut=new byte[3][];
            for(int c=0;c<3;c++) {
                lut[c]=new byte[256];
                for(int v=0;v<256;v++)lut[c][v]=(byte)(inks[c]+(papers[c]-inks[c])*v/255);
            }
            var pixels=new FormatConvertedBitmap(src,PixelFormats.Bgra32,null,0);
            int width=pixels.PixelWidth,height=pixels.PixelHeight;
            int stride=width*4;byte[] data=new byte[stride*height];pixels.CopyPixels(data,stride,0);
            // Images keep their own colours. Only whole pixels inside an image are kept, so its edge blends into the paper.
            // Where an image is partly transparent the white page shows through; that white is still recoloured.
            var keep=new List<int[]>();
            foreach(var p in pictures??new PdfPicture[0]) {
                int l=(int)Math.Ceiling(p.Left*width),t=(int)Math.Ceiling(p.Top*height),r=(int)Math.Floor(p.Right*width),b=(int)Math.Floor(p.Bottom*height);
                if(r>l && b>t) keep.Add(new[]{Math.Max(0,l),Math.Max(0,t),Math.Min(width,r),Math.Min(height,b),p.Transparent?2:1});
            }
            var row=new byte[width];
            for(int y=0;y<height;y++) {
                bool any=false;
                foreach(var k in keep) if(y>=k[1] && y<k[3]) { any=true; for(int x=k[0];x<k[2];x++) if(row[x]!=1) row[x]=(byte)k[4]; }
                for(int x=0,i=y*stride;x<width;x++,i+=4) {
                    if(any && row[x]!=0) {
                        bool white=data[i]>=248 && data[i+1]>=248 && data[i+2]>=248;
                        if(row[x]==1 || !white) continue;
                    }
                    if(theme==2) {
                        int lum=(data[i]*19+data[i+1]*183+data[i+2]*54)>>8;
                        for(int c=0;c<3;c++)data[i+c]=lut[c][lum];
                    } else {for(int c=0;c<3;c++)data[i+c]=lut[c][data[i+c]];}
                }
                if(any) Array.Clear(row,0,width);
            }
            var result=BitmapSource.Create(pixels.PixelWidth,pixels.PixelHeight,96,96,PixelFormats.Bgra32,null,data,stride);
            result.Freeze();return result;
        }
    }
    public static class Program {
        // Reopens the tabs from last time (when reading positions are remembered), then opens any files
        // passed on the command line, such as one double-clicked in Explorer.
        public static Reader Startup(string[] args,Preferences preferences) {
            var restore=new List<string>();
            if(preferences.Remember) {
                restore.AddRange(preferences.Tabs??new List<string>());
                // Settings saved before tabs existed only know the last document.
                var last=preferences.Recent.FirstOrDefault();
                if(restore.Count==0 && last!=null && last.Path!="@field-notes") restore.Add(last.Path);
                restore.RemoveAll(p=>!File.Exists(p));
            }
            var files=args.Select(Path.GetFullPath).ToList();
            var reader=new Reader(preferences);
            if(restore.Count>0 || files.Count>0) {
                RoutedEventHandler open=null;
                open=async delegate {
                    reader.Window.Loaded-=open;
                    await reader.Restore(restore);
                    await reader.Open(files);
                };
                reader.Window.Loaded+=open;
            }
            return reader;
        }
        [STAThread] public static void Main(string[] args) {
            var app=new Application();var reader=Startup(args,Preferences.Read());
            app.Run(reader.Window);
        }
    }
}
