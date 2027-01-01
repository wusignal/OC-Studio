using System.Diagnostics;
using Microsoft.UI.Input;
using Windows.UI.Core;

namespace OCStudio;
sealed partial class StudioWindow
{
    void Navigate(PageKind target,string label="")
    {
        bool fromSettings=settingsOpen;
        if(fromSettings){settingsOpen=false;DrawSidebar();}
        if(!fromSettings&&(person!=null||provider!=null)&&section==target&&(target!=PageKind.Tag||label==tag)){Back();return;}
        if(!fromSettings&&person==null&&provider==null&&section==target&&(target!=PageKind.Tag||tag==label))return;
        LeaveSection(false,false);
        section=target;tag=target==PageKind.Tag?label:"";person=null;provider=null;
        returnOffset=0;groupFilter=null;query=returnQuery="";profileOpen=false;roleTabs.Clear();
        ClearSelection();Notice(null);ShowPage();EnterSection(false);
    }
    void ClearSelection(){selecting=false;selected.Clear();}
    void EnterPerson(Person p,Area target=Area.Art)
    {
        if(person==p&&area==target)return;
        var transfer=PrepareRole(p,false);LeaveSection(false,transfer!=null);
        if(person==null){returnOffset=scroller?.VerticalOffset??0;returnQuery=query;}
        folderQuery="";folderScroll=0;
        person=p;provider=null;groupFilter=null;area=target;query="";profileOpen=false;roleTabs.Clear();
        ClearSelection();Notice(null);ShowPage();
        if(transfer!=null)ConnectRole(transfer,p,false);else EnterSection(false);
    }
    void EnterProvider(string value)
    {
        LeaveSection(false,false);
        if(provider==null){returnOffset=scroller?.VerticalOffset??0;returnQuery=query;}
        activeFolder=null;folderOffsets.Clear();
        provider=value;person=null;groupFilter=null;query="";section=PageKind.Providers;
        ClearSelection();Notice(null);ShowPage();EnterSection(false);
    }
    void Back()
    {
        if(locked||busy||dialogOpen)return;
        if(settingsOpen){LeaveSettings();return;}
        if(viewer!=null){AfterEditing(CloseViewer);return;}
        if(selecting){ClearSelection();ShowResults(scroller?.VerticalOffset??0,direction:-1);return;}
        if(InExplorer&&groupFilter!=null){OpenArtworkGroup(null);return;}
        if(provider!=null&&activeFolder!=null){GoToFolder(Origins.ParentOf(activeFolder),true);return;}
        if(person!=null||provider!=null)
        {
            var old=person;
            var transfer=old==null?null:PrepareRole(old,true);
            LeaveSection(true,transfer!=null);
            person=null;provider=null;query=returnQuery;groupFilter=null;roleTabs.Clear();Notice(null);ShowPage(offset:returnOffset);
            if(transfer!=null&&old!=null)ConnectRole(transfer,old,true);else EnterSection(true);
        }
        else if(search!=null&&search.Text.Length>0)search.Text="";
    }

    void KeyDown(object sender,KeyRoutedEventArgs e)
    {
        if(locked||dialogOpen||busy||e.Handled)return;
        var ctrl=InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if(e.Key==VirtualKey.Escape){e.Handled=true;Back();return;}
        if(viewer!=null)
        {
            if(ctrl&&e.Key==VirtualKey.S&&infoOpen){e.Handled=true;_=CommitInline();return;}
            if(e.Key==VirtualKey.F2&&previewFiles[slide].Area==Area.Art){e.Handled=true;ToggleInspector(true);return;}
            if(infoOpen&&inspector!=null)
            {
                var focused=FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject;
                while(focused!=null)
                {
                    if(focused==inspector)return;
                    focused=VisualTreeHelper.GetParent(focused);
                }
            }
            if(e.Key==VirtualKey.Delete&&!HasDraft&&CanRemove(previewFiles[slide]))
            {e.Handled=true;_=RemoveFile(previewFiles[slide]);return;}
            switch((int)e.Key)
            {
                case 37:Step(-1);break;
                case 39:Step(1);break;
                case 187:case 107:Zoom(1.2);break;
                case 189:case 109:Zoom(1/1.2);break;
                case 48:case 96:Zoom(0);break;
                default:return;
            }
            e.Handled=true;return;
        }
        if(e.Key==VirtualKey.F5){e.Handled=true;_=Refresh();return;}
        if(settingsOpen)return;
        if(ctrl&&e.Key==VirtualKey.F&&search!=null&&!selecting)
        {
            search.Focus(FocusState.Keyboard);Descendant<TextBox>(search)?.SelectAll();e.Handled=true;
        }
        if(ctrl&&e.Key==VirtualKey.I&&library!=null)
        {
            if(person!=null){e.Handled=true;_=Import(person,area==Area.Other?Area.Art:area);}
            else if(provider is {Length:>0}){e.Handled=true;_=ImportTemplates(TemplateLocation);}
            return;
        }
        if(ctrl&&e.Key==VirtualKey.N&&library!=null)
        {
            e.Handled=true;
            if(provider is {Length:>0})_=EditFolder();else if(section==PageKind.Providers)_=EditProvider(null);else if(!IsStarredPeople&&!IsStarredArt)_=EditPerson(null);
        }
    }

