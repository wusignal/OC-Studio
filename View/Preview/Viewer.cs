namespace OCStudio;
sealed partial class StudioWindow
{
    Grid? viewer,stage;
    Button? viewerStar;
    Action<bool>? updateStar;
    void RefreshViewerStar(Media m)
    {
        if(viewerStar==null)return;
        Tip(viewerStar,m.Info.Starred?"取消收藏稿件":"收藏稿件");
        viewerStar.Content=Icon(m.Info.Starred?Glyph.Star:Glyph.StarOutline,16,m.Info.Starred?Accent:Text);
        viewerStar.IsEnabled=!HasDraft;
        updateStar?.Invoke(m.Info.Starred);
    }
    Image? fullPhoto;
    TextBlock? zoomLabel,loadLabel;
    StackPanel? zoomTools;
    Border? previousPhoto,nextPhoto;
    CompositeTransform photoTransform=new();
    long lastStep;
    bool outsideResults;
    Action? updatePreviewCaption;
    CancellationTokenSource? viewToken;
    List<Media> previewFiles=[];
    int slide;
    double zoom=1,panX,panY;
    Storyboard? zoomMotion;
    void StopZoom()
    {
        zoomMotion?.Stop();zoomMotion=null;
    }
    void ApplyZoom(bool animate)
    {
        var t=photoTransform;
        double from=t.ScaleX,x=t.TranslateX,y=t.TranslateY;
        StopZoom();
        t.ScaleX=t.ScaleY=zoom;t.TranslateX=panX;t.TranslateY=panY;
        if(!animate||!Animations)return;
        var next=new Storyboard();
        var duration=TimeSpan.FromMilliseconds(Duration(Math.Abs(zoom-from)>.72?215:158));
        void Add(string property,double a,double b)
        {
            if(Math.Abs(a-b)<.0001)return;
            var motion=new DoubleAnimation{From=a,To=b,Duration=duration,FillBehavior=FillBehavior.Stop,
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
            Storyboard.SetTarget(motion,t);Storyboard.SetTargetProperty(motion,property);
            next.Children.Add(motion);
        }
        Add("ScaleX",from,zoom);Add("ScaleY",from,zoom);Add("TranslateX",x,panX);Add("TranslateY",y,panY);
        if(next.Children.Count==0)return;
        zoomMotion=next;
        next.Completed+=(_,_)=>{if(zoomMotion==next)zoomMotion=null;};
        next.Begin();
    }
    Point? drag;

    static bool CanInspect(Media item)=>item.IsImage||item.IsVideo;
    void Inspect(Media m)
    {
        if(!CanInspect(m)){if(m.InDatabase)_=ExportMedia(m);else Open(m.FilePath);return;}
        previewFiles=VisibleFiles().Where(CanInspect).ToList();
        if(!previewFiles.Contains(m))previewFiles=[m];
        outsideResults=false;slide=previewFiles.IndexOf(m);ShowSlide();
    }
    void DropSlide(bool animate=false)
    {
        StopGif();DropLayers();layerButton=null;StopZoom();viewToken?.Cancel();viewToken?.Dispose();viewToken=null;
        if(animate)Depart(viewer,0,12,150);
        else if(fullPhoto!=null)fullPhoto.Source=null;
        if(viewer!=null)root.Children.Remove(viewer);
        previousPhoto=nextPhoto=null;loadLabel=null;zoomTools=null;
        viewer=null;stage=null;fullPhoto=null;zoomLabel=null;updatePreviewCaption=null;previewBack=null;
        drag=null;inspector=null;inlineFields=null;inlineError=null;infoButton=null;photoOptions=null;viewerStar=null;updateStar=null;
    }
    void CloseViewer()
    {
        DropSlide(true);previewFiles.Clear();infoOpen=layersOpen=false;
        ResetPanelMotion(frame);
        frame.Visibility=Visibility.Visible;
        Appear(frame,0,-6,195,.38f);
        Notice(null);SyncNavigation();Reflow();
    }
    void Step(int delta)
    {
        if(previewFiles.Count<=1)return;
        AfterEditing(()=>{
            if(outsideResults)
            {
                previewFiles.RemoveAt(slide);
                if(delta<0)slide--;
                slide=(slide+previewFiles.Count)%previewFiles.Count;
                outsideResults=false;
            }
            else slide=(slide+delta+previewFiles.Count)%previewFiles.Count;
            DisplaySlide(Math.Sign(delta));
        });
    }
    // A just-edited picture can leave a search/group, but stay open until the next step.
    void SyncPreviewOrder()
    {
        if(viewer==null)return;
        var current=previewFiles[slide];
        var results=VisibleFiles().Where(CanInspect).ToList();
        var index=results.IndexOf(current);
        outsideResults=index<0;
        if(outsideResults){index=Math.Min(slide,results.Count);results.Insert(index,current);}
        slide=index;previewFiles=results;
        updatePreviewCaption?.Invoke();
    }

    void Zoom(double factor,Point? anchor=null)
    {
        if(stage==null||fullPhoto?.Source==null)return;
        double before=zoom;
        zoom=factor==0?1:Math.Clamp(zoom*factor,1,6);
        if(zoom==1){panX=0;panY=0;}
        else
        {
            var origin=anchor??new Point(stage.ActualWidth/2,stage.ActualHeight/2);
            var x=origin.X-stage.ActualWidth/2;var y=origin.Y-stage.ActualHeight/2;
            panX=x-(x-panX)*zoom/before;panY=y-(y-panY)*zoom/before;
        }
        MovePhoto(true);
    }
    void MovePhoto(bool animate=false)
    {
        if(stage==null||fullPhoto==null)return;
        double width=stage.ActualWidth,height=stage.ActualHeight;
        if(width<=0||height<=0)return;
        if(stage.Clip is RectangleGeometry clip)clip.Rect=new(0,0,width,height);
        else stage.Clip=new RectangleGeometry{Rect=new(0,0,width,height)};
        if(fullPhoto.Source is not BitmapSource bitmap||bitmap.PixelHeight<=0||bitmap.PixelWidth<=0)return;
        double fit=Math.Max(.001,Math.Min((width-100)/bitmap.PixelWidth,(height-32)/bitmap.PixelHeight));
        double dx=Math.Max(0,(bitmap.PixelWidth*fit*zoom-width+30)/2);
        double dy=Math.Max(0,(bitmap.PixelHeight*fit*zoom-height+30)/2);
        panX=Math.Clamp(panX,-dx,dx);panY=Math.Clamp(panY,-dy,dy);
        fullPhoto.Width=bitmap.PixelWidth*fit;
        fullPhoto.Height=bitmap.PixelHeight*fit;
        ApplyZoom(animate);
        if(zoomLabel!=null)zoomLabel.Text=$"{zoom*100:F0}%";
    }

    void ShowSlide()
    {
        bool opening=viewer==null;
        if(opening){Depart(frame,0,-5,125);frame.Visibility=Visibility.Collapsed;Notice(null);}
        else DropSlide();
        var m=previewFiles[slide];
        viewer=Rows(59,-1,48);
        viewer.Background=Fill(Canvas);
        var top=Columns(0,-1,0);
        top.ColumnSpacing=12;top.Padding=Pad(18,0);top.Background=Fill(Rail);top.BorderThickness=new(0,0,0,1);top.BorderBrush=Fill(Line);
        SyncNavigation();
        Put(top,previewBack=Tool(Glyph.Back,"返回  Esc",Back,false,40));
        var title=Txt(m.Label,16,Text,true);
        var details=Txt("",12,Sub);
        var text=Stack(4,title,details);text.VerticalAlignment=V.Center;
        Put(top,text,1);
        var tools=Row(8);
        if(m.Area==Area.Templates||previewFiles.Any(HasLayers))
        {
            layerButton=Pill(Glyph.Layers,"图层",ToggleLayers);
            tools.Children.Add(layerButton);
            if(m.Area==Area.Templates)
                tools.Children.Add(Btn(Glyph.Download,"导出 PSD",()=>_=ExportOne(previewFiles[slide],false),true));
        }
        if(m.Area==Area.Art)
        {
            viewerStar=Tool(Glyph.StarOutline,"收藏稿件",()=>_=ToggleArtStar(previewFiles[slide]));
            tools.Children.Add(viewerStar);updateStar=RevealEditNear(top,viewerStar,m.Info.Starred);
            infoButton=Btn(Glyph.Info,"稿件信息",()=>ToggleInspector(),false,"查看或编辑稿件信息  F2");
            infoButton.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
            tools.Children.Add(infoButton);
        }
        if(!m.InDatabase||m.Area!=Area.Templates)tools.Children.Add(LocateTool(previewFiles[slide],current:true));
        photoOptions=More("更多操作",FileMenu(m,true));tools.Children.Add(photoOptions);
        Put(top,tools,2);Put(viewer,top);
        var center=Columns(-1,0);
        var canvas=new Grid();
        inspector=new Grid();
        Put(center,canvas);Put(center,inspector,1);Put(viewer,center,0,1);
        var drawer=inspector;
        // The drawer overlays the image on small windows. Reparenting it
        // would lose in-progress edits, focus and PSD layer visibility.
        center.SizeChanged+=(_,e)=>{
            if(drawer!=inspector)return;
            var w=e.NewSize.Width;
            bool overlay=w<710;
            Grid.SetColumn(drawer,overlay?0:1);
            drawer.HorizontalAlignment=H.Right;
            drawer.Background=overlay?Fill(Canvas):null;
            if(drawer.Children.FirstOrDefault() is FrameworkElement panel)
                panel.Width=AdaptiveLayout.PanelWidth(w,layersOpen);
            if(viewerStar!=null)viewerStar.Visibility=w<505*TextScale?Visibility.Collapsed:Visibility.Visible;
            FitActions(tools,w<675*TextScale,w<460*TextScale);
            top.Padding=Pad(w<570?9:18,0);
        };
        stage=new Grid{Background=Fill(MColors.Transparent)};
        var load=loadLabel=Txt("正在载入图片…",13,Sub);
        load.HorizontalAlignment=H.Center;
        fullPhoto=PhotoSurface();
        Put(stage,load);Put(stage,fullPhoto);
        stage.SizeChanged+=(_,_)=>MovePhoto();
        stage.PointerWheelChanged+=(_,e)=>{
            if(fullPhoto?.Source==null)return;
            var p=e.GetCurrentPoint(stage);
            Zoom(Math.Pow(1.2,Math.Clamp(p.Properties.MouseWheelDelta/120d,-3,3)),p.Position);
            e.Handled=true;
        };
        stage.DoubleTapped+=(_,e)=>{if(fullPhoto?.Source==null)return;Zoom(zoom>1?0:2,e.GetPosition(stage));e.Handled=true;};
        stage.PointerPressed+=(_,e)=>{
            var p=e.GetCurrentPoint(stage);
            if(p.Properties.IsLeftButtonPressed&&zoom>1)
            {
                if(zoomMotion!=null)
                {
                    zoom=photoTransform.ScaleX;panX=photoTransform.TranslateX;panY=photoTransform.TranslateY;
                    MovePhoto();
                }
                drag=p.Position;stage.CapturePointer(e.Pointer);
            }
        };
        stage.PointerMoved+=(_,e)=>{
            if(drag is Point old)
            {
                var p=e.GetCurrentPoint(stage);
                if(!p.Properties.IsLeftButtonPressed){drag=null;return;}
                panX+=p.Position.X-old.X;panY+=p.Position.Y-old.Y;drag=p.Position;MovePhoto();
            }
        };
        stage.PointerReleased+=(_,e)=>{drag=null;stage?.ReleasePointerCapture(e.Pointer);};
        stage.PointerCaptureLost+=(_,_)=>drag=null;
        Put(canvas,stage);
        // A group may cease to exist while its last member is being edited.
        // Keep both controls available and let the caption update their visibility.
        {
            // The photo can fill the whole viewport after a zoom. Keep a
            // theme background under the native button in every pointer state.
            Border Arrow(int direction)
            {
                bool left=direction<0;
                var button=Tool(left?Glyph.Left:Glyph.Right,left?"上一张  ←":"下一张  →",()=>Step(direction),false,37);
                button.Background=Fill(Panel);
                return new Border{Child=button,Background=new SolidColorBrush(Rail){Opacity=.91},
                    CornerRadius=new(5),HorizontalAlignment=left?H.Left:H.Right,VerticalAlignment=V.Center,Margin=Pad(13,0)};
            }
            Put(canvas,previousPhoto=Arrow(-1));Put(canvas,nextPhoto=Arrow(1));
        }
        var bottom=Columns(-1,0,0);bottom.ColumnSpacing=22;bottom.Background=Fill(Rail);bottom.Padding=Pad(22,0);
        bottom.BorderThickness=new(0,1,0,0);bottom.BorderBrush=Fill(Line);
        var counter=Txt("",13,Sub);Put(bottom,counter);
        zoomLabel=Txt("100%",13,Text,true);zoomLabel.Width=54;zoomLabel.TextAlignment=TextAlignment.Center;
        Put(bottom,zoomTools=Row(5,Tool(Glyph.Minus,"缩小",()=>Zoom(1/1.2)),zoomLabel,Tool(Glyph.Add,"放大",()=>Zoom(1.2)),
            Tool(Glyph.Fit,"适应窗口  0",()=>Zoom(0))),2);
        var ext=Txt(m.Ext.TrimStart('.').ToUpperInvariant()+"  ·  "+Rules.Size(m.Size),12,Hint);
        ext.HorizontalAlignment=H.Right;Put(bottom,ext,1);
        bottom.SizeChanged+=(_,e)=>{
            bool narrow=e.NewSize.Width<495*TextScale;
            bottom.ColumnSpacing=narrow?6:22;bottom.Padding=Pad(narrow?8:22,0);
            ext.Visibility=e.NewSize.Width<395*TextScale?Visibility.Collapsed:Visibility.Visible;
        };
        Put(viewer,bottom,0,2);Put(root,viewer,0,1);
        updatePreviewCaption=()=>{
            var current=previewFiles[slide];
            title.Text=current.Label;
            var caption=Caption(current,fileDetails:false);
            details.Text=string.Join("   ·   ",new[]{current.Owner?.Profile.Name,caption}.Where(s=>!string.IsNullOrWhiteSpace(s)));
            details.Visibility=details.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            Tip(text,title.Text+"\n"+details.Text);
            counter.Text=outsideResults?"已移出当前筛选":$"{slide+1} / {previewFiles.Count}";
            ext.Text=current.Ext.TrimStart('.').ToUpperInvariant()+"  ·  "+Rules.Size(current.Size);
            if(previousPhoto!=null&&nextPhoto!=null)
                previousPhoto.Visibility=nextPhoto.Visibility=previewFiles.Count>1?Visibility.Visible:Visibility.Collapsed;
        };
        lastStep=0;DisplaySlide();
        if(opening)Appear(viewer,0,14,205,.05f);
        tools.Children.OfType<Control>().FirstOrDefault(c=>c.Visibility==Visibility.Visible)?.Focus(FocusState.Programmatic);
    }

    Image PhotoSurface()=>new(){HorizontalAlignment=H.Center,VerticalAlignment=V.Center,
        Stretch=Stretch.Uniform,IsHitTestVisible=false,RenderTransform=photoTransform=new(),RenderTransformOrigin=new(.5,.5)};

    void DisplaySlide(int direction=0)
    {
        if(fullPhoto==null||loadLabel==null||stage==null)return;
        StopGif();DropLayers();StopZoom();viewToken?.Cancel();viewToken?.Dispose();
        viewToken=new();
        var m=previewFiles[slide];
        var now=Environment.TickCount64;
        bool rapid=lastStep!=0&&now-lastStep<170;
        lastStep=now;
        if(direction!=0&&Animations&&fullPhoto.Source!=null)
        {
            Depart(fullPhoto,-direction*16,0,rapid?65:105);
            stage.Children.Remove(fullPhoto);fullPhoto=PhotoSurface();Put(stage,fullPhoto);
        }
        drag=null;zoom=1;panX=panY=0;
        if(zoomLabel!=null)zoomLabel.Text="100%";
        if(!HasLayers(m))layersOpen=false;
        if(layerButton!=null)
        {
            layerButton.Visibility=HasLayers(m)?Visibility.Visible:Visibility.Collapsed;
            layerButton.Background=Fill(layersOpen?Tint:MColors.Transparent);
        }
        updatePreviewCaption?.Invoke();DrawInspector();
        if(layersOpen)_=OpenLayerPanel(m,false);
        if(alert!=null)Notice(null);
        if(zoomTools!=null)zoomTools.Visibility=m.IsVideo?Visibility.Collapsed:Visibility.Visible;
        if(m.IsVideo)
        {
            fullPhoto.Source=null;
            loadLabel.Text="正在打开视频…";loadLabel.Visibility=Visibility.Visible;
            _=PlayVideo(m,stage,loadLabel,viewToken.Token,rapid);
            return;
        }
        loadLabel.Text="正在载入图片…";
        if(thumbs.TryGet(m,0,out var quick))
        {
            fullPhoto.Source=quick;
            if(HasLayers(m))mergedPreview=quick;
            loadLabel.Visibility=Visibility.Collapsed;
            MovePhoto();
            if(direction!=0)Appear(fullPhoto,18*direction,0,rapid?95:175,.18f);
        }
        else
        {
            fullPhoto.Source=null;
            loadLabel.Visibility=Visibility.Visible;
        }
        _=LoadLarge(m,loadLabel,viewToken.Token,rapid,direction);
    }

    async Task LoadLarge(Media m,TextBlock label,CancellationToken ct,bool rapid,int direction)
    {
        try
        {
            // During a run of arrow key repeats, only decode the full-size image we stop on.
            if(rapid)await Task.Delay(75,ct);
            if(m.Ext==".gif")
            {
                var gif=await ReadGif(m,0,ct);
                if(ct.IsCancellationRequested||closed||fullPhoto==null){gif.Stop();return;}
                fullPhoto.Source=playingGif=gif;label.Visibility=Visibility.Collapsed;MovePhoto();
                if(gif.IsAnimatedBitmap)gif.Play();
                return;
            }
            var decoded=await ReadImage(m,true,ct);
            if(ct.IsCancellationRequested||closed||fullPhoto==null)return;
            if(HasLayers(m))
            {
                mergedPreview=decoded;
                if(customPreview!=null)return;
            }
            bool reveal=fullPhoto.Source==null;
            fullPhoto.Source=decoded;label.Visibility=Visibility.Collapsed;MovePhoto();
            if(reveal)Appear(fullPhoto,18*direction,0,rapid?105:170,.2f);
            _=WarmNeighbours(ct);
        }
        catch(OperationCanceledException){}
        catch(Exception e)
        {
            if(ct.IsCancellationRequested)return;
            label.Text="无法预览这张图片，可导出原件查看。";Fail(e);
        }
    }
    async Task WarmNeighbours(CancellationToken ct)
    {
        if(previewFiles.Count<=1)return;
        try
        {
            await Task.Delay(260,ct);
            foreach(int distance in new[]{1,-1})
            {
                if(closed||ct.IsCancellationRequested||previewFiles.Count<=1)return;
                var neighbour=previewFiles[(slide+distance+previewFiles.Count)%previewFiles.Count];
                if(!thumbs.TryGet(neighbour,0,out _))await Thumb(neighbour,448,ct);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception e){Program.Trace("adjacent preview "+e.Message);}
    }
}
