using System.Globalization;

namespace OCStudio;

sealed partial class StudioWindow
{
    MenuFlyoutItem Command(string glyph,string label,Action execute,string shortcut="")
    {
        var item=new MenuFlyoutItem{Text=label,KeyboardAcceleratorTextOverride=shortcut};
        if(glyph.Length!=0)item.Icon=new FontIcon{Glyph=glyph};
        item.Click+=(_,_)=>{if(!closed&&!busy&&!dialogOpen)Try(execute);};
        return item;
    }

    Button More(string label,MenuFlyout menu)
    {
        var button=Tool(Glyph.More,label,()=>{});
        button.Flyout=menu;
        return button;
    }

    void ContextActions(FrameworkElement host,Func<MenuFlyout> make)
    {
        host.ContextRequested+=(_,e)=>{
            if(closed||busy||dialogOpen||selecting||e.Handled)return;
            e.Handled=true;
            Try(()=>{
                var menu=make();
                if(e.TryGetPosition(host,out var point))
                    menu.ShowAt(host,new FlyoutShowOptions{Position=point});
                else menu.ShowAt(host);
            });
        };
    }

    SplitButton ImportButton(Person owner,Area target)
    {
        var menu=new MenuFlyout();
        foreach(var kind in new[]{Area.Art,Area.Views,Area.Rights})
        {
            var glyph=kind switch{Area.Rights=>Glyph.Shield,Area.Views=>Glyph.Layers,_=>Glyph.Photo};
            menu.Items.Add(Command(glyph,"导入"+kind.Title()+"…",()=>_=Import(owner,kind),kind==target?"Ctrl+I":""));
        }
        var button=new SplitButton{Content=Row(8,new FontIcon{Glyph=Glyph.Add,FontSize=15},
            new TextBlock{Text="导入"+target.Title()}),Flyout=menu,VerticalAlignment=V.Center};
        // Use native accent resources, including Windows' light, dark and high-contrast states.
        foreach(var property in new[]{"Background","Foreground","BorderBrush"})
        foreach(var state in new[]{"","PointerOver","Pressed","Disabled"})
            if(resolvedTheme?.TryGetValue("AccentButton"+property+state,out var brush)==true)
                button.Resources["SplitButton"+property+state]=brush;
        if(resolvedTheme?.TryGetValue("AccentButtonForeground",out var ink)==true)
        {
            button.Resources["SplitButtonForegroundSecondary"]=ink;
            button.Resources["SplitButtonBorderBrushDivider"]=ink;
        }
        Tip(button,"导入"+target.Title()+(target==Area.Art?"（图片或视频）":"")+"  Ctrl+I  ·  展开可选其他文件类型");
        button.Click+=(_,_)=>{if(person==owner&&!busy&&!dialogOpen)_=Import(owner,target);};
        return button;
    }

