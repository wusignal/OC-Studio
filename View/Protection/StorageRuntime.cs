namespace OCStudio;

sealed partial class StudioWindow
{
    Grid securityPage=new();
#if STUDIO_PROBE
    int lockSample,unlockSample;
#endif
    bool recovered;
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
        alert=null;offline=false;recovered=false;profileOpen=false;
        ClearSelection();roleTabs.Clear();previewFiles.Clear();roleCards.Clear();identityHeader=null;
        frame.IsEnabled=false;
        frame.MenuItems.Clear();frame.FooterMenuItems.Clear();frame.PaneFooter=null;links.Clear();
        header.Children.Clear();filters.Children.Clear();body.Children.Clear();
        search=null;profileExtras.Clear();fitHeader=fitTools=null;fitGallery=null;
        windowLease?.Dispose();windowLease=null;
    }

    void LockedPage(string? error=null,LockHeader? failedJob=null)
    {
        if(closed)return;
        windowLease?.Dispose();windowLease=null;
        var retry=LocalButton(Glyph.Shield,error==null?"解锁资料库":"重试",()=>_=OpenStorage(false),true);
        var exit=LocalButton(Glyph.Close,"退出",Close);
        var controls=Row(10,retry,exit);controls.HorizontalAlignment=H.Center;
        var heading=Txt(error==null?"资料库已锁定":"暂时无法打开资料库",24,Text,true);
        heading.HorizontalAlignment=H.Center;
        var group=Stack(18,heading);
        if(error!=null)group.Children.Add(Txt(error,14,Sub,false,true));
        if(failedJob!=null)
            controls.Children.Insert(1,LocalButton(Glyph.Left,"验证并撤回任务",()=>_=RollBackJob(failedJob)));
        group.SizeChanged+=(_,e)=>controls.Orientation=e.NewSize.Width<(failedJob!=null?410:226)*TextScale?
            Orientation.Vertical:Orientation.Horizontal;
        group.Children.Add(controls);
        LockScreen(group);
#if STUDIO_PROBE
        int frameNumber=++lockSample;
        _=CheckLayout($"locked-{frameNumber}",470);
        _=CheckLayout($"locked-late-{frameNumber}",1040);
#endif
    }

    async Task RollBackJob(LockHeader pending)
    {
        if(closed||dialogOpen||loadingStorage||activeTransfer!=null)return;
        loadingStorage=true;
        try
        {
            using var rollback=new WindowLease(Location.Read(Program.Root));
            using var only=rollback.ReserveChange();
            var state=await Task.Run(()=>LibraryDatabase.Inspect(Program.Root));
            if(state.Job==null||!pending.Encode().AsSpan().SequenceEqual(state.Job.Encode()))
                throw new IOException("任务已变化，请重新打开资料库。");
            bool adding=state.Header.Mode==LockMode.None;
            var required=adding?pending:state.Header;
            var verified=await Credential(required.Mode,"验证后撤回任务","验证并撤回",header:required);
            if(verified==null)return;
            using var proof=verified.Access;
            LockScreen(Stack(12,Txt("正在核对原资料库…",20,Text,true)));
            bool retained=await Task.Run(()=>{
                using var original=new LibraryDatabase(LibraryDatabase.PathAt(Program.Root),
                    adding?LibraryProtection.Unlock(state.Header):proof);
                original.Verify(lifetime.Token,allowJob:true);
                return original.CancelChange(pending,proof,preserveInvalid:true);
            });
            only.Dispose();
            rollback.Dispose();
            loadingStorage=false;
            await OpenStorage(false);
            if(!locked)Notice(retained?"已撤回任务，无法识别的临时文件保留在资料库目录。":"任务已取消，原资料库未改动。",retained);
        }
        catch(Exception ex){if(!closed){ForgetSession();LockedPage(SafeMessage(ex),pending);}}
        finally{loadingStorage=false;}
    }

    async Task OpenStorage(bool first)
    {
        if(closed||loadingStorage||activeTransfer!=null)return;
        loadingStorage=true;
        LockHeader? failedJob=null;
        try
        {
            string folder=Program.Root;
            if(!LibraryDatabase.Exists(folder))
            {
                if(locked||storage!=null)throw new IOException("未找到 OC Studio.db，请检查资料库所在位置。");
#if STUDIO_PROBE
                if(Program.View=="editing"){await Refresh(first);return;}
#endif
                await Task.Run(()=>LibraryDatabase.CreateIfMissing(folder));
                if(closed)return;
            }
            if(library!=null||storage!=null||windowLease!=null)ForgetSession();
            var lease=await Task.Run(()=>new WindowLease(Location.Read(folder)));
            if(closed){lease.Dispose();return;}
            windowLease=lease;
            var state=await Task.Run(()=>LibraryDatabase.Inspect(folder));
            if(closed)return;
            using var recovery=state.Job!=null?windowLease!.ReserveChange():null;
            if(state.Header.Mode!=LockMode.None||state.Job!=null)
                LockScreen(Stack(14,Txt(state.Job!=null?"正在恢复任务…":"资料库已锁定",21,Text,true)));
            Grant? grant=state.Header.Mode==LockMode.None?new(LibraryProtection.Unlock(state.Header),false):
                await Credential(state.Header.Mode,"解锁资料库","解锁",header:state.Header,allowRecovery:true);
            if(grant==null){LockedPage();return;}
            storage=TakeSession(grant.Access);
            recovered=grant.Recovered;
            if(state.Job is { } pending)
            {
                failedJob=pending;
                var current=storage;
                var latest=await Task.Run(()=>current.LatestTarget(pending));
                if(closed)return;
                LibraryProtection target;
                if(latest.Mode==LockMode.Password)
                {
                    var continuation=await Credential(latest.Mode,"继续加密资料库","继续",header:latest,allowRecovery:true);
                    if(continuation==null){ForgetSession();LockedPage(null,pending);return;}
                    target=continuation.Access;recovered=continuation.Recovered;
                }
                else target=latest.Mode==LockMode.YubiKey?
                    await Task.Run(()=>PivProtection.ContinueWithPublicKey(latest)):LibraryProtection.Unlock(latest);
                loadingStorage=false;
                await RunChange(pending,target,true);return;
            }
            await DisplayLibrary(first);
        }
        catch(Exception ex)
        {
            if(!closed){ForgetSession();LockedPage(SafeMessage(ex),failedJob);}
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
        if(recovered)Notice("已通过恢复密钥解锁");
        if(loadingStorage)await CheckSigningWorkspace(current);
    }

    static LibraryDatabase TakeSession(LibraryProtection grant)
    {
        try{return new LibraryDatabase(LibraryDatabase.PathAt(Program.Root),grant);}
        catch{grant.Dispose();throw;}
    }

    WindowLease RequireWindow()=>windowLease??throw new IOException("请重新打开资料库后重试。");

    async Task Enroll()
    {
        if(storage==null||library?.Database==null||storage.Access.Protected)return;
        using var reservation=RequireWindow().ReserveChange();
        Busy("正在准备保护设置…");
        RecoveryKit created;
        try{created=await Task.Run(()=>new RecoveryKit());}
        finally{if(!closed)Busy(null);}
        using var kit=created;
        if(closed)return;
        var grant=await Credential(LockMode.Password,"增加保护","验证并继续",setup:kit);
        if(grant==null)return;
        bool accepted=false;
        try
        {
            if(!await DisplayRecovery(kit))return;
            await StartChange(grant.Access);accepted=true;
        }
        finally{if(!accepted)grant.Access.Dispose();}
    }

    async Task RemoveProtection()
    {
        if(storage==null||library?.Database==null||!storage.Access.Protected)return;
        using var reservation=RequireWindow().ReserveChange();
        // The current session already holds all segments. Cancelling an in-progress
        // transfer still requires a fresh check of the original credential.
        if(!await Decision("移除保护？","移除","移除后，持有程序和资料库的人都能直接打开资料。"))return;
        await StartChange(LibraryProtection.Basic());
    }

    async Task StartChange(LibraryProtection target)
    {
        var snapshot=library?.Database??throw new IOException("请先刷新资料库。");
        var db=storage!;
        Busy("正在准备资料库…");
        try{await Task.Run(()=>db.BeginChange(snapshot,target));}
        catch{target.Dispose();throw;}
        finally{Busy(null);}
        await RunChange(target.Header,target,false);
    }
}
