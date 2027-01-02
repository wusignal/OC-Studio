namespace OCStudio;

sealed partial class StudioWindow
{
    UIElement Tools(int count)
    {
        moveSelected=null;
        var tools=Columns(-1,0);
        var left=Row(6);var right=Row(5);
        ComboBox? grouping=null;
        DropDownButton? browse=null;
        Button? parentFolder=null;
        if(person!=null&&area==Area.Art)
        {
            left.Children.Add(browse=BrowseButton());
            if(InExplorer&&groupFilter!=null)
            {
                parentFolder=Pill(Glyph.Back,groupFilter,()=>OpenArtworkGroup(null));
                Tip(parentFolder,"返回全部分组 · "+groupFilter);
                var label=(TextBlock)((StackPanel)parentFolder.Content).Children[1];
                label.MaxWidth=136;label.TextTrimming=TextTrimming.CharacterEllipsis;
                left.Children.Add(parentFolder);
            }
        }
        TextBlock? total=null;
        if(!selecting)
        {
            if(person!=null&&area is Area.Art or Area.Views)
                right.Children.Add(SimilarButton(true));
            right.Children.Add(SortButton());
        }
        if(!InExplorer&&person!=null&&area==Area.Art&&person.ArtGroups is { Length:>0 } groups)
        {
            var chooser=grouping=new ComboBox{MinWidth=0,VerticalAlignment=V.Center};
            AutomationProperties.SetName(chooser,"按分组筛选稿件");
            chooser.Items.Add("全部分组");chooser.Items.Add("未分组");
            foreach(var name in groups)chooser.Items.Add(name);
            chooser.SelectedIndex=groupFilter==null?0:groupFilter.Length==0?1:Array.IndexOf(groups,groupFilter)+2;
            chooser.SelectionChanged+=(_,_)=>{
                if(!chooser.IsLoaded||busy||chooser.SelectedIndex<0)return;
                groupFilter=chooser.SelectedIndex switch{0=>null,1=>"",var n=>groups[n-2]};
                ShowResults();
            };
            left.Children.Add(chooser);
        }
        if(provider!=null&&(count>0||selecting))
        {
            left.Children.Add(Pill(selecting?Glyph.Close:Glyph.Multi,selecting?"退出多选":"多选",()=>{
                selecting=!selecting;selected.Clear();ShowResults(scroller?.VerticalOffset??0,direction:selecting?1:-1);
            }));
            if(selecting)
            {
                selectionLabel=Txt($"已选 {selected.Count}",12,Sub);left.Children.Add(selectionLabel);
                moveSelected=Pill(Glyph.Move,"移动到",()=>_=ChangeProvider(selected.ToArray()),true);
                moveSelected.IsEnabled=selected.Count>0;
                left.Children.Add(moveSelected);
            }
        }
        if(person!=null&&(query.Trim().Length>0||groupFilter!=null))
            left.Children.Add(total=Txt(area==Area.Art?$"{count} 份":area==Area.Views?$"{count} 张":$"{count} 个文件",12,Hint));
        if(IsPeople||IsProviders||CurrentArea is not (Area.Rights or Area.Other))
        {
            right.Children.Add(Tool(Glyph.Grid,"卡片视图",()=>SwitchLayout(false),!listMode));
            right.Children.Add(Tool(Glyph.List,"列表视图",()=>SwitchLayout(true),listMode));
        }
        Put(tools,left);Put(tools,right,1);
        fitTools=size=>{
            if(search==null)return;
            bool split=size.SplitFilters(person!=null||provider!=null,selecting)||browse!=null&&size.Inner<(grouping==null&&parentFolder==null?765:970)*size.Scale;
            if(browse?.Content is StackPanel mode)
            {
                bool tiny=size.Inner<535*size.Scale;
                mode.Children[1].Visibility=tiny?Visibility.Collapsed:Visibility.Visible;
                browse.Padding=tiny?Pad(6,3):Pad(10,4);
            }
            Grid.SetColumnSpan(search,split?2:1);
            Grid.SetRow(filters,split?1:0);Grid.SetColumn(filters,split?0:1);
            Grid.SetColumnSpan(filters,split?2:1);
            search.Width=split?double.NaN:Math.Clamp(size.Inner*(person==null?.36:.31),130,310);
            search.Margin=split?new(0,0,0,6):new(0,0,size.Small?6:12,0);
            if(grouping!=null)grouping.Width=Math.Clamp(size.Inner*.16,85,165);
            if(total!=null)total.Visibility=size.Inner<(browse!=null?1140:850)*size.Scale?Visibility.Collapsed:Visibility.Visible;
            left.Spacing=right.Spacing=size.Small?3:7;
            FitActions(right,size.Inner<920*size.Scale);
            FitActions(left,size.Small,selecting&&size.Narrow);
            if(parentFolder!=null)
            {
                CompactLabel(parentFolder,false);
                ((TextBlock)((StackPanel)parentFolder.Content).Children[1]).MaxWidth=Math.Clamp(size.Inner-(size.Narrow?255:380)*size.Scale,36,136);
            }
        };
        fitTools(Metrics);
        return tools;
    }