    MenuFlyout RoleMenu(Person p,bool home)
    {
        var menu=new MenuFlyout();
        menu.Items.Add(Command(p.Profile.Starred?Glyph.Star:Glyph.StarOutline,p.Profile.Starred?"取消收藏设定":"收藏设定",()=>_=ToggleRoleStar(p)));
        if(home)
        {
            menu.Items.Add(Command(Glyph.People,"查看角色档案",()=>EnterPerson(p)));
            menu.Items.Add(Command(Glyph.Edit,"编辑角色资料…",()=>_=EditPerson(p)));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        else
        {
            menu.Items.Add(Command(Glyph.Refresh,"刷新资料库",()=>_=Refresh(),"F5"));
            if(p.NeedsSync&&p.Config.Error==null)
                menu.Items.Add(Command(Glyph.FolderAdd,"把新图片加入索引",
                    ()=>_=RunJob("正在更新索引…",()=>p.Edit(new Dictionary<Media,PictureInfo>()),"图片索引已同步")));
        }
        if(p.Database!=null)menu.Items.Add(Command(Glyph.Download,"导出角色资料…",()=>_=ExportArchive(p)));
        else menu.Items.Add(Command(Glyph.Folder,"打开角色文件夹",()=>Open(p.Folder)));
        return menu;
    }

    MenuFlyout ProviderMenu(string owner,int count,bool home)
    {
        var menu=new MenuFlyout();
        if(home)menu.Items.Add(Command(Glyph.Store,"查看模板",()=>EnterProvider(owner)));
        else menu.Items.Add(Command(Glyph.Refresh,"刷新资料库",()=>_=Refresh(),"F5"));
        if(owner.Length>0)menu.Items.Add(Command(Glyph.Edit,"修改提供商名称…",()=>_=EditProvider(owner)));
        if(home&&count>0)menu.Items.Add(Command(Glyph.Download,"整组导出…",()=>_=ExportProvider(owner)));
        if(count==0&&owner.Length>0&&!library!.MissingTemplates.ContainsKey(owner)&&!library.ChildrenOf(owner).Any())menu.Items.Add(Command(Glyph.Delete,"移除空提供商…",()=>_=ForgetProvider(owner)));
        return menu;
    }

    MenuFlyout FileMenu(Media m,bool inViewer=false)
    {
        var menu=new MenuFlyout();
        var items=menu.Items;
        if(!inViewer&&m.IsVideo)items.Add(Command(Glyph.Play,"播放视频",()=>Inspect(m)));
        else if(!inViewer&&m.IsImage)items.Add(Command(Glyph.Photo,"查看大图",()=>Inspect(m)));
        if(IsMarked(m))items.Add(Command(Glyph.Copy,"对照相似图片…",()=>_=ShowSimilar(m)));
        if(m.Area==Area.Art&&m.Owner is Person owner)
        {
            items.Add(Command(m.Info.Starred?Glyph.Star:Glyph.StarOutline,m.Info.Starred?"取消收藏稿件":"收藏稿件",()=>_=ToggleArtStar(m)));
            if(IsStarredArt&&!inViewer)items.Add(Command(Glyph.People,"查看角色档案",()=>EnterPerson(owner)));
            if(!inViewer)items.Add(Command(Glyph.Edit,m.IsVideo?"编辑视频信息…":"编辑图片信息…",()=>_=EditInfo(m)));
            var group=new MenuFlyoutSubItem{Text="所属分组",Icon=new FontIcon{Glyph=Glyph.Group}};
            group.Items.Add(Command(Glyph.Add,"新建分组…",()=>_=EditInfo(m,true)));
            group.Items.Add(new MenuFlyoutSeparator());
            foreach(var value in owner.ArtGroups.Prepend(""))
            {
                var choice=Command(m.Info.Group==value?Glyph.Check:"",value.Length==0?"未分组":value,
                    ()=>_=SavePicture(m,m.Info with{Group=value}));
                choice.IsEnabled=m.Info.Group!=value;
                group.Items.Add(choice);
            }
            items.Add(group);
            if(m.IsImage)
            {
                items.Add(Command(Glyph.People,owner.Avatar==m?"重新裁切头像":"设为头像",()=>_=CropPortrait(owner,m)));
                items.Add(Command(Glyph.Pin,m.IsView?"取消设定例图标记":"标为设定例图",()=>_=ToggleView(m)));
            }
        }
        if(m.Area==Area.Templates)
        {
            items.Add(Command(Glyph.Edit,"重命名…",()=>_=EditTemplate(m)));
            items.Add(Command(Glyph.Move,"移动到…",()=>_=ChangeProvider([m])));
            if(!inViewer)items.Add(Command(Glyph.Download,"导出 PSD 原件…",()=>_=ExportOne(m,false)));
            items.Add(Command(Glyph.Folder,"连同来源导出…",()=>_=ExportOne(m,true)));
        }
        if(CanRemove(m))
        {
            if(!inViewer&&m.Area==Area.Art)items.Add(Command(Glyph.Download,"导出…",()=>_=ExportMedia(m)));
            if(items.Count>0)items.Add(new MenuFlyoutSeparator());
            items.Add(Command(Glyph.Delete,"删除"+(m.Area switch{Area.Art=>"稿件",Area.Templates=>"模板",_=>"版权文件"})+"…",()=>_=RemoveFile(m)));
        }
        if(m.InDatabase&&m.Area==Area.Art)
        {
            return menu;
        }
        if(items.Count>0)items.Add(new MenuFlyoutSeparator());
        if(m.InDatabase)
        {
            if(m.Area!=Area.Templates)items.Add(Command(Glyph.Download,"导出原件…",()=>_=ExportMedia(m)));
            if(Rules.RightsFiles.Contains(m.Ext)||m.Ext==".psd")items.Add(Command(Glyph.Share,"导出并打开…",()=>_=ExportMedia(m,true)));
            return menu;
        }
        if(Rules.RightsFiles.Contains(m.Ext)||m.Ext==".psd")
            items.Add(Command(Glyph.Share,"用默认应用打开",()=>Open(m.FilePath)));
        if(!inViewer)items.Add(Command(Glyph.Open,"在文件夹中显示",()=>Open(m.FilePath,true)));
        return menu;
    }

    static string SortName(OrderBy key)=>key switch{
        OrderBy.Number=>"默认顺序",OrderBy.Artist=>"画师",OrderBy.Price=>"价格",OrderBy.Date=>"约稿日期",_=>"名称"};

    Button SortButton()
    {
        var menu=new MenuFlyout();
        bool art=CurrentArea is Area.Art or Area.Views;
        void Choice(string text,bool on,Action choose)
        {
            var option=new ToggleMenuFlyoutItem{Text=text,IsChecked=on};
            option.Click+=(_,_)=>{
                if(on){option.IsChecked=true;return;}
                if(!busy&&!dialogOpen&&!closed){choose();ShowResults();}
            };
            menu.Items.Add(option);
        }
        if(art)
        {
            foreach(var key in new[]{OrderBy.Number,OrderBy.Name,OrderBy.Artist,OrderBy.Date,OrderBy.Price})
                Choice(key==OrderBy.Name?"文件名":SortName(key),sortMode==key,()=>{sortMode=key;if(key==OrderBy.Number)descending=false;});
        }
        if(!art||sortMode!=OrderBy.Number)
        {
            if(art)menu.Items.Add(new MenuFlyoutSeparator());
            Choice("升序",!descending,()=>descending=false);
            Choice("降序",descending,()=>descending=true);
        }
        var label=art&&sortMode==OrderBy.Number?"默认顺序":"按"+(art&&sortMode==OrderBy.Name?"文件名":SortName(sortMode))+(descending?"降序":"升序");
        var control=Pill(Glyph.Sort,label,()=>{});
        control.Flyout=menu;
        Tip(control,label);
        return control;
    }

    List<Media> SortMedia(List<Media> files)
    {
        if(CurrentArea is not (Area.Art or Area.Views)||sortMode==OrderBy.Number)
        {
            if(descending)files.Reverse();
            return files;
        }
        if(sortMode==OrderBy.Price)
        {
            decimal? Price(Media m)=>decimal.TryParse(m.Info.Price,NumberStyles.Number,CultureInfo.InvariantCulture,out var n)?n:null;
            var prices=files.OrderBy(m=>Price(m)==null);
            return (descending?prices.ThenByDescending(Price):prices.ThenBy(Price)).ToList();
        }
        string Value(Media m)=>sortMode switch{
            OrderBy.Artist=>m.Info.Artist,OrderBy.Date=>m.Info.Date,_=>m.Label};
        var sorted=files.OrderBy(m=>string.IsNullOrWhiteSpace(Value(m)));
        return (descending?sorted.ThenByDescending(Value,StringComparer.CurrentCultureIgnoreCase):
            sorted.ThenBy(Value,StringComparer.CurrentCultureIgnoreCase)).ToList();
    }
}
