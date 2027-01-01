#if STUDIO_PROBE
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;

namespace OCStudio;

// All input and output for these UI tests lives inside one newly created directory.
// Only the OS picker result is substituted. Dialog controls and storage are real.
sealed class WorkflowFixture:IDisposable
{
    public static WorkflowFixture? Current {get;private set;}
    public string Folder {get;}=Directory.CreateTempSubdirectory("OCStudio-Flows-").FullName;
    readonly Location location;
    public string Output {get;}
    public string Psd {get;}
    public string Bad {get;}
    public string Png {get;}
    public string Document {get;}
    public string[] Paths {get;set;}=[];
    public string[] Filter {get;private set;}=[];
    public WorkflowFixture()
    {
        location=Location.Read(Folder);
        var input=SafeIO.Child(Folder,"input",true);
        Output=SafeIO.Child(Folder,"out",true);
        Psd=Path.Join(input,"示范文件.psd");Bad=Path.Join(input,"损坏.psd");
        Png=Path.Join(input,"输入.png");Document=Path.Join(input,"版权说明.txt");
        File.WriteAllBytes(Psd,Convert.FromHexString("3842505300010000000000000003000000010000000100080003"+new string('0',28)+"2080F0"));
        File.WriteAllBytes(Bad,[1,2,3,4]);File.WriteAllText(Document,"sample only");
        using var png=Assembly.GetExecutingAssembly().GetManifestResourceStream("OCStudio.png")!;
        using(var file=File.Create(Png))png.CopyTo(file);
        Current=this;
    }
    public string[] Choose(IEnumerable<string> extensions,int max)
    {
        location.Check(Folder);
        var files=Paths;Paths=[];Filter=extensions.ToArray();
        if(files.Length>max||files.Any(n=>n!=Psd&&n!=Bad&&n!=Png&&n!=Document))
            throw new InvalidOperationException("Test input outside fixture.");
        return files;
    }
    public void Dispose()
    {
        Current=null;
        try
        {
            location.Check(Folder);
            if(!Path.GetFileName(Folder).StartsWith("OCStudio-Flows-",StringComparison.Ordinal)||
                Path.GetDirectoryName(Folder)!=Path.TrimEndingDirectorySeparator(Path.GetTempPath()))return;
            void Clean(string path)
            {
                SafeIO.CheckAncestors(path);
                foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if(!entry.FullName.StartsWith(Folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                        (entry.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected object in UI fixture.");
                    if(entry is DirectoryInfo)Clean(entry.FullName);
                    else entry.Delete();
                }
                Directory.Delete(path);
            }
            Clean(Folder);
        }
        catch(IOException e){Program.Trace(e.Message);}
    }
}

sealed partial class StudioWindow
{
    async Task ExerciseWorkflows()
    {
        try
        {
            var fx=WorkflowFixture.Current??throw new InvalidOperationException("No workflow fixture.");
            Check(library?.Root==fx.Folder&&library.People.Count==0&&storage!=null&&LibraryDatabase.Exists(fx.Folder),"start with empty database");
            async Task Settle()
            {
                for(int i=0;i<150&&(busy||matching!=null);i++)await Task.Delay(60);
                await Task.Delay(235);
                if(busy||dialogOpen)throw new InvalidOperationException("UI still busy.");
            }
            async Task<DependencyObject> Popup(string button)
            {
                for(int i=0;i<100;i++)
                {
                    await Task.Delay(65);
                    foreach(var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot))
                    {
                        if(FindControls<Button>(popup.Child).Any(b=>b.Content as string==button))
                        {
                            await Task.Delay(200);return popup.Child;
                        }
                    }
                }
                throw new Exception("Missing dialog button "+button+" "+alert);
            }
            TextBox Input(DependencyObject popup,string name)=>FindControls<TextBox>(popup)
                .First(t=>AutomationProperties.GetName(t)==name);
            async Task Submit(Task operation,DependencyObject popup,string button)
            {
                var next=FindControls<Button>(popup).First(b=>b.Content as string==button);
                if(!next.IsEnabled)throw new InvalidOperationException("Disabled: "+button);
                if(popup is not UIElement scope||!HitsElement(scope,next))
                    throw new InvalidOperationException("Unreachable dialog button: "+button);
                Invoke(next);
                await operation.WaitAsync(TimeSpan.FromSeconds(25));
                await Settle();
            }
            async Task Confirm(Task operation,string label)=>await Submit(operation,await Popup(label),label);
            async Task BlockWrite(Task edit,DependencyObject pane,string action,string label)
            {
                var file=LibraryDatabase.PathAt(fx.Folder);
                if(storage?.FilePath!=file||library?.Root!=fx.Folder)
                    throw new InvalidOperationException("Only a workflow fixture can be locked.");
                byte[] Digest()=>SHA256.HashData(File.ReadAllBytes(file));
                var original=Digest();
                using var hold=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                var submit=FindControls<Button>(pane).First(b=>b.Content as string==action);
                Invoke(submit);
                for(int i=0;i<150;i++)
                {
                    await Task.Delay(55);
                    if(edit.IsCompleted||!busy&&FindControls<TextBlock>(pane).Any(t=>
                        t.Visibility==Visibility.Visible&&t.Text.Contains("重试")))break;
                }
                Program.Trace($"editor {label} open={dialogOpen} closed={edit.IsCompleted} busy={busy} submit={submit.IsEnabled} retry="+
                    string.Join("/",FindControls<TextBlock>(pane).Where(t=>t.Text.Contains("重试")).Select(t=>t.Visibility)));
                Check(dialogOpen&&!edit.IsCompleted&&!busy&&submit.IsEnabled&&
                    FindControls<TextBlock>(pane).Any(t=>t.Visibility==Visibility.Visible&&t.Text.Contains("重试"))&&
                    original.SequenceEqual(Digest()),label+" blocked write preserves DB and offers retry");
            }
            async Task Provider(string? oldName,string name)
            {
                var t=EditProvider(oldName);var action=oldName==null?"创建":"保存";
                var modal=await Popup(action);
                Input(modal,"提供商名称").Text=name;
                if(oldName!=null)
                {
                    await BlockWrite(t,modal,action,"provider");
                    Check(Input(modal,"提供商名称").Text==name&&library!.Providers.Contains(oldName),"provider rename preserves proposed name");
                }
                await Submit(t,modal,action);
                Check(provider==name&&library!.Providers.Contains(name)&&listMode,"provider opened in list mode "+name);
            }
            Grid[] Shades()=>root.Children.OfType<Grid>().Where(g=>g.Name=="DialogShade").ToArray();
            await Settle();
            using(var transfer=new TransferState())
            {
                var checkpoint=transfer.PauseAsync();
                Check(!checkpoint.IsCompleted&&transfer.PauseRequested,
                    "pause request waits for the active writer");
                var writer=Task.Run(transfer.WaitForResume,transfer.Stop.Token);
                Check(await checkpoint.WaitAsync(TimeSpan.FromSeconds(4))&&!writer.IsCompleted,
                    "pause is acknowledged only at a blocked boundary");
                transfer.Continue();
                await writer.WaitAsync(TimeSpan.FromSeconds(4));
                var pending=transfer.PauseAsync();
                transfer.Continue();
                Check(!await pending&&!transfer.PauseRequested,"released request cannot acknowledge a later pause");
                var cancelled=transfer.PauseAsync();
                writer=Task.Run(transfer.WaitForResume,transfer.Stop.Token);
                await cancelled.WaitAsync(TimeSpan.FromSeconds(4));
                transfer.Stop.Cancel();
                try{await writer.WaitAsync(TimeSpan.FromSeconds(4));}catch(OperationCanceledException){}
                Check(writer.IsCanceled,"cancelling a paused worker releases it");
            }
            var completion=ShowSignatureComplete();
            var finish=await Popup("完成");
            Check(finish is ContentDialog{Title:"签名完成",PrimaryButtonText:"完成",Content:null} result&&
                string.IsNullOrEmpty(result.SecondaryButtonText)&&string.IsNullOrEmpty(result.CloseButtonText),
                "signature completion contains one action and no helper text");
            ((ContentDialog)finish).Hide();
            await Task.Delay(370);
            Check(!completion.IsCompleted&&dialogOpen,"implicit dismissal cannot bypass signature acknowledgement");
            await Submit(completion,finish,"完成");
            Check(!dialogOpen&&Shades().Length==0,"acknowledgement releases the modal shade");
            var work=EditPerson(null);
            var pane=await Popup("创建");
            Input(pane,"姓名").Text="星屑";
            Input(pane,"昵称").Text="小星";
            Input(pane,"出生日期").Text="2023-02-29";
            Invoke(FindControls<Button>(pane).First(b=>b.Content as string=="创建"));
            await Task.Delay(290);
            Check(!work.IsCompleted&&storage!.Load().Index.People.Count==0,"invalid birthday keeps create dialog open and writes nothing");
            Input(pane,"出生日期").Text="2024-02-29";
            Input(pane,"简介").Text="测试角色";
            Input(pane,"角色标签").Text="冷色，星";
            await Submit(work,pane,"创建");
            Check(storage!=null&&library!.People.Count==1&&person?.Profile.Alias=="小星"&&
                !Directory.Exists(Path.Join(fx.Folder,Rules.Characters)),"first write creates only the database");
            work=EditPerson(person!);pane=await Popup("保存");
            var beforeDiscard=Shades().SingleOrDefault();
            Input(pane,"姓名").Text="星尘";
            Input(pane,"简介").Text=new string('星',5000);
            Input(pane,"角色标签").Text=string.Join("，",Enumerable.Range(1,36).Select(i=>new string('冬',25)+i));
            Invoke(FindControls<Button>(pane).First(b=>b.Content as string=="取消"));
            var discard=await Popup("继续编辑");
            Check(dialogOpen&&!work.IsCompleted&&FindControls<Button>(discard).Any(b=>b.Content as string=="放弃修改"),
                "discard uses a separate decision dialog");
            Invoke(FindControls<Button>(discard).First(b=>b.Content as string=="继续编辑"));
            pane=await Popup("保存");
            Input(pane,"昵称").Text="星子";
            await Task.Delay(145);
            Invoke(FindControls<Button>(pane).First(b=>b.Content as string=="取消"));
            discard=await Popup("继续编辑");
            Invoke(FindControls<Button>(discard).First(b=>b.Content as string=="继续编辑"));
            pane=await Popup("保存");
            Check(dialogOpen&&!work.IsCompleted&&Input(pane,"昵称").Text=="星子","cancel discard keeps profile draft");
            Check(!Animations||beforeDiscard!=null&&beforeDiscard==Shades().SingleOrDefault(),
                "editor and both dismissal confirmations retain the same shade");
            await BlockWrite(work,pane,"保存","role profile");
            Check(Input(pane,"简介").Text==new string('星',5000)&&person!.Profile.Bio=="测试角色",
                "failed profile update retains the whole draft and the previous version");
            await Submit(work,pane,"保存");
            Check(nextDialogShade==null&&Shades().Length==0,"saved editor leaves no residual shade");
            Check(person!.Profile.Bio==new string('星',5000)&&person.Profile.Alias=="星子","long biography and alias survive retry");
            Check(person!.Profile.Name=="星尘"&&person.FolderName=="'星屑'","editing profile preserves original record id");
            var more=FindControls<Button>(header).First(b=>AutomationProperties.GetName(b)=="查看资料");
            Invoke(more);await Task.Delay(410);
            Check(profileOpen&&body.ActualHeight>100&&header.ActualHeight<root.ActualHeight*.65&&
                FindControls<ScrollViewer>(header).Any(v=>v.ScrollableHeight>100),"long biography and tags scroll without pushing artwork out");
            Invoke(more);await Task.Delay(310);
            fx.Paths=[fx.Png,fx.Psd];
            work=Import(person,Area.Art);pane=await Popup("确认导入");
            Input(pane,"画师").Text="手绘测试";
            Input(pane,"每张价格（元）").Text="36";
            Invoke(FindControls<Button>(pane).First(b=>AutomationProperties.GetName(b)=="新建分组"));
            await Task.Delay(170);
            Input(pane,"新分组名称").Text="冬夜";
            await BlockWrite(work,pane,"确认导入","art import");
            Check(Input(pane,"新分组名称").Text=="冬夜"&&Input(pane,"画师").Text=="手绘测试"&&
                Input(pane,"每张价格（元）").Text=="36"&&person.ArtCount==0,"batch metadata retained after write failure");
            await Submit(work,pane,"确认导入");
            Check(person!.ArtCount==2&&person.Files.All(m=>m.Info.Artist=="手绘测试"&&m.Info.Group=="冬夜"&&m.Label==ArtworkNumbers.Name(m.Ext==".png"?fx.Png:fx.Psd))&&
                person.Files.Select(m=>m.NameOnDisk).SequenceEqual(["00001.PNG","00002.PSD"]),"import PNG and PSD preserving serial order and shared group");
            work=EditInfo(person.Files[0],true);pane=await Popup("保存");
            Input(pane,"文件名").Text="第一稿";
            Input(pane,"新分组名称").Text="复核组";
            await BlockWrite(work,pane,"保存","picture edit");
            Check(Input(pane,"文件名").Text=="第一稿"&&Input(pane,"新分组名称").Text=="复核组"&&
                person.Files[0].Info.Group=="冬夜","art and group draft remain in the editor");
            await Submit(work,pane,"保存");
            Check(person.Files[0].Info.Group=="复核组"&&person.Files[0].NameOnDisk=="00001.PNG"&&
                person.Files[1].Info.Group=="冬夜","one retry changes only the edited picture");
            fx.Paths=[fx.Png];
            await Confirm(Import(person,Area.Views),"确认导入");
            Check(area==Area.Views&&person!.ArtCount==3&&person.Files.Single(m=>m.IsView).NameOnDisk=="00003.PNG",
                "dual-view import co-located with art and marked");
            work=ChoosePortrait(person!);pane=await Popup("下一步");
            var search=FindControls<AutoSuggestBox>(pane).Single(b=>AutomationProperties.GetName(b)=="查找头像稿件");
            var portraits=FindControls<GridView>(pane).First();
            Descendant<TextBox>(search)!.Text="00002";
            for(int spin=0;spin<20&&portraits.Items.Count!=1;spin++)await Task.Delay(65);
            Program.Trace($"portrait filter value={search.Text} results={portraits.Items.Count} expected={person!.Files.Count(m=>m.Matches("00002"))}");
            Check(portraits.Items.Count==1,"portrait chooser filters by serial number");
            portraits.SelectedIndex=0;
            Invoke(FindControls<Button>(pane).Single(b=>b.Content as string=="下一步"));
            pane=await Popup("设为头像");
            var zoom=FindControls<Slider>(pane).Single();
            for(int i=0;i<60&&!zoom.IsEnabled;i++)await Task.Delay(50);
            Check(person!.Avatar==null&&zoom.IsEnabled&&HitsElement((UIElement)pane,zoom),"crop required before choosing portrait");
            zoom.Value=2;
            await Submit(work,pane,"设为头像");
            Check(person.Avatar?.NameOnDisk=="00002.PSD"&&person.Profile.Crop?.Zoom==2,"set cropped portrait from filtered art");
            await Confirm(CropPortrait(person,person.Files[0]),"取消");
            Check(person.Avatar?.NameOnDisk=="00002.PSD","cancel replacement leaves portrait intact");
            work=ChoosePortrait(person);pane=await Popup("下一步");
            Check(!FindControls<Button>(pane).Any(b=>b.Content as string=="清除头像"),"cannot clear portrait");
            await Submit(work,pane,"取消");
            fx.Paths=[fx.Document];
            await Confirm(Import(person,Area.Rights),"确认导入");
            Check(area==Area.Rights&&person!.RightsCount==1&&person.ArtCount==3,"import role-specific rights");
            await ExportMedia(person!.Files.Single(m=>m.Area==Area.Rights));
            Check(File.ReadAllText(Path.Join(fx.Output,Path.GetFileName(fx.Document)))=="sample only","export original from database");
            await Confirm(ExportArchive(person),"导出");
            var restored=new Core.Archive(Directory.GetDirectories(fx.Output).Single());
            Check(restored.People.Single().Profile.Name=="星尘"&&restored.People.Single().RightsCount==1&&
                restored.People.Single().Files.Single(f=>f.IsView).NameOnDisk=="输入.png","single role export includes correct view, profile and rights");

            var role=person!;
            Navigate(PageKind.People);await Settle();
            async Task ClickStar(DependencyObject host,string name)
            {
                var button=FindControls<Button>(host).First(b=>AutomationProperties.GetName(b)==name);
                Check(HitsElement(root,button),name+" reachable");
                Invoke(button);await Task.Delay(240);await Settle();
            }
            await ClickStar(body,"收藏设定");
            Navigate(PageKind.StarredPeople);await Settle();
            Check(role.Profile.Starred&&IsPeople&&roleCards.Count==1,"favorite role in sidebar");
            EnterPerson(role);await Task.Delay(550);
            await ClickStar(body,"收藏稿件");
            var starred=role.Files.Single(m=>m.Info.Starred);
            Check(person==role&&viewer==null,"star click stays on card page");
            await ToggleArtStar(role.Files.First(m=>m.IsView));
            Back();await Settle();
            Check(IsStarredPeople,"role back restores favorites");
            Navigate(PageKind.StarredArt);await Settle();
            Check(VisibleFiles().Count==2&&CurrentArea==Area.Art,"two favorite references");
            search!.Text=role.Profile.Name;await Settle();
            Check(VisibleFiles().Count==2,"search favorites by role");
            Inspect(starred);await Task.Delay(440);
            Check(viewerStar!=null&&previewFiles.Count==2,"favorite viewer opens");
            await ClickStar(viewer!,"取消收藏稿件");
            Check(outsideResults&&VisibleFiles().Count==1&&!starred.Info.Starred,"unstar in preview keeps current visible");
            Step(1);await Settle();
            Check(previewFiles.Count==1&&previewFiles[slide].IsView&&previewFiles[slide].Info.Starred,"step to remaining favorite");
            Back();await Task.Delay(450);
            await ClickStar(body,"取消收藏稿件");
            Check(VisibleFiles().Count==0&&role.ArtCount==3,"remove final star keeps all art");
            Navigate(PageKind.StarredPeople);await Settle();
            await ClickStar(body,"取消收藏设定");
            Check(!role.Profile.Starred&&roleCards.Count==0,"remove role star preserves role");
            Navigate(PageKind.Providers);
            await Provider(null,"雪原");
            fx.Paths=[fx.Png];
            await Confirm(ImportTemplates("雪原"),"校验并导入");
            Check(fx.Filter.SequenceEqual([".psd"])&&library!.Templates.Count==0&&alertIsError,"template filter and backend reject ordinary PNG");
            Notice(null);
            fx.Paths=[fx.Psd,fx.Bad];
            await Confirm(ImportTemplates("雪原"),"校验并导入");
            Check(library!.Templates.Count==0&&alertIsError,"bad PSD rolls back a mixed template batch");
            Notice(null);
            fx.Paths=[fx.Psd,fx.Psd];
            await Confirm(ImportTemplates("雪原"),"校验并导入");
            Check(library.Templates.Count==2&&library.Templates.All(t=>t.Source=="雪原")&&library.Templates.Select(t=>t.Relative).Distinct().Count()==2,
                "valid PSDs get unique names and correct provider");
            await Provider("雪原","雪色");
            Check(library.Templates.All(t=>t.Source=="雪色"),"renamed provider propagated to source map");
            Back();await Settle();
            await Provider(null,"远方");Back();await Settle();EnterProvider("雪色");
            work=ChangeProvider([library.Templates.First()]);
            pane=await Popup("移动");
            var picker=FindControls<ComboBox>(pane).First();
            picker.SelectedIndex=picker.Items.IndexOf("远方");
            await Submit(work,pane,"移动");
            Check(library.Templates.Count(t=>t.Source=="远方")==1&&library.Templates.Count(t=>t.Source=="雪色")==1,
                "template moves to selected provider only");
            var template=library.Templates.Single(t=>t.Source=="远方");
            await ExportOne(template,false);
            Check(File.ReadAllBytes(Path.Join(fx.Output,template.NameOnDisk)).SequenceEqual(File.ReadAllBytes(fx.Psd)),"single PSD output is byte exact");
            await ExportProvider("远方");
            var origin=Directory.EnumerateDirectories(fx.Output).Single(d=>File.Exists(Path.Join(d,Rules.Config)));
            Check(new Origins(origin).Files.Values.Single()=="远方","group export retains source provider");
            async Task Folder(string? oldPath,string name)
            {
                var edit=EditFolder(oldPath);string button=oldPath==null?"创建":"保存";
                var form=await Popup(button);Input(form,"文件夹名称").Text=name;
                await Submit(edit,form,button);
            }
            async Task Move(Task edit,string path)
            {
                var modal=await Popup("移动");
                var picker=FindControls<ComboBox>(modal).First();
                picker.SelectedIndex=picker.Items.IndexOf(path.Replace("/","  ›  "));
                if(picker.SelectedIndex<0)throw new Exception("Missing folder option");
                await Submit(edit,modal,"移动");
            }
            await Folder(null,"春");
            GoToFolder("雪色/春");await Settle();
            await Folder(null,"图包");
            Check(library.HasTemplateFolder("雪色/春/图包")&&FindControls<BreadcrumbBar>(header).Any(),
                "folder and nested folder created with a breadcrumb");
            Back();await Settle();
            Check(TemplateLocation=="雪色"&&VisibleFiles().Count==1,"back moves up a single level");
            await Move(ChangeProvider(VisibleFiles()),"雪色/春/图包");
            Check(VisibleFiles().Count==0&&library.Templates.Any(t=>t.TemplatePath=="雪色/春/图包"),
                "template moved into nested folder");
            GoToFolder("雪色/春");await Settle();GoToFolder("雪色/春/图包");await Settle();
            work=EditTemplate(VisibleFiles().Single());pane=await Popup("保存");
            Input(pane,"文件名").Text="雪地样本";
            await Submit(work,pane,"保存");
            Check(VisibleFiles().Single().NameOnDisk=="雪地样本.psd"&&VisibleFiles().Single().Relative=="雪色/春/图包/雪地样本.psd",
                "rename changes actual PSD path");
            Back();await Settle();Back();await Settle();
            await Folder("雪色/春","春天");
            await Move(PickTemplateDestination([],"雪色/春天"),"远方");
            Check(library.Templates.Any(t=>t.Relative=="远方/春天/图包/雪地样本.psd")&&library.HasTemplateFolder("远方/春天/图包"),
                "folder rename and cross-provider move preserve descendants");
            await Folder(null,"待移除");
            await Confirm(ForgetFolder("雪色/待移除"),"移除");
            Check(!library.HasTemplateFolder("雪色/待移除"),"empty folder removed using native confirmation");
            Back();await Provider(null,"临时");Back();await Settle();
            await Confirm(ForgetProvider("临时"),"移除");
            Check(!library.Providers.Contains("临时")&&library.Templates.Count==2,"remove empty provider safely");
            await Confirm(ExportArchive(),"导出");
            var all=Directory.EnumerateDirectories(fx.Output).Single(d=>Directory.Exists(Path.Join(d,Rules.Templates)));
            var complete=new Core.Archive(all);
            Check(complete.People.Single().ArtCount==3&&complete.Templates.Count==2&&complete.Providers.Count==2,
                "full library export reopens with templates and characters");
            await Task.Run(()=>storage!.Verify());
            Check(true,"database verifies after all UI write operations");
            byte[] sample=[11,44,55,255];
            var frameSample=UploadPixels(new(1,1,sample),default);
            Check(sample.All(x=>x==0),"decoded pixel copies cleared immediately after upload");
            using(var pixels=frameSample.PixelBuffer.AsStream())
                Check(pixels.ReadByte()==11,"uploaded sample visible in active session");
            var imageToken=imageSession.Token;
            ForgetSession();LockedPage();
            using(var pixels=frameSample.PixelBuffer.AsStream())
                Check(imageToken.IsCancellationRequested&&pixels.ReadByte()==0&&pixels.ReadByte()==0&&
                    pixels.ReadByte()==0&&pixels.ReadByte()==0&&storage==null&&library==null,
                    "lock cancels session and clears surviving preview pixels");
            Program.Trace("PASS all workflow interactions");
        }
        catch(Exception ex){Program.Trace("FAIL "+ex);}
        finally
        {
            if(!closed)
            {
                if(busy||dialogOpen||HasDraft)Application.Current.Exit();
                else Close();
            }
        }
    }
}
#endif
