namespace OCStudio;

sealed partial class StudioWindow
{
    string? activeFolder;
    string TemplateLocation=>activeFolder??provider??"";
    readonly Dictionary<string,double> folderOffsets=new(StringComparer.OrdinalIgnoreCase);

    void GoToFolder(string path,bool back=false)
    {
        if(provider==null||library==null||path==TemplateLocation||busy||dialogOpen||locked)return;
        if(Origins.RootOf(path)!=provider||path.Contains('/')&&!library.TemplateFolders.Contains(path))
        {Notice("文件夹已变化，请刷新。",true);return;}
        if(query.Length==0)folderOffsets[TemplateLocation]=scroller?.VerticalOffset??0;
        LeaveSection(back,false);
        activeFolder=path==provider?null:path;
        ClearSelection();Notice(null);query="";
        ShowPage(offset:folderOffsets.GetValueOrDefault(path));
        EnterSection(back);
    }

    FrameworkElement FolderTrail(string path)
    {
        var parts=path.Split('/');
        var trail=new BreadcrumbBar{ItemsSource=parts,HorizontalAlignment=H.Stretch};
        AutomationProperties.SetName(trail,"模板路径");
        trail.ItemClicked+=(_,e)=>{
            if(!closed&&e.Index>=0&&e.Index<parts.Length-1)
                GoToFolder(string.Join("/",parts.Take(e.Index+1)),true);
        };
        return trail;
    }

