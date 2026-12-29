#if STUDIO_PROBE
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
namespace OCStudio;

// Read-only interaction checks on a fixture library in the test build.
sealed partial class StudioWindow
{
    static void Check(bool ok,string label)
    {
        if(!ok)throw new InvalidOperationException(label);
        Program.Trace("PASS "+label);
    }
    static void Invoke(FrameworkElement target)
    {
        var peer=FrameworkElementAutomationPeer.CreatePeerForElement(target);
        if(peer?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider action)
            throw new InvalidOperationException("No Invoke pattern: "+target.GetType());
        action.Invoke();
    }
    Point Center(FrameworkElement e)=>e.TransformToVisual(root).TransformPoint(new Point(e.ActualWidth*.5,e.ActualHeight*.5));
    bool TitleHit(FrameworkElement element)
    {
        var point=Center(element);var scale=root.XamlRoot.RasterizationScale;
        var regions=InputNonClientPointerSource.GetForWindowId(AppWindow.Id).GetRegionRects(NonClientRegionKind.Passthrough);
        Program.Trace("title hit rects "+string.Join(" ",regions.Select(r=>$"{r.X},{r.Y},{r.Width}x{r.Height}")));
        double x=point.X*scale,y=point.Y*scale;
        return regions.Any(r=>x>=r.X&&x<r.X+r.Width&&y>=r.Y&&y<r.Y+r.Height);
    }
    async Task MotionPreview(string view)
    {
        if(view=="motion-list"){listMode=true;ShowResults();}
        await Task.Delay(1050);
        if(closed||library==null)return;
        var subject=library.People.Last();
        if(view is "motion-speed" or "motion-burst")
        {
            try
            {
                var button=FindControls<Button>(caption).First(b=>b.Name=="PART_PaneToggleButton");
                double fixedX=Center(button).X;
                for(int i=0;i<6;i++)
                {
                    if(i==3){listMode=true;ShowResults();await Task.Delay(300);}
                    Program.Trace($"motion navigate enabled={Animations}");
                    EnterPerson(subject);
                    await Task.Delay(view=="motion-speed"?630:65+i*20);
                    Back();
                    await Task.Delay(view=="motion-speed"?540:165);
                }
                await Task.Delay(710);
                Check(IsPeople&&pageHost.Children.Count==1&&stopFlight==null,"rapid navigation releases animation overlay");
                Check(backSlot.ActualWidth<1&&Math.Abs(fixedX-Center(button).X)<1,"fixed menu after animation reversals");
                Check(roleCards.Values.All(t=>t.Label.Opacity==1&&t.Portrait.Opacity==1),"avatar and label visible after all transitions");
                Program.Trace("PASS all transition interactions");
            }
            catch(Exception ex){Program.Trace("FAIL "+ex);}
            return;
        }
        Program.Trace($"motion navigate enabled={Animations}");
        EnterPerson(subject);
        await Task.Delay(1820);
        if(closed)return;
        Program.Trace($"motion stable button={backSlot.ActualWidth}");
        if(view=="motion-return")
        {
            Back();
            if(!Program.View.Contains("layout-motion-"))return;
            await Task.Delay(1850);
            try
            {
                Check(IsPeople&&pageHost.Children.Count==1&&stopFlight==null,"motion capture leaves only the current page");
                Check(filterBar.Opacity==1&&body.Children[0].Opacity==1&&header.Children[0].Opacity==1,
                    "header, filters and cards fully visible after return");
                Check(roleCards.Values.All(t=>t.Portrait.Opacity==1&&t.Label.Opacity==1)&&backSlot.ActualWidth<1,
                    "portrait, label and back slot restored");
                await CheckLayout("rest",0);
                Program.Trace("PASS all motion layout interactions");
            }
            catch(Exception ex){Program.Trace("FAIL "+ex);}
        }
    }

