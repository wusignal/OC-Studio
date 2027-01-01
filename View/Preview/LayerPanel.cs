namespace OCStudio;

sealed partial class StudioWindow
{
    // State belongs to the current slide. Closing the panel keeps the preview,
    // switching slides discards all visibility and solo changes.
    sealed class LayerView(Media file,Psd.LayerDocument doc)
    {
        public readonly Media File=file;
        public readonly Psd.LayerDocument Doc=doc;
        public readonly HashSet<int> Hidden=doc.Items.Where(l=>!l.Visible).Select(l=>l.Id).ToHashSet();
        public readonly HashSet<int> Collapsed=[];
        public readonly Psd.LayerCanvas? Canvas=doc.Supported?new(doc,doc.Items.Length>32?1440:2048):null;
        public readonly Psd.LayerCanvas? Mini=doc.Supported?new(doc,88):null;
        public readonly SemaphoreSlim MiniGate=new(1);
        public Action? SyncTree;
        public readonly Dictionary<int,WriteableBitmap> Thumbnails=[];
        public Grid? Panel;
        public readonly SemaphoreSlim Gate=new(1);
        public int? Solo;
        public Action? RefreshRows;
        public Action? RefreshHeader;
        public TextBlock? Error;
        public ProgressBar? Progress;
        public bool Modified=>Solo!=null||Doc.Items.Any(l=>Hidden.Contains(l.Id)==l.Visible);
    }
    bool layersOpen;
    static bool HasLayers(Media m)=>string.Equals(m.Ext,".psd",StringComparison.OrdinalIgnoreCase);
    Button? layerButton;
    LayerView? currentLayers;
    CancellationTokenSource? rendering;
    WriteableBitmap? mergedPreview,customPreview;

    void DropLayers()
    {
        rendering?.Cancel();rendering=null;
        mergedPreview=customPreview=null;
        var old=currentLayers;currentLayers=null;
        if(old==null)return;
        old.RefreshRows=null;old.RefreshHeader=null;old.Error=null;old.Progress=null;old.Panel=null;old.Thumbnails.Clear();
        old.SyncTree=null;_=Task.Run(()=>ReleaseLayers(old));
        static async Task ReleaseLayers(LayerView state)
        {
            await state.Gate.WaitAsync().ConfigureAwait(false);
            try{state.Canvas?.Dispose();}finally{state.Gate.Release();}
            await state.MiniGate.WaitAsync().ConfigureAwait(false);
            try{state.Mini?.Dispose();}finally{state.MiniGate.Release();}
        }
    }

    void ToggleLayers()
    {
        if(viewer==null||inspector==null||viewToken==null||!HasLayers(previewFiles[slide]))return;
        if(!layersOpen&&infoOpen)
        {
            AfterEditing(()=>{
                infoOpen=false;DrawInspector();
                ToggleLayers();
            });
            return;
        }
        layersOpen=!layersOpen;
        if(layerButton!=null)layerButton.Background=Fill(layersOpen?Tint:MColors.Transparent);
        if(!layersOpen)
        {
            Reveal(inspector,false,true,true);
            layerButton?.Focus(FocusState.Programmatic);
        }
        else if(currentLayers?.Panel is {} panel)
        {
            panel.Width=AdaptiveLayout.PanelWidth(root.ActualWidth,true);
            if(panel.Parent!=inspector)Replace(inspector,panel);
            Reveal(inspector,true,true,true);
        }
        else _=OpenLayerPanel(previewFiles[slide],true);
    }