    void SwitchLayout(bool rows)
    {
        if(rows==listMode)return;
        var offset=scroller is {ScrollableHeight:>0} s?s.VerticalOffset/s.ScrollableHeight:0;
        listMode=rows;
        ShowResults(direction:rows?1:-1);
        if(offset>0&&body.Children.FirstOrDefault() is ListViewBase view)
            view.Loaded+=(_,_)=>{
                if(body.Children.FirstOrDefault()==view&&scroller!=null)
                    scroller.ChangeView(null,offset*scroller.ScrollableHeight,null,true);
            };
    }

    sealed record TileAction(Action Invoke,Media? File,Action? Redraw=null);
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement,TileAction> cardActions=new();
    Grid Tile(FrameworkElement content,string title,Action click,Media? file=null)
    {
        var grid=new Grid{VerticalAlignment=V.Top,Background=Fill(Panel),BorderBrush=Fill(Line),BorderThickness=new(1),CornerRadius=new(8)};
        // A native ToolTip attached to the whole hit target can stay over the
        // viewer after the card has been hidden. Keep its accessible label.
        Put(grid,content);AutomationProperties.SetName(grid,title);
        cardActions.Add(grid,new TileAction(click,file));
        return grid;
    }
    static void Float(Grid g,FrameworkElement button,double insetX=12,double insetY=14)
    {
        button.HorizontalAlignment=H.Right;button.VerticalAlignment=V.Bottom;
        button.Margin=new(0,0,insetX,insetY);Put(g,button);
    }