    MenuFlyout FolderMenu(string path)
    {
        var menu=new MenuFlyout();
        menu.Items.Add(Command(Glyph.Folder,"打开文件夹",()=>GoToFolder(path)));
        menu.Items.Add(Command(Glyph.Edit,"重命名…",()=>_=EditFolder(path)));
        menu.Items.Add(Command(Glyph.Move,"移动到…",()=>_=PickTemplateDestination([],path)));
        if(!library!.ChildrenOf(path).Any()&&!library.Templates.Any(m=>Origins.Within(m.TemplatePath,path)))
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Command(Glyph.Delete,"移除空文件夹…",()=>_=ForgetFolder(path)));
        }
        return menu;
    }

    FrameworkElement FolderCard(string path,double width,bool rows,int count)
    {
        var label=path.Split('/')[^1];
        string summary=count==0?"文件夹":$"文件夹  ·  {count} 份模板";
        var text=Stack(4,Txt(label,14,Text,true),Txt(summary,12,Hint));text.VerticalAlignment=V.Center;
        var more=More("文件夹选项 · "+label,FolderMenu(path));
        Grid layout;
        if(rows)
        {
            layout=Columns(76,-1,0);layout.ColumnSpacing=14;layout.Height=78;layout.Padding=new(14,7,9,7);
            Put(layout,Icon(Glyph.Folder,30,Accent));Put(layout,text,1);Put(layout,more,2);
        }
        else
        {
            layout=Rows(0,64);
            var picture=new Border{Height=PhotoHeight(width),Child=Icon(Glyph.Folder,48,Accent),Background=Fill(Tint),CornerRadius=new(7,7,0,0)};
            Put(layout,picture);
            var footer=Columns(-1,0);footer.Padding=new(13,0,9,0);
            Put(footer,text);Put(footer,more,1);Put(layout,footer,0,1);
        }
        var tile=Tile(layout,label+"\n"+summary,()=>GoToFolder(path));
        ContextActions(tile,()=>FolderMenu(path));
        return tile;
    }

    async Task EditFolder(string? path=null)
    {
        if(library==null||string.IsNullOrEmpty(provider))return;
        try
        {
            string parent=path==null?TemplateLocation:Origins.ParentOf(path);
            var previous=path?.Split('/')[^1]??"";
            var name=Field("文件夹名称",previous,"输入文件夹名称",120);
            string value="";
            await Ask(path==null?"新建文件夹":"重命名文件夹",path==null?"创建":"保存",Stack(12,name),
                ()=>{value=name.Text.Trim();SafeIO.ValidateName(value);},
                ()=>previous!=name.Text,name,()=>RunJob("正在更新文件夹…",()=>{
                    if(path==null)library.CreateTemplateFolder(parent,value);
                    else library.MoveTemplateFolder(path,parent,value);
                },path==null?"已创建文件夹":"已重命名文件夹"));
        }
        catch(Exception e){Fail(e);}
    }

    async Task ForgetFolder(string path)
    {
        if(library==null)return;
        try
        {
            if(!await Ask("移除空文件夹","移除",Stack(10,Txt("移除「"+path.Split('/')[^1]+"」？",14,Text,false,true))))return;
            await RunJob("正在移除文件夹…",()=>library.RemoveTemplateFolder(path),"已移除空文件夹");
        }
        catch(Exception e){Fail(e);}
    }

    async Task EditTemplate(Media file)
    {
        if(library==null||file.Area!=Area.Templates)return;
        try
        {
            string previous=Path.GetFileNameWithoutExtension(file.NameOnDisk);
            string value="";
            var name=Field("文件名",previous,"输入文件名",241);
            var row=Columns(-1,0);row.ColumnSpacing=8;Put(row,name);
            var extension=Txt(Path.GetExtension(file.NameOnDisk),14,Sub);extension.Margin=new(0,20,0,0);Put(row,extension,1);
            await Ask("重命名模板","保存",Stack(12,row),()=>{
                value=name.Text.Trim();
                if(value.EndsWith(".psd",StringComparison.OrdinalIgnoreCase))value=value[..^4].TrimEnd();
                SafeIO.ValidateName(value);
                value+=Path.GetExtension(file.NameOnDisk);
                Core.Archive.CheckTemplateName(value);
            },()=>name.Text!=previous,name,()=>RunJob("正在重命名…",()=>library.RenameTemplate(file,value),"已重命名模板",
                ()=>{if(viewer!=null)CloseViewer();}));
        }
        catch(Exception e){Fail(e);}
    }

    async Task PickTemplateDestination(IReadOnlyList<Media> files,string? folder=null)
    {
        if(library==null)return;
        if(folder==null&&files.Count==0){Notice("请先选择模板。",true);return;}
        try
        {
            string? current=folder==null?(files.All(m=>m.TemplatePath==files[0].TemplatePath)?files[0].TemplatePath:null):Origins.ParentOf(folder);
            var options=library.Providers.Where(x=>x.Length>0).Concat(library.TemplateFolders)
                .Where(path=>!string.Equals(path,current,StringComparison.OrdinalIgnoreCase)&&
                    (folder==null||!Origins.Within(path,folder))).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            if(options.Length==0){Notice("请先新建另一个文件夹或提供商。",true);return;}
            var picker=new ComboBox{Header="目标位置",HorizontalAlignment=H.Stretch,HorizontalContentAlignment=H.Stretch,
                PlaceholderText="选择提供商或文件夹",ItemsSource=options.Select(path=>path.Replace("/","  ›  ")).ToArray()};
            AutomationProperties.SetName(picker,"目标位置");
            var summary=folder==null?files.Count==1?files[0].NameOnDisk:$"{files.Count} 份模板":folder.Split('/')[^1];
            var title=Txt(summary,14,Sub);Tip(title,summary);
            string dest="";
            await Ask(folder==null?"移动模板":"移动文件夹","移动",Stack(12,title,picker),()=>{
                if(picker.SelectedIndex<0)throw new ArgumentException("请选择目标位置。");
                dest=options[picker.SelectedIndex];
            },null,picker,()=>RunJob("正在移动…",()=>{
                if(folder==null)library.MoveTemplates(files,dest);
                else library.MoveTemplateFolder(folder,dest,folder.Split('/')[^1]);
            },"已移动到 "+dest,()=>{if(viewer!=null)CloseViewer();}));
        }
        catch(Exception e){Fail(e);}
    }
}
