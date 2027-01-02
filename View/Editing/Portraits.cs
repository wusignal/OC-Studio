namespace OCStudio;

sealed partial class StudioWindow
{
    Task SavePortrait(Person p,Media choice,PortraitCrop crop)
    {
        var old=p.Avatar;
        return RunJob("正在更新头像…",()=>p.SetAvatar(choice,crop),
            "头像已更新",
            ()=>RefreshMarkers(p,old,choice),reload:false);
    }

    Task ToggleView(Media m)
    {
        if(!m.IsImage)return Task.CompletedTask;
        var owner=m.Owner!;
        bool mark=!m.IsView;
        return RunJob("正在更新设定例图…",()=>owner.SetView(m,mark),
            mark?"已加入设定例图":"已取消标记，稿件仍保留",
            ()=>RefreshMarkers(owner,m,null,area==Area.Views),reload:false);
    }

    void RefreshMarkers(Person owner,Media? first,Media? second,bool membershipChanged=false)
    {
        if(IsStarredArt)
        {
            if(viewer!=null){SyncPreviewOrder();DrawInspector();}
            ShowResults(scroller?.VerticalOffset??0);
            return;
        }
        if(person!=owner)return;
        if(viewer==null)ChangeContent(header,(FrameworkElement)PersonHeader(owner));
        else Replace(header,PersonHeader(owner));
        SyncPreviewOrder();
        if(viewer!=null)DrawInspector();
        if(membershipChanged){ShowResults(scroller?.VerticalOffset??0);return;}
        if(body.Children.FirstOrDefault() is not ListViewBase view)return;
        foreach(var card in view.Items.OfType<FrameworkElement>())
            if(cardActions.TryGetValue(card,out var entry)&&entry.File!=null&&(entry.File==first||entry.File==second))
                entry.Redraw?.Invoke();
    }

    async Task ChoosePortrait(Person p)
    {
        if(closed||busy||dialogOpen)return;
        dialogOpen=true;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        Media? choice=p.Avatar;
        bool confirm=false;
        try
        {
            var pictures=p.Files.Where(m=>m.Area==Area.Art&&m.IsImage).ToArray();
            var dialog=new ContentDialog{XamlRoot=root.XamlRoot,Title="选择头像",
                PrimaryButtonText="下一步",IsPrimaryButtonEnabled=false,CloseButtonText="取消",
                PrimaryButtonStyle=(Style)Application.Current.Resources["AccentButtonStyle"]};
            var filter=new AutoSuggestBox{PlaceholderText="搜索文件名、画师或分组",QueryIcon=new SymbolIcon(Symbol.Find)};
            AutomationProperties.SetName(filter,"查找头像稿件");
            var note=Txt("",13,Sub);
            var list=new GridView{SelectionMode=ListViewSelectionMode.Single,IsItemClickEnabled=false,
                ItemContainerTransitions=new TransitionCollection(),IsMultiSelectCheckBoxEnabled=false,Height=Math.Clamp(root.ActualHeight-345,155,387),Padding=new(0)};
            var placeholder=Txt("",14,Sub,false,true);placeholder.HorizontalAlignment=H.Center;
            var host=new Grid();
            Put(host,list);Put(host,placeholder);
            var layout=Stack(10,filter,host,note);dialog.Content=layout;
            void Fit(object? sender,SizeChangedEventArgs? args)
            {
                layout.Width=AdaptiveLayout.DialogWidth(root.ActualWidth,460);
                list.Height=Math.Clamp(root.ActualHeight-313,96,387);
            }
            Fit(null,null);
            var media=new Dictionary<object,Media>();
            bool updating=false;
            void Describe()
            {
                note.Text=choice==null?$"{p.Profile.Name}  ·  共 {media.Count} 张稿件":
                    $"{p.Profile.Name}  ·  {choice.Label}  ·  {Rules.Size(choice.Size)}";
                dialog.IsPrimaryButtonEnabled=choice!=null;
            }
            void Draw()
            {
                updating=true;
                if(host.IsLoaded)Appear(host,0,4,150,.42f);
                var q=filter.Text.Trim();
                list.Items.Clear();media.Clear();
                foreach(var entry in pictures.Where(m=>m.Matches(q)))
                {
                    var content=new Grid{Width=103,Height=105,Margin=new(3,4,3,6)};
                    WatchViewport(content,()=>{
                        string label=entry.Label;
                        var title=Txt(label,12,Text);
                        title.MaxWidth=101;
                        title.HorizontalAlignment=H.Center;
                        Put(content,Stack(4,Preview(entry,83,5,2,stop.Token),title));
                    },()=>content.Children.Clear());
                    Tip(content,entry.Label+" · "+Rules.Size(entry.Size));
                    list.Items.Add(content);
                    media.Add(content,entry);
                    if(entry==choice)list.SelectedItem=content;
                }
                if(list.SelectedItem==null)choice=null;
                placeholder.Text=media.Count>0?"":pictures.Length==0?"在角色档案中导入图片后，即可选作头像。":"没有匹配的稿件";
                placeholder.IsHitTestVisible=false;
                Describe();updating=false;
            }
            list.SelectionChanged+=(_,_)=>{
                if(updating)return;
                choice=list.SelectedItem==null?null:media.GetValueOrDefault(list.SelectedItem);
                Describe();
            };
            var timer=Once(145,Draw);
            filter.TextChanged+=(_,_)=>Restart(timer);
            dialog.Opened+=(_,_)=>{if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);};
            Draw();
            root.SizeChanged+=Fit;
            try
            {
                var result=await ShowDialog(dialog,r=>r==ContentDialogResult.Primary);
                confirm=result==ContentDialogResult.Primary;
            }
            finally{root.SizeChanged-=Fit;timer.Stop();}
        }
        catch(Exception ex){Fail(ex);}
        finally{stop.Cancel();dialogOpen=false;}
        if(confirm&&!closed&&choice!=null)await CropPortrait(p,choice);
    }
}
