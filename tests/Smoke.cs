using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WRead;

class Smoke {
    static void Check(bool ok,string name) {
        if(!ok)throw new Exception(name);
        Console.WriteLine("PASS "+name);
    }
    static void Add(ZipArchive zip,string path,string xml) {
        using(var output=new StreamWriter(zip.CreateEntry(path).Open(),new UTF8Encoding(false)))output.Write(xml);
    }
    static void Fixtures(string dir) {
        File.WriteAllText(Path.Combine(dir,"book.txt"),"第一章 天色\n"+string.Concat(Enumerable.Repeat("银杏树旁的风。",400))+"\n第二章 雨后\n正文",Encoding.GetEncoding(936));
        using(var zip=ZipFile.Open(Path.Combine(dir,"book.epub"),ZipArchiveMode.Create)) {
            Add(zip,"META-INF/container.xml","<container><rootfile full-path='OPS/book.opf'/></container>");
            Add(zip,"OPS/book.opf","<package><metadata><title>测试书</title></metadata><manifest><item id='b' href='b.xhtml' media-type='application/xhtml+xml'/><item id='a' href='a.xhtml' media-type='application/xhtml+xml'/></manifest><spine><itemref idref='a'/><itemref idref='b'/></spine></package>");
            Add(zip,"OPS/a.xhtml","<html><body><h1>第一章</h1><p>第一段文字</p></body></html>");
            Add(zip,"OPS/b.xhtml","<html><body><h1>第二章</h1><p>第二段文字</p></body></html>");
        }
        var pdf=new StringBuilder("%PDF-1.4\n");
        var draw="0.1 0.5 0.2 rg 30 30 160 210 re f";
        string[] blocks={"<< /Type /Catalog /Pages 2 0 R >>","<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 420] /Contents 5 0 R /Resources << >> >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 300] /Contents 5 0 R /Resources << >> >>",
            "<< /Length "+draw.Length+" >>\nstream\n"+draw+"\nendstream"};
        var offsets=new StringBuilder("0000000000 65535 f \n");
        for(int i=0;i<blocks.Length;i++){offsets.Append(pdf.Length.ToString("D10")+" 00000 n \n");pdf.Append((i+1)+" 0 obj\n"+blocks[i]+"\nendobj\n");}
        int pos=pdf.Length;pdf.Append("xref\n0 6\n"+offsets+"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n"+pos+"\n%%EOF");
        File.WriteAllText(Path.Combine(dir,"book.pdf"),pdf.ToString(),Encoding.ASCII);
    }
    static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject d) {
        yield return d;
        foreach(var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
            foreach(var x in Descendants(child)) yield return x;
    }
    static IEnumerable<DependencyObject> VisualDescendants(DependencyObject d) {
        yield return d;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(d);i++)
            foreach(var x in VisualDescendants(VisualTreeHelper.GetChild(d,i))) yield return x;
    }
    static void Fire(ButtonBase b) { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,b)); }
    static async Task CheckPageMenu(Reader reader,bool select) {
        await reader.Window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var body=VisualDescendants(reader.UI<StackPanel>("Pages")).OfType<TextBox>().First(box=>Equals(box.Tag,"body"));
        body.Select(0,select?1:0);
        var menu=body.ContextMenu;
        menu.PlacementTarget=body;
        menu.IsOpen=true;
        try {
            await reader.Window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            menu.UpdateLayout();
            var panel=VisualDescendants(menu).OfType<Border>().First();
            var copy=(MenuItem)menu.Items[0];
            var all=(MenuItem)menu.Items[1];
            var shortcut=VisualDescendants(all).OfType<TextBlock>().First(t=>t.Text=="Ctrl+A");
            var resources=reader.Window.Resources;
            var bar=reader.UI<Border>("TopBar");
            Check(panel.Background==bar.Background && panel.BorderBrush==bar.BorderBrush
                && panel.Background==resources["Surface"]
                && all.Foreground==resources[all.IsHighlighted?"Accent":"Ink"]
                && shortcut.Foreground==resources[all.IsHighlighted?"Accent":"Muted"]
                && copy.IsEnabled==select && (select || copy.Foreground==resources["Muted"]),
                "page menu matches the toolbar palette and current selection");
        } finally { menu.IsOpen=false; }
    }
    static void Layout(Grid root,int width,int height) {
        root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
    }
    static void Screenshot(Grid root,string path) {
        var b=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        b.Render(root);
        var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b));
        using(var f=File.Create(path))png.Save(f);
    }
    static string Long(string s) { return string.Concat(Enumerable.Repeat(s,40)); }
    static string Headings(string text) { return string.Join(" | ",Chapters.Split(text,"书名").Select(c=>c.Heading)); }
    static void ChapterChecks() {
        string[][] yes={
            new[]{"第一章 天色","第一章 天色"},new[]{"第12章：雨后","第12章：雨后"},new[]{"第 3 章 风","第 3 章 风"},
            new[]{"第一百二十三章","第一百二十三章"},new[]{"第壹章 起","第壹章 起"},new[]{"第十二回 宝玉","第十二回 宝玉"},
            new[]{"第二卷 风起","第二卷 风起"},new[]{"第一部分 总论","第一部分 总论"},new[]{"第三节","第三节"},
            new[]{"第１２章 全角","第１２章 全角"},new[]{"第一章天色","第一章天色"},new[]{"第二卷 风起 第一章 少年","第二卷 风起 第一章 少年"},
            new[]{"　　第五章　归来","第五章 归来"},new[]{"【第六章】夜行","第六章 夜行"},new[]{"===第七章 风===","第七章 风"},
            new[]{"★ 第八章 ★","第八章"},new[]{"\uFEFF第一章 开头","第一章 开头"},
            new[]{"卷三 江湖","卷三 江湖"},new[]{"上卷","上卷"},new[]{"序章 少年","序章 少年"},new[]{"楔子","楔子"},
            new[]{"番外一 春","番外一 春"},new[]{"后记","后记"},new[]{"尾声","尾声"},new[]{"目 录","目 录"},
            new[]{"Chapter 1","Chapter 1"},new[]{"CHAPTER 12: The End","CHAPTER 12: The End"},new[]{"Chapter Twenty-One","Chapter Twenty-One"},
            new[]{"Chapter 3 The Storm","Chapter 3 The Storm"},new[]{"Part IV","Part IV"},new[]{"Book One","Book One"},
            new[]{"Prologue","Prologue"},new[]{"Epilogue: Home","Epilogue: Home"}};
        foreach(var c in yes)Check(Chapters.Heading(c[0])==c[1],"heading "+c[0].Trim()+" -> "+Chapters.Heading(c[0]));
        string[] no={"第二天他醒了。","第一次见面，她笑了","第三回合下来，他已经喘不过气","第一章写得很好，我觉得",
            "前言不搭后语","后记得他说过的话","序号：1","上部分是红色","chapter 3 explains this","Part of the problem",
            "Book I was reading","Introduction to algorithms","第一章 "+new string('长',70),"一、准备材料","1. 打开文件"};
        foreach(var s in no)Check(Chapters.Heading(s)==null,"not a heading: "+s);

        Check(Headings("一\n"+Long("风吹过。")+"\n二\n"+Long("雨落下。")+"\n三\n"+Long("天晴了。"))=="一 | 二 | 三",
            "bare Chinese numbers in order become chapters");
        Check(Headings("001 初遇\n"+Long("风吹过。")+"\n002 重逢\n"+Long("雨落下。")+"\n003 离别\n"+Long("天晴了。"))=="001 初遇 | 002 重逢 | 003 离别",
            "zero-padded numbered chapters");
        Check(Headings("开头"+Long("字。")+"\n1. 打开\n2. 关闭\n3. 退出\n"+Long("字。"))=="书名","short numbered list stays in the text");
        Check(Headings("一、甲\n"+Long("风吹过。")+"\n三、乙\n"+Long("风吹过。")+"\n一、丙\n"+Long("风吹过。")+"\n二、丁\n"+Long("风吹过。"))=="书名",
            "numbering that keeps restarting is not chapters");
        Check(Headings("第一章 开始\n"+Long("字。")+"\n一、甲\n短\n二、乙\n短\n三、丙\n短")=="第一章 开始","sections inside a chapter stay in the text");
        var toc=Chapters.Split("书名\n目录\n第一章 甲\n第二章 乙\n\n第三章 丙\n第一章 甲\n正文甲\n第二章 乙\n正文乙\n第三章 丙\n正文丙","书名");
        Check(toc.Count==5 && toc[1].Heading=="目录" && toc[1].Body=="第一章 甲\n第二章 乙\n第三章 丙" && toc[2].Body=="正文甲",
            "table of contents folded into one page: "+string.Join(" | ",toc.Select(c=>c.Heading)));
        var volume=Chapters.Split("第一卷 风起\n第一章 少年\n正文","书名");
        Check(volume.Count==2 && volume[0].Heading=="第一卷 风起" && volume[0].Body=="" && volume[1].Body=="正文","volume title page");
        var twice=Chapters.Split("第一章 天色\n\n第一章 天色\n正文","书名");
        Check(twice.Count==1 && twice[0].Body=="正文","heading repeated on the next line is kept once");
        var front=Chapters.Split("作者：某人\n第一章 甲\n正文","书名");
        Check(front.Count==2 && front[0].Heading=="书名" && !front[0].Detected && front[1].Detected,"text before the first chapter");
    }
    // Clipboard managers can hold the clipboard briefly, so retry a few times.
    static async Task Retry(Action set) {
        for(int i=0;i<10;i++){ bool ok=false; try{set();ok=true;}catch(System.Runtime.InteropServices.COMException){} if(ok)return; await Task.Delay(50); }
    }
    static void TimerChecks() {
        var p=new Preferences();
        var now=new DateTime(2026,3,10,21,0,0);var clock=TimeSpan.Zero;
        var t=new ReadingTimer(p,()=>now,()=>clock);
        Action<double> pass=s=>{clock+=TimeSpan.FromSeconds(s);now=now.AddSeconds(s);};
        pass(5);t.Flush();
        Check(t.Today==TimeSpan.Zero,"timer counts nothing while stopped");
        t.Update(true);for(int i=0;i<90;i++){pass(1);t.Flush();}
        Check(t.Today==TimeSpan.FromSeconds(90) && ReadingTimer.Format(t.Today)=="1 分钟","timer counts running seconds");
        t.Update(false);pass(600);t.Flush();t.Update(true);
        Check(t.Today==TimeSpan.FromSeconds(90),"time in the background is not counted");
        pass(3600);t.Flush();
        Check(t.Today==TimeSpan.FromSeconds(90)+ReadingTimer.MaxStep,"a long gap such as sleep counts at most "+ReadingTimer.MaxStep.TotalSeconds+" s");
        now=new DateTime(2026,3,11,1,59,0);
        for(int i=0;i<30;i++){pass(1);t.Flush();}
        Check(p.ReadingDay=="2026-03-10" && t.Today.TotalSeconds>=120,"reading after midnight counts for the evening before");
        now=new DateTime(2026,3,11,2,0,5);clock+=TimeSpan.FromSeconds(1);t.Flush();
        Check(p.ReadingDay=="2026-03-11" && t.Today==TimeSpan.FromSeconds(1),"the day resets at 2:00: "+t.Today.TotalSeconds);
        Check(ReadingTimer.Format(TimeSpan.FromMinutes(65))=="1 小时 05 分" && ReadingTimer.Format(TimeSpan.Zero)=="0 分钟","reading time format");
        // Time since the last eye break
        var bp=new Preferences();var bclock=TimeSpan.Zero;var bt=new ReadingTimer(bp,()=>now,()=>bclock);
        Action<double> step=s=>{bclock+=TimeSpan.FromSeconds(s);bt.Flush();};
        bt.Update(true);for(int i=0;i<1800;i++)step(1);
        Check(bt.SinceBreak==TimeSpan.FromMinutes(30),"reading time since the last break adds up");
        bt.Update(false);step(300);bt.Update(true);
        Check(bt.SinceBreak==TimeSpan.FromMinutes(30),"a short time away is not a break");
        bt.Update(false);step(600);bt.Update(true);
        Check(bt.SinceBreak==TimeSpan.Zero,"ten minutes away counts as a break");
        bt.Update(false);bclock+=TimeSpan.FromHours(2);bt.Update(true);
        Check(bt.SinceBreak==TimeSpan.Zero,"sleep counts as a break");
        double counted=bt.Today.TotalSeconds;bp.CountTime=false;
        for(int i=0;i<60;i++)step(1);
        Check(bt.Today.TotalSeconds==counted && bt.SinceBreak==TimeSpan.FromMinutes(1),"with counting off, today's time stays but the eye-rest timer still runs");
        bp.CountTime=true;
        var restarted=new ReadingTimer(p,()=>now,()=>TimeSpan.Zero);
        Check(restarted.Today==TimeSpan.FromSeconds(1),"today's time survives a restart");
        p.ReadingDay="2026-03-01";p.ReadingSeconds=5000;
        Check(restarted.Today==TimeSpan.Zero,"time saved on an earlier day starts again from zero");
    }
    // Two independent copies of the serializer and mutex, sharing only the settings folder.
    static int SaveFromChild(string dir) {
        var prefs=Preferences.Read(dir);
        var book=prefs.Recent.Single();
        book.Page=24;
        book.Marks.Add(12);
        book.Notes.Add(new BookmarkNote {Page=12,Text="child"});
        prefs.ReadingSeconds+=7;
        prefs.Save();
        return 0;
    }
    static void CheckSharedSettings(string dir) {
        var prefs=Preferences.Read(dir);
        var book=new History {Path="shared",Page=3};
        prefs.Recent.Add(book);
        prefs.ReadingDay="2026-12-15";
        prefs.ReadingSeconds=10;
        prefs.Save();
        var start=new ProcessStartInfo(typeof(Smoke).Assembly.Location,"--save-child \""+dir+"\"") {
            CreateNoWindow=true,UseShellExecute=false
        };
        using(var child=Process.Start(start)) {
            Check(child.WaitForExit(15000) && child.ExitCode==0,"second process saved the shared book");
        }
        book.Page=9;book.Offset=.5;book.Character=320;
        book.Marks.Add(5);
        prefs.ReadingSeconds+=11;
        prefs.Save();
        var result=Preferences.Read(dir);
        var saved=result.Recent.Single();
        Check(saved.Page==9 && saved.Character==320 && saved.Offset==.5 && result.ReadingSeconds==28
            && saved.Marks.OrderBy(n=>n).SequenceEqual(new[]{5,12}),"processes merge bookmarks and elapsed time");
        var stale=Preferences.Read(dir);
        saved.Offset=.7;saved.Character=500;
        saved.Marks.Remove(12);saved.Notes.Clear();result.Save();
        stale.Recent[0].Page=10;
        stale.Recent[0].Notes.Single().Text="edit in another window";
        stale.Save();
        saved=Preferences.Read(dir).Recent.Single();
        Check(saved.Page==10 && saved.Character==320 && saved.Offset==.5 && !saved.Notes.Any(),
            "a location stays together and a deleted bookmark leaves no orphaned note");
    }
    static async Task Run(string[] args) {
        ChapterChecks();TimerChecks();
        var dir=Path.Combine(Path.GetTempPath(),"WRead-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        CheckSharedSettings(Path.Combine(dir,"processes"));
        Fixtures(dir);var prefs=Preferences.Read(dir);
        var edgePath=Path.Combine(dir,"boundary.txt");
        File.WriteAllText(edgePath,new string('甲',1098)+"银河渡口"+new string('乙',35000));
        var boundary=await Book.Open(edgePath);
        var cross=new SearchIndex(boundary,"银河渡口");
        Check(cross.Count==1 && cross[0].Start==1098 && cross.Continuation(1)==2
            && boundary.Snippet(cross[0],4).Match=="银河渡口","search and preview across a text page break");
        var common=new SearchIndex(boundary,"乙");
        Check(common.Count==35000 && common.First(9999).Count==9999 && common[common.FirstOnPage(22)].Page==22,
            "navigation beyond the preview limit");
        var separate=new Book();
        separate.Pages.Add(new LeafPage("A","银河")); separate.Pages.Add(new LeafPage("B","渡口"));
        Check(separate.Find("银河渡口",10).Count==0,"no match across chapter boundaries");
        string folder=Path.Combine(dir,"concurrent");
        var one=Preferences.Read(folder);
        var two=Preferences.Read(folder);
        one.Recent.Add(new History {Path="demo",Page=8,Marks=new List<int>{1,3}});
        one.Save();two.FontSize=23;two.Save();
        var left=Preferences.Read(folder);
        var right=Preferences.Read(folder);
        Check(left.FontSize==23 && left.Recent.Single().Page==8,"two windows preserve history and settings");
        left.Recent[0].Marks.Remove(1);left.Save();
        right.Recent[0].Marks.Add(7);right.Save();
        Check(Preferences.Read(folder).Recent.Single().Marks.SequenceEqual(new[]{3,7}),"simultaneous bookmark add and removal");
        File.WriteAllText(Path.Combine(folder,"reader.xml"),"<damaged");
        var recovered=Preferences.Read(folder);
        Check(recovered.Recent.Single().Marks.SequenceEqual(new[]{3}),"restore last valid backup");
        recovered.Save();
        Check(Preferences.Read(folder).Recent.Single().Page==8,"repair settings after recovery");
        // Settings saved under the old LeafReader name carry over, and are then saved under the new one.
        var oldPrefs=new Preferences{DirectoryPath=Path.Combine(dir,"old"),FontSize=24};oldPrefs.Tabs.Add(@"C:\书\a.txt");oldPrefs.Save();
        var moved=Preferences.Read(Path.Combine(dir,"new"),Path.Combine(dir,"old"));
        Check(moved.FontSize==24 && moved.Tabs.Count==1 && moved.DirectoryPath==Path.Combine(dir,"new"),"settings from the LeafReader folder are read");
        moved.FontSize=20;moved.Save();
        Check(Preferences.Read(Path.Combine(dir,"new"),Path.Combine(dir,"old")).FontSize==20 && Preferences.Read(Path.Combine(dir,"old")).FontSize==24,
            "settings are then saved to the WRead folder, leaving the old one alone");
        var txt=await Book.Open(Path.Combine(dir,"book.txt"));
        Check(txt.Count>=3 && txt.Pages[0].Body.StartsWith("银杏") && txt.Pages.Last().Heading=="第二章 雨后","GBK TXT chapters and pagination");
        Check(txt.Pages[0].StartsChapter && !txt.Pages[1].StartsChapter,"long chapter continues on pages without a new start");
        var epub=await Book.Open(Path.Combine(dir,"book.epub"));
        Check(epub.Title=="测试书" && epub.Count==2 && epub.Pages[0].Body=="第一段文字","EPUB spine order and paragraphs");
        var pdf=await Book.Open(Path.Combine(dir,"book.pdf"));var img=await pdf.RenderPdf(0,320);
        Check(pdf.Count==2 && img.PixelWidth>=320 && Math.Abs(img.PixelHeight/(double)img.PixelWidth-1.4)<.01,"system PDF renderer with mixed page sizes");
        foreach(string ext in new[]{"txt","epub"}) {
            string path=Path.Combine(dir,"拖放 测试."+ext);
            File.Copy(Path.Combine(dir,"book."+ext),path);
            var launch=Program.Startup(new[]{path},Preferences.Read(dir));
            launch.Window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent,launch.Window));
            var wait=Stopwatch.StartNew();
            while(!launch.Window.Title.StartsWith(ext=="txt"?"拖放 测试":"测试书") && wait.ElapsedMilliseconds<4000)await Task.Delay(20);
            Check(wait.ElapsedMilliseconds<4000,"Explorer startup argument with spaces and Chinese: "+ext);
            launch.Window.Close();
        }
        var r=new Reader(prefs);
        r.Window.Width=1320;
        var root=r.UI<Grid>("Root");
        Fire(r.UI<Button>("SettingsToggle"));
        if(r.UI<Border>("Settings").Visibility!=Visibility.Visible) Fire(r.UI<Button>("SettingsToggle"));
        if(r.UI<Border>("Nav").Visibility!=Visibility.Visible) Fire(r.UI<Button>("NavToggle"));
        Layout(root,1320,775);
        await Task.Delay(350);Layout(root,1320,775);
        var view=r.UI<ScrollViewer>("Viewport");var pages=r.UI<StackPanel>("Pages");
        Check(pages.Children.Count==1 && pages.Children[0] is Canvas && view.ScrollableHeight>0,"continuous layout on startup");
        var logo=r.UI<Image>("AppLogo").Source as BitmapSource;
        Check(logo!=null && logo.PixelWidth==128 && Math.Abs(r.UI<Image>("AppLogo").ActualWidth-35)<1,
            "app logo loads from the embedded image: "+(logo==null?"none":logo.PixelWidth+" px, shown "+r.UI<Image>("AppLogo").ActualWidth));
        if(args.Length>0)Screenshot(root,Path.Combine(args[0],"day.png"));
        var strip=(Canvas)pages.Children[0];
        Check(strip.Children.Count>=2,"adjacent pages available while scrolling");
        var wheel=new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,-120);
        wheel.RoutedEvent=UIElement.PreviewMouseWheelEvent;view.RaiseEvent(wheel);
        for(int i=0;i<20;i++){await Task.Delay(20);Layout(root,1320,775);}
        Check(wheel.Handled && view.VerticalOffset>0,"wheel moves the continuous reading surface");
        double second=Canvas.GetTop(strip.Children[1])+60;
        view.ScrollToVerticalOffset(second); Layout(root,1320,775);await Task.Delay(100);
        Check(r.UI<TextBox>("PageEntry").Text=="2","scroll across page boundary updates current page");
        double offset=view.VerticalOffset;
        view.ScrollToVerticalOffset(offset-30);Layout(root,1320,775);await Task.Delay(60);
        Check(view.VerticalOffset<offset,"reverse scroll");
        // Selectable page text
        Func<TextBox> bodyBox=()=>((Canvas)pages.Children[0]).Children.OfType<FrameworkElement>()
            .SelectMany(p=>Descendants(p)).OfType<TextBox>().OrderByDescending(t=>t.Text.Length).First();
        var body=bodyBox();
        Check(body.IsReadOnly && body.Text.Length>20,"page text is a read-only selectable box");
        body.Focus();body.Select(0,6);body.Copy();
        string copied=null;
        // Clipboard managers can hold the clipboard briefly right after a copy.
        for(int i=0;i<20 && copied==null;i++){
            try{copied=Clipboard.GetText();}catch(System.Runtime.InteropServices.COMException){}
            if(copied==null)await Task.Delay(50);
        }
        Check(copied==body.Text.Substring(0,6),"copy selected text to clipboard");
        Check(body.ContextMenu!=null && body.ContextMenu.Items.Count==2,"right-click copy menu");
        Fire((Button)r.UI<UniformGrid>("Spacing").Children[0]);Layout(root,1320,775);await Task.Delay(50);Layout(root,1320,775);
        double tight=bodyBox().ActualHeight;
        Fire((Button)r.UI<UniformGrid>("Spacing").Children[2]);Layout(root,1320,775);await Task.Delay(50);Layout(root,1320,775);
        Check(bodyBox().ActualHeight>tight*1.2,"line spacing applies to selectable text");
        Check(bodyBox().FontFamily.Source==(prefs.Serif?Reader.SerifFonts:Reader.SansFonts),"body uses the paired Latin + Chinese font list");
        Fire((Button)r.UI<UniformGrid>("Fonts").Children[1]);Layout(root,1320,775);
        Check(!prefs.Serif && bodyBox().FontFamily.Source==Reader.SansFonts,"sans option switches the body font");
        Fire((Button)r.UI<UniformGrid>("Fonts").Children[2]);Layout(root,1320,775);
        Check(r.UI<UniformGrid>("Fonts").Children.Count==3 && prefs.Kai && bodyBox().FontFamily.Source==Reader.KaiFonts,"KaiTi option switches the body font");
        // GitHub's Windows Server image has no Chinese supplemental fonts; only desktop machines must have KaiTi.
        bool kaiInstalled=System.Windows.Media.Fonts.SystemFontFamilies.Any(f=>f.Source=="KaiTi"||f.Source=="STKaiti");
        if(!kaiInstalled && Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true")Console.WriteLine("SKIP a KaiTi font is installed (CI runner)");
        else Check(kaiInstalled,"a KaiTi font is installed");
        // Interface language: Chinese by default, English with the text-only button
        var langButton=r.UI<Button>("LangToggle");
        Check(!r.English && (string)langButton.Content=="EN" && langButton.Content is string && r.UI<TextBlock>("SizeValue")!=null
            && (string)r.Window.Resources["T.Open"]=="打开文件","Chinese is the default language");
        Fire(langButton);Layout(root,1320,775);
        Func<string> optionText=()=>string.Join(",",r.UI<UniformGrid>("Fonts").Children.OfType<Button>().Select(b=>b.Content as string));
        Check(r.English && prefs.Language=="en" && (string)langButton.Content=="中" && (string)r.Window.Resources["T.Open"]=="Open"
            && optionText()=="Serif,Sans,Kai" && r.UI<TextBlock>("MeterText").Text.StartsWith("Progress") && r.UI<TextBlock>("ReadingTime").Text.StartsWith("Today"),
            "the language button switches the interface to English: "+optionText());
        Check(ReadingTimer.Format(TimeSpan.FromMinutes(65))=="1 h 05 min","English time format");
        // Every text in the layout comes from the language table, so nothing is left in Chinese.
        var chinese=new System.Text.RegularExpressions.Regex("[\u4e00-\u9fff]");
        // The language button's own tip is written in the language it switches to, so a reader who cannot read the current one finds it.
        var leftover=UiText.All.Where(row=>row[0]!="LangTip" && chinese.IsMatch(row[2])).Select(row=>row[0]).ToList();
        Check(leftover.Count==0 && UiText.All.All(row=>r.Window.Resources["T."+row[0]] as string==row[2]),"every interface text has an English version: "+string.Join(",",leftover));
        Fire(langButton);Layout(root,1320,775);
        Check(!r.English && prefs.Language=="zh" && (string)r.Window.Resources["T.Open"]=="打开文件" && optionText()=="宋体,黑体,楷体","switching back restores Chinese");
        Fire((Button)r.UI<UniformGrid>("Fonts").Children[0]);Layout(root,1320,775);
        Check(prefs.Serif && !prefs.Kai && bodyBox().FontFamily.Source==Reader.SerifFonts,"serif option switches back");
        Fire((Button)r.UI<UniformGrid>("Spacing").Children[1]);
        // Word-style zoom
        r.ChangeZoom(10);int z1=prefs.Zoom;
        Check(z1%10==0 && z1>0,"zoom step snaps to 10%: "+z1);
        var slider=r.UI<Slider>("ZoomSlider");
        slider.Value=50;Check(prefs.Zoom==100,"slider centre is 100%");
        slider.Value=100;Check(prefs.Zoom==Reader.MaxZoom,"slider right end is max zoom");
        slider.Value=0;Check(prefs.Zoom==Reader.MinZoom,"slider left end is min zoom");
        await Task.Delay(300);Layout(root,1320,775);
        Check((string)r.UI<Button>("ZoomPercent").Content==Reader.MinZoom+"%","zoom readout");
        for(int i=0;i<40;i++)r.ChangeZoom(10);
        Check(prefs.Zoom==Reader.MaxZoom,"zoom in clamps at max");
        for(int i=0;i<8;i++){await Task.Delay(60);Layout(root,1320,775);}
        Check(view.ScrollableWidth>0 && Math.Abs(view.HorizontalOffset-view.ScrollableWidth/2)<view.ScrollableWidth*.1+2,
            "zoomed-in page stays centred horizontally");
        r.ChangeZoom(-1000);Check(prefs.Zoom==Reader.MinZoom,"zoom out clamps at min");
        prefs.Zoom=0;Fire((Button)r.UI<UniformGrid>("Spacing").Children[1]);Layout(root,1320,775);
        // Full screen
        bool settingsShown=r.UI<Border>("Settings").Visibility==Visibility.Visible;
        r.ToggleFullScreen();Layout(root,1320,775);
        Check(r.IsFullScreen && r.Window.WindowStyle==WindowStyle.None && r.Window.WindowState==WindowState.Maximized
            && r.UI<Border>("TopBar").Visibility==Visibility.Collapsed && r.UI<Border>("Nav").Visibility==Visibility.Collapsed
            && r.UI<Border>("Settings").Visibility==Visibility.Collapsed,"full screen hides window chrome and panels");
        r.ToggleFullScreen();Layout(root,1320,775);
        Check(!r.IsFullScreen && r.Window.WindowStyle==WindowStyle.SingleBorderWindow && r.UI<Border>("TopBar").Visibility==Visibility.Visible
            && (r.UI<Border>("Settings").Visibility==Visibility.Visible)==settingsShown,"leaving full screen restores layout");
        r.Window.WindowState=WindowState.Normal;
        // Dragging the navigation edge
        r.UI<Thumb>("NavSplitter").RaiseEvent(new DragStartedEventArgs(0,0));
        r.ResizeNav(300);r.EndNavResize();Layout(root,1320,775);
        Check(r.UI<Border>("Nav").ActualWidth==300 && prefs.NavWidth==300,"drag widens navigation");
        r.ResizeNav(50);Layout(root,1320,775);
        Check(r.UI<Border>("Nav").Visibility==Visibility.Collapsed && r.NavWidth==0,"drag past the edge hides navigation");
        r.ResizeNav(130);Layout(root,1320,775);
        Check(r.UI<Border>("Nav").Visibility==Visibility.Visible && r.NavWidth==Reader.NavMin,"drag back out shows navigation at minimum width");
        r.ResizeNav(5000);Check(r.NavWidth==Reader.NavMax,"navigation width clamps at maximum");
        r.ResizeNav(240);r.EndNavResize();
        r.UI<Thumb>("NavSplitter").RaiseEvent(new DragStartedEventArgs(0,0));
        r.ResizeNav(20);r.EndNavResize();Layout(root,1320,775);
        Check(r.NavWidth==0 && r.UI<Border>("Nav").Visibility==Visibility.Collapsed,"drag ending hidden leaves navigation hidden");
        Fire(r.UI<Button>("NavToggle"));Layout(root,1320,775);
        Check(r.NavWidth==240,"toggle restores the width from before hiding");
        r.ResizeNav(260);r.EndNavResize();
        for(int i=0;i<60 && Preferences.Read(dir).NavWidth!=260;i++)await Task.Delay(50);
        Check(Preferences.Read(dir).NavWidth==260,"navigation width is saved");
        Fire(r.UI<Button>("Mark")); Fire(r.UI<Button>("MarksTab"));
        Check(r.UI<ListBox>("Navigation").Items.Count==1,"bookmark under cursor page");
        r.Go(0);Fire(r.UI<Button>("ContentsTab"));
        Fire((Button)r.UI<UniformGrid>("Themes").Children[2]);Layout(root,1320,775);
        if(args.Length>0)Screenshot(root,Path.Combine(args[0],"night.png"));
        Check(prefs.Theme==2,"night palette");
        r.UI<TextBox>("PaperHex").Text="#1a1B1c";r.UI<TextBox>("InkHex").Text="fFFFFF";
        Fire(r.UI<Button>("ApplyColors"));
        // Saving is debounced and any queued re-render restarts the timer, so poll instead of a fixed wait.
        for(int i=0;i<60 && Preferences.Read(dir).TextColors[2]!="#FFFFFF";i++)await Task.Delay(50);
        Check(Preferences.Read(dir).TextColors[2]=="#FFFFFF" && prefs.PaperColors[2]=="#1A1B1C","saved custom reading colors");
        r.UI<TextBox>("InkHex").Text="oops";Fire(r.UI<Button>("ApplyColors"));
        Check(r.UI<TextBlock>("ColorError").Visibility==Visibility.Visible && prefs.TextColors[2]=="#FFFFFF","invalid color preserves saved value");
        await r.Load(Path.Combine(dir,"book.pdf"));Layout(root,1320,775);
        // A drawn PDF page holds its picture and, over it, the page's text layer.
        Func<Image> pdfImage=()=>((Canvas)pages.Children[0]).Children.OfType<Border>().Select(x=>x.Child is Grid?((Grid)x.Child).Children.OfType<Image>().FirstOrDefault():null).FirstOrDefault(x=>x!=null);
        var timer=Stopwatch.StartNew();
        while(pdfImage()==null && timer.ElapsedMilliseconds<8000){await Task.Delay(60);Layout(root,1320,775);}
        Check(pdfImage()!=null,"PDF visible in continuous reader");
        var bitmap=(BitmapSource)pdfImage().Source;var pix=new byte[4];
        bitmap.CopyPixels(new Int32Rect(0,0,1,1),pix,4,0);
        Check(pix[0]==28 && pix[1]==27 && pix[2]==26,"PDF white paper remapped for night reading");
        Fire((Button)r.UI<UniformGrid>("Layouts").Children[2]);Layout(root,1320,775);
        Check(pages.Children.Count==2,"two-page layout");
        Fire((Button)r.UI<UniformGrid>("Layouts").Children[0]);await r.Load(Path.Combine(dir,"book.txt"));Layout(root,1320,775);
        r.Go(2);Fire(r.UI<Button>("Mark"));
        Func<bool> savedMark=()=>{var h=Preferences.Read(dir).Recent.FirstOrDefault(x=>x.Path.EndsWith(".txt"));return h!=null && h.Page==2 && h.Marks.Contains(2);};
        for(int i=0;i<60 && !savedMark();i++)await Task.Delay(50);
        var restored=Preferences.Read(dir);
        var last=restored.Recent.First(x=>x.Path.EndsWith(".txt"));
        Check(last.Page==2 && last.Marks.Contains(2) && restored.Theme==2,"persistent progress bookmarks and theme");
        await r.Load(Path.Combine(dir,"book.epub"));await r.Load(Path.Combine(dir,"book.txt"));Layout(root,1320,775);
        Check(r.UI<TextBox>("PageEntry").Text=="3","reopen resumes current page");
        // Selection across pages (book.txt: one long chapter over pages 0 and 1, then chapter two on page 2)
        r.Go(0);Layout(root,1320,775);await Task.Delay(50);Layout(root,1320,775);
        var b0=txt.Pages[0].Body;var b1=txt.Pages[1].Body;
        int ch2=txt.Pages.FindIndex(1,pg=>pg.StartsChapter);
        r.Selection.Select(new TextSpot(0,1,b0.Length-5),new TextSpot(ch2,1,2));Layout(root,1320,775);
        Check(ch2>1 && r.Selection.Text==b0.Substring(b0.Length-5)+"\n"+string.Concat(txt.Pages.Skip(1).Take(ch2-1).Select(pg=>pg.Body+"\n"))
            +txt.Pages[ch2].Heading+"\n"+txt.Pages[ch2].Body.Substring(0,2),
            "selection across pages joins each page's part, including the next chapter title: "+r.Selection.Text.Length);
        r.Selection.Select(new TextSpot(1,1,3),new TextSpot(0,1,b0.Length-4));
        Check(r.Selection.Text==b0.Substring(b0.Length-4)+"\n"+b1.Substring(0,3),"selection dragged upwards reads in page order");
        Func<int,TextBox> livePageBody=n=>((Canvas)pages.Children[0]).Children.OfType<Border>().Where(p=>p.Tag is int && (int)p.Tag==n)
            .SelectMany(p=>((StackPanel)p.Child).Children.OfType<TextBox>()).FirstOrDefault(t=>(string)t.Tag=="body");
        var marks0=SelectionMarks.Of(livePageBody(0));var marks1=SelectionMarks.Of(livePageBody(1));
        Check(marks0!=null && marks0.Start==b0.Length-4 && marks0.End==b0.Length && marks1!=null && marks1.Start==0 && marks1.End==3,"both pages show their part of the selection");
        // The painted lines must sit on the selected text, including with the reader's line spacing.
        var tb0=livePageBody(0);
        Func<TextBox,int,int,bool> onText=(box,from,to)=>{
            var runs=TextRuns.Of(box,from,to,false).ToList();
            Rect firstChar=box.GetRectFromCharacterIndex(from),lastChar=box.GetRectFromCharacterIndex(to-1);
            double c1=firstChar.Top+firstChar.Height/2,c2=lastChar.Top+lastChar.Height/2;
            return runs.Count>0 && runs[0].Top<=c1 && runs[0].Bottom>=c1 && runs[runs.Count-1].Top<=c2 && runs[runs.Count-1].Bottom>=c2
                && Math.Abs(runs[0].Left-firstChar.Left)<1;
        };
        Check(onText(tb0,b0.Length-300,b0.Length) && onText(tb0,b0.Length-4,b0.Length) && onText(tb0,40,90),"selection marks are drawn on the selected lines");
        var searchRuns=TextRuns.Of(tb0,b0.Length-300,b0.Length-298).ToList();
        Rect hitAt=tb0.GetRectFromCharacterIndex(b0.Length-300);
        Check(searchRuns.Count==1 && searchRuns[0].Top<=hitAt.Top+hitAt.Height/2 && searchRuns[0].Bottom>=hitAt.Top+hitAt.Height/2,"search marks are drawn on the matched text");
        livePageBody(1).Focus();
        Check(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null,livePageBody(1)),"copy is available for a selection across pages");
        System.Windows.Input.ApplicationCommands.Copy.Execute(null,livePageBody(1));
        string crossCopied=null;
        for(int i=0;i<20 && crossCopied==null;i++){ try{crossCopied=Clipboard.GetText();}catch(System.Runtime.InteropServices.COMException){} if(crossCopied==null)await Task.Delay(50); }
        Check(crossCopied==b0.Substring(b0.Length-4)+"\n"+b1.Substring(0,3),"Ctrl+C copies text from both pages");
        Fire((Button)r.UI<UniformGrid>("Spacing").Children[1]);Layout(root,1320,775);await Task.Delay(80);Layout(root,1320,775);
        Check(SelectionMarks.Of(livePageBody(0))!=null,"the selection is repainted when pages are rebuilt");
        r.Selection.Clear();
        Check(!r.Selection.Active && SelectionMarks.Of(livePageBody(0))==null && !System.Windows.Input.ApplicationCommands.Copy.CanExecute(null,livePageBody(1)),"clearing removes the marks");
        // Opening files from inside the app
        Check(r.DialogFolder==dir,"the open dialog starts in the current document's folder: "+r.DialogFolder);
        int tabsBefore=r.TabCount;
        var drop=new System.Collections.Specialized.StringCollection();drop.Add(Path.Combine(dir,"book.epub"));
        await Retry(()=>Clipboard.SetFileDropList(drop));
        Check(await r.PasteOpen() && r.Window.Title.StartsWith("测试书"),"Ctrl+V opens a file copied in Explorer");
        await Retry(()=>Clipboard.SetText("\""+Path.Combine(dir,"book.txt")+"\""));
        Check(await r.PasteOpen() && r.Window.Title.StartsWith("book"),"Ctrl+V opens a pasted file path");
        await Retry(()=>Clipboard.SetText("not a path"));
        Check(!await r.PasteOpen(),"pasting other text does nothing");
        // Back to where the later tab checks expect this book to be.
        r.Go(2);Layout(root,1320,775);
        var titles=((Canvas)pages.Children[0]).Children.OfType<FrameworkElement>().SelectMany(p=>Descendants(p)).OfType<TextBox>()
            .Where(t=>t.FontWeight==FontWeights.Bold).Select(t=>t.Text).ToList();
        Check(titles.Count==titles.Distinct().Count() && titles.Count<((Canvas)pages.Children[0]).Children.Count,
            "chapter title only on its first page: "+string.Join(" | ",titles));
        // Contents list scrolls in proportion to the wheel distance
        File.WriteAllText(Path.Combine(dir,"many.txt"),string.Concat(Enumerable.Range(1,80).Select(i=>"第"+i+"章 标题\n正文。\n")),Encoding.UTF8);
        await r.Load(Path.Combine(dir,"many.txt"));Layout(root,1320,775);
        var nav=r.UI<ListBox>("Navigation");Func<DependencyObject,ScrollViewer> findView=null;findView=d=>{for(int i=0;i<VisualTreeHelper.GetChildrenCount(d);i++){var c=VisualTreeHelper.GetChild(d,i);var v=c as ScrollViewer??findView(c);if(v!=null)return v;}return null;};var navView=findView(nav);
        Func<int,double> spin=delta=>{
            double before=navView.VerticalOffset;
            var e=new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,delta);
            e.RoutedEvent=UIElement.PreviewMouseWheelEvent;nav.RaiseEvent(e);Layout(root,1320,775);
            return navView.VerticalOffset-before;
        };
        double notch=spin(-120),nudge=spin(-12);
        int wheelLines=SystemParameters.WheelScrollLines;
        Check(navView.ScrollableHeight>notch*2 && (wheelLines<0 || Math.Abs(notch-wheelLines*Reader.NavWheelLine)<.5)
            && Math.Abs(nudge-notch/10)<.5,"contents list wheel scroll is proportional: "+notch+" / "+nudge);
        // Search (Ctrl+F)
        var manyBook=await Book.Open(Path.Combine(dir,"many.txt"));
        var found=manyBook.Find("第50章",100);
        Check(found.Count==1 && found[0].Page==49 && found[0].InHeading && found[0].Start==0,"search finds a chapter title");
        Check(manyBook.Find("标题",100).Count==80 && manyBook.Find("正文",10).Count==10 && manyBook.Find("",10).Count==0
            && Book.Sample().Find("银杏",100).Count>0 && txt.Find("天色",100).Count==1,"search counts, limit and empty term");
        Check(Book.Sample().Find("ABC",9).Count==0 && pdf.Find("a",9).Count==0,"no matches and PDF");
        // Word count as Word gives it: a Chinese character is one word, an English word or number is one, punctuation is none.
        Check(Book.CountWords("银杏，一枚秋天的折扇。")==9 && Book.CountWords("Ginkgo biloba, 1771 年命名。")==6
            && Book.CountWords("don't stop well-known")==3 && Book.CountWords("")==0,"word count");
        // many.txt: 80 chapters "第n章 标题" (5 words: 第, n, 章, 标, 题) each with the text "正文。" (2 words).
        Check(manyBook.WordCount()==80*(5+2),"book word count adds every page and chapter title: "+manyBook.WordCount());
        Check(Reader.WordsLabel(3456)=="3,456 字" && Reader.WordsLabel(123456)=="12.3 万字" && Reader.WordsLabel(2500000)=="250 万字","word count label: "+Reader.WordsLabel(123456));
        File.WriteAllText(Path.Combine(dir,"case.txt"),"Chapter 1\nThe Leaf and the leaf.\n",Encoding.UTF8);
        Check((await Book.Open(Path.Combine(dir,"case.txt"))).Find("LEAF",9).Count==2,"search ignores letter case");
        // Results list: the sentence around each match, with the chapter title above the first match of each chapter.
        Func<SearchResult,string> resultText=x=>(x.Chapter??"-")+"|"+x.Before+"["+x.Match+"]"+x.After;
        var quotes=new Book{Title="t"};
        quotes.Pages.Add(new LeafPage("第一章 四派","前一句。\n“白衣剑客则是天极门的弟子，虽然他没有动用天极门的独门武学。”他说。"));
        quotes.Pages.Add(new LeafPage("第一章 四派","下一页也有天极门。",false));
        quotes.Pages.Add(new LeafPage("第二章 长句",new string('甲',100)+"天极"+new string('乙',200)+"。"));
        var rows=quotes.Results(quotes.Find("天极",99),2);
        Check(rows.Count==4 && resultText(rows[0])=="第一章 四派|“白衣剑客则是[天极]门的弟子，虽然他没有动用天极门的独门武学。”"
            && resultText(rows[1])=="-|“白衣剑客则是天极门的弟子，虽然他没有动用[天极]门的独门武学。”","a result shows its whole sentence: "+resultText(rows[0])+" / "+resultText(rows[1]));
        Check(resultText(rows[2])=="-|下一页也有[天极]门。","a chapter that goes on to the next page has its title once: "+resultText(rows[2]));
        Check(resultText(rows[3])=="第二章 长句|…"+new string('甲',Book.SnippetBefore)+"[天极]"+new string('乙',Book.SnippetAfter)+"…","a long sentence is cut around the match: "+resultText(rows[3]));
        var asked=new Book{Title="t"}; asked.Pages.Add(new LeafPage("章","他问：“去哪？”她说天极门。"));
        asked.Pages.Add(new LeafPage("Two","He left. \"Who?\" she asked. Then rain."));
        Check(resultText(asked.Results(asked.Find("天极",9),2)[0])=="章|她说[天极]门。" && resultText(asked.Results(asked.Find("she",9),3)[0])=="Two|[she] asked.",
            "a quote closing the sentence before is left out");
        var searchBox=r.UI<TextBox>("SearchBox");var searchCount=r.UI<TextBlock>("SearchCount");var resultList=r.UI<ListBox>("SearchResults");
        Func<string,Task> waitCount=async prefix=>{for(int i=0;i<100 && !searchCount.Text.StartsWith(prefix);i++){await Task.Delay(30);Layout(root,1320,775);}};
        Func<System.Windows.Input.MouseButtonEventArgs> press=()=>new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left);
        r.Go(0);r.OpenSearch();Layout(root,1320,775);
        Check(r.SearchOpen && r.UI<Border>("SearchBar").ActualWidth>0 && !r.ResultsShown,"Ctrl+F opens the search bar");
        r.Go(4);Layout(root,1320,775);
        searchBox.Text="第50章";await waitCount("1 个结果");Layout(root,1320,775);
        Func<IEnumerable<TextBox>> pageBoxes=()=>pages.Children.OfType<FrameworkElement>().SelectMany(p=>Descendants(p)).OfType<TextBox>();
        // The text box holding the current match, and the matched text.
        Func<TextBox> selectedBox=()=>pageBoxes().FirstOrDefault(t=>MatchMarks.Of(t)!=null && MatchMarks.Of(t).Current>=0);
        Func<TextBox,string> marked=b=>b.Text.Substring(MatchMarks.Of(b).Current,MatchMarks.Of(b).Length);
        Check(searchCount.Text=="1 个结果" && r.UI<TextBox>("PageEntry").Text=="5" && selectedBox()==null && r.ResultsShown
            && resultList.Items.Count==1 && resultText((SearchResult)resultList.Items[0])=="第50章 标题|[第50章] 标题",
            "typing lists the results and stays on the page: "+searchCount.Text+" page "+r.UI<TextBox>("PageEntry").Text);
        // Click the matched words of the first result.
        Func<int,TextBlock> snippet=n=>{
            var item=(DependencyObject)resultList.ItemContainerGenerator.ContainerFromIndex(n);
            return item==null?null:VisualDescendants(item).OfType<TextBlock>().LastOrDefault();
        };
        var clicked=snippet(0).Inlines.OfType<System.Windows.Documents.Run>().ElementAt(1);
        // As the mouse sends it: PreviewMouseUp tunnels to the text, and each element on the way raises its PreviewMouseLeftButtonUp.
        var up=press();up.RoutedEvent=System.Windows.Input.Mouse.PreviewMouseUpEvent;clicked.RaiseEvent(up);Layout(root,1320,775);
        var hitBox=selectedBox();
        Check(clicked.Text=="第50章" && searchCount.Text=="1 / 1" && r.UI<TextBox>("PageEntry").Text=="50" && hitBox!=null && marked(hitBox)=="第50章" && !r.ResultsShown,
            "clicking a result goes to and highlights the match, and puts the list away: "+searchCount.Text+" page "+r.UI<TextBox>("PageEntry").Text);
        var hitRect=hitBox.TransformToAncestor(view).TransformBounds(hitBox.GetRectFromCharacterIndex(MatchMarks.Of(hitBox).Current));
        Check(hitRect.Top>=0 && hitRect.Bottom<=view.ViewportHeight,"match is scrolled into view: "+hitRect.Top);
        var down=press();down.RoutedEvent=UIElement.PreviewMouseDownEvent;searchBox.RaiseEvent(down);Layout(root,1320,775);
        Check(r.ResultsShown && resultList.SelectedIndex==0,"clicking the search box shows the list again, with the match shown selected");
        searchBox.Text="标题";await waitCount("80 个结果");Layout(root,1320,775);
        Check(searchCount.Text=="80 个结果" && r.UI<TextBox>("PageEntry").Text=="50" && r.ResultsShown && resultList.Items.Count==80
            && r.Results.All(x=>x.Chapter!=null && x.Match=="标题"),"a new term lists every match without moving: "+searchCount.Text+" page "+r.UI<TextBox>("PageEntry").Text);
        down=press();down.RoutedEvent=UIElement.PreviewMouseDownEvent;view.RaiseEvent(down);Layout(root,1320,775);
        Check(!r.ResultsShown && searchCount.Text=="80 个结果" && r.UI<TextBox>("PageEntry").Text=="50","clicking the page puts the list away");
        r.FindNext(1);Layout(root,1320,775);
        Check(searchCount.Text=="50 / 80","next match (F3) starts from the reading position: "+searchCount.Text);
        // Page index holding the highlighted match, if it is on screen.
        Func<int> hitPage=()=>{
            var b=selectedBox(); if(b==null)return -1;
            var paper=((Canvas)pages.Children[0]).Children.OfType<FrameworkElement>().First(p=>Descendants(p).Contains(b));
            var at=b.TransformToAncestor(view).TransformBounds(b.GetRectFromCharacterIndex(MatchMarks.Of(b).Current));
            return at.Top>=0 && at.Bottom<=view.ViewportHeight && marked(b)=="标题"?(int)paper.Tag:-2;
        };
        await Task.Delay(50);
        var others=pageBoxes().Where(b=>MatchMarks.Of(b)!=null && MatchMarks.Of(b).Current<0).ToList();
        Check(others.Count>=1 && others.All(b=>MatchMarks.Of(b).Starts.Count==1 && b.Text.Substring(MatchMarks.Of(b).Starts[0],2)=="标题"),
            "other matches on screen are marked too: "+others.Count);
        r.FindNext(1);Layout(root,1320,775);
        Check(searchCount.Text=="51 / 80" && hitPage()==50,"next match: "+searchCount.Text+" on page index "+hitPage());
        for(int i=0;i<30;i++)r.FindNext(1);
        Layout(root,1320,775);
        Check(searchCount.Text=="1 / 80" && hitPage()==0 && r.UI<TextBox>("PageEntry").Text=="1","search wraps past the end: "+searchCount.Text+" "+hitPage());
        r.FindNext(-1);Layout(root,1320,775);
        Check(searchCount.Text=="80 / 80" && hitPage()==79,"previous wraps to the last match: "+hitPage());
        searchBox.Text="找不到的词";await waitCount("无结果");
        Check(searchCount.Text=="无结果" && !r.UI<Button>("SearchNext").IsEnabled && !r.ResultsShown,"no match message");
        searchBox.Text="第3章";await waitCount("1 个结果");
        r.ShowResult(0);
        Fire((Button)r.UI<UniformGrid>("Layouts").Children[1]);Layout(root,1320,775);await Task.Delay(50);
        Check(r.UI<TextBox>("PageEntry").Text=="3" && selectedBox()!=null && marked(selectedBox())=="第3章","search in single-page layout keeps the highlight after re-rendering");
        Fire((Button)r.UI<UniformGrid>("Layouts").Children[0]);Layout(root,1320,775);
        r.CloseSearch();Layout(root,1320,775);
        Check(!r.SearchOpen && pageBoxes().All(b=>MatchMarks.Of(b)==null) && resultList.Items.Count==0,"closing search clears the highlight and the list");
        // Tabs
        var tabBar=r.UI<StackPanel>("Tabs");
        Check(r.TabCount==4 && string.Join("|",r.TabTitles)=="book|book|测试书|many" && r.TabIndex==3 && tabBar.Children.Count==4,
            "each opened document has a tab; the sample was replaced: "+string.Join("|",r.TabTitles));
        prefs.Remember=false;
        r.Go(5);Layout(root,1320,775);
        r.ActivateTab(1);Layout(root,1320,775);
        Check(r.Window.Title.StartsWith("book") && r.UI<TextBox>("PageEntry").Text=="3","switching tabs shows that document at its page");
        r.ActivateTab(3);Layout(root,1320,775);
        Check(r.UI<TextBox>("PageEntry").Text=="6","each tab keeps its own reading position");
        prefs.Remember=true;
        var click=new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left);
        click.RoutedEvent=UIElement.MouseLeftButtonUpEvent;((UIElement)tabBar.Children[2]).RaiseEvent(click);Layout(root,1320,775);
        Check(r.TabIndex==2 && r.Window.Title.StartsWith("测试书"),"clicking a tab switches to it");
        await r.Load(Path.Combine(dir,"book.txt"));
        Check(r.TabCount==4 && r.TabIndex==1,"opening an open file switches to its tab");
        foreach(var name in new[]{"甲","乙"})File.WriteAllText(Path.Combine(dir,name+".txt"),"第一章 "+name+"\n正文。",Encoding.UTF8);
        await r.Open(new[]{Path.Combine(dir,"甲.txt"),Path.Combine(dir,"乙.txt")});Layout(root,1320,775);
        Check(r.TabCount==6 && r.TabIndex==5 && r.Window.Title.StartsWith("乙"),"dropping several files opens a tab for each");
        r.NextTab(1);Check(r.TabIndex==0,"next tab wraps around");
        r.NextTab(-1);Check(r.TabIndex==5,"previous tab wraps around");
        r.ActivateTab(4);r.CloseTab(4);Layout(root,1320,775);
        Check(r.TabCount==5 && r.TabIndex==4 && r.Window.Title.StartsWith("乙") && tabBar.Children.Count==5,"closing a tab shows its neighbour");
        r.CloseTab(0);
        Check(r.TabCount==4 && r.TabIndex==3 && r.Window.Title.StartsWith("乙"),"closing another tab keeps the current one");
        while(r.TabCount>1)r.CloseTab(0);
        r.CloseTab(0);Layout(root,1320,775);
        Check(r.TabCount==1 && r.Window.Title.StartsWith("草木观察手记"),"closing the last tab shows the sample book");
        await r.Load(Path.Combine(dir,"book.txt"));await r.Load(Path.Combine(dir,"book.epub"));Layout(root,1320,775);
        Check(r.TabCount==2,"first document replaces the sample tab again");
        Func<bool> savedTabs=()=>{var t=Preferences.Read(dir).Tabs;return t.Count==2 && t[0].EndsWith("book.txt") && t[1].EndsWith("book.epub");};
        for(int i=0;i<60 && !savedTabs();i++)await Task.Delay(50);
        Check(savedTabs(),"open tabs are saved");
        var reopened=Program.Startup(new string[0],Preferences.Read(dir));
        reopened.Window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent,reopened.Window));
        for(int i=0;i<80 && reopened.TabCount<2;i++)await Task.Delay(50);
        Check(reopened.TabCount==2 && string.Join("|",reopened.TabTitles)=="book|测试书" && reopened.Window.Title.StartsWith("测试书"),
            "tabs reopen on the next start, showing the last one read: "+string.Join("|",reopened.TabTitles));
        reopened.Window.Close();
        Fire(r.UI<Button>("NavToggle"));Fire(r.UI<Button>("CloseSettings"));
        Layout(root,660,480);await Task.Delay(260);Layout(root,660,480);
        Check(view.ViewportWidth>500 && view.ScrollableWidth<2,"compact window fits text without horizontal scrolling");
        // Keyboard focus needs a window on screen.
        var shown=new Reader(Preferences.Read(dir));shown.Window.Show();await Task.Delay(200);
        shown.OpenSearch();await Task.Delay(50);
        Check(shown.UI<TextBox>("SearchBox").IsKeyboardFocused,"search box takes the cursor when opened");
        // Keys as the keyboard sends them to the element with the cursor: PreviewKeyDown, then KeyDown unless handled.
        Action<System.Windows.Input.Key> key=k=>{
            var target=(UIElement)System.Windows.Input.Keyboard.FocusedElement;
            var source=PresentationSource.FromVisual(target);
            var pre=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,source,0,k){RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent};
            target.RaiseEvent(pre);
            if(!pre.Handled) target.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,source,0,k){RoutedEvent=System.Windows.Input.Keyboard.KeyDownEvent});
        };
        var shownCount=shown.UI<TextBlock>("SearchCount");var shownList=shown.UI<ListBox>("SearchResults");
        string shownPage=shown.UI<TextBox>("PageEntry").Text;
        shown.UI<TextBox>("SearchBox").Text="叶";key(System.Windows.Input.Key.Enter);
        for(int i=0;i<100 && !shownCount.Text.EndsWith("个结果");i++)await Task.Delay(30);
        Check(shownCount.Text.EndsWith("个结果") && shown.ResultsShown && shown.UI<TextBox>("PageEntry").Text==shownPage && shown.Results.Count>2,
            "Enter in the search box lists the results without moving: "+shownCount.Text);
        key(System.Windows.Input.Key.Down);await Task.Delay(50);
        Check(shownList.IsKeyboardFocusWithin && shownList.SelectedIndex==0,"↓ moves the cursor into the results");
        key(System.Windows.Input.Key.Down);await Task.Delay(50);
        Check(shownList.IsKeyboardFocusWithin && shownList.SelectedIndex==1 && shownCount.Text.EndsWith("个结果"),"arrow keys move through the results without going there");
        key(System.Windows.Input.Key.Enter);await Task.Delay(50);
        Check(shownCount.Text.StartsWith("2 / ") && !shown.ResultsShown && !shownList.IsKeyboardFocusWithin,"Enter goes to the chosen result: "+shownCount.Text);
        shown.CloseSearch();
        shown.Window.Activate();await Task.Delay(50);
        Check(shown.Window.IsActive && !shown.ShouldCountTime && !shown.Timer.Running,"sample book is not timed");
        await shown.Load(Path.Combine(dir,"book.txt"));shown.Window.Activate();await Task.Delay(50);
        Check(shown.ShouldCountTime && shown.Timer.Running,"open document in the front window is timed");
        Check(shown.UI<TextBlock>("ReadingTime").Text.StartsWith("今日阅读"),"reading time shown in the status bar");
        var countBox=shown.UI<CheckBox>("CountTime");
        Check(countBox.IsChecked==true,"reading time is on by default");
        countBox.IsChecked=false;Fire(countBox);
        Check(shown.UI<TextBlock>("ReadingTime").Visibility==Visibility.Collapsed && shown.UI<Border>("ReadingTimeRule").Visibility==Visibility.Collapsed,"turning reading time off hides it");
        countBox.IsChecked=true;Fire(countBox);
        Check(shown.UI<TextBlock>("ReadingTime").Visibility==Visibility.Visible,"turning it back on shows it");
        shown.Window.WindowState=WindowState.Minimized;await Task.Delay(50);
        Check(!shown.ShouldCountTime && !shown.Timer.Running,"minimized window is not timed");
        shown.Window.WindowState=WindowState.Normal;shown.Window.Activate();await Task.Delay(50);
        Check(shown.Timer.Running,"timing resumes when the window is back in front");
        Check(!r.Window.IsActive && !r.ShouldCountTime,"a window that is not in front is not timed");
        // Eye-rest reminder
        var restCard=shown.UI<Grid>("RestOverlay");
        // The reminder only comes while the window is in front; another window on the desktop may have taken focus.
        shown.Window.Activate();await Task.Delay(100);
        shown.Timer.SinceBreak=Reader.RestEvery;await Task.Delay(1300);
        if(!shown.RestOpen && !shown.Window.IsActive){Console.WriteLine("NOTE window not in front; opening the reminder directly");shown.ShowRest();}
        Check(shown.UI<Button>("RestStart").FocusVisualStyle==null && shown.UI<Button>("RestLater").FocusVisualStyle==null,
            "buttons in the reminder have no dotted focus rectangle");
        Check(shown.RestOpen && restCard.Visibility==Visibility.Visible && shown.RestStage=="intro" && !shown.Timer.Running
            && shown.UI<TextBlock>("RestMessage").Text.Contains("30 分钟") && shown.UI<ScrollViewer>("Viewport").Effect is System.Windows.Media.Effects.BlurEffect,
            "reminder appears after 30 minutes of reading, pauses the timer and blurs the page");
        shown.SnoozeRest();await Task.Delay(400);
        // Whether the window is in front depends on the desktop, so check only that the reminder no longer holds the timer.
        Check(!shown.RestOpen && restCard.Visibility==Visibility.Collapsed && shown.UI<ScrollViewer>("Viewport").Effect==null && shown.Timer.Running==shown.Window.IsActive
            && Math.Abs((shown.Timer.SinceBreak-(Reader.RestEvery-Reader.RestSnooze)).TotalSeconds)<3,"snooze closes it and reminds again in 5 minutes: "+shown.Timer.SinceBreak);
        Reader.RestSeconds=1;
        shown.ShowRest();shown.StartRest();
        Check(shown.RestStage=="countdown" && shown.UI<TextBlock>("RestCount").Text=="1","rest countdown starts");
        for(int i=0;i<60 && shown.RestStage!="done";i++)await Task.Delay(50);
        Check(shown.RestStage=="done" && shown.Timer.SinceBreak==TimeSpan.Zero && shown.RestOpen,"finishing the countdown resets the break time");
        shown.CloseRest(true);
        // Whether the window is in front depends on the desktop, so check only that the reminder no longer holds the timer.
        Check(!shown.RestOpen && shown.ShouldCountTime==shown.Window.IsActive && shown.Timer.Running==shown.Window.IsActive,"continue reading closes the reminder and lets the timer run");
        shown.Timer.SinceBreak=Reader.RestEvery;shown.UI<CheckBox>("RestReminder").IsChecked=false;
        Fire(shown.UI<CheckBox>("RestReminder"));await Task.Delay(1300);
        Check(!shown.RestOpen,"the reminder can be turned off");
        Reader.RestSeconds=20;
        await shown.Load(edgePath);
        await Task.Delay(300);
        shown.Go(22);await Task.Delay(150);
        shown.OpenSearch();shown.UI<TextBox>("SearchBox").Text="乙";
        for(int i=0;i<100 && shown.Results.Count!=9999;i++) await Task.Delay(30);
        shown.FindNext(1);await Task.Delay(100);
        Check(shown.UI<TextBox>("PageEntry").Text=="23","F3 continues from the reading page beyond 9999 hits");
        shown.CloseSearch();
        shown.OpenSearch();shown.UI<TextBox>("SearchBox").Text="银河渡口";
        for(int i=0;i<100 && shown.Results.Count!=1;i++) await Task.Delay(30);
        shown.ShowResult(0);await Task.Delay(150);
        Check(shown.UI<TextBox>("PageEntry").Text=="1","jump to split phrase");
        var painted=VisualDescendants(shown.UI<StackPanel>("Pages")).OfType<TextBox>()
            .Where(t=>Equals(t.Tag,"body")).Select(MatchMarks.Of).Where(m=>m!=null).ToList();
        Check(painted.Any(m=>m.Current==1098) && painted.Any(m=>m.Current==-2),
            "active search highlight spans both pages");
        shown.Travel(true);await Task.Delay(150);
        Check(shown.UI<TextBox>("PageEntry").Text=="23","return to pre-search location");
        shown.Travel(false);await Task.Delay(150);
        Check(shown.UI<TextBox>("PageEntry").Text=="1","forward returns to the split match");
        shown.Travel(true);await Task.Delay(150);
        var own=shown.UI<CheckBox>("OwnStyle");
        Fire(own);Fire((Button)shown.UI<UniformGrid>("Widths").Children[2]);
        Fire((Button)shown.UI<UniformGrid>("Gaps").Children[1]);await Task.Delay(250);
        Check(VisualDescendants(shown.UI<StackPanel>("Pages")).OfType<RichPage>().Any(),"paragraph spacing renders plain text");
        shown.NextTab(1);shown.NextTab(-1);await Task.Delay(250);
        Check(own.IsChecked==true && VisualDescendants(shown.UI<StackPanel>("Pages")).OfType<RichPage>().Any(),"per-book typography survives tab switching");
        Fire(own);await Task.Delay(200);
        Fire((Button)shown.UI<UniformGrid>("Themes").Children[0]);
        await CheckPageMenu(shown,true);
        shown.UI<TextBox>("PaperHex").Text="#1D282B";
        Fire(shown.UI<Button>("ApplyColors"));
        await CheckPageMenu(shown,false);
        shown.Window.Close();
    }
    [STAThread] static int Main(string[] args) {
        if(args.Length==2 && args[0]=="--save-child") return SaveFromChild(args[1]);
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        int result=0;
        app.Dispatcher.BeginInvoke(new Action(async delegate {
            try {await Run(args);}catch(Exception ex){Console.Error.WriteLine(ex); result=1;}finally{app.Shutdown();}
        }));
        app.Run();return result;
    }
}
