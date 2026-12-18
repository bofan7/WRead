using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Threading;

namespace WRead {
    // Reading tools carried over from the Windows app (src/ReadingTools.cs).
    public partial class MainWindow {
        // ---------- Back and forward (Alt+← / Alt+→) ----------
        // Going to a chapter, a page number or the first search result remembers where reading was.
        ReadingPlace CurrentPlace() {
            var place = new ReadingPlace { Page = page };
            if (pageList != null) {
                var c = pageList.ContainerFromIndex(page);
                var at = c == null ? null : c.TranslatePoint(new Point(0, 0), viewer);
                if (at != null && c.Bounds.Height > 0) place.Offset = Math.Max(0, Math.Min(.999, -at.Value.Y / c.Bounds.Height));
            } else if (viewer.Extent.Height > 0) place.Offset = viewer.Offset.Y / viewer.Extent.Height;
            return place;
        }
        void RememberJump() {
            if (tab == null || book == null) return;
            tab.Back.Push(CurrentPlace());
            tab.Forward.Clear();
        }
        public void JumpTo(int target) { RememberJump(); Go(target); }
        public bool CanTravel(bool back) { return tab != null && (back ? tab.Back : tab.Forward).Count > 0; }
        public void Travel(bool back) {
            if (!CanTravel(back)) return;
            var from = back ? tab.Back : tab.Forward;
            (back ? tab.Forward : tab.Back).Push(CurrentPlace());
            var place = from.Pop();
            if (SearchOpen) CloseSearch();
            GoTo(place);
        }
        // Goes to the page, then down it by the same share of its height.
        void GoTo(ReadingPlace place) {
            Go(place.Page);
            if (place.Offset <= 0) return;
            Dispatcher.UIThread.Post(() => {
                suppressScroll++;
                try {
                    if (pageList != null) {
                        var c = pageList.ContainerFromIndex(place.Page);
                        var at = c == null ? null : c.TranslatePoint(new Point(0, 0), viewer);
                        if (at != null) viewer.Offset = new Vector(viewer.Offset.X, Math.Max(0, viewer.Offset.Y + at.Value.Y + place.Offset * c.Bounds.Height));
                    } else viewer.Offset = new Vector(viewer.Offset.X, place.Offset * viewer.Extent.Height);
                } finally { Dispatcher.UIThread.Post(() => suppressScroll--, DispatcherPriority.Background); }
            }, DispatcherPriority.Background);
        }
        // ---------- Text width, paragraph spacing and a layout for this book ----------
        // "Layout for this book" keeps the font, size, spacing, width, zoom and page layout with the book
        // (History.Style, shared with the Windows app); other books keep using the general settings.
        ReadingStyle defaultStyle;
        static readonly int[] Widths = { 540, 640, 780 }, Gaps = { 0, 8, 16 };
        ReadingStyle CurrentStyle() {
            return new ReadingStyle { FontSize = pref.FontSize, Width = pref.TextWidth, Paragraph = pref.ParagraphGap, Family = pref.BodyFamily,
                Serif = pref.Serif, Kai = pref.Kai, LineHeight = pref.LineHeight, Zoom = pref.Zoom, Layout = pref.Layout };
        }
        void ApplyStyle(ReadingStyle style) {
            if (style == null) return;
            pref.FontSize = Math.Max(13, Math.Min(30, style.FontSize));
            pref.TextWidth = Math.Max(480, Math.Min(920, style.Width));
            pref.ParagraphGap = Math.Max(0, Math.Min(48, style.Paragraph));
            pref.BodyFamily = style.Family; pref.Kai = style.Kai; pref.Serif = style.Serif;
            pref.LineHeight = style.LineHeight >= 1.35 && style.LineHeight <= 2.4 ? style.LineHeight : 1.85;
            pref.Zoom = style.Zoom >= -2 && style.Zoom <= 0 ? style.Zoom : Math.Max(MinZoom, Math.Min(MaxZoom, style.Zoom));
            pref.Layout = Math.Max(0, Math.Min(2, style.Layout));
        }
        public bool OwnStyle { get { return record != null && record.Style != null; } }
        public void SetOwnStyle(bool on) {
            if (record == null || book == null || book.IsSample || on == OwnStyle) return;
            if (on) { defaultStyle = CurrentStyle(); record.Style = CurrentStyle(); }
            else { record.Style = null; ApplyStyle(defaultStyle); RefreshSettings(); Render(); }
            SaveSoon();
        }
        // Before another book is shown: this book keeps its layout, and the general one comes back.
        void LeaveStyle() {
            if (!OwnStyle) return;
            record.Style = CurrentStyle();
            ApplyStyle(defaultStyle);
        }
        void EnterStyle() {
            if (!OwnStyle) return;
            defaultStyle = CurrentStyle();
            ApplyStyle(record.Style);
        }
        // Saving writes the general settings; the book's own layout goes in its History.Style.
        void SavePreferences() {
            if (!OwnStyle) { pref.Save(); return; }
            var mine = CurrentStyle();
            record.Style = mine;
            ApplyStyle(defaultStyle);
            try { pref.Save(); } finally { ApplyStyle(mine); }
        }
        void RefreshSettings() { foreach (var a in relabel.ToList()) a(); }
        public void SetTextWidth(int width) { pref.TextWidth = Math.Max(480, Math.Min(920, width)); RefreshSettings(); Render(); SaveSoon(); }
        public void SetParagraphGap(int gap) { pref.ParagraphGap = Math.Max(0, Math.Min(48, gap)); RefreshSettings(); Render(); SaveSoon(); }
        public void SetFontSize(int size) { pref.FontSize = Math.Max(13, Math.Min(30, size)); RefreshSettings(); Render(); SaveSoon(); }