    FrameworkElement PersonCard(Person p,double width)
    {
        int art=p.ArtCount,rights=p.RightsCount;
        var name=Txt(p.Profile.Name+(string.IsNullOrWhiteSpace(p.Profile.Alias)?"":"   ·   "+p.Profile.Alias),listMode?16:19,Text,true);
        name.HorizontalAlignment=H.Left;
        bool narrow=width<374&&!listMode;
        var details=Row(narrow?4:6,Icon(Glyph.Album,14,Hint),Txt($"{art} 份稿件",12,Sub));
        if(rights>0)
        {
            details.Children.Add(new Border{Width=1,Height=11,Background=Fill(Line),Margin=Pad(4,0)});
            details.Children.Add(Icon(Glyph.Shield,14,Hint));details.Children.Add(Txt(narrow?$"{rights} 份版权":$"{rights} 份版权文件",12,Sub));
        }
        if(p.Error!=null)details.Children.Add(Icon(Glyph.Info,14,Alert));
        var text=Stack(6,name,details);
        text.VerticalAlignment=V.Center;
        Grid shell;
        Button portrait;
        if(listMode)
        {
            var horizontal=Columns(86,-1);
            horizontal.Padding=new(8,7,80,7);horizontal.ColumnSpacing=12;
            portrait=Portrait(p,66);Put(horizontal,portrait);Put(horizontal,text,1);
            shell=Tile(horizontal,p.Profile.Name,()=>EnterPerson(p));
        }
        else
        {
            var vertical=Rows(-1,0);
            var size=Math.Clamp(width*.50,124,216);
            portrait=Portrait(p,size);
            var backdrop=new Border{Child=portrait,Padding=Pad(8,8),Background=Fill(Mat),CornerRadius=new(7,7,0,0)};
            backdrop.SizeChanged+=(_,e)=>{
                var d=Math.Clamp(Math.Min(e.NewSize.Height-26,e.NewSize.Width*.50),32,216);
                var picture=(FrameworkElement)portrait.Content;
                picture.Width=picture.Height=d;portrait.CornerRadius=new(d/2+4);
            };
            Put(vertical,backdrop);
            text.Margin=new(narrow?12:18,15,narrow?12:18,17);
            Put(vertical,text,0,1);
            shell=Tile(vertical,p.Profile.Name+" · 查看角色档案",()=>EnterPerson(p));
        }
        var star=RoleStar(p);
        if(listMode)
        {
            Float(shell,Icon(Glyph.Right,14,Hint),18,37);
            star.Margin=new(0,0,36,0);
        }
        else
        {
            star.VerticalAlignment=V.Top;star.Margin=new(8);
        }
        star.HorizontalAlignment=H.Right;
        Put(shell,star);RevealEditNear(shell,star,p.Profile.Starred);
        roleCards[p.Folder]=new((FrameworkElement)portrait.Content,name);
        ContextActions(shell,()=>RoleMenu(p,true));
        return shell;
    }

    FrameworkElement ProviderCard(string owner,Media[] files,double width)
    {
        string name=Rules.ProviderTitle(owner);
        string sub=files.Length==0?"尚未导入模板":$"{files.Length} 份 PSD   ·   {Rules.Size(files.Sum(m=>m.Size))}";
        int missing=library!.MissingTemplates.GetValueOrDefault(owner);
        if(missing>0)sub=files.Length==0?$"{missing} 份原件缺失，来源记录已保留":sub+$"   ·   缺失 {missing} 份";
        var line=Columns(42,-1,18);line.ColumnSpacing=13;
        line.Margin=new(16,15,17,15);
        Put(line,new Border{Width=42,Height=42,CornerRadius=new(8),Background=Fill(Tint),Child=Icon(owner==""?Glyph.Folder:Glyph.Store,21,Accent)});
        Put(line,Stack(4,Txt(name,17,Text,true),Txt(sub,12,Sub)),1);
        Put(line,Icon(Glyph.Right,14,Accent),2);
        var v=Rows(0,-1);Put(v,line);
        if(!listMode)
        {
            int n=Math.Min(files.Length,3);
            var photo=Columns(Enumerable.Repeat(-1d,Math.Max(1,n)).ToArray());
            photo.ColumnSpacing=9;photo.Margin=new(15,3,15,15);
            if(files.Length==0)
            {
                var empty=new Border{Background=Fill(Mat),CornerRadius=new(10),
                    Child=Txt("进入后可导入 PSD",13,Hint)};
                ((TextBlock)empty.Child).HorizontalAlignment=H.Center;
                Put(photo,empty);
            }
            for(int i=0;i<n;i++)
            {
                Put(photo,Preview(files[i],150,9,6,stretch:true),i);
                if(i==n-1&&files.Length>n)
                {
                    var amount=Txt($"+{files.Length-n}",19,Text,true);amount.HorizontalAlignment=H.Center;
                    Put(photo,new Border{CornerRadius=new(9),Background=Fill(Canvas),Child=amount},i);
                }
            }
            Put(v,photo,0,1);
        }
        var tile=Tile(v,"查看"+name+"的模板",()=>EnterProvider(owner));
        ContextActions(tile,()=>ProviderMenu(owner,files.Length,true));
        return tile;
    }

