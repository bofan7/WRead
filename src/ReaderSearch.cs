using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WRead {
    public partial class Reader {
        // Search: matches for searchedQuery in searchedBook, and the one shown (-1 until one is chosen).
        // results lists the same matches for the list under the search box; resultsOpen is whether that list is wanted.
        public const int MaxHits = 9999; // Preview rows only. Navigation uses the entire index.
        SearchIndex hits = new SearchIndex();
        List<SearchResult> results = new List<SearchResult>();
        bool resultsOpen;
        int hitIndex = -1, searchVersion;
        string searchedQuery;
        Book searchedBook;
        readonly DispatcherTimer searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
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
            if(searchedQuery!=box.Text || searchedBook!=book) RunSearch();
            ShowResults(true);
        }
        public void CloseSearch() {
            searchTimer.Stop(); ++searchVersion; searching=false;
            hits=new SearchIndex(); hitIndex=-1; searchedQuery=null; searchedBook=null;
            SetResults(new List<SearchResult>());
            MarkPages();
            UI<Border>("SearchBar").Visibility=Visibility.Collapsed;
            Keyboard.ClearFocus();
        }
        // F3 and Shift+F3 may arrive while the list is still being prepared.
        int pendingDirection;
        bool searching;
        async void RunSearch(int direction = 0) {
            pendingDirection=direction;
            searching=true;
            searchTimer.Stop();
            string query=UI<TextBox>("SearchBox").Text;
            var current=book;
            int version=++searchVersion;
            // The old list stays up while searching, so it does not flicker between keystrokes.
            hits=new SearchIndex(); hitIndex=-1; searchedQuery=query; searchedBook=current;
            MarkPages();
            var rows=new List<SearchResult>();
            if(query.Length>0) {
                UI<TextBlock>("SearchCount").Text=L("搜索中…","Searching…");
                // A PDF's text is read in the background after it opens; wait for all of it.
                if(current.Pdf!=null && !current.PdfTextRead.IsCompleted) {
                    UI<TextBlock>("SearchCount").Text=L("正在读取 PDF 文字…","Reading the PDF's text…");
                    await current.PdfTextRead;
                    if(version!=searchVersion || query!=UI<TextBox>("SearchBox").Text) return;
                }
                var done=await Task.Run(()=>{ var found=new SearchIndex(current, query); return Tuple.Create(found,current.Results(found.First(MaxHits),query.Length)); });
                if(version!=searchVersion || query!=UI<TextBox>("SearchBox").Text) return;
                hits=done.Item1; rows=done.Item2;
            }
            searching=false;
            SetResults(rows);
            SearchStatus();
            if(pendingDirection!=0) FindNext(pendingDirection); else MarkPages();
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
            if(searchedQuery!=UI<TextBox>("SearchBox").Text || searchedBook!=book) { RunSearch(direction); return; }
            if(searching) { pendingDirection=direction; return; }
            if(hits.Count==0) return;
            int next;
            if(hitIndex>=0) next=(hitIndex+direction+hits.Count)%hits.Count;
            else if(direction>0) { next=hits.FirstOnPage(page); if(next==hits.Count) next=0; }
            else { next=hits.FirstOnPage(page)-1; if(next<0) next=hits.Count-1; }
            ShowResult(next);
        }
        // Goes to match number index (a result clicked in the list, or the next one) and puts the list away.
        public void ShowResult(int index) {
            if(index<0 || index>=hits.Count || searchedQuery!=UI<TextBox>("SearchBox").Text) return;
            if(hitIndex<0) RememberJump();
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
            // Distinguish extraction errors from a page without a text layer.
            bool noText=book.Pdf!=null && book.PdfTextRead.IsCompleted && !book.PdfHasText;
            var count=UI<TextBlock>("SearchCount");
            if(query.Length==0) count.Text="";
            else if(hits.Count>0) {
                count.Text=(hitIndex<0?"":(hitIndex+1)+" / ")+hits.Count+(hitIndex<0?L(" 个结果"," results"):"");
                if(book.PdfTextFailed) count.Text+=L(" · 部分页面提取失败"," · Partial PDF text");
            } else if(book.PdfTextFailed) count.Text=L("PDF 文字提取不完整","Incomplete PDF text extraction");
            else count.Text=noText?L("此 PDF 没有文字（可能是扫描件）","This PDF has no text (scanned?)"):L("无结果","No results");
            UI<Button>("SearchPrev").IsEnabled=UI<Button>("SearchNext").IsEnabled=hits.Count>0;
        }
        // Search matches on a PDF page; the current one is darker.
        void MarkPdf(PdfTextLayer layer,int n) {
            var starts=new List<int>(); int current=-1;
            if(searchedBook==book && searchedQuery!=null) {
                for(int i=hits.FirstOnPage(n);i<hits.FirstOnPage(n+1);i++) { starts.Add(hits[i].Start); if(i==hitIndex) current=hits[i].Start; }
            }
            layer.Mark(starts,searchedQuery==null?0:searchedQuery.Length,current,Brush("Accent"));
        }
        // Marks every match in one of a page's text boxes; the current match is darker.
        void Mark(TextBox box,int n) {
            bool heading=(string)box.Tag=="heading";
            var starts=new List<int>();
            int current=-1;
            if(searchedBook==book && searchedQuery!=null) {
                // TextRuns clips a negative start at the page boundary.
                if(!heading && hits.Continuation(n)>0) {
                    int start=hits.Continuation(n)-searchedQuery.Length;
                    starts.Add(start);
                    if(start==-1) current=int.MinValue;
                    if(hitIndex==hits.FirstOnPage(n)-1) current=start;
                }
                for(int i=hits.FirstOnPage(n);i<hits.FirstOnPage(n+1);i++) {
                    if(hits[i].InHeading!=heading) continue;
                    starts.Add(hits[i].Start);
                    if(i==hitIndex) current=hits[i].Start;
                }
            }
            MatchMarks.Set(box,starts,searchedQuery==null?0:searchedQuery.Length,current,Brush("Accent"));
        }
        // Marks the matches in a formatted page body; the current one is darker.
        void MarkRich(RichPage rich,int n) {
            var all=new List<Rect>(); var now=new List<Rect>();
            if(searchedBook==book && searchedQuery!=null && rich.IsLoaded && n<book.Count) {
                if(hits.Continuation(n)>0)
                    (hitIndex==hits.FirstOnPage(n)-1?now:all).AddRange(RichView.Rects(rich,0,Math.Min(hits.Continuation(n),book.Pages[n].Body.Length)));
                for(int i=hits.FirstOnPage(n);i<hits.FirstOnPage(n+1);i++) {
                    if(hits[i].InHeading) continue;
                    (i==hitIndex?now:all).AddRange(RichView.Rects(rich,hits[i].Start,Math.Min(searchedQuery.Length,book.Pages[n].Body.Length-hits[i].Start)));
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
    }
}
