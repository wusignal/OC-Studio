#if STUDIO_PROBE
namespace OCStudio;

sealed partial class StudioWindow
{
    async Task CheckImageInput()
    {
        if(EditorFixture.Current!=Program.Root||library?.Root!=Program.Root)return;
        try
        {
            int missed=0;
            void Hit(UIElement scope,FrameworkElement control,string label)
            {
                bool ok=HitsElement(scope,control);
                if(!ok)missed++;
                Program.Trace((ok?"PASS ":"MISS ")+label);
            }
            async Task Resize(int width,int height)
            {
                double k=root.XamlRoot.RasterizationScale;
                AppWindow.Resize(new((int)(width*k),(int)(height*k)));
                await Task.Delay(330);
                Program.Trace($"FIT {root.ActualWidth}x{root.ActualHeight} body {body.ActualWidth}x{body.ActualHeight}");
            }
            async Task Wait(Func<bool> ready)
            {
                for(int i=0;i<150&&!ready();i++)await Task.Delay(55);
                if(!ready())throw new InvalidOperationException("UI did not settle");
                await Task.Delay(340);
            }
            async Task Compare()
            {
                var task=ShowSimilar();
                ContentDialog? Dialog()=>VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                    .Select(p=>p.Child).OfType<ContentDialog>().FirstOrDefault();
                await Wait(()=>Dialog()!=null&&matching==null&&FindControls<Button>(Dialog()!).Any(b=>b.Content as string=="同步放大"));
                var modal=Dialog()!;
                Button BtnAt(string title)=>FindControls<Button>(modal).First(b=>b.Content as string==title);
                var zoomControl=BtnAt("同步放大");
                void Inputs()
                {
                    Hit(modal,zoomControl,zoomControl.Content.ToString()!);
                    foreach(string label in new[]{"重新检查","关闭"})Hit(modal,BtnAt(label),label);
                    foreach(var img in FindControls<Image>(modal).Where(i=>i.Source!=null&&i.ActualWidth>80))
                        Hit(modal,img,"comparison image");
                }
                Inputs();
                Invoke(BtnAt("同步放大"));await Task.Delay(320);
                await Resize(432,555);Inputs();
                Invoke(BtnAt("关闭"));
                await task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(250);
                Check(!dialogOpen&&!busy,"comparison closed");
                await Resize(1170,780);
            }
            await Task.Delay(580);
            var owner=library.People.Single();
            Hit(root,roleCards[owner.Folder].Portrait,"portrait");
            EnterPerson(owner);
            await Task.Delay(750);
            Hit(root,search!,"search");
            Hit(root,navBack!,"role back");
            var view=(GridView)body.Children[0];
            var item=(FrameworkElement)view.Items[0];
            Hit(root,item,"artwork card");
            foreach(var (width,height) in new[]{(425,495),(748,630),(1120,745)})
            {
                await Resize(width,height);
                Check(view==body.Children[0]&&ReferenceEquals(view.Items[0],item),"resize preserves gallery");
                var bounds=RelativeRect(item,body);
                Program.Trace($"FIT first cell {bounds} slots {((ItemsWrapGrid)view.ItemsPanelRoot).MaximumRowsOrColumns}");
                Check(bounds.Width>175&&bounds.Right<=body.ActualWidth+2,"card fits viewport");
            }
            await Compare();
            Inspect(owner.Files.First(f=>f.Area==Area.Art));
            await Wait(()=>fullPhoto?.Source!=null);
            Hit(root,stage!,"picture viewport");Hit(root,infoButton!,"picture info");
            Hit(root,navBack!,"photo back");
            Invoke(infoButton!);await Wait(()=>inlineFields!=null);
            var text=(TextBox)inlineFields!.Initial;
            text.Text="draft";
            await Resize(424,540);Hit(root,text,"editing in narrow drawer");
            await Resize(1060,760);Hit(root,text,"editing in wide drawer");
            Check(HasDraft&&text==inlineFields.Initial&&text.Text=="draft","resize retains draft");
            text.Text=previewFiles[slide].Info.Name;DrawInspector();CloseViewer();
            await Task.Delay(410);
            Hit(root,search!,"return to pictures");
            Inspect(owner.Files.First(m=>HasLayers(m)));
            await Wait(()=>fullPhoto?.Source!=null);
            Hit(root,layerButton!,"artwork PSD layer button");
            ToggleLayers();await Wait(()=>currentLayers?.Thumbnails.Count==4);
            var state=currentLayers!;
            Check(state.Doc.Items.Single(l=>l.IsGroup).Children.Any(l=>l.Clipped),"clipping mask in nested group");
            var names=FindControls<TextBlock>(inspector!).ToList();
            Check(names.Any(t=>t.Text=="剪辑蒙版")&&names.Any(t=>t.Text=="组")&&
                Center(names.First(t=>t.Text=="剪辑层")).X>Center(names.First(t=>t.Text=="前景")).X,
                "nested group, clipping label, indentation and thumbnails");
            ToggleInspector();await Task.Delay(315);
            Hit(root,(TextBox)inlineFields!.Initial,"PSD information drawer");
            ToggleLayers();await Task.Delay(325);
            Check(currentLayers==state&&layersOpen&&!infoOpen,"switch back to existing layers");
            Invoke(navBack!);await Task.Delay(430);
            Navigate(PageKind.Providers);EnterProvider("画室");await Task.Delay(450);
            Hit(root,navBack!,"provider back");
            var providerTitle=FindControls<TextBlock>(header).First(t=>t.Text=="画室");
            Check(Center(navBack!).X<Center(providerTitle).X&&Math.Abs(Center(navBack!).Y-Center(providerTitle).Y)<5,
                "back directly left of provider title");
            await Resize(400,485);
            Hit(root,navBack!,"provider back on narrow display");
            Hit(root,providerTitle,"narrow heading");
            var templateList=(ListView)body.Children[0];
            var overflow=FindControls<Button>(templateList).First(b=>AutomationProperties.GetName(b)=="文件选项");
            Hit(root,overflow,"compact template commands");
            selecting=true;ShowResults();await Task.Delay(280);
            var multi=(ListView)body.Children[0];
            multi.SelectedItems.Add(multi.Items[0]);
            await Resize(1190,775);
            Check(multi.SelectedItems.Count==1&&selected.Count==1&&body.Children[0]==multi,"selection survives resize");
            ClearSelection();ShowResults();
            Inspect(library.Templates.First());
            await Wait(()=>fullPhoto?.Source!=null);
            Hit(root,layerButton!,"template layer button");
            ToggleLayers();await Wait(()=>currentLayers!=null);
            Hit(root,stage!,"template viewport");
            var eye=FindControls<Button>(inspector!).First(b=>AutomationProperties.GetName(b).StartsWith("显示或隐藏 "));
            Hit(root,eye,"layer visibility");Invoke(eye);
            await Wait(()=>customPreview!=null);
            Check(currentLayers!.Modified,"working layer preview");
            CloseViewer();await Task.Delay(360);
            Check(missed==0,"all image hit targets reachable");
            Program.Trace("PASS all image input checks");
        }
        catch(Exception ex){Program.Trace("FAIL "+ex);}
        finally
        {
            if(!closed)
            {
                if(dialogOpen||busy||HasDraft)Application.Current.Exit();
                else Close();
            }
        }
    }
}
#endif
