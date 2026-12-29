namespace OCStudio;

sealed partial class StudioWindow
{
    void ShowPage(bool preserveScroll=false,double? offset=null)
    {
        StopFlight();filterTimer.Stop();CancelPreviews();SyncNavigation();
        layoutWidth=pageHost.ActualWidth;layoutHeight=root.ActualHeight;
        double previous=offset??(preserveScroll?scroller?.VerticalOffset??0:0);
        var focused=preserveScroll&&search!=null&&search.FocusState!=FocusState.Unfocused;
        var edit=search==null?null:Descendant<TextBox>(search);
        var caret=edit?.SelectionStart??query.Length;
        search=null;countBadge=null;identityHeader=null;profileExtras.Clear();
        if(page.Children.Count==0)
        {
            foreach(var size in new[]{0,0,-1})page.RowDefinitions.Add(new(){Height=Unit(size)});
            Put(page,header);Put(page,filterBar,0,1);Put(page,body,0,2);
            Put(filterBar,filters,1);
        }
        page.Padding=new(Inset,person!=null?14:24,Inset,0);page.RowSpacing=13;
        if(settingsOpen){StoragePage();return;}
        filterBar.Visibility=Visibility.Visible;
        Replace(header,person!=null?PersonHeader(person):provider!=null?ProviderHeader(provider):MainHeader());
        BuildFilters();
        ShowResults(previous,false);
        if(focused&&search!=null)search.Loaded+=(s,_)=>{
            if(!ReferenceEquals(s,search)||search==null)return;
            search.Focus(FocusState.Programmatic);
            if(Descendant<TextBox>(search) is TextBox input)input.SelectionStart=Math.Min(caret,input.Text.Length);
        };
    }
    void BuildFilters()
    {
        while(filterBar.Children.Count>1)filterBar.Children.RemoveAt(1);
        var placeholder=IsPeople?"搜索角色、标签或文件":IsProviders?"搜索提供商或模板":
            provider!=null?"搜索模板或文件夹":area is Area.Art or Area.Views?"搜索文件名、画师或分组":"搜索文件";
        var input=Search(placeholder,Math.Clamp(Inner*(person==null?.36:.31),165,310));
        input.IsEnabled=library!=null;
        input.Margin=new(0,0,Small?6:12,0);Put(filterBar,input);
    }
    static T? Descendant<T>(DependencyObject obj) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
        {
            var next=VisualTreeHelper.GetChild(obj,i);
            if(next is T result)return result;
            if(Descendant<T>(next) is T nested)return nested;
        }
        return null;
    }
    AutoSuggestBox Search(string hint,double width)
    {
        var box=new AutoSuggestBox{PlaceholderText=hint,Text=query,MinWidth=120,Width=width,
            QueryIcon=new SymbolIcon(Symbol.Find),VerticalAlignment=V.Center};
        AutomationProperties.SetName(box,hint);
        box.TextChanged+=(_,_)=>{
            if(search!=box||query==box.Text)return;
            query=box.Text;
            if(query.Length==0){filterTimer.Stop();ShowResults();}else Restart(filterTimer);
        };
        box.QuerySubmitted+=(_,_)=>{if(search==box){filterTimer.Stop();query=box.Text;ShowResults();}};
        search=box;
        return box;
    }
    Border Count(string label)
    {
        countBadge=Txt(label,12,Accent,true);
        return new(){Child=countBadge,Padding=Pad(9,3),Background=Fill(Tint),CornerRadius=new(13),VerticalAlignment=V.Center};
    }
    UIElement MainHeader()
    {
        var bar=Columns(-1,0);
        var heading=Columns(0,0,-1);heading.ColumnSpacing=10;
        var title=Txt(PageTitle,Small?21:25,Text,true);
        title.MaxWidth=Math.Max(88,Inner-(Small?365:526));
        Put(heading,title);Put(heading,Count("0"),1);
        Put(bar,heading);
        var refresh=Tool(Glyph.Refresh,"刷新资料库  F5",()=>_=Refresh());
        if(library==null){Put(bar,refresh,1);return bar;}
        var tools=Row(Small?6:10,SimilarButton(),refresh);
        if(IsProviders)tools.Children.Add(Btn(Glyph.Add,"新建提供商",()=>_=EditProvider(null),true));
        else if(IsPeople)tools.Children.Add(Btn(Glyph.Add,"新建角色",()=>_=EditPerson(null),true));
        Put(bar,tools,1);return bar;
    }
    UIElement ProviderHeader(string owner)
    {
        string path=TemplateLocation;
        int n=library!.Templates.Count(m=>m.Source==owner);
        int here=activeFolder==null?n:library.Templates.Count(m=>Origins.Within(m.TemplatePath,path));
        var bar=Columns(-1,0);bar.ColumnSpacing=12;
        var name=activeFolder?.Split('/')[^1]??Rules.ProviderTitle(owner);
        var title=Txt(name,Small?21:25,Text,true);
        title.MaxWidth=Math.Max(80,Inner-(Small?360:555));Tip(title,name);
        var heading=Columns(0,0);heading.ColumnSpacing=10;
        Put(heading,title);Put(heading,Capsule($"{here} 份"),1);Put(bar,heading);
        var tools=Row(Small?6:10);
        if(n>0&&activeFolder==null)tools.Children.Add(Small?
            Tool(Glyph.Download,"整组导出",()=>_=ExportProvider(owner)):
            Btn(Glyph.Download,"整组导出",()=>_=ExportProvider(owner)));
        if(owner.Length>0)
        {
            tools.Children.Add(Small?Tool(Glyph.FolderAdd,"新建文件夹",()=>_=EditFolder()):
                Btn(Glyph.FolderAdd,"新建文件夹",()=>_=EditFolder()));
            tools.Children.Add(Btn(Glyph.Upload,"导入模板",()=>_=ImportTemplates(path),true));
        }
        else tools.Children.Add(Btn(Glyph.Add,"新建提供商",()=>_=EditProvider(null),true));
        tools.Children.Add(More("提供商选项",ProviderMenu(owner,n,false)));
        Put(bar,tools,1);
        return activeFolder==null?bar:Stack(7,bar,FolderTrail(path));
    }
    sealed record TabPosition(string Query,string? Group,double Offset);
    readonly Dictionary<Area,TabPosition> roleTabs=[];
    TabPosition CurrentTab()=>new(query,groupFilter,scroller?.VerticalOffset??0);
    void RestoreTab(Person owner,Area next)
    {
        int direction=next>area?1:-1;
        filterTimer.Stop();roleTabs[area]=CurrentTab();area=next;
        ClearSelection();Notice(null);
        var saved=roleTabs.GetValueOrDefault(area);
        query=saved?.Query??"";
        groupFilter=saved?.Group;
        if(groupFilter is {Length:>0} group&&!owner.ArtGroups.Contains(group))groupFilter=null;
        Depart(search,-9*direction,0,85);
        BuildFilters();Appear(search,10*direction,0,160);
        ShowResults(saved?.Offset??0,direction:direction);
    }

    UIElement PersonHeader(Person p)
    {
        profileExtras.Clear();
        var data=p.Profile;
        var top=Columns(0,-1,0);top.ColumnSpacing=Small?12:16;
        var portrait=Portrait(p,Small?54:66,true);
        Put(top,portrait);
        var identity=Stack(4);identity.VerticalAlignment=V.Center;
        var name=Txt(data.Name+(data.Alias.Length==0?"":"   ·   "+data.Alias),Small?21:25,Text,true);
        name.HorizontalAlignment=H.Left;
        identityHeader=new((FrameworkElement)portrait.Content,name);
        Tip(name,name.Text);identity.Children.Add(name);
        var facts=string.Join("   ·   ",new[]{data.Species,data.Gender,data.Birthday}.Where(v=>v.Length>0));
        var summary=facts.Length>0?facts:data.Bio.Length>0?data.Bio.ReplaceLineEndings(" "):data.Tags;
        var summaryHost=new Grid();
        if(summary.Length>0)
        {
            Put(summaryHost,Txt(summary,13,Sub));identity.Children.Add(summaryHost);
            profileExtras.Add(summaryHost);
        }
        Put(top,identity,1);
        var tools=Row(Small?6:9);
        var detailsHost=new Grid();
        if(summary.Length>0)
        {
            var expand=Btn(Glyph.Info,"查看资料",()=>{});
            void Display(bool animate=false)
            {
                expand.Content=Row(8,new FontIcon{Glyph=profileOpen?Glyph.Up:Glyph.Down,FontSize=14},
                    new TextBlock{Text=profileOpen?"收起资料":"查看资料"});
                Tip(expand,profileOpen?"收起资料":"查看资料");
                Reveal(summaryHost,!profileOpen,false,animate);
                Reveal(detailsHost,profileOpen,false,animate);
            }
            expand.Click+=(_,_)=>{if(!busy&&!dialogOpen){profileOpen=!profileOpen;Display(true);}};
            tools.Children.Add(expand);
            var details=Stack(7);
            if(facts.Length>0)details.Children.Add(Txt(facts,13,Sub,true,true));
            if(data.Bio.Length>0)
            {
                var bio=Txt(data.Bio,14,Text,false,true);bio.IsTextSelectionEnabled=true;
                details.Children.Add(bio);
            }
            if(data.Tags.Length>0)details.Children.Add(Txt(string.Join("     ",Rules.Tags(data.Tags).Select(t=>"# "+t)),12,Accent,false,true));
            // Keep the tabs and the first row of artwork reachable even for very long
            // biographies and several lines of tags. Scroll all facts as one region.
            var detailScroll=Scroll(details);
            detailScroll.MaxHeight=Math.Clamp(root.ActualHeight*.22,86,184);
            var detail=Box(detailScroll,8,Panel,14);detail.Margin=new(0,10,0,0);detail.VerticalAlignment=V.Top;
            Put(detailsHost,detail);Display();
        }
        tools.Children.Add(Btn(Glyph.Edit,"编辑资料",()=>_=EditPerson(p)));
        tools.Children.Add(More("角色选项",RoleMenu(p,false)));
        Put(top,tools,2);
        var container=Stack(0,top);
        if(summary.Length>0)container.Children.Add(detailsHost);
        if(p.Error!=null)container.Children.Add(Txt(p.Error,12,Alert,false,true));
        else if(p.HasUnresolvedImages)container.Children.Add(Txt("头像或双视图文件缺失，请检查 info.txt 中的文件名。",12,Alert,false,true));
        var tabs=Columns(-1,0);tabs.Margin=new(0,10,0,0);
        profileExtras.Add(tools);profileExtras.Add(tabs);
        var sections=new SelectorBar{VerticalAlignment=V.Center};
        var targets=new Dictionary<SelectorBarItem,Area>();
        foreach(var category in new[]{Area.Art,Area.Views,Area.Rights,Area.Other})
        {
            int n=p.Files.Count(m=>m.InArea(category));
            if(category is Area.Rights or Area.Other&&n==0)continue;
            var item=new SelectorBarItem{Text=$"{category.Title()}  {n}"};
            sections.Items.Add(item);targets[item]=category;
            if(area==category)sections.SelectedItem=item;
        }
        void SetImportButton()
        {
            if(tabs.Children.Count>1)
            {
                Depart(tabs.Children[1] as FrameworkElement,0,-2,85);tabs.Children.RemoveAt(1);
            }
            var import=ImportButton(p,area==Area.Other?Area.Art:area);
            Put(tabs,import,1);if(tabs.IsLoaded)Appear(import,0,4,140);
        }
        Put(tabs,sections);SetImportButton();
        sections.SelectionChanged+=(_,_)=>{
            if(person!=p||!sections.IsLoaded||sections.SelectedItem is not { } selected||
                !targets.TryGetValue(selected,out var category)||category==area||busy)return;
            RestoreTab(p,category);SetImportButton();
        };
        tabs.BorderBrush=Fill(Line);tabs.BorderThickness=new(0,0,0,1);
        container.Children.Add(tabs);
        return container;
    }

    List<Media> VisibleFiles()
    {
        if(library==null)return [];
        string q=query.Trim();
        IEnumerable<Media> files=person!=null?person.Files:
            provider!=null?library.Templates.Where(m=>m.Source==provider&&
                (m.TemplatePath==TemplateLocation||q.Length>0&&Origins.Within(m.TemplatePath,TemplateLocation))):[];
        var result=files.Where(m=>m.InArea(CurrentArea)&&m.Matches(q)&&
            (CurrentArea!=Area.Art||groupFilter==null||m.Info.Group==groupFilter)).ToList();
        return SortMedia(result);
    }
    void ScrollToLast()
    {
        if(body.Children.FirstOrDefault() is not ListViewBase view||view.Items.Count==0)return;
        DispatcherQueue.TryEnqueue(()=>{
            if(closed||body.Children.FirstOrDefault()!=view)return;
            view.UpdateLayout();
            if(scroller is { ScrollableHeight:>0 } scroll)scroll.ChangeView(null,scroll.ScrollableHeight,null,true);
            else view.ScrollIntoView(view.Items[view.Items.Count-1]);
        });
    }
    void ShowResults(double offset=0,bool cancel=true,int direction=0)
    {
        if(settingsOpen)return;
        StopFlight();if(cancel)CancelPreviews();
        scroller=null;roleCards.Clear();
        if(library==null)
        {
            filters.Children.Clear();Replace(body,Empty(Glyph.Drive,offline?"未连接资料库":"正在读取本地资料",offline?"检查资料库位置后按 F5 刷新。":""));
            return;
        }
        var data=new List<Func<double,FrameworkElement>>();
        string q=query.Trim();
        bool rows=listMode||(!IsPeople&&!IsProviders&&CurrentArea is Area.Rights or Area.Other);
        int folderCount=0;
        if(IsPeople)
        {
            IEnumerable<Person> people=library.People.Where(p=>
                (section!=PageKind.Tag||Rules.Tags(p.Profile.Tags).Contains(tag))
                &&(p.Profile.Matches(q)||p.Files.Any(m=>m.Matches(q))));
            if(descending)people=people.Reverse();
            foreach(var p in people)data.Add(w=>PersonCard(p,w));
        }
        else if(IsProviders)
        {
            var sets=library.Templates.ToLookup(m=>m.Source);
            foreach(var owner in descending?library.Providers.AsEnumerable().Reverse():library.Providers)
            {
                var items=sets[owner].OrderByDescending(a=>a.Matches(q)).ToArray();
                if(!Rules.ProviderTitle(owner).Has(q)&&!items.Any(a=>a.Matches(q)))continue;
                data.Add(w=>ProviderCard(owner,items,w));
            }
        }
        else
        {
            if(provider is {Length:>0}&&!selecting)
            {
                var children=library.ChildrenOf(TemplateLocation).Where(f=>f.Split('/')[^1].Has(q));
                var counts=library.Templates.Where(m=>Origins.Within(m.TemplatePath,TemplateLocation)&&m.TemplatePath!=TemplateLocation)
                    .GroupBy(m=>m.TemplatePath[(TemplateLocation.Length+1)..].Split('/')[0],StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.OrdinalIgnoreCase);
                foreach(var child in descending?children.Reverse():children)
                {
                    int count=counts.GetValueOrDefault(child.Split('/')[^1]);
                    data.Add(w=>FolderCard(child,w,rows,count));folderCount++;
                }
            }
            var visible=VisibleFiles();
            if(selecting)selected.IntersectWith(visible);
            foreach(var media in visible)data.Add(w=>FileSlot(media,w,rows));
        }
        if(countBadge!=null)countBadge.Text=IsProviders?$"{data.Count} 家":data.Count.ToString();
        selectionLabel=null;
        if(search!=null&&(provider!=null||person!=null))search.Visibility=selecting?Visibility.Collapsed:Visibility.Visible;
        ChangeContent(filters,(FrameworkElement)Tools(data.Count-folderCount),direction,cancel&&direction!=0);
        if(data.Count==0)
        {
            var blank=groupFilter!=null&&q.Length==0?Empty(Glyph.Filter,"该分组中没有稿件","选择「全部分组」查看所有稿件。"):
                q.Length>0?Empty(Glyph.Search,"没有匹配结果","换个关键词，或清空搜索框。"):
                IsProviders?Empty(Glyph.Store,"还没有提供商","先新建提供商，再为它导入 PSD 模板。"):
                provider!=null?Empty(Glyph.Upload,"还没有模板","点击「导入模板」，可一次选择多份 PSD 原件。"):
                person!=null?Empty(Glyph.Folder,"暂无"+area.Title(),"点击上方的「导入"+area.Title()+"」添加文件。"):
                IsPeople?Empty(Glyph.People,"还没有角色","点击「新建角色」建立第一份档案。"):
                Empty(Glyph.Folder,"暂无文件","在对应的角色档案中导入文件。");
            ChangeContent(body,(FrameworkElement)blank,direction,cancel);return;
        }
        int cols=rows?1:IsPeople?Math.Max(2,(int)((Inner+18)/344)):
            IsProviders?Math.Clamp((int)((Inner+18)/354),1,data.Count):CurrentArea==Area.Views?1:Math.Max(2,(int)((Inner+16)/263));
        cols=Math.Min(cols,6);
        var gap=rows?3:7;
        var tile=Math.Floor((Inner+2*gap-9)/cols)-2*gap;
        ListViewBase view=rows?new ListView():new GridView();
        view.ItemContainerTransitions=new TransitionCollection();
        view.IsItemClickEnabled=!selecting;
        view.SelectionMode=selecting?ListViewSelectionMode.Multiple:ListViewSelectionMode.None;
        // The checkbox lives in the same rounded surface as its image and selection.
        // Keep native keyboard, automation, range selection and focus behavior.
        view.IsMultiSelectCheckBoxEnabled=false;
        view.HorizontalContentAlignment=H.Stretch;
        view.Padding=new(0,0,0,18);
        view.Margin=rows?new Thickness(0):new Thickness(-gap,0,-gap,0);
        var style=new Style(rows?typeof(ListViewItem):typeof(GridViewItem))
            {BasedOn=(Style)Application.Current.Resources[rows?"DefaultListViewItemStyle":"DefaultGridViewItemStyle"]};
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,H.Stretch));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty,V.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(rows?0:gap,gap,rows?0:gap,gap)));
        if(selecting)
            style.Setters.Add(new Setter(Control.TemplateProperty,Application.Current.Resources[rows?"CardListChoice":"CardGridChoice"]));
        view.ItemContainerStyle=style;
        var entries=new Dictionary<object,TileAction>();
        foreach(var make in data)
        {
            var card=make(tile);
            if(!rows)card.Width=tile;
            var entry=cardActions.GetValue(card,x=>throw new InvalidOperationException("缺少列表项。"));
            entries[card]=entry;
            view.Items.Add(card);
            if(selecting&&entry.File!=null&&selected.Contains(entry.File))view.SelectedItems.Add(card);
        }
        view.ItemClick+=(_,e)=>{
            if(!busy&&!dialogOpen&&entries.TryGetValue(e.ClickedItem,out var item))Try(item.Invoke);
        };
        view.SelectionChanged+=(_,e)=>{
            if(!selecting||busy||body.Children.FirstOrDefault()!=view)return;
            foreach(var item in e.RemovedItems)if(entries.TryGetValue(item,out var removed)&&removed.File!=null){selected.Remove(removed.File);MarkSelected(item,false);}
            foreach(var item in e.AddedItems)if(entries.TryGetValue(item,out var added)&&added.File!=null){selected.Add(added.File);MarkSelected(item,true);}
            if(selectionLabel!=null)selectionLabel.Text=$"已选 {selected.Count}";
            if(moveSelected!=null)moveSelected.IsEnabled=selected.Count>0;
        };
        view.Loaded+=(_,_)=>{
            if(body.Children.FirstOrDefault()!=view)return;
            scroller=Descendant<ScrollViewer>(view);
            if(offset>0)scroller?.ChangeView(null,offset,null,true);
        };
        ChangeContent(body,view,direction,cancel);
    }
}
