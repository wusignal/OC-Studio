#if STUDIO_PROBE
using System.Reflection;

namespace OCStudio;

// The write test creates its own private directory. It never uses a supplied library.
sealed class EditorFixture : IDisposable
{
    public string Folder {get;}=Directory.CreateTempSubdirectory("OCStudio-UI-").FullName;
    readonly string role;
    readonly Location rootId;
    public static string? Current {get;private set;}

    public EditorFixture(bool database)
    {
        var db=new Core.Archive(Folder);rootId=db.Volume;
        role=db.CreatePerson(new Profile("蓝色小星","星星","2024-03-12","猫","未知","编辑测试用角色","小星，蓝色",
            Avatar:"00001.PNG",Views:["00003.PNG"]));
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("OCStudio.png")!;
        for(int n=1;n<=4;n++)
        {
            using var file=File.Create(Path.Join(role,Rules.Collection,$"{n:D5}.PNG"));
            stream.Position=0;stream.CopyTo(file);
        }
        var p=new Core.Archive(Folder).People.Single();
        p.Edit(new Dictionary<Media,PictureInfo>{{p.Files[2],new("效果图","作者","8","2024-04-27","春季")}});
        if(database)LibraryDatabase.Migrate(Folder,Folder);
        if(Program.View=="image-hit")
        {
            using var store=new LibraryDatabase(LibraryDatabase.PathAt(Folder),LibraryProtection.Unlock(LibraryDatabase.Inspect(Folder).Header));
            Core.Archive Read()=>new(Folder,store);
            Read().SaveProvider(null,"画室");
            var source=Path.Join(Folder,"layers.psd");
            File.WriteAllBytes(source,LayerSamples.Document(1,true));
            try
            {
                Read().ImportTemplates([source,source,source],"画室");
                var catalog=Read();
                catalog.Import(catalog.People.Single(),Area.Art,[source],new("分层图","画师","90","2026-12-01","示例"));
            }
            finally{File.Delete(source);}
        }
        Current=Folder;
    }
    public void Dispose()
    {
        Current=null;
        rootId.Check(Folder);
        if(!Path.GetFileName(Folder).StartsWith("OCStudio-UI-",StringComparison.Ordinal)||
            Path.GetDirectoryName(Folder)!=Path.TrimEndingDirectorySeparator(Path.GetTempPath()))return;
        try
        {
            SafeIO.CheckAncestors(Path.Join(role,Rules.Collection));
            File.Delete(LibraryDatabase.PathAt(Folder));
            for(int n=1;n<=5;n++)File.Delete(Path.Join(role,Rules.Collection,$"{n:D5}.PNG"));
            File.Delete(Path.Join(role,Rules.Config));File.Delete(Path.Join(role,Rules.Info));
            Directory.Delete(Path.Join(role,Rules.Collection));Directory.Delete(role);
            Directory.Delete(Path.Join(Folder,Rules.Characters));Directory.Delete(Folder);
        }
        catch(IOException ex){Program.Trace(ex.Message);}
    }
}

sealed partial class StudioWindow
{
    static IEnumerable<T> FindControls<T>(DependencyObject host) where T:DependencyObject
    {
        for(int n=0;n<VisualTreeHelper.GetChildrenCount(host);n++)
        {
            var child=VisualTreeHelper.GetChild(host,n);
            if(child is T found)yield return found;
            foreach(var nested in FindControls<T>(child))yield return nested;
        }
    }