        Avalonia.Controls.Control BuildTextLayout() {
            var panel = new Avalonia.Controls.StackPanel();
            Avalonia.Controls.TextBlock Heading(string zh, string en) {
                var t = Plain("", 12, true); t.Margin = new Thickness(0, 14, 0, 8);
                relabel.Add(() => t.Text = Text.L(zh, en));
                return t;
            }
            panel.Children.Add(Heading("正文宽度", "Text width"));
            panel.Children.Add(Options(() => new[] { Text.L("窄", "Narrow"), Text.L("标准", "Normal"), Text.L("宽", "Wide") }, () => Array.IndexOf(Widths, pref.TextWidth), n => SetTextWidth(Widths[n])));
            panel.Children.Add(Heading("段落间距", "Paragraph spacing"));
            panel.Children.Add(Options(() => new[] { Text.L("原始", "Default"), "8 px", "16 px" }, () => Array.IndexOf(Gaps, pref.ParagraphGap), n => SetParagraphGap(Gaps[n])));
            var own = new Avalonia.Controls.CheckBox { Margin = new Thickness(0, 12, 0, 0) };
            bool syncing = false;
            relabel.Add(() => {
                syncing = true;
                own.Content = Text.L("本书独立排版", "Layout for this book"); own.Foreground = B(pal.Ink);
                own.IsEnabled = book != null && !book.IsSample; own.IsChecked = OwnStyle;
                Avalonia.Controls.ToolTip.SetTip(own, Text.L("这本书单独记住字体、字号、行距、宽度、段距、缩放和布局", "This book keeps its own font, size, spacing, width, zoom and layout"));
                syncing = false;
            });
            own.IsCheckedChanged += delegate { if (!syncing) SetOwnStyle(own.IsChecked == true); };
            panel.Children.Add(own);
            return panel;
        }

        // ---------- Auto-scroll (F8) ----------
        // Continuous layout only. It pauses while the window is in the background, the rest reminder or search is
        // open, or text is being selected with the mouse, and stops at the end of the book. The page moves by whole
        // screen pixels, so the text does not blur between them.
        // Input priority: at the default Background priority, layout and drawing held the timer back to a few ticks a second.
        readonly DispatcherTimer autoRead = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        readonly System.Diagnostics.Stopwatch autoWatch = new System.Diagnostics.Stopwatch();
        double scrollRemainder;
        Avalonia.Controls.CheckBox autoCheck;
        Avalonia.Controls.Slider speedSlider;
        public bool AutoScrolling { get { return autoRead.IsEnabled; } }
        public double ScrollSpeed { get { return speedSlider.Value; } set { speedSlider.Value = value; } }
        public double ScrollTop { get { return viewer.Offset.Y; } }