    async Task OpenLayerPanel(Media file,bool animate)
    {
        if(viewToken==null||inspector==null)return;
        var token=viewToken.Token;
        var parent=inspector;
        var panel=Rows(0,0,-1,0);panel.Width=AdaptiveLayout.PanelWidth(root.ActualWidth,true);
        panel.HorizontalAlignment=H.Left;panel.Padding=new(12,9,10,13);panel.RowSpacing=7;
        panel.Background=Fill(Panel);panel.BorderBrush=Fill(Line);panel.BorderThickness=new(1,0,0,0);
        var heading=Columns(-1,0,0,0);heading.ColumnSpacing=3;
        var title=Txt("图层",16,Text,true);title.Margin=new(7,0,0,0);Put(heading,title);
        var reset=Tool(Glyph.Back,"还原原始图层状态",ResetLayers);reset.IsEnabled=false;Put(heading,reset,1);
        var menu=new MenuFlyout();
        var more=More("图层选项",menu);more.IsEnabled=false;Put(heading,more,2);
        Put(heading,Tool(Glyph.Close,"关闭图层",ToggleLayers),3);Put(panel,heading);
        var progress=new ProgressBar{IsIndeterminate=true,Height=3,VerticalAlignment=V.Center};
        Put(panel,progress,0,1);
        var host=new Grid();Put(panel,host,0,2);
        var error=Txt("",12,Alert,false,true);error.Visibility=Visibility.Collapsed;Put(panel,error,0,3);
        Replace(parent,panel);Reveal(parent,true,true,animate);
        try
        {
            var doc=await Task.Run(()=>{
                using var source=file.OpenCurrent();
                return Psd.ReadLayers(source,token);
            },token);
            if(closed||token.IsCancellationRequested||parent!=inspector||parent.Children.FirstOrDefault()!=panel)return;
            progress.IsIndeterminate=false;progress.Opacity=0;
            if(doc.Items.Length==0)
            {
                var empty=Txt("此 PSD 没有独立图层。",13,Sub,false,true);
                empty.HorizontalAlignment=H.Center;Put(host,empty);return;
            }
            var state=currentLayers=new LayerView(file,doc){Error=error,Progress=progress,Panel=panel};
            if(doc.Supported)
                menu.Items.Add(Command(Glyph.Layers,"显示全部图层",()=>{
                    if(currentLayers!=state)return;
                    state.Hidden.Clear();state.Solo=null;RefreshLayers(state);
                }));
            if(doc.Items.Any(l=>l.IsGroup))
            {
                void Expand(bool open)
                {
                    if(currentLayers!=state)return;
                    state.Collapsed.Clear();
                    if(!open)state.Collapsed.UnionWith(doc.Items.Where(l=>l.IsGroup).Select(l=>l.Id));
                    state.SyncTree?.Invoke();
                }
                menu.Items.Add(Command(Glyph.Down,"展开所有组",()=>Expand(true)));
                menu.Items.Add(Command(Glyph.Right,"折叠所有组",()=>Expand(false)));
            }
            more.IsEnabled=menu.Items.Count>0;
            state.RefreshHeader=()=>{
                title.Text="图层  "+doc.Items.Length;reset.IsEnabled=state.Modified;
                error.Visibility=Visibility.Collapsed;
            };
            state.RefreshHeader();
            if(!doc.Supported){error.Text="此颜色模式仅显示合成图。";error.Visibility=Visibility.Visible;}
            BuildLayerList(state,host);
        }
        catch(OperationCanceledException){}
        catch(Exception)
        {
            if(token.IsCancellationRequested||closed)return;
            progress.IsIndeterminate=false;progress.Opacity=0;
            var empty=Txt("无法读取图层，已保留合成图。",13,Sub,false,true);
            empty.HorizontalAlignment=H.Center;Replace(host,empty);
        }
    }

