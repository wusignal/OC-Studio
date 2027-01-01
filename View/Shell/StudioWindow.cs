using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using WinRT.Interop;

namespace OCStudio;

internal enum PageKind { People, Providers, Tag, StarredPeople, StarredArt }
sealed partial class StudioWindow : Window
{
    readonly Grid root=Rows(0,-1,0);
    readonly TitleBar caption=new(){Title="OC Studio",Subtitle="角色资料库",IsPaneToggleButtonVisible=true};
    readonly NavigationView frame=new()
    {
        IsEnabled=false,OpenPaneLength=214,CompactPaneLength=48,CompactModeThresholdWidth=710,ExpandedModeThresholdWidth=964,
        PaneDisplayMode=NavigationViewPaneDisplayMode.Auto,IsPaneToggleButtonVisible=false,IsSettingsVisible=false,
        IsBackButtonVisible=NavigationViewBackButtonVisible.Collapsed,AlwaysShowHeader=false,IsTitleBarAutoPaddingEnabled=false
    };
    readonly Windows.UI.ViewManagement.UISettings settings=new();
    readonly Grid pageHost=new(),status=new();
    Grid page=new(),header=new(),filterBar=Columns(0,-1),filters=new(),body=new();
    readonly DispatcherQueueTimer filterTimer,cardTimer;
    readonly CancellationTokenSource lifetime=new();
    Core.Archive? library;
    LibraryDatabase? storage;
    WindowLease? windowLease;
    bool locked,loadingStorage;
    Person? person;
    PageKind section;
    string? provider;
    string tag="",query="",returnQuery="";
    Area area=Area.Art;
    double returnOffset;
    string? groupFilter; // null shows everything, an empty string selects ungrouped works.
    bool selecting,offline,busy,closed,dialogOpen;
    // Local preferences last for this window only. The collection view stays independent of the provider catalog.
    enum ViewArea { People, Work, Sheets, Providers, Templates, Rights, StarredPeople, StarredArt }
    ViewArea ModeKey=>IsStarredArt?ViewArea.StarredArt:IsStarredPeople?ViewArea.StarredPeople:
        IsPeople?ViewArea.People:IsProviders?ViewArea.Providers:CurrentArea switch
    {
        Area.Templates=>ViewArea.Templates,Area.Views=>ViewArea.Sheets,
        Area.Rights or Area.Other=>ViewArea.Rights,_=>ViewArea.Work
    };
    readonly HashSet<ViewArea> lists=[ViewArea.Providers,ViewArea.Templates,ViewArea.Rights];
    enum OrderBy { Number, Name, Artist, Price, Date }
    readonly Dictionary<ViewArea,OrderBy> orders=new();
    OrderBy sortMode
    {
        get=>orders.GetValueOrDefault(ModeKey,ModeKey is ViewArea.Work or ViewArea.Sheets or ViewArea.StarredArt?OrderBy.Number:OrderBy.Name);
        set=>orders[ModeKey]=value;
    }
    readonly HashSet<ViewArea> reversed=[];
    bool descending
    {
        get=>reversed.Contains(ModeKey);
        set{if(value)reversed.Add(ModeKey);else reversed.Remove(ModeKey);}
    }
    bool listMode
    {
        get=>lists.Contains(ModeKey);
        set{if(value)lists.Add(ModeKey);else lists.Remove(ModeKey);}
    }
    bool profileOpen;
    readonly HashSet<Media> selected=[];
    AutoSuggestBox? search;
    TextBlock? countBadge,selectionLabel;
    ScrollViewer? scroller;
    string? alert;
    bool alertIsError;
    string? operation;
    double TextScale=>Math.Clamp(settings.TextScaleFactor,1,2.25);
    AdaptiveLayout Metrics=>new(pageHost.ActualWidth>0?pageHost.ActualWidth:940,
        pageHost.ActualHeight>0?pageHost.ActualHeight:700,TextScale);
    double Inner=>Metrics.Inner;
    Action<AdaptiveLayout>? fitHeader,fitTools;
    Action? fitGallery;
    string PageTitle=>section switch{PageKind.People=>"角色图鉴",PageKind.Providers=>"购买的模板",
        PageKind.StarredPeople=>"收藏的设定",PageKind.StarredArt=>"收藏的稿件",_=>tag};
    bool IsStarredPeople=>person==null&&section==PageKind.StarredPeople;
    bool IsStarredArt=>person==null&&section==PageKind.StarredArt;
    bool IsPeople=>person==null&&section is PageKind.People or PageKind.Tag or PageKind.StarredPeople;
    bool IsProviders=>section==PageKind.Providers&&provider==null;
    Area CurrentArea=>IsStarredArt?Area.Art:person==null?Area.Templates:area;