    async Task Exercise()
    {
        try
        {
            await Task.Delay(460);
            var toggle=FindControls<Button>(caption).First(b=>b.Name=="PART_PaneToggleButton");
            var origin=Center(toggle);
            Check(backSlot.ActualWidth<1&&navBack is {IsEnabled:false,IsTabStop:false},"no active hidden back hit target");
            var home=library!.People.First();
            Check(IsPeople&&!listMode&&home.Avatar!=null,"avatar visible and grid default");
            Check(body.Children[0] is GridView,"native grid");
            var grid=(GridView)body.Children[0];
            var row=(FrameworkElement)grid.ContainerFromIndex(0);
            Check(links.Keys.All(link=>link.InfoBadge==null)&&links.Values.Count(dest=>dest.page!=PageKind.Tag)==2,
                "sidebar has only roles and providers, no counts");
            var button=Descendant<Button>(row)!;
            Check(button.Content is PersonPicture,"homepage portrait is a button");
            Invoke(button);
            await Task.Delay(390);
            var left=Center(toggle);var right=Center(navBack!);
            Program.Trace($"title positions {origin.X}/{left.X}/{right.X} hit={TitleHit(toggle)}/{TitleHit(navBack!)} slot={backSlot.ActualWidth}");
            Check(Math.Abs(left.X-origin.X)<1&&right.X-left.X is >35 and <52&&Math.Abs(left.Y-right.Y)<1&&Math.Abs(backSlot.ActualWidth-44)<1,
                "fixed menu then full back button");
            Check(TitleHit(navBack!)&&TitleHit(toggle),"menu and back inside interactive title regions");
            Check(person==home&&area==Area.Art&&!dialogOpen,"enter role from grid portrait");
            Check(Descendant<SelectorBar>(header)!.Items.Any(i=>i.Text.StartsWith("版权文件"))==(home.RightsCount>0),"only show owned rights");
            var portrait=Descendant<PersonPicture>(header)!;
            DependencyObject? parent=portrait;
            while(parent!=null&&parent is not Button)parent=VisualTreeHelper.GetParent(parent);
            Check(parent is Button edit&&AutomationProperties.GetName(edit).Contains("更换"),"edit portrait inside profile");
            search!.Text=home.Avatar!.NameOnDisk;
            await Task.Delay(550);
            Check(((GridView)body.Children[0]).Items.Count==1,"filter by exact filename");
            search.Text="";
            await Task.Delay(550);
            Check(((GridView)body.Children[0]).Items.Count==home.Files.Count(f=>f.Area==Area.Art),"reset search shows all");
            var tabs=Descendant<SelectorBar>(header)!;
            tabs.SelectedItem=tabs.Items[1];
            await Task.Delay(230);
            Check(area==Area.Views&&VisibleFiles().All(f=>f.IsView)&&VisibleFiles().Count==1,"native dual view tab");
            var sheets=(GridView)body.Children[0];
            Invoke((FrameworkElement)sheets.ContainerFromIndex(0));
            await Task.Delay(330);
            Check(viewer!=null&&previewFiles.Count==1,"open image viewer");
            Invoke(navBack!);await Task.Delay(220);
            Check(viewer==null&&person==home,"title back dismisses viewer");
            Invoke(navBack!);await Task.Delay(300);
            Check(Math.Abs(Center(toggle).X-origin.X)<1&&backSlot.ActualWidth<1,"menu anchor survives back exit");
            Check(IsPeople&&viewer==null,"back from viewer and profile");
            SwitchLayout(true);await Task.Delay(240);
            var people=(ListView)body.Children[0];
            int last=library.People.FindIndex(p=>p.RightsCount==0);
            var personRow=(FrameworkElement)people.ContainerFromIndex(last);
            Invoke(Descendant<Button>(personRow)!);await Task.Delay(310);
            Check(person==library.People[last]&&!dialogOpen,"enter role from list portrait");
            Check(!Descendant<SelectorBar>(header)!.Items.Any(i=>i.Text.StartsWith("版权文件")),"hide empty rights");
            var album=(GridView)body.Children[0];
            int total=person!.Files.Count(m=>m.Area==Area.Art);
            Check(total>12&&album.Items.Count==total,$"one grid of {total} files");
            ScrollToLast();await Task.Delay(710);
            var finalCard=(FrameworkElement)album.ContainerFromIndex(total-1);
            Program.Trace($"Scroll end {scroller?.VerticalOffset} / {scroller?.ScrollableHeight}, last card loaded {finalCard?.IsLoaded}");
            Check(finalCard is {IsLoaded:true}&&scroller?.VerticalOffset>0&&Math.Abs(scroller.ScrollableHeight-scroller.VerticalOffset)<5,
                "scroll to final artwork");
            int realized=album.Items.Cast<Grid>().Count(slot=>slot.Children.Count>0);
            Check(realized>0&&realized<total/2,$"virtualized grid, {realized}/{total} realized");
            Check(Descendant<Image>(finalCard!)?.Source!=null,"last image displays a decoded preview");
            double end=scroller!.VerticalOffset;
            Invoke(finalCard!);await Task.Delay(320);
            Check(viewer!=null&&slide==total-1&&previewFiles.Count==total,"open last image");
            Back();await Task.Delay(300);
            Check(Math.Abs(scroller!.VerticalOffset-end)<5,"return at same scroll position");
            ShowPage(preserveScroll:true);await Task.Delay(320);
            Program.Trace($"Redraw at {scroller?.VerticalOffset} / {scroller?.ScrollableHeight}");
            Check(Math.Abs(scroller!.VerticalOffset-end)<5,"keep position on redraw");
            var bigTabs=Descendant<SelectorBar>(header)!;
            bigTabs.SelectedItem=bigTabs.Items[1];await Task.Delay(190);
            Check(area==Area.Views&&scroller!.VerticalOffset==0,"independent position for dual view");
            bigTabs.SelectedItem=bigTabs.Items[0];await Task.Delay(340);
            Check(area==Area.Art&&Math.Abs(scroller!.VerticalOffset-end)<5,"restore last row after switching tabs");
            SwitchLayout(true);await Task.Delay(300);
            Check(((ListView)body.Children[0]).Items.Count==total,"all files in one list");
            Check(scroller!.VerticalOffset>0&&Math.Abs(scroller.ScrollableHeight-scroller.VerticalOffset)<10,"layout switch keeps position");
            SwitchLayout(false);
            Back();SwitchLayout(false);
            Navigate(PageKind.Providers);
            await Task.Delay(190);
            Check(body.Children[0] is ListView&&listMode,"native provider list");
            var sources=(ListView)body.Children[0];
            Invoke((FrameworkElement)sources.ContainerFromIndex(0));
            await Task.Delay(250);
            Check(provider!=null&&body.Children[0] is ListView&&listMode,"native template list");
            var box=search!;
            box.Text=library.Templates.First(m=>m.Source==provider).NameOnDisk;
            await Task.Delay(500);
            Check(ReferenceEquals(search,box)&&((ListView)body.Children[0]).Items.Count==1,"template search retains control");
            box.Text="";
            await Task.Delay(500);
            selecting=true;ShowResults();
            await Task.Delay(160);
            var pick=(ListView)body.Children[0];
            pick.SelectedItems.Add(pick.Items[0]);pick.SelectedItems.Add(pick.Items[1]);
            Check(selected.Count==2,"multiple selection");
            Back();
            Check(!selecting&&selected.Count==0,"cancel multiple selection");
            Back();
            Navigate(PageKind.People);EnterPerson(home);
            await Task.Delay(160);
            Check(!listMode&&VisibleFiles().Count>20,"independent artwork layout");
            var first=VisibleFiles().First();
            Inspect(first);Step(1);Step(1);Step(-1);
            await Task.Delay(1150);
            Check(slide==1&&fullPhoto?.Source!=null,"rapid navigation");
            Zoom(2);Check(zoom==2,"zoom");Zoom(0);Back();
            Navigate(PageKind.People);await Refresh();
            Check(!busy&&person==null&&viewer==null&&IsPeople,"refresh");
            await Task.Delay(380);
            EnterPerson(library.People.Last());await Task.Delay(55);Back();await Task.Delay(60);
            EnterPerson(library.People.First());await Task.Delay(55);Back();await Task.Delay(500);
            Check(IsPeople&&backSlot.ActualWidth<1&&!navBack!.IsEnabled&&Math.Abs(Center(toggle).X-origin.X)<1,"reverse navigation during animation");
            Check(pageHost.Children.Count==1&&roleCards.Values.All(v=>v.Portrait.IsLoaded&&v.Label.IsLoaded),"one active page with live role landmarks");
            Program.Trace("PASS all interactions");
        }
        catch(Exception ex){Program.Trace("FAIL "+ex);}
    }
}
#endif
