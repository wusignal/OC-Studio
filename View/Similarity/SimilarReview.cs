namespace OCStudio;

sealed partial class StudioWindow
{
    Button? scanStatus;
    TextBlock? scanLabel;
    void DrawScanStatus()
    {
        if(closed||scanLabel==null||scanStatus==null)return;
        bool was=scanStatus.Visibility==Visibility.Visible;
        StatusVisibility();
        bool show=matching!=null;
        if(was&&!show)Depart(scanStatus);
        scanStatus.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show)return;
        scanLabel.Text=scanned>=scanTotal?"正在核对相似图片…":$"识别相似图片   {scanned} / {scanTotal}";
        if(!was)Appear(scanStatus,6,0);
    }
    Button SimilarButton(bool compact=false)
    {
        const string tip="仅检查当前设定的稿件";
        var button=Btn(Glyph.Copy,"相似图片",()=>_=ShowSimilar(),false,tip);
        if(compact)button.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
        return button;
    }
    static string OwnerTitle(Media m)=>m.Owner?.Profile.Name??"模板 · "+Rules.ProviderTitle(m.Source);

    // The first pass through a large set should show each file without repeating every combination.
    static PicturePair[] BestMatches(IEnumerable<PicturePair> all)
    {
        var seen=new HashSet<Media>();
        return all.Where(p=>seen.Add(p.First)|seen.Add(p.Second)).ToArray();
    }

    FrameworkElement DifferenceLayer(PicturePrint print,PicturePair pair)
    {
        if(pair.Detail is FineDetail detail)
        {
            var ink=AccentFill;
            byte[] pixels=new byte[detail.Mask.Length*4];
            for(int i=0;i<detail.Mask.Length;i++)
            {
                if(detail.Mask[i]==0)continue;
                pixels[4*i]=(byte)(ink.B*3/4);pixels[4*i+1]=(byte)(ink.G*3/4);
                pixels[4*i+2]=(byte)(ink.R*3/4);pixels[4*i+3]=192;
            }
            var map=UploadPixels(new(detail.Width,detail.Height,pixels),lifetime.Token);
            return new Image{Source=map,Stretch=Stretch.Uniform,IsHitTestVisible=false};
        }
        var regions=pair.Regions;
        var layer=new Microsoft.UI.Xaml.Controls.Canvas{IsHitTestVisible=false};
        void Position()
        {
            layer.Children.Clear();
            if(layer.ActualWidth<1||layer.ActualHeight<1)return;
            double w=Math.Min(layer.ActualWidth,layer.ActualHeight*print.Aspect),h=w/print.Aspect;
            foreach(var region in regions)
            {
                double x=Math.Max(0,w*region.Left-4),y=Math.Max(0,h*region.Top-4);
                var box=new Border{BorderThickness=new(1),BorderBrush=Fill(Canvas),CornerRadius=new(5),
                    Width=Math.Min(w,w*region.Right+4)-x,Height=Math.Min(h,h*region.Bottom+4)-y,
                    Child=new Border{BorderBrush=Fill(AccentFill),BorderThickness=new(2),CornerRadius=new(4)}};
                Microsoft.UI.Xaml.Controls.Canvas.SetLeft(box,x+(layer.ActualWidth-w)*.5);
                Microsoft.UI.Xaml.Controls.Canvas.SetTop(box,y+(layer.ActualHeight-h)*.5);
                layer.Children.Add(box);
            }
        }
        layer.SizeChanged+=(_,_)=>Position();
        return layer;
    }

    async Task ShowSimilar(Media? focus=null)
    {
        if(closed||dialogOpen||busy||library==null||person==null||focus!=null&&focus.Owner!=person)return;
        Dictionary<Media,Media?>? removal=null;
        bool batch=false;
        dialogOpen=true;
        using var life=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        CancellationTokenSource? pictures=null;
        try
        {
            var width=AdaptiveLayout.DialogWidth(root.ActualWidth,872);
            var dialog=new ContentDialog{XamlRoot=root.XamlRoot,Title="相似图片",CloseButtonText="关闭",SecondaryButtonText="重新检查"};
            dialog.Resources["ContentDialogMaxWidth"]=936d;
            var surface=new Grid{Width=width};
            dialog.Content=surface;
            var progress=new ProgressBar{Minimum=0,Maximum=1};
            var progressText=Txt("",14,Text,true);
            var loading=Stack(15,progressText,progress);
            loading.Padding=new(0,8,0,14);
            int index=0;
            PicturePair[] pairs=[];
            var compare=new Grid();
            var regions=new List<FrameworkElement>();
            var photos=new List<Grid>(2);
            Action? fitControls=null;
            double SideHeight()=>Math.Clamp(root.ActualHeight-(surface.Width<580?468:412),84,326);
            void Fit(object sender,SizeChangedEventArgs args)
            {
                surface.Width=AdaptiveLayout.DialogWidth(args.NewSize.Width,872);
                foreach(var photo in photos)photo.Height=SideHeight();
                fitControls?.Invoke();
            }
            var differences=new CheckBox();
            var summary=Txt("",13,Sub);
            var zoomButton=new Button();
            ComparisonZoom? lens=null;
            bool markChanges=false;
            void ShowRegions(bool visible)
            {
                foreach(var layer in regions)
                {
                    if(!visible)Depart(layer,0,0,85);
                    layer.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                    if(visible)Appear(layer,0,0,145);
                }
            }
            var position=Txt("",13,Sub,true);
            Button ActionButton(string glyph,string tip,Action click)
            {
                var b=new Button{Content=Icon(glyph,15,Text),Padding=Pad(9,6),MinWidth=30,MinHeight=28,
                    Style=(Style)Application.Current.Resources["SubtleButtonStyle"]};
                Tip(b,tip);b.Click+=(_,_)=>Try(click);
                return b;
            }
            Media? exportAfter=null;
            Grid Side(Media m,Media other,PicturePrint print,CancellationToken token)
            {
                var side=Rows(0,0);side.RowSpacing=10;
                double height=SideHeight();
                var photo=new Grid{Height=height,CornerRadius=new(6),Padding=new(9),Background=Fill(Mat)};
                photos.Add(photo);
                var image=new Image{Stretch=Stretch.Uniform,HorizontalAlignment=H.Stretch,VerticalAlignment=V.Stretch};
                var hint=Txt("正在加载…",12,Sub);hint.HorizontalAlignment=H.Center;
                Put(photo,hint);
                var boxes=DifferenceLayer(print,pairs[index]);
                boxes.Visibility=markChanges?Visibility.Visible:Visibility.Collapsed;
                regions.Add(boxes);Put(photo,lens!.Attach(image,boxes,m,print));
                Put(side,photo);
                LoadWhileVisible(image,m,token,900,bitmap=>{
                    hint.Visibility=Visibility.Collapsed;
                    if(image.Source==null){image.Source=bitmap;Appear(image,0,3,135,.45f);}
                },_=>hint.Text="无法载入，按 F5 刷新资料库");
                var text=Columns(-1,0);text.ColumnSpacing=5;
                var file=Txt(m.Label,15,Text,true);Tip(file,m.Label+" · "+Rules.Size(m.Size));
                var caption=Txt($"{OwnerTitle(m)}    ·    {print.Width} × {print.Height}    ·    {Rules.Size(m.Size)}",12,Sub);
                Tip(caption,caption.Text);
                Put(text,Stack(4,file,caption));
                Put(text,m.InDatabase?ActionButton(Glyph.Download,"导出原件 "+m.Label,()=>{exportAfter=m;dialog.Hide();}):
                    ActionButton(Glyph.Open,"在文件夹中显示 "+m.Label,()=>Open(m.FilePath,true)),1);
                if(ComparableArt(m,other)&&!HasDraft)
                {
                    var keep=new Button{Content="保留此图",Padding=Pad(8,4),IsEnabled=other!=other.Owner!.Avatar};
                    Tip(keep,keep.IsEnabled?"删除另一张稿件":"另一张是当前头像，不能删除");
                    keep.Click+=(_,_)=>{removal=new(){{other,m}};dialog.Hide();};
                    text.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                    text.RowDefinitions.Add(new(){Height=GridLength.Auto});
                    text.RowDefinitions.Add(new(){Height=GridLength.Auto});
                    Put(text,keep,2);
                    text.SizeChanged+=(_,e)=>{
                        bool small=e.NewSize.Width<275*TextScale;
                        Grid.SetRow(keep,small?1:0);Grid.SetColumn(keep,small?0:2);
                        Grid.SetColumnSpan(keep,small?3:1);
                    };
                }
                Put(side,text,0,1);
                return side;
            }
            void Display(int direction)
            {
                if(pairs.Length==0||matching!=null||similarities==null)return;
                index=(index+direction+pairs.Length)%pairs.Length;
                var pair=pairs[index];
                regions.Clear();photos.Clear();
                bool local=pair.HasLocations;
                differences.Visibility=local?Visibility.Visible:Visibility.Collapsed;
                var a=pair.First;var b=pair.Second;
                if(focus==b)(a,b)=(b,a);
                int tone=pair.ToneDirection*(pair.First==a?1:-1);
                summary.Text=pair.SameContent?"原文件内容相同":
                    tone!=0?$"右图{(local?"局部":"整体")}{(tone<0?"略暗":"略亮")}":
                    pair.Detail!=null?"检测到细线或纹理差异":local?"检测到局部差异":
                    pair.DifferentMatte?"画面相近，透明背景有差别":"两张预览画面几乎一致";
                var help=pair.SameContent?"已核对两个原文件的内容。":
                    tone!=0?"预览中有连续的亮度变化，也可能来自编码或色彩转换。":"依据预览画面判断，细微变化可能未被检出。";
                if(a.Ext==".psd"||b.Ext==".psd")help+=" PSD 只比较合并预览，图层可能不同。";
                ToolTipService.SetToolTip(summary,help);
                AutomationProperties.SetName(summary,summary.Text);
                AutomationProperties.SetHelpText(summary,help);
                pictures?.Cancel();pictures?.Dispose();
                pictures=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                zoomButton.Content="同步放大";
                lens=new(this,pair,zoomButton,pictures.Token);
                var split=Columns(-1,-1);split.ColumnSpacing=16;
                Put(split,Side(a,b,similarities.Prints[a],pictures.Token));Put(split,Side(b,a,similarities.Prints[b],pictures.Token),1);
                position.Text=$"{index+1} / {pairs.Length}";
                if(direction!=0)Depart(compare.Children.FirstOrDefault() as FrameworkElement,-9*direction,0,90);
                Replace(compare,split);
                if(direction!=0)Appear(split,direction*12,0,175);
            }
            void Draw()
            {
                if(closed||life.IsCancellationRequested)return;
                dialog.PrimaryButtonText="";
                if(matching!=null)
                {
                    dialog.CloseButtonText="在后台继续";dialog.SecondaryButtonText="停止检测";
                    progress.Maximum=Math.Max(1,scanTotal);progress.Value=scanned;
                    progress.IsIndeterminate=scanned>=scanTotal;
                    progressText.Text=scanned>=scanTotal?"正在对比图片…":$"正在读取图片    {scanned} / {scanTotal}";
                    if(loading.Parent==null)Replace(surface,loading);
                    return;
                }
                dialog.CloseButtonText="关闭";dialog.SecondaryButtonText="重新检查";
                var result=similarities;
                if(result==null||offline)
                {
                    Replace(surface,Txt(offline?"资料库已断开，重新连接后按 F5 刷新。":"检测未完成，请重试。",14,Sub,false,true));
                    return;
                }
                var all=result.Pairs.Where(pair=>focus==null||pair.Includes(focus)).ToArray();
                if(!HasDraft&&all.Any(p=>ComparableArt(p.First,p.Second)))
                    dialog.PrimaryButtonText=focus==null?"一键去重":"此图去重";
                pairs=focus==null?BestMatches(all):all;
                index=0;compare=new Grid();position=Txt("",13,Sub,true);
                var top=Columns(-1,0);top.ColumnSpacing=6;
                top.RowDefinitions.Add(new(){Height=GridLength.Auto});
                top.RowDefinitions.Add(new(){Height=GridLength.Auto});
                var options=Columns(-1,0);options.ColumnSpacing=5;Put(top,options,1);
                string title=focus!=null?"与 "+focus.Label+" 相似的图片":
                    $"{person.Profile.Name}  ·  已检查 {result.Prints.Count} 张    ·    {result.Marked.Count} 张相似";
                var heading=Txt(title,14,Text,true);Tip(heading,title);Put(top,heading);
                if(result.Skipped.Count>0)
                {
                    var skip=new Button{Content=$"跳过 {result.Skipped.Count} 张",Padding=Pad(7,3)};
                    var list=Stack(7,Txt("以下图片无法生成预览",14,Text,true));
                    foreach(var m in result.Skipped.Take(50))list.Children.Add(Txt(OwnerTitle(m)+"  ·  "+m.Label,12,Sub));
                    if(result.Skipped.Count>50)list.Children.Add(Txt("仅显示前 50 项",12,Hint));
                    var scroll=Scroll(list);scroll.MaxHeight=220;
                    skip.Flyout=new Flyout{Content=scroll};Put(top,skip,1);
                }
                var layout=Stack(14,top);
                if(pairs.Length>0)
                {
                    var pager=Row(7,ActionButton(Glyph.Left,"上一对",()=>Display(-1)),position,
                        ActionButton(Glyph.Right,"下一对",()=>Display(1)));
                    Put(options,pager,1);pager.Visibility=pairs.Length>1?Visibility.Visible:Visibility.Collapsed;
                    if(all.Length>1)
                    {
                        var modes=new List<(string Title,PicturePair[] List)>();
                        if(pairs.Length<all.Length)modes.Add(("最佳匹配",pairs));
                        modes.Add(("候选对照",all));
                        var copies=all.Where(p=>p.SameContent).ToArray();
                        if(copies.Length>0&&copies.Length<all.Length)modes.Add(("原件相同",copies));
                        void Subset(string title,Func<PicturePair,bool> include)
                        {
                            var subset=all.Where(include).ToArray();
                            if(subset.Length>0&&subset.Length<all.Length)modes.Add((title,subset));
                        }
                        Subset("几乎一致",p=>!p.SameContent&&!p.HasLocations&&p.ToneDirection==0&&!p.DifferentMatte);
                        Subset("细微明暗",p=>p.ToneDirection!=0);
                        Subset("透明背景",p=>p.DifferentMatte);
                        Subset("细线或纹理",p=>p.Detail!=null);
                        Subset("局部有差异",p=>p.HasLocations);
                        if(modes.Count>1)
                        {
                            var mode=new ComboBox{ItemsSource=modes.Select(m=>m.Title).ToArray(),SelectedIndex=0,MinWidth=125,VerticalAlignment=V.Center};
                            AutomationProperties.SetName(mode,"筛选相似图片");
                            mode.SelectionChanged+=(_,_)=>{
                                if(mode.SelectedIndex<0||!mode.IsLoaded||matching!=null)return;
                                pairs=modes[mode.SelectedIndex].List;index=0;
                                pager.Visibility=pairs.Length>1?Visibility.Visible:Visibility.Collapsed;
                                Display(0);Appear(compare,0,4,140);
                            };
                            Put(options,mode);
                        }
                    }
                    layout.Children.Add(compare);
                    var note=Columns(-1,0,0);note.ColumnSpacing=12;
                    summary=Txt("",13,Accent,true);
                    differences=new CheckBox{Content="标出差异",IsChecked=markChanges,MinWidth=0,MinHeight=26};
                    differences.Click+=(_,_)=>{markChanges=differences.IsChecked==true;ShowRegions(markChanges);};
                    zoomButton=new Button{Content="同步放大",MinWidth=78,Padding=Pad(10,5)};
                    ToolTipService.SetToolTip(zoomButton,"同步放大到主要差异处，也可单击任一预览选择位置");
                    zoomButton.Click+=(_,_)=>lens?.Toggle();
                    Put(note,summary);Put(note,differences,1);Put(note,zoomButton,2);layout.Children.Add(note);
                    Display(0);
                }
                else layout.Children.Add(Box(Txt(result.Prints.Count<2?"可供比对的图片不足两张。":"未发现高度相似的图片。",14,Sub,false,true),7,Mat,17));
                fitControls=()=>{
                    bool narrow=surface.Width<580*TextScale||result.Skipped.Count>0;
                    Grid.SetRow(options,narrow?1:0);Grid.SetColumn(options,narrow?0:1);Grid.SetColumnSpan(options,narrow?2:1);
                    options.Margin=new(0,narrow&&options.Children.Count>0?6:0,0,0);
                    layout.Spacing=narrow?7:14;
                };
                fitControls();
                Replace(surface,layout);Appear(layout,0,5,170);
            }
            dialog.SecondaryButtonClick+=(sender,e)=>{
                e.Cancel=true;
                if(matching!=null){matching.Cancel();return;}
                focus=null;_=ScanPictures(true);
            };
            dialog.KeyDown+=(_,e)=>{
                if(matching!=null||pairs.Length<2||e.Handled||e.OriginalSource is ComboBox)return;
                if(e.Key==VirtualKey.Left||e.Key==VirtualKey.Right){e.Handled=true;Display(e.Key==VirtualKey.Left?-1:1);}
            };
            updateReview=Draw;
            if(similarities==null&&matching==null)_=ScanPictures();
            else Draw();
            root.SizeChanged+=Fit;
            try{batch=await ShowDialog(dialog)==ContentDialogResult.Primary;}finally{root.SizeChanged-=Fit;}
            if(exportAfter!=null&&!closed)DispatcherQueue.TryEnqueue(()=>_=ExportMedia(exportAfter));
        }
        catch(Exception ex){Fail(ex);}
        finally
        {
            updateReview=null;life.Cancel();pictures?.Dispose();dialogOpen=false;
        }
        if(closed||HasDraft||similarities==null||library==null)return;
        try
        {
            if(batch)removal=await PlanRemoval(similarities,focus);
            else if(removal!=null)
            {
                var (drop,keep)=removal.Single();
                string Name(Media m)=>$"{m.Label}  ·  {similarities.Prints[m].Width} × {similarities.Prints[m].Height}  ·  {Rules.Size(m.Size)}";
                if(!await Decision("永久删除另一张稿件？","删除",$"保留  {Name(keep!)}\n删除  {Name(drop)}\n删除后无法恢复。"))return;
            }
            if(removal is {Count:>0})
                await RunJob("正在去重…",()=>library.RemoveArt(removal),$"已删除 {removal.Count} 张重复稿件",checkPictures:true);
        }
        catch(Exception ex){Fail(ex);}
    }
}
