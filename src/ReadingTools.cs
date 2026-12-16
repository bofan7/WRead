using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace WRead {
    sealed class ReadingPlace {
        public int Page, Character;
        public double Offset;
    }
    public partial class Reader {
        Book renderedBook;
        int resumeCharacter = -1;
        ReadingStyle defaultStyle;
        double scrollRemainder;
        readonly DispatcherTimer autoRead = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(32) };

        void WireReading() {
            pref.TextWidth=Clamp(pref.TextWidth,480,920);
            pref.ParagraphGap=Clamp(pref.ParagraphGap,0,48);
            UI<CheckBox>("AutoRead").Click+=delegate { ToggleScroll(); };
            UI<CheckBox>("OwnStyle").Click+=delegate {
                if(record.Style==null) { defaultStyle=CurrentStyle(); record.Style=CurrentStyle(); }
                else { record.Style=null; ApplyStyle(defaultStyle); }
                UpdateView();
            };
            UI<Button>("Mark").PreviewMouseRightButtonUp+=(s,e)=>{ e.Handled=true; EditNote(); };
            Window.PreviewMouseMove+=(s,e)=>{
                if(!fullScreen || ConverterOpen || restOpen) return;
                double y=e.GetPosition(Window).Y;
                var top=UI<Border>("TopBar");
                var bottom=UI<Border>("PageBar");
                top.Visibility=y<=10 || top.IsMouseOver?Visibility.Visible:Visibility.Collapsed;
                bottom.Visibility=y>=Window.ActualHeight-10 || bottom.IsMouseOver || UI<TextBox>("PageEntry").IsKeyboardFocused?Visibility.Visible:Visibility.Collapsed;
            };
            autoRead.Tick+=delegate {
                if(!Window.IsActive || restOpen || ConverterOpen || SearchOpen || Mouse.LeftButton==MouseButtonState.Pressed) return;
                var view=UI<ScrollViewer>("Viewport");
                if(view.VerticalOffset>=view.ScrollableHeight-.5) { StopScrolling(); return; }
                scrollRemainder+=UI<Slider>("ReadSpeed").Value*autoRead.Interval.TotalSeconds;
                int pixels=(int)scrollRemainder;
                scrollRemainder-=pixels;
                if(pixels>0) view.ScrollToVerticalOffset(view.VerticalOffset+pixels);
            };
        }
        void StopScrolling() {
            autoRead.Stop();
            scrollRemainder=0;
            UI<CheckBox>("AutoRead").IsChecked=false;
            UI<Slider>("ReadSpeed").Visibility=Visibility.Collapsed;
        }
        void ToggleScroll() {
            if(autoRead.IsEnabled || pref.Layout!=0) { StopScrolling(); return; }
            UI<CheckBox>("AutoRead").IsChecked=true;
            UI<Slider>("ReadSpeed").Visibility=Visibility.Visible;
            autoRead.Start();
        }
        void FitBars(double width) {
            var normal=width>=850?Visibility.Visible:Visibility.Collapsed;
            UI<TextBlock>("Wordmark").Visibility=normal;
            foreach(string name in new[]{"FullCaption","ConvertCaption","OpenCaption","SettingsCaption"})
                UI<TextBlock>(name).Visibility=width>=1100?Visibility.Visible:Visibility.Collapsed;
            UI<Slider>("ZoomSlider").Visibility=UI<Border>("SliderRule").Visibility=normal;
            UI<Button>("FullScreenBar").Visibility=UI<Border>("FullRule").Visibility=fullScreen?Visibility.Visible:Visibility.Collapsed;
            UI<StackPanel>("WordsPart").Visibility=book!=null && UI<TextBlock>("WordCount").Text.Length>0?normal:Visibility.Collapsed;
            ShowReadingTime();
        }
        ReadingStyle CurrentStyle() {
            return new ReadingStyle {FontSize=pref.FontSize,Width=pref.TextWidth,Paragraph=pref.ParagraphGap,
                Family=pref.BodyFamily,Serif=pref.Serif,Kai=pref.Kai,LineHeight=pref.LineHeight,Zoom=pref.Zoom,Layout=pref.Layout};
        }
        void ApplyStyle(ReadingStyle style) {
            if(style==null) return;
            pref.FontSize=Clamp(style.FontSize,13,30);
            pref.TextWidth=Clamp(style.Width,480,920);
            pref.ParagraphGap=Clamp(style.Paragraph,0,48);
            pref.BodyFamily=style.Family; pref.Kai=style.Kai; pref.Serif=style.Serif;
            pref.LineHeight=style.LineHeight>=1.35 && style.LineHeight<=2.4?style.LineHeight:1.85;
            pref.Zoom=style.Zoom>=-2 && style.Zoom<=0?style.Zoom:Clamp(style.Zoom,MinZoom,MaxZoom);
            pref.Layout=Clamp(style.Layout,0,2);
        }
        void SavePreferences() {
            if(record==null || record.Style==null) { pref.Save(); return; }
            ApplyStyle(defaultStyle);
            try { pref.Save(); } finally { ApplyStyle(record.Style); }
        }
        void ReadingOptions() {
            UI<TextBlock>("WidthLabel").Text=L("正文宽度","Text width");
            UI<TextBlock>("GapLabel").Text=L("段落间距","Paragraph spacing");
            int[] widths={540,640,780}, gaps={0,8,16};
            SetOptions("Widths",new[]{L("窄","Narrow"),L("标准","Normal"),L("宽","Wide")},Array.IndexOf(widths,pref.TextWidth),
                n=>{ pref.TextWidth=widths[n]; UpdateView(); });
            SetOptions("Gaps",new[]{L("原始","Default"),"8 px","16 px"},Array.IndexOf(gaps,pref.ParagraphGap),
                n=>{ pref.ParagraphGap=gaps[n]; UpdateView(); });
            var own=UI<CheckBox>("OwnStyle");
            own.Content=L("本书独立排版","Layout for this book");
            own.IsEnabled=!book.IsSample;
            own.IsChecked=record.Style!=null;
            var scroll=UI<CheckBox>("AutoRead");
            scroll.Content=L("自动滚动","Auto-scroll")+"  F8";
            scroll.IsEnabled=pref.Layout==0;
            if(!scroll.IsEnabled) StopScrolling();
            UI<Slider>("ReadSpeed").ToolTip=L("滚动速度","Scroll speed");
            UI<Button>("Mark").ToolTip=L("书签 (Ctrl+D) · 右键编辑备注","Bookmark (Ctrl+D) · Right-click to edit note");
        }
        static List<RichBlock> Paragraphs(string text) {
            return text.Split('\n').Select(line=>new RichBlock(BlockKind.Paragraph) {
                Continued=true, Inlines={new RichInline(line,InlineStyle.None)}
            }).ToList();
        }
        // A line at the top of the viewport stays there after reflow. In headers,
        // pictures and fixed-layout PDFs retain the fractional page position.
        int CharacterAtTop() {
            if(renderedBook!=book || book.IsPdf) return -1;
            var view=UI<ScrollViewer>("Viewport");
            var box=PageText(page,false);
            var rich=RichBody(PageElement(page));
            FrameworkElement body=box!=null?(FrameworkElement)box:rich;
            if(body==null || !body.IsArrangeValid || !body.IsDescendantOf(view)) return -1;
            var point=view.TranslatePoint(new Point(0,4),body);
            if(point.Y<0 || point.Y>=body.ActualHeight) return -1;
            point.X=1;
            return box!=null?box.GetCharacterIndexFromPoint(point,true):RichView.OffsetAt(rich,point);
        }
        void RestoreCharacter(int index) {
            if(index<0 || book.IsPdf || index>=book.Pages[page].Body.Length) return;
            var view=UI<ScrollViewer>("Viewport");
            int expected=page;
            view.UpdateLayout();
            if(expected!=page) return;
            var box=PageText(page,false);
            var rich=RichBody(PageElement(page));
            FrameworkElement body=box!=null?(FrameworkElement)box:rich;
            if(body==null || !body.IsDescendantOf(view)) return;
            Rect rect=box!=null?box.GetRectFromCharacterIndex(index):RichView.Rects(rich,index,1).FirstOrDefault();
            if(rect.IsEmpty || rect.Height<=0) return;
            double y=body.TranslatePoint(rect.TopLeft,view).Y;
            view.ScrollToVerticalOffset(view.VerticalOffset+y);
            view.UpdateLayout();
        }
        void StorePlace() {
            if(tab==null || record==null || book!=tab.Book) return;
            tab.Page=page; tab.Offset=pageOffset;
            tab.Character=CharacterAtTop();
            if(pref.Remember) {
                record.Character=tab.Character;
                record.Offset=pageOffset;
                record.Page=page;
            }
            if(record.Style!=null) record.Style=CurrentStyle();
        }
        ReadingPlace CurrentPlace() {
            var view=UI<ScrollViewer>("Viewport");
            return new ReadingPlace {Page=page,Character=CharacterAtTop(),
                Offset=strip!=null?pageOffset:view.VerticalOffset/Math.Max(1,view.ExtentHeight)};
        }
        void RememberJump() {
            tab.Back.Push(CurrentPlace());
            tab.Forward.Clear();
        }
        void JumpTo(int target) { RememberJump(); Go(target); }
        public void Travel(bool back) {
            var from=back?tab.Back:tab.Forward;
            if(from.Count==0) return;
            (back?tab.Forward:tab.Back).Push(CurrentPlace());
            var place=from.Pop();
            wheelTimer.Stop();
            StopScrolling();
            if(SearchOpen) CloseSearch();
            Go(place.Page);
            var view=UI<ScrollViewer>("Viewport");
            if(strip!=null) strip.Jump(place.Page,place.Offset);
            else view.ScrollToVerticalOffset(view.ExtentHeight*place.Offset);
            view.UpdateLayout();
            RestoreCharacter(place.Character);
        }
        string Excerpt() {
            var box=PageText(page,false);
            var rich=RichBody(PageElement(page));
            string text=Selection.Active?Selection.Text:box!=null?box.SelectedText:rich!=null?rich.Selection.Text:"";
            if(string.IsNullOrWhiteSpace(text)) {
                text=book.Pages[page].Body;
                int start=CharacterAtTop();
                if(start>0 && start<text.Length) text=text.Substring(start);
            }
            text=text.Trim().Replace("\r","").Replace("\n"," ");
            text=new string(text.Where(c=>!char.IsControl(c) && c!='\uffff' && c!='\ufffe').ToArray());
            if(text.Length<=100) return text;
            return text.Substring(0,char.IsHighSurrogate(text[99])?99:100)+"…";
        }
        void AddBookmark() {
            record.Marks.Add(page);
            record.Notes.Add(new BookmarkNote {Page=page,Quote=Excerpt()});
        }
        string BookmarkLabel(int n) {
            var note=record.Notes.FirstOrDefault(x=>x.Page==n);
            if(note!=null && !string.IsNullOrWhiteSpace(note.Text+note.Quote))
                return string.Join(" · ",new[]{note.Text,note.Quote}.Where(x=>!string.IsNullOrWhiteSpace(x)));
            return book.IsPdf?PageName(n):book.Pages[n].Heading;
        }
        Window ToolWindow(string title,FrameworkElement content) {
            var dialog=new Window {Title=title, Owner=Window, WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=Brush("Surface"),Foreground=Brush("Ink"),FontFamily=Window.FontFamily,FontSize=13,
                Width=420,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Content=content};
            dialog.SourceInitialized+=delegate { StyleTitleBar(dialog); };
            foreach(string key in ThemeColors.Keys) dialog.Resources[key]=Brush(key);
            dialog.Resources[typeof(Button)]=Window.Resources[typeof(Button)];
            dialog.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape) dialog.Close();};
            return dialog;
        }
        TextBox ToolInput() {
            return new TextBox {Background=Brush("Well"),Foreground=Brush("Ink"),CaretBrush=Brush("Ink"),
                BorderBrush=Brush("Line"),Padding=new Thickness(7),Margin=new Thickness(0,8,0,8)};
        }
        void EditNote() {
            StopScrolling();
            var note=record.Notes.FirstOrDefault(x=>x.Page==page);
            string quote=note==null?Excerpt():note.Quote;
            var panel=new StackPanel {Margin=new Thickness(18)};
            panel.Children.Add(Text(quote,13,"Muted"));
            var input=ToolInput(); input.Text=note==null?"":note.Text;
            System.Windows.Automation.AutomationProperties.SetName(input,L("书签备注","Bookmark note"));
            input.TextWrapping=TextWrapping.Wrap; input.MaxLength=500; input.MaxHeight=160;
            panel.Children.Add(input);
            var save=new Button {Content=L("保存","Save"),Background=Brush("Tint"),Foreground=Brush("Accent"),IsDefault=true,Padding=new Thickness(10,6,10,6)};
            panel.Children.Add(save);
            var dialog=ToolWindow(L("书签备注","Bookmark note"),panel);
            save.Click+=delegate { dialog.DialogResult=true; };
            dialog.Loaded+=delegate { input.Focus(); };
            if(dialog.ShowDialog()!=true) return;
            if(!record.Marks.Contains(page)) record.Marks.Add(page);
            if(note==null) { note=new BookmarkNote{Page=page,Quote=quote}; record.Notes.Add(note); }
            note.Text=input.Text.Trim();
            if(marks) BuildNav();
            UpdateStatus(); SaveSoon();
        }
        void Shelf() {
            var panel=new StackPanel {Margin=new Thickness(14)};
            var search=ToolInput(); panel.Children.Add(search);
            var list=new ListBox {Height=300,Background=Brush("Surface"),Foreground=Brush("Ink"),BorderThickness=new Thickness(0)};
            panel.Children.Add(list);
            var dialog=ToolWindow(L("本地书架","Library"),panel);
            Action filter=()=>{
                list.Items.Clear();
                foreach(var h in pref.Recent.Where(x=>x.Path!="@field-notes" && (x.Title+" "+x.Path).IndexOf(search.Text,StringComparison.OrdinalIgnoreCase)>=0))
                    list.Items.Add(new ListBoxItem {Content=h.Title+"   ·   "+PageName(h.Page),ToolTip=h.Path,Tag=h.Path,Padding=new Thickness(6)});
                if(list.Items.Count>0) list.SelectedIndex=0;
            };
            filter();
            System.Windows.Automation.AutomationProperties.SetName(search,L("搜索书名或路径","Search title or path"));
            search.TextChanged+=delegate {filter();};
            Action open=()=>{if(list.SelectedItem!=null)dialog.DialogResult=true;};
            list.MouseDoubleClick+=(s,e)=>{
                if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject)!=null) open();
            };
            dialog.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Enter) open();
                if(e.Key==Key.Down && search.IsKeyboardFocused) list.Focus();
            };
            dialog.Loaded+=delegate {search.Focus();};
            if(dialog.ShowDialog()==true) OpenFromUi((string)((ListBoxItem)list.SelectedItem).Tag);
        }
    }
}