    void BuildLayerList(LayerView state,Grid host)
    {
        var transitions=new TransitionCollection();
        if(Animations)transitions.Add(new RepositionThemeTransition());
        var list=new ListView{SelectionMode=ListViewSelectionMode.None,IsItemClickEnabled=false,
            ItemContainerTransitions=transitions,Padding=new(0,1,8,0),HorizontalContentAlignment=H.Stretch};
        var style=new Style(typeof(ListViewItem)){BasedOn=(Style)Application.Current.Resources["DefaultListViewItemStyle"]};
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,H.Stretch));
        list.ItemContainerStyle=style;
        var update=new Dictionary<int,Action>();
        state.RefreshRows=()=>{foreach(var paint in update.Values)paint();};
        var shown=new List<int>();
        var parents=new Dictionary<int,int>();
        var surfaces=new Dictionary<int,Grid>();
        bool Expanded(Psd.Layer layer)=>!state.Collapsed.Contains(layer.Id);
        bool ParentVisible(int id)
        {
            while(parents.TryGetValue(id,out id))if(state.Hidden.Contains(id))return false;
            return true;
        }
        Grid Make(Psd.Layer item,int depth)
        {
            var line=new Grid{Height=item.IsGroup?46:55,CornerRadius=new(6),Margin=new(0,1,0,1)};
            AutomationProperties.SetName(line,item.Name);
            WatchViewport(line,()=>{
                var row=Columns(0,0,0,-1,0);row.ColumnSpacing=3;row.Padding=new(2,0,2,0);
                int indent=Math.Min(60,depth*16);
                for(int level=0;level<Math.Min(4,depth);level++)
                {
                    var rule=new Border{Width=1,HorizontalAlignment=H.Left,Margin=new(43+level*16,0,0,0),
                        Background=Fill(level==depth-1?Line:Tint),IsHitTestVisible=false};
                    Put(line,rule);
                }
                var eye=Tool("\uE7B3","显示或隐藏 "+item.Name,()=>{
                    state.Solo=null;
                    if(!state.Hidden.Remove(item.Id))state.Hidden.Add(item.Id);
                    RefreshLayers(state);
                },false,31);
                eye.IsEnabled=state.Doc.Supported;Put(row,eye);
                FrameworkElement mark;
                RotateTransform? rotation=null;
                if(item.IsGroup)
                {
                    var toggle=Tool(Glyph.Right,(Expanded(item)?"收起 ":"展开 ")+item.Name,()=>{
                        if(!state.Collapsed.Remove(item.Id))state.Collapsed.Add(item.Id);
                        state.SyncTree?.Invoke();
                    },false,25);
                    var arrow=(FontIcon)toggle.Content;
                    arrow.FontSize=12;arrow.RenderTransformOrigin=new(.5,.5);
                    arrow.RenderTransform=rotation=new RotateTransform{Angle=Expanded(item)?90:0};
                    mark=toggle;
                }
                else mark=item.Clipped?Icon("\uE7F8",13,Sub):new Grid{Width=3};
                mark.Margin=new(indent+(item.Clipped?12:0),0,0,0);Put(row,mark,1);
                var preview=LayerThumbnail(state,item);
                Put(row,preview,2);
                var text=Txt(item.Name,item.IsGroup?14:13,Text,item.IsGroup);
                var labels=Stack(1,text);labels.VerticalAlignment=V.Center;
                string kind=string.Join(" · ",new[]{item.IsGroup?"组":null,item.Clipped?"剪辑蒙版":null,item.Mask!=null?"图层蒙版":null}.Where(x=>x!=null));
                if(item.IsGroup)labels.Children.Add(Row(6,Txt("组",11,Accent),Txt(item.Children.Length+" 项",11,Sub)));
                else if(kind.Length>0)labels.Children.Add(Txt(kind,11,item.Clipped?Accent:Sub));
                if(Animations)labels.OpacityTransition=new ScalarTransition{Duration=TimeSpan.FromMilliseconds(140)};
                var name=new Border{Child=labels,Background=Fill(MColors.Transparent)};
                Tip(name,kind.Length==0?item.Name:item.Name+" · "+kind);
                void Isolate()
                {
                    if(!state.Doc.Supported||state!=currentLayers)return;
                    state.Solo=state.Solo==item.Id?null:item.Id;
                    RefreshLayers(state);
                }
                name.Tapped+=(_,e)=>{e.Handled=true;Isolate();};
                preview.Tapped+=(_,e)=>{e.Handled=true;Isolate();};
                Put(row,name,3);
                var solo=Tool(Glyph.Fit,"仅显示 "+item.Name,Isolate,false,31);
                solo.IsEnabled=state.Doc.Supported;Put(row,solo,4);
                void Paint()
                {
                    bool visible=!state.Hidden.Contains(item.Id);
                    bool isolated=state.Solo==item.Id;
                    ((FontIcon)eye.Content).Glyph=visible?"\uE7B3":"\uF78D";
                    eye.Foreground=Fill(visible?Text:Sub);
                    bool dim=!isolated&&(!visible||!ParentVisible(item.Id)||state.Solo!=null);
                    labels.Opacity=dim?.48:1;
                    preview.Opacity=dim?.45:1;
                    if(rotation!=null)
                    {
                        double angle=Expanded(item)?90:0;
                        if(rotation.Angle!=angle)
                        {
                            Tip(mark,(Expanded(item)?"收起 ":"展开 ")+item.Name);
                            var before=rotation.Angle;rotation.Angle=angle;
                            if(Animations)
                            {
                                var turn=new DoubleAnimation{From=before,To=angle,Duration=TimeSpan.FromMilliseconds(165),
                                    FillBehavior=FillBehavior.Stop,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
                                Storyboard.SetTarget(turn,rotation);Storyboard.SetTargetProperty(turn,"Angle");
                                var story=new Storyboard();story.Children.Add(turn);story.Begin();
                            }
                        }
                    }
                    solo.Foreground=Fill(isolated?Accent:Sub);
                    line.Background=Fill(isolated?Tint:item.IsGroup?Panel:MColors.Transparent);
                    Tip(solo,(isolated?"退出单独显示 ":"仅显示 ")+item.Name);
                }
                Put(line,row);update[item.Id]=Paint;Paint();
            },()=>{update.Remove(item.Id);line.Children.Clear();});
            return line;
        }
        // Keep the native list, scroll position and unaffected rows alive.
        void SyncTree()
        {
            if(currentLayers!=state)return;
            var next=new List<(Psd.Layer Item,int Depth)>();
            void Visit(Psd.Layer item,int depth)
            {
                next.Add((item,depth));
                if(!item.IsGroup||!Expanded(item))return;
                foreach(var child in item.Children.Reverse()){parents[child.Id]=item.Id;Visit(child,depth+1);}
            }
            foreach(var rootLayer in state.Doc.Roots.Reverse())Visit(rootLayer,0);
            var keep=next.Select(t=>t.Item.Id).ToHashSet();
            for(int n=shown.Count-1;n>=0;n--)
            {
                if(keep.Contains(shown[n]))continue;
                list.Items.RemoveAt(n);shown.RemoveAt(n);
            }
            int delay=0;
            for(int n=0;n<next.Count;n++)
            {
                var (item,depth)=next[n];
                if(n<shown.Count&&shown[n]==item.Id)continue;
                if(!surfaces.TryGetValue(item.Id,out var line))surfaces[item.Id]=line=Make(item,depth);
                shown.Insert(n,item.Id);
                list.Items.Insert(n,line);
                if(list.IsLoaded&&delay<80){Appear(line,0,-5,170,.25f,delay/240f);delay+=12;}
            }
            state.RefreshRows?.Invoke();
        }
        state.SyncTree=SyncTree;SyncTree();Replace(host,list);Appear(list,7,0,175);
    }

    // One small decoder for visible rows. It cannot delay an interactive
    // recomposite behind a queue of thumbnails or replace the main preview.
    Grid LayerThumbnail(LayerView state,Psd.Layer item)
    {
        if(item.IsGroup)
        {
            var folder=new Grid{Width=26,Height=30,Margin=new(0,0,5,0)};
            Put(folder,Icon(Glyph.Folder,20,Accent));return folder;
        }
        var box=new Grid{Width=39,Height=39,CornerRadius=new(4),Margin=new(1,0,4,0),
            Background=Fill(Mat),BorderBrush=Fill(Line),BorderThickness=new(1)};
        var symbol=Icon(item.IsGroup?Glyph.Folder:Glyph.Photo,15,Sub);Put(box,symbol);
        if(!item.Drawable||!state.Doc.Supported||viewToken==null)return box;
        var image=new Image{Stretch=Stretch.Uniform,IsHitTestVisible=false};Put(box,image);
        var token=viewToken.Token;
        CancellationTokenSource? running=null;
        async Task Load()
        {
            if(state!=currentLayers||token.IsCancellationRequested)return;
            using var request=CancellationTokenSource.CreateLinkedTokenSource(token);
            running=request;
            var stop=request.Token;
            try
            {
                if(!state.Thumbnails.TryGetValue(item.Id,out var bitmap))
                {
                    await Task.Delay(65,stop);
                    await state.MiniGate.WaitAsync(stop);
                    try
                    {
                        if(!state.Thumbnails.TryGetValue(item.Id,out bitmap))
                        {
                            var pixels=await Task.Run(()=>{
                                using var stream=state.File.OpenCurrent();
                                return state.Mini!.Render(stream,new HashSet<int>(),item.Id,stop);
                            },stop);
                            bitmap=UploadPixels(pixels,stop);
                            if(state.Thumbnails.Count>=96)state.Thumbnails.Remove(state.Thumbnails.Keys.First());
                            state.Thumbnails[item.Id]=bitmap;
                        }
                    }
                    finally{state.MiniGate.Release();}
                }
                if(stop.IsCancellationRequested||state!=currentLayers||request!=running)return;
                image.Source=bitmap;symbol.Visibility=Visibility.Collapsed;Appear(image,0,2,125);
            }
            catch(OperationCanceledException){}
            catch(Exception ex){Program.Trace("Layer thumbnail: "+ex.Message);}
            finally{if(running==request)running=null;}
        }
        WatchViewport(box,()=>_=Load(),()=>{
            running?.Cancel();running=null;image.Source=null;symbol.Visibility=Visibility.Visible;
        });
        return box;
    }

    void ResetLayers()
    {
        if(currentLayers is not {} state)return;
        state.Solo=null;state.Hidden.Clear();
        foreach(var item in state.Doc.Items)if(!item.Visible)state.Hidden.Add(item.Id);
        RefreshLayers(state);
    }

    void RefreshLayers(LayerView state)
    {
        if(currentLayers!=state||fullPhoto==null||viewToken==null)return;
        state.RefreshRows?.Invoke();state.RefreshHeader?.Invoke();
        rendering?.Cancel();
        if(!state.Modified)
        {
            state.Progress!.IsIndeterminate=false;state.Progress.Opacity=0;
            customPreview=null;
            if(mergedPreview!=null){fullPhoto.Source=mergedPreview;MovePhoto();}
            return;
        }
        _=RenderLayers(state,viewToken.Token);
    }

    async Task RenderLayers(LayerView state,CancellationToken lifetime)
    {
        using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var token=request.Token;rendering=request;
        var solo=state.Solo;var hidden=state.Hidden.ToHashSet();
        var busyBar=state.Progress!;
        try
        {
            await Task.Delay(32,token);
            busyBar.Opacity=1;busyBar.IsIndeterminate=true;
            await state.Gate.WaitAsync(token);
            Pixels pixels;
            try
            {
                pixels=await Task.Run(()=>{
                    using var input=state.File.OpenCurrent();
                    return state.Canvas!.Render(input,hidden,solo,token);
                },token);
            }
            finally{state.Gate.Release();}
            var image=UploadPixels(pixels,token);
            if(currentLayers!=state||fullPhoto==null||closed)return;
            fullPhoto.Source=customPreview=image;
            if(loadLabel!=null)loadLabel.Visibility=Visibility.Collapsed;
            MovePhoto();
            if(state.Doc.Approximate&&solo==null)
            {
                state.Error!.Text="部分图层效果仅在原始合成图中显示。";
                state.Error.Foreground=Fill(Sub);state.Error.Visibility=Visibility.Visible;
            }
        }
        catch(OperationCanceledException){}
        catch(Exception)
        {
            if(token.IsCancellationRequested||closed)return;
            state.Error!.Text="此图层无法预览，请点「还原」。";
            state.Error.Foreground=Fill(Alert);state.Error.Visibility=Visibility.Visible;
        }
        finally
        {
            if(rendering==request)
            {
                rendering=null;
                busyBar.Opacity=0;busyBar.IsIndeterminate=false;
            }
        }
    }
}