        Avalonia.Controls.Control BuildAutoScroll() {
            var panel = new Avalonia.Controls.StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            autoCheck = new Avalonia.Controls.CheckBox();
            relabel.Add(() => { autoCheck.Content = Text.L("自动滚动  F8", "Auto-scroll  F8"); autoCheck.Foreground = B(pal.Ink); });
            autoCheck.IsCheckedChanged += delegate { if ((autoCheck.IsChecked == true) != autoRead.IsEnabled) ToggleScroll(); };
            speedSlider = new Avalonia.Controls.Slider { Minimum = 10, Maximum = 100, Value = 32, IsVisible = false };
            relabel.Add(() => Avalonia.Controls.ToolTip.SetTip(speedSlider, Text.L("滚动速度", "Scroll speed")));
            panel.Children.Add(autoCheck); panel.Children.Add(speedSlider);
            autoRead.Tick += delegate { ScrollTick(); };
            return panel;
        }
        void ScrollTick() {
            double seconds = autoWatch.Elapsed.TotalSeconds; autoWatch.Restart();
            if (!IsActive || restOpen || SearchOpen || selDragging || pageList == null) return;
            if (viewer.Offset.Y >= viewer.Extent.Height - viewer.Viewport.Height - .5) { StopScrolling(); return; }
            double pixel = 1 / Math.Max(1, RenderScaling);
            scrollRemainder += speedSlider.Value * Math.Min(.25, seconds);
            double move = Math.Floor(scrollRemainder / pixel) * pixel;
            if (move <= 0) return;
            scrollRemainder -= move;
            viewer.Offset = new Vector(viewer.Offset.X, viewer.Offset.Y + move);
        }
        public void ToggleScroll() {
            if (autoRead.IsEnabled || pref.Layout != 0) { StopScrolling(); return; }
            scrollRemainder = 0; autoWatch.Restart(); autoRead.Start();
            autoCheck.IsChecked = true; speedSlider.IsVisible = true;
        }
        void StopScrolling() {
            autoRead.Stop(); scrollRemainder = 0;
            if (autoCheck == null) return;
            autoCheck.IsChecked = false; speedSlider.IsVisible = false;
        }

        // ---------- Bookmark notes ----------
        // A new bookmark keeps an excerpt: the selected text, or the page from the line at the top of the reading area,
        // up to 100 characters. Right-clicking the bookmark button writes a note; the bookmarks list shows both.
        // Removing a bookmark removes its note. History.Marks and History.Notes are shared with the Windows app.
        int CharacterAtTop() {
            List<TextPart> parts;
            if (book == null || book.IsPdf || !bodies.TryGetValue(page, out parts)) return -1;
            foreach (var part in parts) {
                var at = viewer.TranslatePoint(new Point(0, 4), part.Block);
                if (at == null || part.Block.TextLayout == null) continue;
                if (at.Value.Y < 0) return part.Start;
                if (at.Value.Y >= part.Block.Bounds.Height) continue;
                return part.Start + part.ToPlain(part.Block.TextLayout.HitTestPoint(new Point(1, at.Value.Y)).TextPosition);
            }
            return -1;
        }
        string SelectedPageText() {
            List<TextPart> parts;
            if (!bodies.TryGetValue(page, out parts)) return "";
            return string.Concat(parts.Select(p => p.Block.SelectedText ?? ""));
        }
        string Excerpt() {
            string text = SelectedPageText();
            if (string.IsNullOrWhiteSpace(text) && !book.IsPdf) {
                text = book.Pages[page].Body;
                int start = CharacterAtTop();
                if (start > 0 && start < text.Length) text = text.Substring(start);
            }
            text = new string((text ?? "").Trim().Replace("\r", "").Replace("\n", " ").Where(c => !char.IsControl(c) && c != '\uffff' && c != '\ufffe').ToArray());
            if (text.Length <= 100) return text;
            return text.Substring(0, char.IsHighSurrogate(text[99]) ? 99 : 100) + "…";
        }
        void AddBookmark() {
            if (!record.Marks.Contains(page)) record.Marks.Add(page);
            if (!record.Notes.Any(x => x.Page == page)) record.Notes.Add(new BookmarkNote { Page = page, Quote = Excerpt() });
        }
        string BookmarkLabel(int n) {
            var note = record.Notes.FirstOrDefault(x => x.Page == n);
            if (note != null && !string.IsNullOrWhiteSpace(note.Text + note.Quote))
                return string.Join(" · ", new[] { note.Text, note.Quote }.Where(x => !string.IsNullOrWhiteSpace(x)));
            return book.IsPdf ? PageName(n) : book.Pages[n].Heading;
        }
        public BookmarkNote NoteFor(int n) { return record.Notes.FirstOrDefault(x => x.Page == n); }
        public bool IsMarked(int n) { return record.Marks.Contains(n); }
        public IList<string> BookmarkLabels { get { return record.Marks.OrderBy(x => x).Select(BookmarkLabel).ToList(); } }
        public void ShowBookmarks(bool on) { marks = on; BuildNavList(); }