    string PictureMark(Media m)=>similarities?.Copies.Contains(m)==true?"原件相同":"相似";
    string Caption(Media m,bool mark=true,bool price=true,bool fileDetails=true)
    {
        List<string> bits=[];
        if(m.IsView&&m.Label!="设定例图")bits.Add("设定例图");
        if(m.Owner?.Avatar==m)bits.Add("头像");
        if(m.Area==Area.Templates)bits.Add(Rules.ProviderTitle(m.TemplatePath).Replace("/"," › "));
        if(m.Info.Group.Length>0)bits.Add(m.Info.Group);
        if(m.Info.Artist.Length>0)bits.Add("画师 "+m.Info.Artist);
        if(price&&m.Info.Price.Length>0)bits.Add("¥ "+m.Info.Price);
        if(m.Info.Date.Length>0)bits.Add(m.Info.Date);
        if(fileDetails)
        {
            if(bits.Count==0&&m.Area!=Area.Art)bits.Add(m.Ext.TrimStart('.').ToUpperInvariant());
            if(m.Area==Area.Art)bits.Insert(0,Rules.Size(m.Size));else bits.Add(Rules.Size(m.Size));
        }
        if(mark&&IsMarked(m))bits.Insert(0,PictureMark(m));
        if(m.IsVideo)bits.Insert(0,"视频");
        if(IsStarredArt&&fileDetails&&m.Owner!=null)bits.Insert(0,m.Owner.Profile.Name);
        return string.Join("  ·  ",bits);
    }

    static bool HasPreview(Media m)=>(m.IsImage||m.IsVideo)&&m.Area is Area.Templates or Area.Art or Area.Views;

    // Reserve the exact size so GridView can scroll to any item before its picture is decoded.
    // Only the slots currently realized by the native panel own images and action buttons.
    FrameworkElement FileSlot(Media m,double width,bool rows)
    {
        var slot=new Grid{MinHeight=rows?(HasPreview(m)?80:72):160};
        void Redraw()
        {
            AutomationProperties.SetName(slot,m.Label+" · "+Caption(m));
            if(slot.Children.Count!=0)ChangeContent(slot,FileCard(m,width,rows));
        }
        Redraw();
        ContextActions(slot,()=>FileMenu(m));
        cardActions.Add(slot,new TileAction(()=>Inspect(m),m,Redraw));
        WatchViewport(slot,()=>Put(slot,FileCard(m,width,rows)),()=>slot.Children.Clear());
        return slot;
    }

