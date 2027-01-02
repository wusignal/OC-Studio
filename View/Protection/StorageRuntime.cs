namespace OCStudio;

sealed partial class StudioWindow
{
    Grid securityPage=new();
#if STUDIO_PROBE
    int unlockSample;
#endif
    void LockScreen(FrameworkElement contents,bool replace=true)
    {
        locked=true;StopFlight();filterTimer.Stop();ResetMatches(true);
        if(frame.Visibility==Visibility.Visible)ResetPanelMotion(frame);
        frame.Visibility=status.Visibility=Visibility.Collapsed;
        caption.IsPaneToggleButtonVisible=false;
        if(securityPage.Parent==null)
        {
            Put(root,securityPage,0,1);Grid.SetRowSpan(securityPage,2);
        }
        pageBack=previewBack=null;
        contents.MaxWidth=475;contents.HorizontalAlignment=H.Stretch;contents.VerticalAlignment=V.Center;
        contents.Margin=new(16,0,16,0);
        if(replace)ChangeContent(securityPage,contents);else Replace(securityPage,contents);
    }
    void LeaveLock()
    {
        locked=false;
        bool returning=securityPage.Parent!=null;
        if(returning)
        {
            var previous=securityPage;
            securityPage=new();
            Depart(previous,0,-8,140);
            root.Children.Remove(previous);
        }
        frame.Visibility=Visibility.Visible;
        if(returning)Appear(frame,0,6,195,.2f);
        caption.IsPaneToggleButtonVisible=true;
        status.Visibility=Visibility.Collapsed;status.Height=0;statusWanted=null;
        ApplyColors();DrawSidebar();DrawStatus();
    }
    void ForgetSession()
    {
        StopFlight();noticeTimer?.Stop();
        if(viewer!=null)DropSlide();
        ResetMatches(true);CancelPreviews();EndImageSession();
        library=null;storage?.Dispose();storage=null;
        settingsOpen=false;settingsReturnOffset=0;activeFolder=null;folderOffsets.Clear();
        filterBar.Children.Clear();Put(filterBar,filters,1);moveSelected=null;selectionLabel=null;scroller=null;
        person=null;provider=null;query=tag=returnQuery="";groupFilter=null;
        section=PageKind.People;area=Area.Art;
        alert=null;offline=false;profileOpen=false;
        ClearSelection();roleTabs.Clear();previewFiles.Clear();roleCards.Clear();identityHeader=null;
        frame.IsEnabled=false;
        frame.MenuItems.Clear();frame.FooterMenuItems.Clear();frame.PaneFooter=null;links.Clear();
        header.Children.Clear();filters.Children.Clear();body.Children.Clear();
        search=null;profileExtras.Clear();fitHeader=fitTools=null;fitGallery=null;
    }

    void LockedPage(string error)
    {
        if(closed)return;
        var retry=LocalButton(Glyph.Drive,"重试",()=>_=OpenStorage(false),true);
        var exit=LocalButton(Glyph.Close,"退出",Close);
        var controls=Row(10,retry,exit);controls.HorizontalAlignment=H.Center;
        LockScreen(Stack(18,Txt("暂时无法打开资料库",24,Text,true),Txt(error,14,Sub,false,true),controls));
    }
    async Task OpenStorage(bool first)
    {
        if(closed||loadingStorage)return;
        loadingStorage=true;
        try
        {
            if(library!=null||storage!=null)ForgetSession();
            var opened=await Task.Run(()=>{
                Directory.CreateDirectory(Program.Root);
                LibraryDatabase.CreateIfMissing(Program.Root);
                return OpenBasic(Program.Root);
            });
            if(closed){opened.Dispose();return;}
            storage=opened;
            await DisplayLibrary(first);
        }
        catch(Exception ex)
        {
            Program.Report(ex,"open");
            if(!closed){ForgetSession();LockedPage(SafeMessage(ex));}
        }
        finally{loadingStorage=false;}
    }

    async Task DisplayLibrary(bool first)
    {
        var current=storage??throw new IOException("没有可用的数据库。");
        var index=await Task.Run(()=>new Core.Archive(Program.Root,current));
        if(closed)return;
        LeaveLock();
        SetLibrary(index,fresh:true);
#if STUDIO_PROBE
        if(first&&Program.Probe)PreviewPage();
        if(Program.View.Contains("layout-security"))_=CheckLayout($"home-{++unlockSample}",600);
#endif
    }
}