        // The note editor: the excerpt, a box for the note (up to 500 characters) and Save; Esc closes it unsaved.
        Avalonia.Controls.Window noteDialog;
        Avalonia.Controls.TextBox noteInput;
        public bool NoteOpen { get { return noteDialog != null && noteDialog.IsVisible; } }
        public void TypeNote(string text) { noteInput.Text = text; }
        public void SaveNote() { noteDialog.Close(true); }
        public void CancelNote() { noteDialog.Close(false); }
        public async void EditNote() {
            if (book == null || NoteOpen) return;
            StopScrolling();
            int n = page;
            var note = NoteFor(n);
            string quote = note == null ? Excerpt() : note.Quote;
            var panel = new Avalonia.Controls.StackPanel { Margin = new Thickness(18) };
            var excerpt = new Avalonia.Controls.TextBlock { Text = quote, FontSize = 13, Foreground = B(pal.Muted), TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = !string.IsNullOrEmpty(quote) };
            panel.Children.Add(excerpt);
            noteInput = new Avalonia.Controls.TextBox {
                Text = note == null ? "" : note.Text, MaxLength = 500, TextWrapping = Avalonia.Media.TextWrapping.Wrap, AcceptsReturn = true,
                MinHeight = 70, MaxHeight = 160, Margin = new Thickness(0, 10, 0, 10), Watermark = Text.L("写点什么…", "Write a note…")
            };
            Avalonia.Automation.AutomationProperties.SetName(noteInput, Text.L("书签备注", "Bookmark note"));
            panel.Children.Add(noteInput);
            var save = new Avalonia.Controls.Button { Content = Text.L("保存", "Save"), Background = B(pal.Tint), Foreground = B(pal.Accent), Padding = new Thickness(14, 6), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, IsDefault = false };
            panel.Children.Add(save);
            noteDialog = new Avalonia.Controls.Window {
                Title = Text.L("书签备注", "Bookmark note"), Width = 420 * UiFactor, SizeToContent = Avalonia.Controls.SizeToContent.Height, CanResize = false,
                WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner, Background = B(pal.Surface), Content = ScaledDialog(panel), ShowInTaskbar = false
            };
            var dialog = noteDialog;
            save.Click += delegate { dialog.Close(true); };
            dialog.KeyDown += (s, e) => {
                if (e.Key == Avalonia.Input.Key.Escape) { dialog.Close(false); e.Handled = true; }
                // Enter saves, Shift+Enter starts a new line.
                else if (e.Key == Avalonia.Input.Key.Enter && e.KeyModifiers == Avalonia.Input.KeyModifiers.None) { dialog.Close(true); e.Handled = true; }
            };
            dialog.Opened += delegate { noteInput.Focus(); };
            bool saved = await dialog.ShowDialog<bool>(this);
            noteDialog = null;
            if (!saved || book == null || n >= book.Count) return;
            if (!record.Marks.Contains(n)) record.Marks.Add(n);
            note = NoteFor(n);
            if (note == null) { note = new BookmarkNote { Page = n, Quote = quote }; record.Notes.Add(note); }
            note.Text = (noteInput.Text ?? "").Trim();
            if (marks) BuildNavList();
            UpdateStatus(); SaveSoon();
        }

        // Where reading is now, for the self-test: the page and the share of it above the reading area.
        public double PageOffset { get { return CurrentPlace().Offset; } }
        public void ScrollBy(double dip) { viewer.Offset = new Vector(viewer.Offset.X, Math.Max(0, viewer.Offset.Y + dip)); }
    }
}