    FrameworkElement FileCard(Media m,double width,bool rows)
    {
        Button? edit=null,listStar=null;
        string heading=m.Label;
        bool showPrice=m.Area==Area.Art&&!string.IsNullOrWhiteSpace(m.Info.Price);
        string sub=Caption(m,rows,price:!showPrice);
        string ext=m.Ext.TrimStart('.').ToUpperInvariant();
        void Click()=>Inspect(m);
        var actions=Row(4);
        if(!selecting)
        {
            if(rows&&IsMarked(m))actions.Children.Add(Tool(Glyph.Copy,"对照相似图片",()=>_=ShowSimilar(m),true));
            if(m.Area==Area.Templates)
            {
                actions.Children.Add(Tool(Glyph.Edit,"重命名模板",()=>_=EditTemplate(m)));
                actions.Children.Add(Tool(Glyph.Move,"移动到",()=>_=ChangeProvider([m])));
                actions.Children.Add(Tool(Glyph.Download,"导出 PSD 原件",()=>_=ExportOne(m,false)));
            }
            if(m.Area==Area.Art&&rows)actions.Children.Add(listStar=ArtStar(m));
            if(m.Area is Area.Art or Area.Views)actions.Children.Add(edit=Tool(Glyph.Edit,m.IsVideo?"编辑视频信息":"编辑图片信息",()=>_=EditInfo(m)));
            if(rows&&m.Area!=Area.Templates)actions.Children.Add(LocateTool(m));
        }
        var title=Txt(heading,14,Text,true);
        var label=Stack(4,title);
        if(showPrice)
        {
            // Keep amounts intact at small card widths. Long metadata can
            // ellipsize in the flexible column without chopping the price.
            var line=Columns(-1,0);line.ColumnSpacing=8;
            Put(line,Txt(sub,12,Hint));
            Put(line,Txt("¥ "+m.Info.Price,12,Sub),1);
            label.Children.Add(line);
        }
        else label.Children.Add(Txt(sub,12,Hint));
        label.VerticalAlignment=V.Center;
        Grid tile;
        string tip=heading+"\n"+(showPrice?Caption(m,rows):sub);
        if(rows)
        {
            bool picture=HasPreview(m);
            var line=Columns(picture?76:45,-1,0);
            line.ColumnSpacing=14;line.Height=picture?78:70;line.Padding=new(selecting?52:14,7,16+actions.Children.Count*38,7);
            if(picture)Put(line,Preview(m,62,5,2));
            else Put(line,new Border{CornerRadius=new(5),Background=Fill(Mat),Height=43,
                Child=Icon(m.IsImage?Glyph.Photo:Glyph.Doc,20,Sub)});
            Put(line,label,1);
            var extension=Txt(ext,12,Hint);
            if(!sub.StartsWith(ext+"  ·  "))Put(line,extension,2);
            tile=Tile(line,tip,Click,m);Float(tile,actions,9,picture?22:18);
            var overflow=!selecting&&actions.Children.Count>1?Tool(Glyph.More,"文件选项",()=>{}):null;
            if(overflow!=null)
            {
                overflow.Visibility=Visibility.Collapsed;
                overflow.Click+=(_,_)=>{if(!busy&&!dialogOpen)FileMenu(m).ShowAt(overflow);};
                Float(tile,overflow,9,picture?22:18);
            }
            line.SizeChanged+=(_,e)=>{
                bool narrow=e.NewSize.Width<495*TextScale;
                extension.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
                line.ColumnSpacing=narrow?7:14;
                int n=actions.Children.Count;
                if(overflow!=null)
                {
                    actions.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
                    overflow.Visibility=narrow?Visibility.Visible:Visibility.Collapsed;
                    if(narrow)n=1;
                }
                line.Padding=new(selecting?52:narrow?8:14,7,16+n*38,7);
            };
        }
        else
        {
            var frame=Rows(-1,Math.Ceiling(64*TextScale));
            var photo=Preview(m,CurrentArea==Area.Views?300:240,12,9,stretch:true);if(photo is Grid image)image.CornerRadius=new(7,7,0,0);
            Put(frame,photo);
            if(IsMarked(m))
            {
                var badge=new Button{Content=Row(5,Icon(Glyph.Copy,13,Accent),Txt(PictureMark(m),12,Accent,true)),
                    Background=Fill(Canvas),Padding=Pad(8,3),MinWidth=0,MinHeight=0,Margin=new(9),
                    VerticalAlignment=V.Top,HorizontalAlignment=H.Left,IsHitTestVisible=!selecting,IsTabStop=!selecting};
                Put(frame,Wire(badge,"对照相似图片",()=>_=ShowSimilar(m)));
            }
            label.Margin=new(13,0,13+actions.Children.Count*38,0);Put(frame,label,0,1);
            tile=Tile(frame,tip,Click,m);
            tile.VerticalAlignment=V.Stretch;
            Float(tile,actions,9,16);
            if(m.Area==Area.Art)
            {
                var star=ArtStar(m);
                var plate=new Border{Child=star,Background=Fill(Canvas),CornerRadius=new(5),
                    Margin=new(8),HorizontalAlignment=H.Right,VerticalAlignment=V.Top};
                Put(tile,plate);RevealEditNear(tile,star,m.Info.Starred,plate);
            }
            if(m.Area==Area.Templates&&!selecting)
            {
                var move=actions.Children[1];
                tile.SizeChanged+=(_,e)=>{
                    bool tight=e.NewSize.Width<300*TextScale;
                    move.Visibility=tight?Visibility.Collapsed:Visibility.Visible;
                    label.Margin=new(13,0,13+(tight?2:3)*38,0);
                };
            }

        }
        if(selecting)SelectionSurface(tile,m,rows);
        if(edit!=null)RevealEditNear(tile,edit);
        if(listStar!=null)RevealEditNear(tile,listStar,m.Info.Starred);
        return tile;
    }
}