    public StudioWindow()
    {
        Title="OC Studio · 角色资料库";
        ExtendsContentIntoTitleBar=true;
        Content=root;
        if(Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())SystemBackdrop=new MicaBackdrop();
        SetupNavigationButtons();
        Put(root,caption);SetTitleBar(caption);
        Put(root,frame,0,1);Put(root,status,0,2);frame.Content=pageHost;Put(pageHost,page);
        frame.ItemInvoked+=(sender,args)=>{
            if(busy||locked||dialogOpen||args.InvokedItemContainer is not NavigationViewItem entry)return;
            if(links.TryGetValue(entry,out var dest))Navigate(dest.page,dest.name);
            if(frame.DisplayMode!=NavigationViewDisplayMode.Expanded)frame.IsPaneOpen=false;
        };
        filterTimer=Once(45,()=>{if(!closed&&viewer==null)ShowResults();});
        cardTimer=DispatcherQueue.CreateTimer();
        cardTimer.Interval=TimeSpan.FromSeconds(4);
        cardTimer.Tick+=async (_,_)=>{
            if(busy||closed||locked||loadingStorage)return;
            bool present=await Task.Run(()=>Connected());
            if(!closed&&offline==present){offline=!present;DrawStatus();DrawSidebar();}
        };
        cardTimer.Start();
        var hwnd=WindowNative.GetWindowHandle(this);
        double scale=GetDpiForWindow(hwnd)/96d;
        var work=DisplayArea.Primary.WorkArea;
        int w=(int)Math.Min(1210*scale,work.Width*.92);
        int h=(int)Math.Min(795*scale,work.Height*.94);
        if(Program.Probe&&Program.View.StartsWith("compact-")){w=(int)(845*scale);h=(int)(595*scale);}
        AppWindow.MoveAndResize(new RectInt32(work.X+(work.Width-w)/2,work.Y+(work.Height-h)/2,w,h));
        void MinimumSize()
        {
            if(AppWindow.Presenter is not OverlappedPresenter pres)return;
            var bounds=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest)?.WorkArea??work;
            var dpi=GetDpiForWindow(hwnd)/96d;
            pres.PreferredMinimumWidth=Math.Min((int)(384*dpi),bounds.Width);
            pres.PreferredMinimumHeight=Math.Min((int)(432*dpi),bounds.Height);
        }
        MinimumSize();
        AppWindow.Changed+=(_,e)=>{if(!closed&&e.DidPositionChange)MinimumSize();};
        InstallIcons(hwnd);
        root.ActualThemeChanged+=(_,_)=>DispatcherQueue.TryEnqueue(ThemeUpdated);
        settings.ColorValuesChanged+=ColorsChanged;
        pageHost.SizeChanged+=(_,_)=>Reflow();
        root.SizeChanged+=(_,e)=>{
            var subtitle=e.NewSize.Width<500*TextScale?"":"角色资料库";
            if(caption.Subtitle!=subtitle)caption.Subtitle=subtitle;
        };
        settings.TextScaleFactorChanged+=TextScaleChanged;
        root.AddHandler(UIElement.KeyDownEvent,new KeyEventHandler(KeyDown),true);
        AppWindow.Closing+=(_,e)=>{
            if(activeTransfer!=null){e.Cancel=true;SuspendTransfer();return;}
            if(loadingStorage&&locked){e.Cancel=true;return;}
            if((busy&&operation!="正在读取资料库…")||dialogOpen)e.Cancel=true;
            else if(HasDraft){e.Cancel=true;AfterEditing(Close);}
        };
        Closed+=(_,_)=>{
            closed=true;StopFlight();noticeTimer?.Stop();lifetime.Cancel();ResetMatches(true);storage?.Dispose();settings.TextScaleFactorChanged-=TextScaleChanged;filterTimer.Stop();cardTimer.Stop();settings.ColorValuesChanged-=ColorsChanged;
            previewToken.Cancel();viewToken?.Cancel();DropLayers();EndImageSession();ReleaseIcons();windowLease?.Dispose();windowLease=null;
        };
        ApplyColors();
        DrawSidebar();DrawStatus();ShowPage();
        root.Loaded+=Started;
    }

    [DllImport("user32")]static extern uint GetDpiForWindow(nint window);
    [DllImport("user32")]static extern bool SetForegroundWindow(nint window);
    internal void RestoreInstance()
    {
        if(closed)return;
        if(AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Minimized} presenter)
            presenter.Restore();
        Activate();
        SetForegroundWindow(WindowNative.GetWindowHandle(this));
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern uint ExtractIconEx(string file,int index,out IntPtr big,out IntPtr small,uint count);
    [DllImport("user32.dll",EntryPoint="SendMessageW")]static extern nint SendIcon(nint hwnd,uint message,nint type,nint handle);
    [DllImport("user32.dll")]static extern bool DestroyIcon(nint handle);
    nint large,small;
    void InstallIcons(nint hwnd)
    {
        if(ExtractIconEx(Environment.ProcessPath!,0,out large,out small,1)>0)
        {
            SendIcon(hwnd,0x80,1,large);
            SendIcon(hwnd,0x80,0,small);
        }
    }
    void ReleaseIcons(){if(large!=0)DestroyIcon(large);if(small!=0&&large!=small)DestroyIcon(small);}

    async void Started(object sender,RoutedEventArgs args)
    {
        root.Loaded-=Started;
        await OpenStorage(true);
    }

    DispatcherQueueTimer Once(int milliseconds,Action action)
    {
        var timer=DispatcherQueue.CreateTimer();
        timer.IsRepeating=false;timer.Interval=TimeSpan.FromMilliseconds(milliseconds);
        timer.Tick+=(_,_)=>Try(action);
        return timer;
    }
    static void Restart(DispatcherQueueTimer timer){timer.Stop();timer.Start();}
    void Try(Action work){try{work();}catch(Exception e){Fail(e);}}
    void Fail(Exception e)
    {
        Program.Trace(e.ToString());
        var message=e switch
        {
            CatalogChangedException {Reopen:false} when dialogOpen||HasDraft=>
                "其他窗口已保存更新。请先复制要保留的文字，退出编辑后按 F5 刷新，再核对修改。",
            CatalogChangedException when dialogOpen||HasDraft=>
                "资料库或保护方式已更换。请先保留你的修改，退出编辑后重新打开资料库。",
            Microsoft.Data.Sqlite.SqliteException or IOException=>SafeMessage(e),
            UnauthorizedAccessException=>"文件访问被拒绝。请检查写入权限或存储卡写保护后重试。",
            _=>e.Message
        };
        Notice(message,true);
    }
    DispatcherQueueTimer? noticeTimer;
    void Notice(string? message,bool bad=false)
    {
        noticeTimer?.Stop();noticeTimer=null;
        alert=message;alertIsError=bad;DrawStatus();
        if(message!=null&&!bad)
        {
            noticeTimer=Once(4200,()=>{if(!closed&&alert==message&&!alertIsError)Notice(null);});
            noticeTimer.Start();
        }
    }
    bool Connected()
    {
        try{return Directory.Exists(Program.Root)&&(storage==null||LibraryDatabase.Exists(Program.Root))&&(library==null||Location.Read(Program.Root)==library.Volume);}
        catch{return false;}
    }
    void ColorsChanged(Windows.UI.ViewManagement.UISettings sender,object args)=>DispatcherQueue.TryEnqueue(ThemeUpdated);
    void ThemeUpdated()
    {
        if(closed||locked)return;
        brushes.Clear();
        ApplyColors();DrawSidebar();DrawStatus();
        if(viewer==null)ShowPage(preserveScroll:true);
        else if(!HasDraft)ShowSlide();
    }
    void ApplyColors()
    {
        UpdateResources();
        root.Background=SystemBackdrop==null?Fill(Canvas):null;
#if STUDIO_PROBE
        // An offscreen RenderTargetBitmap cannot capture the system Mica layer.
        if(Program.Probe&&Program.View.Contains("layout-"))root.Background=Fill(Canvas);
#endif
        var t=AppWindow.TitleBar;
        t.ButtonBackgroundColor=MColors.Transparent;t.ButtonInactiveBackgroundColor=MColors.Transparent;
        t.ButtonForegroundColor=Text;t.ButtonInactiveForegroundColor=Sub;
    }
    void TextScaleChanged(Windows.UI.ViewManagement.UISettings sender,object args)=>DispatcherQueue.TryEnqueue(Reflow);
    void Reflow()
    {
        if(locked||closed||viewer!=null||pageHost.ActualWidth<1)return;
        var size=Metrics;
        if(currentFlight!=null&&Math.Abs(page.ActualWidth-pageHost.ActualWidth)>1)StopFlight();
        page.Padding=new(size.Inset,size.Short?8:person!=null&&!settingsOpen?14:24,size.Inset,0);
        page.RowSpacing=size.Short?7:size.Narrow?9:13;
        fitHeader?.Invoke(size);
        fitTools?.Invoke(size);
        fitGallery?.Invoke();
    }
    int lastState=-1;
    bool? statusWanted;
    void StatusVisibility()
    {
        if(locked||closed)return;
        bool needed=busy||offline||!string.IsNullOrEmpty(alert)||matching!=null;
        if(statusWanted==needed)return;
        statusWanted=needed;
        Reveal(status,needed,false,true);
    }
    void DrawStatus()
    {
        if(closed)return;
        var bar=Columns(-1,0,0);bar.Height=32;
        bar.Padding=Pad(17,0);bar.ColumnSpacing=9;
        bar.BorderThickness=new(0,1,0,0);bar.BorderBrush=Fill(Line);
        if(busy||!string.IsNullOrEmpty(alert)||offline)
        {
            string msg=operation??alert??"请检查资料库位置，按 F5 刷新。";
            var note=Txt(msg,12,busy?Accent:alertIsError||offline?Alert:Good);
            Tip(note,msg);Put(bar,note);
            if(!busy&&alert!=null)Put(bar,Tool(Glyph.Close,"关闭消息",()=>Notice(null),false,25),1);
        }
        scanLabel=Txt("",12,Accent);
        scanStatus=new Button{Height=26,Padding=Pad(7,1),MinWidth=0,MinHeight=0,
            Style=(Style)Application.Current.Resources["SubtleButtonStyle"],Content=scanLabel};
        Wire(scanStatus,"查看全库相似图片",()=>_=ShowSimilar());
        Put(bar,scanStatus,2);
        int state=busy?1:offline?2:alert!=null?3:0;
        if(lastState>=0&&state!=lastState)ChangeContent(status,bar);
        else Replace(status,bar);
        lastState=state;DrawScanStatus();
    }
    readonly Dictionary<NavigationViewItem,(PageKind page,string name)> links=new();

    void SyncNavigation()
    {
        frame.SelectedItem=settingsOpen?null:links.FirstOrDefault(pair=>pair.Value.page==section&&
            (section!=PageKind.Tag||pair.Value.name==tag)).Key;
    }
    void OpenStorageSettings()
    {
        if(!closed&&!busy&&!locked&&!dialogOpen&&viewer==null)_=StorageOptions();
    }
    void DrawSidebar()
    {
        if(closed)return;
        frame.MenuItems.Clear();frame.FooterMenuItems.Clear();links.Clear();
        void Nav(PageKind key,string name,string glyph)
        {
            var item=new NavigationViewItem{Icon=new FontIcon{Glyph=glyph},Content=name};
            AutomationProperties.SetName(item,name);
            links.Add(item,(key,name));frame.MenuItems.Add(item);
        }
        frame.MenuItems.Add(new NavigationViewItemHeader{Content="资料库"});
        Nav(PageKind.People,"角色图鉴",Glyph.People);
        Nav(PageKind.Providers,"购买的模板",Glyph.Layers);
        frame.MenuItems.Add(new NavigationViewItemSeparator());
        Nav(PageKind.StarredArt,"收藏的稿件",Glyph.Star);
        Nav(PageKind.StarredPeople,"收藏的设定",Glyph.Contact);
        var tags=(library?.People??[]).SelectMany(p=>Rules.Tags(p.Profile.Tags)).Distinct().Order().ToArray();
        if(tags.Length>0)
        {
            frame.MenuItems.Add(new NavigationViewItemSeparator());
            frame.MenuItems.Add(new NavigationViewItemHeader{Content="角色标签"});
            foreach(var name in tags)Nav(PageKind.Tag,name,Glyph.Tag);
        }
        var protect=NavigationAction("资料库与保护",Glyph.Shield,OpenStorageSettings);
        protect.IsEnabled=library!=null;
        if(settingsOpen)protect.Background=Fill(Tint);
        frame.PaneFooter=Stack(0,protect);
        SyncNavigation();
    }
}
