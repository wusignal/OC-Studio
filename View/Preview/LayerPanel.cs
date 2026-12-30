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
        public readonly HashSet<int> Collapsed=doc.Items.Where(l=>l.Divider==2).Select(l=>l.Id).ToHashSet();
        public readonly Psd.LayerCanvas Canvas=new(doc);
        public readonly SemaphoreSlim Gate=new(1);
        public int? Solo;
        public Action? RefreshRows;
        public Action? RefreshHeader;
        public TextBlock? Error;
        public ProgressBar? Progress;
        public bool Modified=>Solo!=null||Doc.Items.Any(l=>Hidden.Contains(l.Id)==l.Visible);
    }
    bool layersOpen;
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
        old.RefreshRows=null;old.RefreshHeader=null;old.Error=null;old.Progress=null;
        _=ReleaseLayers(old);
        static async Task ReleaseLayers(LayerView state)
        {
            await state.Gate.WaitAsync().ConfigureAwait(false);
            try{state.Canvas.Dispose();}finally{state.Gate.Release();}
        }
    }

    void ToggleLayers()
    {
        if(viewer==null||inspector==null||viewToken==null||previewFiles[slide].Area!=Area.Templates)return;
        layersOpen=!layersOpen;
        if(layerButton!=null)layerButton.Background=Fill(layersOpen?Tint:MColors.Transparent);
        if(!layersOpen)
        {
            Reveal(inspector,false,true,true);
            layerButton?.Focus(FocusState.Programmatic);
        }
        else if(currentLayers!=null&&inspector.Children.Count>0)Reveal(inspector,true,true,true);
        else _=OpenLayerPanel(previewFiles[slide],true);
    }

    async Task OpenLayerPanel(Media file,bool animate)
    {
        if(viewToken==null||inspector==null)return;
        var token=viewToken.Token;
        var parent=inspector;
        var panel=Rows(0,0,-1,0);panel.Width=Math.Clamp(root.ActualWidth*.29,280,342);
        panel.HorizontalAlignment=H.Left;panel.Padding=new(12,9,10,13);panel.RowSpacing=7;
        panel.Background=Fill(Panel);panel.BorderBrush=Fill(Line);panel.BorderThickness=new(1,0,0,0);
        var heading=Columns(-1,0,0);heading.ColumnSpacing=5;
        var title=Txt("图层",16,Text,true);title.Margin=new(7,0,0,0);Put(heading,title);
        var reset=Pill(Glyph.Back,"还原",ResetLayers);reset.IsEnabled=false;Put(heading,reset,1);
        Put(heading,Tool(Glyph.Close,"关闭图层",ToggleLayers),2);Put(panel,heading);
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
            if(doc.Items.Length==0||!doc.Supported)
            {
                var empty=Txt(doc.Items.Length==0?"此 PSD 没有独立图层。":"此颜色模式仅显示合成图。",13,Sub,false,true);
                empty.HorizontalAlignment=H.Center;Put(host,empty);return;
            }
            var state=currentLayers=new LayerView(file,doc){Error=error,Progress=progress};
            state.RefreshHeader=()=>{
                title.Text="图层  "+doc.Items.Length;reset.IsEnabled=state.Modified;
                error.Visibility=Visibility.Collapsed;
            };
            state.RefreshHeader();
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
        var previous=host.Children.FirstOrDefault() is ListView prior?Descendant<ScrollViewer>(prior)?.VerticalOffset??0:0;
        var list=new ListView{SelectionMode=ListViewSelectionMode.None,IsItemClickEnabled=false,
            ItemContainerTransitions=new TransitionCollection(),Padding=new(0,0,9,0),HorizontalContentAlignment=H.Stretch};
        var style=new Style(typeof(ListViewItem)){BasedOn=(Style)Application.Current.Resources["DefaultListViewItemStyle"]};
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,H.Stretch));
        list.ItemContainerStyle=style;
        var update=new Dictionary<int,Action>();
        state.RefreshRows=()=>{foreach(var paint in update.Values)paint();};
        void Add(Psd.Layer item,int depth)
        {
            var line=new Grid{Height=42,CornerRadius=new(5)};
            AutomationProperties.SetName(line,item.Name);
            WatchViewport(line,()=>{
                var row=Columns(0,0,-1,0);row.ColumnSpacing=3;row.Padding=new(1,0,1,0);
                var eye=Tool("\uE7B3","显示或隐藏 "+item.Name,()=>{
                    state.Solo=null;
                    if(!state.Hidden.Remove(item.Id))state.Hidden.Add(item.Id);
                    RefreshLayers(state);
                },false,31);
                Put(row,eye);
                FrameworkElement mark;
                if(item.IsGroup)mark=Tool(state.Collapsed.Contains(item.Id)?Glyph.Right:Glyph.Down,
                    (state.Collapsed.Contains(item.Id)?"展开 ":"收起 ")+item.Name,()=>{
                        if(!state.Collapsed.Remove(item.Id))state.Collapsed.Add(item.Id);
                        BuildLayerList(state,host);
                    },false,24);
                else mark=Icon(item.Clipped?"\uE7F8":Glyph.Photo,13,Sub);
                mark.Margin=new(Math.Min(34,depth*11),0,3,0);Put(row,mark,1);
                var text=Txt(item.Name,13,item.IsGroup?Text:Sub,item.IsGroup);
                Tip(text,item.Name);
                var name=new Border{Child=text,Background=Fill(MColors.Transparent)};
                void Isolate()
                {
                    state.Solo=state.Solo==item.Id?null:item.Id;
                    RefreshLayers(state);
                }
                name.Tapped+=(_,e)=>{e.Handled=true;Isolate();};
                Put(row,name,2);
                var solo=Tool(Glyph.Fit,"仅显示 "+item.Name,Isolate,false,31);
                Put(row,solo,3);
                void Paint()
                {
                    bool visible=!state.Hidden.Contains(item.Id);
                    bool isolated=state.Solo==item.Id;
                    ((FontIcon)eye.Content).Glyph=visible?"\uE7B3":"\uF78D";
                    eye.Foreground=Fill(visible?Text:Sub);
                    text.Opacity=isolated?1:!visible||state.Solo!=null?.48:1;
                    solo.Foreground=Fill(isolated?Accent:Sub);
                    line.Background=Fill(isolated?Tint:MColors.Transparent);
                    Tip(solo,(isolated?"退出单独显示 ":"仅显示 ")+item.Name);
                }
                Put(line,row);update[item.Id]=Paint;Paint();
            },()=>{update.Remove(item.Id);line.Children.Clear();});
            list.Items.Add(line);
            if(item.IsGroup&&!state.Collapsed.Contains(item.Id))
                foreach(var child in item.Children.Reverse())Add(child,depth+1);
        }
        foreach(var rootLayer in state.Doc.Roots.Reverse())Add(rootLayer,0);
        list.Loaded+=(_,_)=>{
            if(previous>0)Descendant<ScrollViewer>(list)?.ChangeView(null,previous,null,true);
        };
        Replace(host,list);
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
            await Task.Delay(45,token);
            busyBar.Opacity=1;busyBar.IsIndeterminate=true;
            await state.Gate.WaitAsync(token);
            Pixels pixels;
            try
            {
                pixels=await Task.Run(()=>{
                    using var input=state.File.OpenCurrent();
                    return state.Canvas.Render(input,hidden,solo,token);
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
