using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WRead {
    public partial class Reader {
        public void Go(int dest) {
            wheelTimer.Stop();
            int max=book.Count-1;
            // On an odd-numbered final spread the Next button stops at its last real page.
            int target=Clamp(dest,0,max);
            renderedBook=null; resumeCharacter=-1;
            page=target; pageOffset=0;
            if(pref.Remember) {record.Page=page;record.Offset=0;}
            // SyncNav lays out the contents list, which can apply a pending scroll of the reading area
            // and make the page strip report the old page. Jump to the target, not to whatever page now says.
            SyncNav(); UpdateStatus(); SaveSoon();
            if(strip!=null && pref.Layout==0) {strip.Jump(target,0);renderedBook=book;return;}
            Render();
            if(pref.Layout==0)return;
            UI<ScrollViewer>("Viewport").ScrollToTop(); UI<ScrollViewer>("Viewport").ScrollToLeftEnd();
        }
        void ToggleMark() {
            if(!record.Marks.Remove(page)) AddBookmark();
            else record.Notes.RemoveAll(note=>note.Page==page);
            if(marks) BuildNav(); UpdateStatus(); SaveSoon();
        }
        void BuildNav() {
            updating=true;
            var items=new List<NavItem>();
            if(marks) {
                foreach(int n in record.Marks.OrderBy(x=>x)) items.Add(new NavItem {Page=n, Number=(n+1).ToString(),Label=BookmarkLabel(n)});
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
        void SyncNav() {
            updating=true;
            var list=UI<ListBox>("Navigation");
            var items=(List<NavItem>)list.ItemsSource;
            var item=marks?items.FirstOrDefault(x=>x.Page==page):items.LastOrDefault(x=>x.Page<=page);
            list.SelectedItem=item; if(item!=null) list.ScrollIntoView(item);
            updating=false;
        }
    }
}