    public void Open(string path,bool locate=false)
    {
        if(!Connected())throw new IOException("请检查资料库位置。");
        var relative=Path.GetRelativePath(Program.Root,path);
        if(Path.IsPathRooted(relative)||relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
            throw new IOException("位置不在当前资料库中。");
        if(Directory.Exists(path))SafeIO.CheckAncestors(path);
        else
        {
            using var f=SafeIO.Read(path);
            var ext=Path.GetExtension(path).ToLowerInvariant();
            if(!Rules.RightsFiles.Contains(ext)&&ext!=".psd")locate=true;
        }
        if(locate)
        {
            var start=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"))
                {UseShellExecute=false};
            start.ArgumentList.Add("/select,");start.ArgumentList.Add(path);
            Process.Start(start)?.Dispose();
        }
        else Process.Start(new ProcessStartInfo(path){UseShellExecute=true,Verb="open"})?.Dispose();
    }
    void Busy(string? message)
    {
        busy=message!=null;operation=message;
        frame.IsHitTestVisible=!busy;
        if(viewer!=null)viewer.IsHitTestVisible=!busy;
        DrawStatus();
    }
    async Task Refresh(bool first=false)
    {
        if(busy||closed||dialogOpen||locked)return;
        if(!first&&storage==null&&LibraryDatabase.Exists(Program.Root)){await OpenStorage(false);return;}
        alert=null;Busy("正在读取资料库…");
        try
        {
            var result=await Task.Run(()=>{
                if(!Directory.Exists(Program.Root))throw new IOException("资料库所在文件夹暂时不可用。");
                return new Core.Archive(Program.Root,storage);
            });
            if(closed)return;
            thumbs.Clear();
            SetLibrary(result,fresh:true);
#if STUDIO_PROBE
            if(first&&Program.Probe)PreviewPage();
#endif
        }
        catch(CatalogChangedException e) when(e.Reopen)
        {
            if(!closed){ForgetSession();LockedPage(e.Message);}
        }
        catch(Exception e){offline=true;frame.IsEnabled=true;Fail(e);}
        finally{if(!closed){Busy(null);if(!locked)DrawSidebar();}}
    }
    void SetLibrary(Core.Archive result,bool fresh=false,bool checkPictures=false)
    {
        bool first=library==null;
        bool rerun=checkPictures||matching!=null||similarities!=null;
        ResetMatches(fresh);
        string? old=person?.Folder;
        library=result;offline=false;
        person=library.People.FirstOrDefault(p=>p.Folder==old);
        if(provider!=null&&!library.Providers.Contains(provider))provider=null;
        if(activeFolder!=null&&(provider==null||!library.TemplateFolders.Contains(activeFolder)))activeFolder=null;
        if(section==PageKind.Tag&&!library.People.Any(p=>Rules.Tags(p.Profile.Tags).Contains(tag)))
        {
            section=PageKind.People;tag="";
        }
        if(person!=null&&area is Area.Rights or Area.Other&&!person.Files.Any(m=>m.Area==area))area=Area.Art;
        if(person==null||area!=Area.Art||groupFilter is { Length:>0 } filter&&!person.ArtGroups.Contains(filter))groupFilter=null;
        ClearSelection();
        if(result.Warnings.Count>0){alert=string.Join(" · ",result.Warnings);alertIsError=true;}
        if(!first)Depart(body.Children.FirstOrDefault() as FrameworkElement,0,-3,95);
        DrawSidebar();ShowPage(preserveScroll:old==person?.Folder);DrawStatus();
        // Do not expose live commands from the placeholder tree while startup is still reading the disk.
        frame.IsEnabled=true;
        if(first)Appear(page,0,6,190,.36f);
        else Appear(body.Children.FirstOrDefault() as FrameworkElement,0,6,175,.12f);
        Program.Trace($"ready {library.People.Count}/{library.Templates.Count}");
        if(rerun)_=ScanPictures();
    }

    // A committed edit must not be repeated if rebuilding the view subsequently fails.
    async Task<bool> RunJob(string message,Action job,string done,Action? next=null,bool reload=true,bool checkPictures=false,bool changes=true)
    {
        if(busy||closed||locked)return false;
        if(changes&&!dialogOpen&&!await AllowSignedChange())return false;
        bool applied=false;
        alert=null;Busy(message);
        try
        {
            if(storage==null&&LibraryDatabase.Exists(Program.Root))throw new IOException("已有新版数据库，请按 F5 刷新。");
            var result=await Task.Run(()=>{
                if(!Connected())throw new IOException("资料库位置已更改，请刷新后重试。");
                job();
                applied=true;
                return reload?new Core.Archive(Program.Root,storage):null;
            });
            if(closed)return applied;
            if(result!=null)
            {
                if(viewer!=null)CloseViewer();
                SetLibrary(result,checkPictures:checkPictures);
            }
            next?.Invoke();
            if(done.Length>0&&library?.Warnings.Count is not >0)Notice(done);
        }
        catch(Exception e)
        {
            if(applied)
            {
                Program.Trace(e.ToString());
                Notice("操作已完成，但界面未能更新。请按 F5 刷新，避免重复提交。",true);
                return true;
            }
            if(e is ImportException{Saved:>0})
            {
                applied=true; // A folder-based import may already have saved part of the batch.
                try
                {
                    var read=await Task.Run(()=>new Core.Archive(Program.Root,storage));
                    if(!closed)SetLibrary(read,checkPictures:checkPictures);
                }
                catch{offline=true;}
            }
            Fail(e);
        }
        finally{if(!closed)Busy(null);}
        return applied;
    }

#if STUDIO_PROBE
    void PreviewPage()
    {
        string v=Program.View.Replace("compact-","",StringComparison.Ordinal);
        if(v.StartsWith("layout-"))
        {
            v=v[7..];
            if(v!="security")
            {
                _=CheckLayout("view",1550,v is "new-group" or "portrait" or "metadata" or "edit" or "new-provider" or "move" or "settings");
                if(v=="settings"){_=StorageOptions();return;}
            }
        }
        if(v=="workflows"&&WorkflowFixture.Current!=null){_=ExerciseWorkflows();return;}
        if(v=="gallery"&&WorkflowFixture.Current!=null){_=ExerciseGallery();return;}
        if(v=="modal-hit"&&WorkflowFixture.Current!=null){_=CheckDialogInput();return;}
        if(v=="image-hit"&&EditorFixture.Current==Program.Root){_=CheckImageInput();return;}
        if(library==null||library.People.Count==0)return;
        var first=library.People[0];
        switch(v)
        {
            case "similar":case "similar-cards":case "similar-first":case "similar-local":case "similar-last":case "similar-qa":case "similar-start":case "similar-fine":case "similar-zoom":
                _=CheckSimilar(v);break;
            case "performance":_=MeasureBrowsing();break;
            case "motion-grid":case "motion-list":case "motion-return":case "motion-speed":case "motion-burst":
                _=MotionPreview(v);break;
            case "exercise":_=Exercise();break;
            case "editing":case "editing-db":_=ExerciseEditor();break;
            case "detail":EnterPerson(first);break;
            case "large-person":EnterPerson(library.People.MaxBy(p=>p.Files.Count)!);break;
            case "portrait":DispatcherQueue.TryEnqueue(()=>_=ChoosePortrait(first));break;
            case "sheet":EnterPerson(first,Area.Views);break;
            case "rights":EnterPerson(library.People.First(p=>p.RightsCount>0),Area.Rights);break;
            case "last-row":EnterPerson(library.People.MaxBy(p=>p.Files.Count)!);ScrollToLast();break;
            case "art-list":EnterPerson(library.People.MaxBy(p=>p.Files.Count)!);listMode=true;ShowResults();break;
            case "templates":Navigate(PageKind.Providers);break;
            case "provider":case "multiple":case "template-preview":
                if(library.Providers.Count>0){
                    EnterProvider(library.Providers[0]);DrawSidebar();
                    if(v=="multiple"){selecting=true;foreach(var m in VisibleFiles().Take(2))selected.Add(m);ShowResults();}
                    if(v=="template-preview"&&VisibleFiles().FirstOrDefault() is {} template)Inspect(template);
                }
                break;
            case "list":listMode=true;ShowResults();break;
            case "light":root.RequestedTheme=ElementTheme.Light;break;
            case "photo":case "inspector":case "inspector-draft":
                EnterPerson(first);Inspect(first.Files.First(m=>m.Area==Area.Art));
                if(v!="photo")ToggleInspector();
                if(v=="inspector-draft"&&inlineFields?.Initial is TextBox edited)edited.Text="测试备注";
                break;
            case "new-group":EnterPerson(first);DispatcherQueue.TryEnqueue(()=>_=EditInfo(first.Files.First(m=>m.Area==Area.Art),true));break;
            case "edit":DispatcherQueue.TryEnqueue(()=>_=EditPerson(first));break;
            case "metadata":EnterPerson(first);if(first.Files.FirstOrDefault(m=>m.Area==Area.Art) is {} art)DispatcherQueue.TryEnqueue(()=>_=EditInfo(art));break;
            case "new-provider":Navigate(PageKind.Providers);DispatcherQueue.TryEnqueue(()=>_=EditProvider(null));break;
            case "move":if(library.Templates.Count>0){EnterProvider(library.Templates[0].Source);DrawSidebar();DispatcherQueue.TryEnqueue(()=>_=ChangeProvider([library.Templates[0]]));}break;
        }
    }
#endif
}