    async Task ExerciseEditor()
    {
        async Task Respond(string choice)
        {
            await Task.Delay(310);
            var controls=VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                .SelectMany(p=>FindControls<Button>(p.Child)).ToArray();
            var button=controls.FirstOrDefault(b=>b.Content as string==choice);
            if(button==null)throw new Exception("No dialog button "+choice+" in "+string.Join("/",controls.Select(b=>b.Content)));
            Invoke(button);
            await Task.Delay(460);
        }
        T Named<T>(string name) where T:FrameworkElement=>FindControls<T>(inspector!).First(b=>AutomationProperties.GetName(b)==name);
        try
        {
            await Task.Delay(400);
            if(EditorFixture.Current==null||library?.Root!=EditorFixture.Current)throw new InvalidOperationException("Test library required");
            var p=library.People.Single();var a=p.Files[0];var b=p.Files[1];
            byte[] ReadOriginal(Media art)
            {
                using var input=art.OpenCurrent();
                using var output=new MemoryStream();
                input.CopyTo(output);
                return output.ToArray();
            }
            Check((storage!=null)==(Program.View=="editing-db"),"editor uses requested storage");
            var data=ReadOriginal(a);
            EnterPerson(p);await Task.Delay(180);
            var expand=FindControls<Button>(header).First(b=>AutomationProperties.GetName(b)=="查看资料");
            double before=header.ActualHeight;
            Invoke(expand);await Task.Delay(390);
            Check(profileOpen&&header.ActualHeight>before+12,"profile expands and moves tabs");
            Invoke(expand);await Task.Delay(95);Invoke(expand);await Task.Delay(350);
            Check(profileOpen&&header.ActualHeight>before+12,"reverse details animation");
            Invoke(expand);await Task.Delay(330);
            Check(!profileOpen&&Math.Abs(header.ActualHeight-before)<2,"profile returns to original layout");
            Check(Descendant<SplitButton>(header)?.Flyout is MenuFlyout {Items.Count:3},"import kinds include rights for this role");
            Check(Descendant<ComboBox>(filters)?.Items.Count==3,"filter lists groups for one role");
            Check(FileMenu(a).Items.OfType<MenuFlyoutSubItem>().Single().Items.Count==4,"file menu lists group commands");
            Inspect(a);ToggleInspector();await Task.Delay(340);
            Check(!HasDraft&&fullPhoto?.Source!=null&&inspector!.ActualWidth>=317,"clean picture inspector");
            ToggleInspector();await Task.Delay(70);ToggleInspector();await Task.Delay(340);
            Check(infoOpen&&inspector!.ActualWidth>=317,"inspector interruption keeps correct width");
            ToggleInspector();await Task.Delay(310);
            Check(!infoOpen&&inspector!.Visibility==Visibility.Collapsed,"inspector exits cleanly");
            ToggleInspector();await Task.Delay(330);
            Zoom(2);
            Named<TextBox>("文件名").Text="第一张 / 测试";
            Named<TextBox>("画师").Text="新画师";
            Named<TextBox>("价格（元）").Text="-1";
            Check(HasDraft&&!await CommitInline()&&HasDraft&&inlineError?.Visibility==Visibility.Visible,"invalid price keeps draft");
            Named<TextBox>("价格（元）").Text="18.50";
            Named<TextBox>("约稿日期").Text="2026-12-27";
            Invoke(Named<Button>("新建分组"));await Task.Delay(160);
            Check(!await CommitInline(),"reject empty new group");
            Named<TextBox>("新分组名称").Text="春季";
            Check(!await CommitInline(),"reject duplicate group");
            Named<TextBox>("新分组名称").Text="雪地";
            Check(await CommitInline()&&!HasDraft&&viewer!=null&&zoom==2&&slide==0,"save in place without losing zoom");
            var saved=new Core.Archive(library.Root,storage).People.Single();
            Check(saved.Avatar?.Info==new PictureInfo("第一张 / 测试","新画师","18.50","2026-12-27","雪地")&&
                saved.Avatar.NameOnDisk=="00001.PNG"&&data.SequenceEqual(ReadOriginal(a)),"save JSON and preserve original");
            Step(1);await Task.Delay(230);
            var chooser=Named<ComboBox>("所属分组");
            chooser.SelectedIndex=chooser.Items.IndexOf("雪地");
            Check(await CommitInline()&&b.Info.Group=="雪地","assign another image to existing group");
            Check(new Core.Archive(library.Root,storage).People.Single().Avatar?.Info==saved.Avatar?.Info,"second edit preserves first record");
            await Task.Delay(165);
            Named<TextBox>("文件名").Text="尚未保存";
            Step(1);await Respond("取消");
            Check(slide==1&&HasDraft,"cancel navigation leaves draft");
            Step(1);await Respond("放弃修改");
            Check(slide==2&&!HasDraft&&b.Label=="未命名","discard navigates without saving");
            Named<TextBox>("文件名").Text="保留";
            Step(-1);await Respond("保存");
            Check(slide==1&&!HasDraft&&p.Files[2].Label=="保留","save and continue");
            Back();await Task.Delay(280);
            var filter=Descendant<ComboBox>(filters)!;
            filter.SelectedIndex=filter.Items.IndexOf("雪地");await Task.Delay(230);
            Check(groupFilter=="雪地"&&((GridView)body.Children[0]).Items.Count==2,"filter keeps separate cards");
            search!.Text="00002";await Task.Delay(290);
            var tabs=Descendant<SelectorBar>(header)!;
            tabs.SelectedItem=tabs.Items[1];await Task.Delay(210);
            Check(groupFilter==null&&search!.Text==""&&VisibleFiles().Count==1,"dual view has independent filter");
            tabs.SelectedItem=tabs.Items[0];await Task.Delay(210);
            Check(groupFilter=="雪地"&&search!.Text=="00002"&&VisibleFiles().Single()==b,"restore search and group when switching back");
            search!.Text="";await Task.Delay(290);
            Descendant<ComboBox>(filters)!.SelectedIndex=0;await Task.Delay(240);
            Check(groupFilter==null&&VisibleFiles().Count==4,"show all after filtering");
            sortMode=OrderBy.Price;descending=true;ShowResults();await Task.Delay(230);
            Check(VisibleFiles()[0]==a&&VisibleFiles()[1]==p.Files[2],"sort by numeric price and put blank values last");
            sortMode=OrderBy.Number;descending=false;ShowResults();await Task.Delay(160);
            var firstSlot=(FrameworkElement)((GridView)body.Children[0]).Items[0];
            Invoke(FindControls<Button>(firstSlot).Single(button=>AutomationProperties.GetName(button)=="编辑图片信息"));
            await Task.Delay(400);
            var popup=VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).First(window=>FindControls<TextBox>(window.Child).Any());
            Check(FindControls<Image>(popup.Child).Any(image=>image.Source!=null),"editor preview visible");
            Invoke(FindControls<Button>(popup.Child).First(t=>AutomationProperties.GetName(t)=="新建分组"));
            await Task.Delay(220);
            Check(FindControls<TextBox>(popup.Child).Any(t=>AutomationProperties.GetName(t)=="新分组名称"),
                "modal editor switches to new group while it is open");
            FindControls<TextBox>(popup.Child).First(t=>AutomationProperties.GetName(t)=="新分组名称").Text="图册新组";
            Invoke(FindControls<Button>(popup.Child).First(t=>AutomationProperties.GetName(t)=="选择已有"));
            await Task.Delay(220);
            Check(FindControls<ComboBox>(popup.Child).Any(t=>AutomationProperties.GetName(t)=="所属分组"),
                "modal editor returns to existing group choices");
            Invoke(FindControls<Button>(popup.Child).First(t=>AutomationProperties.GetName(t)=="新建分组"));
            await Task.Delay(210);
            FindControls<TextBox>(popup.Child).First(t=>AutomationProperties.GetName(t)=="文件名").Text="";
            await Respond("保存");
            Check(!dialogOpen&&a.Label=="未命名"&&new Core.Archive(library.Root,storage).People.Single().Avatar?.NameOnDisk=="00001.PNG",
                "clear remark in native editor without changing avatar");
            Check(a.Info.Group=="图册新组"&&new Core.Archive(library.Root,storage).People.Single().ArtGroups.Contains("图册新组"),
                "modal new group retained after full reload");
            await SavePicture(a,a.Info with{Group="雪地"});
            Inspect(b);ToggleInspector();await Task.Delay(260);Zoom(2);
            await SavePortrait(p,b,new());
            Check(viewer!=null&&p.Avatar==b&&zoom==2&&!HasDraft,"keep current preview when setting portrait");
            await ToggleView(b);
            Check(viewer!=null&&b.IsView&&zoom==2&&p.Profile.Views?.Length==2,"mark dual view without exiting");
            await ToggleView(b);
            saved=new Core.Archive(library.Root,storage).People.Single();
            Check(!b.IsView&&zoom==2&&saved.Avatar?.NameOnDisk=="00002.PNG"&&saved.Profile.Views!.SequenceEqual(["00003.PNG"]),
                "remove one dual view without losing another or the portrait");
            Back();await Task.Delay(260);
            groupFilter="雪地";ShowResults();await Task.Delay(220);
            Inspect(a);await Task.Delay(250);
            await SavePicture(a,a.Info with{Group="春季"});
            Check(outsideResults&&previewFiles[slide]==a&&VisibleFiles().Single()==b,"edited item stays in viewer after leaving group");
            Step(1);await Task.Delay(260);
            Check(!outsideResults&&previewFiles.Single()==b&&slide==0,"no stale image when stepping in filtered results");
            Back();await Task.Delay(260);
            Check(groupFilter=="雪地"&&((GridView)body.Children[0]).Items.Count==1,"updated filtered view after back");
            Inspect(b);await Task.Delay(280);
            Check(previewFiles.Count==1&&previousPhoto?.Visibility==Visibility.Collapsed,"single filtered item hides navigation");
            await SavePicture(b,b.Info with{Group="春季"});
            Check(groupFilter==null&&!outsideResults&&previewFiles.Count==4&&previousPhoto?.Visibility==Visibility.Visible,
                "removing the last group member restores viewer navigation");
            Step(1);await Task.Delay(250);Check(previewFiles[slide]==p.Files[2],"step from the last former group member");
            Back();await Task.Delay(210);
            await RunJob("测试导入…",()=>library.Import(p,Area.Views,[a.FilePath],new("同图新编码")),"",checkPictures:true);
            for(int i=0;i<100&&matching!=null;i++)await Task.Delay(60);
            Check(!busy&&library.People.Single().ArtCount==5&&similarities?.Marked.Count==5&&
                  similarities.Marked.Any(m=>m.IsView&&m.NameOnDisk=="00005.PNG"),
                  "real PNG re-encode on dual-view import triggers automatic matching");
            var loaded=library;
            await Refresh();
            for(int i=0;i<100&&matching!=null;i++)await Task.Delay(60);
            Check(loaded!=library&&similarities?.Marked.Count==5&&similarities.Marked.All(m=>m.Owner==person),
                "refresh matches only current instances");
            Program.Trace("PASS all editor interactions");
        }
        catch(Exception ex){Program.Trace("FAIL "+ex);}
    }
}
#endif
