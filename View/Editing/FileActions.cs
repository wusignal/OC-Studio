using Windows.Storage.Pickers;
using WinRT.Interop;

namespace OCStudio;

sealed partial class StudioWindow
{
    async Task<string[]> PickFiles(IEnumerable<string> extensions,int max)
    {
        if(dialogOpen||busy||closed)return [];
#if STUDIO_PROBE
        if(WorkflowFixture.Current is { } fixture)return fixture.Choose(extensions,max);
#endif
        dialogOpen=true;
        try
        {
            var picker=new FileOpenPicker{ViewMode=PickerViewMode.Thumbnail,CommitButtonText="选择文件"};
            InitializeWithWindow.Initialize(picker,WindowNative.GetWindowHandle(this));
            foreach(string ext in extensions)picker.FileTypeFilter.Add(ext);
            var files=await picker.PickMultipleFilesAsync();
            if(files==null||files.Count==0)return [];
            if(files.Count>max)throw new ArgumentException($"一次最多选择 {max} 个文件。");
            var paths=files.Select(file=>file.Path).ToArray();
            if(paths.Any(string.IsNullOrEmpty))throw new IOException("请先把云端文件下载到本地。");
            return paths;
        }
        finally{dialogOpen=false;}
    }
    async Task<string?> PickDestination()
    {
        if(dialogOpen||busy||closed)return null;
#if STUDIO_PROBE
        if(WorkflowFixture.Current is { } fixture)return fixture.Output;
#endif
        dialogOpen=true;
        try
        {
            var picker=new FolderPicker{CommitButtonText="导出到此文件夹"};
            InitializeWithWindow.Initialize(picker,WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            var folder=await picker.PickSingleFolderAsync();
            if(folder==null)return null;
            if(string.IsNullOrEmpty(folder.Path))throw new IOException("请选择本地文件夹。");
            return folder.Path;
        }
        finally{dialogOpen=false;}
    }
    Action<int> Progress(int total)
    {
        var dispatcher=DispatcherQueue;
        return n=>dispatcher.TryEnqueue(()=>{
            if(!busy||closed)return;
            operation=$"正在导入   {n} / {total}";DrawStatus();
        });
    }
    async Task Import(Person p,Area target)
    {
        if(library==null)return;
        try
        {
            bool rights=target==Area.Rights;
            var origin=area;
            var previous=CurrentTab();
            var extensions=target switch{
                Area.Rights=>Rules.RightsFiles,
                Area.Art=>Rules.Imports.Union(VideoFormats.Extensions,StringComparer.OrdinalIgnoreCase),
                _=>Rules.Imports.Where(ext=>!VideoFormats.IsVideo(ext))
            };
            var paths=await PickFiles(extensions,500);
            if(paths.Length==0)return;
            bool hasVideo=target==Area.Art&&paths.Any(VideoFormats.IsVideo);
            var before=p.Files.Where(m=>m.InArea(target)).Select(m=>m.Relative).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Task<bool> Save(PictureInfo metadata)
            {
                var update=Progress(paths.Length);
                return RunJob("正在准备导入…",()=>library!.Import(p,target,paths,metadata,update,useFileName:paths.Length>1),$"已导入 {paths.Length} 个文件",()=>{
                    if(origin!=target)roleTabs[origin]=previous;
                    roleTabs.Remove(target);
                    query="";area=target;
                    groupFilter=InExplorer&&metadata.Group.Length>0?metadata.Group:null;
                    ShowPage();Appear(body.Children.FirstOrDefault() as FrameworkElement);
                    ScrollToImported(before);
                },checkPictures:!rights&&paths.Any(path=>!VideoFormats.IsVideo(path)));
            }
            if(rights)
            {
                if(await Ask("导入版权文件","确认导入",Stack(12,MessageCard(Glyph.Shield,
                    p.Profile.Name+"  ·  "+paths.Length+" 个文件"))))
                    await Save(new PictureInfo());
            }
            else await PictureForm(p,target,new PictureInfo(paths.Length==1?ArtworkNumbers.Name(paths[0]):"",
                Group:InExplorer&&target==Area.Art?groupFilter??"":""),null,paths.Length,Save,hasVideo:hasVideo);
        }
        catch(Exception e){Fail(e);}
    }

    async Task EditProvider(string? previous)
    {
        if(library==null)return;
        try
        {
            var input=Field("提供商名称",previous??"","工作室、商店或创作者");
            string value="";
            await Ask(previous==null?"新建提供商":"修改提供商",previous==null?"创建":"保存",Stack(15,input),()=>{
                value=input.Text.Trim();
                if(value==""||value=="待分配"||value.Any(char.IsControl))throw new ArgumentException("请输入有效的提供商名称。");
                if(library.Providers.Any(x=>x!=previous&&x.Equals(value,StringComparison.OrdinalIgnoreCase)))throw new ArgumentException("已经有同名提供商。");
            },()=>(previous??"")!=input.Text,input,()=>
                RunJob("正在更新提供商…",()=>library.SaveProvider(previous,value),previous==null?"已创建提供商":"已更新提供商名称",
                    ()=>{EnterProvider(value);DrawSidebar();}));
        }
        catch(Exception e){Fail(e);}
    }
    async Task ForgetProvider(string name)
    {
        try
        {
            if(library==null||name.Length==0)return;
            var note=MessageCard(Glyph.Store,name);
            if(!await Ask("移除空提供商","移除",Stack(12,note)))return;
            await RunJob("正在移除提供商…",()=>library.RemoveEmpty(name),"已移除空提供商");
        }
        catch(Exception e){Fail(e);}
    }
    Task ChangeProvider(IReadOnlyList<Media> files)=>PickTemplateDestination(files);
    async Task ImportTemplates(string owner)
    {
        if(library==null)return;
        try
        {
            var paths=await PickFiles([".psd"],128);
            if(paths.Length==0)return;
            var note=MessageCard(Glyph.Layers,$"{owner}  ·  {paths.Length} 份模板");
            var files=Stack(7,note);
            foreach(var f in paths.Take(6))
            {
                var title=Txt(Path.GetFileName(f),13,Sub);Tip(title,f);files.Children.Add(title);
            }
            if(paths.Length>6)files.Children.Add(HintLine($"另有 {paths.Length-6} 份…"));
            if(!await Ask("导入 PSD 模板","校验并导入",files))return;
            var update=Progress(paths.Length);
            await RunJob("正在校验 PSD…",()=>library.ImportTemplates(paths,owner,update),$"已为「{owner}」导入 {paths.Length} 份模板",
                ()=>{query="";ShowPage();Appear(body.Children.FirstOrDefault() as FrameworkElement);},checkPictures:true);
        }
        catch(Exception e){Fail(e);}
    }
    Task ExportOne(Media m,bool bundle)=>ExportTemplates([m],bundle?m.Label:null);
    Task ExportProvider(string owner)=>ExportTemplates(library!.Templates.Where(m=>m.Source==owner).ToArray(),Rules.ProviderTitle(owner));
    async Task ExportTemplates(IReadOnlyList<Media> files,string? label)
    {
        if(library==null)return;
        try
        {
            if(files.Count==0){Notice("请先选择要导出的模板。",true);return;}
            var folder=await PickDestination();
            if(folder==null)return;
            if(library.IsTemplateDirectory(folder)&&!await Ask("导出到当前模板库？","仍然导出",
                Stack(10,HintLine("导出到此处会在模板列表中产生重复项。"))))return;
            string output="";
            await RunJob("正在校验并导出 PSD…",()=>{
                if(label!=null)output=library.ExportBundle(files,folder,label);
                else
                {
                    output=SafeIO.Unique(folder,files[0].NameOnDisk);
                    Core.Archive.ExportPsd(files[0],output);
                }
            },"",()=>Notice("已导出至 "+output),false,changes:false);
        }
        catch(Exception e){Fail(e);}
    }
}
