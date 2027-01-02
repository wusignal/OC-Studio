#if STUDIO_PROBE
using System.Diagnostics;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
namespace OCStudio;

sealed partial class StudioWindow
{
    async Task CheckSimilar(string view)
    {
        try
        {
            await Task.Delay(500);
            var watch=Stopwatch.StartNew();
            if(view!="similar-qa")EnterPerson(library!.People.MaxBy(p=>p.ArtCount)!);
            if(view=="similar-qa")
            {
                var first=library!.People.First(p=>p.ArtCount>4);
                EnterPerson(first);await Task.Delay(360);
                Inspect(first.Files.First(m=>m.IsImage));ToggleInspector();await Task.Delay(300);
                ((TextBox)inlineFields!.Initial).Text="相似图检测中的草稿";
                Check(HasDraft,"fixture has an open draft before matching");
            }
            async Task<bool> PreviewsReady()
            {
                for(int attempt=0;attempt<150;attempt++)
                {
                    if(Controls<Image>().Count(image=>image.Source!=null&&image.IsHitTestVisible)>=2)return true;
                    await Task.Delay(40);
                }
                return false;
            }
            if(view=="similar-start")
            {
                Invoke(FindControls<Button>(root).First(b=>AutomationProperties.GetName(b).StartsWith("仅检查当前设定")));
                await Task.Delay(480);
                Check(dialogOpen&&matching!=null&&Controls<ProgressBar>().Length==1,"start interactive scan from the real home command");
                Invoke(Controls<Button>().First(b=>b.Content as string=="在后台继续"));
                await Task.Delay(460);
                Check(!dialogOpen&&matching!=null&&scanStatus is {IsLoaded:true},"continue in background");
                Invoke(scanStatus!);await Task.Delay(410);
                Check(dialogOpen&&matching!=null&&Controls<ProgressBar>().Length==1,"resume from status bar");
                for(int i=0;i<750&&matching!=null;i++)await Task.Delay(100);
                await Task.Delay(850);
                Check(await PreviewsReady(),"progress changes to two previews on completion");
                Check(Controls<TextBlock>().Any(t=>t.Text=="原文件内容相同"),"full file verification label");
            }
            else await ScanPictures();
            var result=similarities!;
            if(view!="similar-qa")EnterPerson(library!.People.MaxBy(p=>p.ArtCount)!);
            if(view=="similar-qa")
            {
                Check(HasDraft&&((TextBox)inlineFields!.Initial).Text=="相似图检测中的草稿"&&
                    photoOptions?.Flyout is MenuFlyout f&&f.Items.OfType<MenuFlyoutItem>().Any(item=>item.Text.Contains("对照相似")),
                    "background match updates current menu without losing the draft");
                DrawInspector();Back();Back();await Task.Delay(380);
                Check(!HasDraft&&!dialogOpen&&IsPeople,"return from unsaved test without editing the fixture");
            }
            Program.Trace("similar milliseconds "+watch.ElapsedMilliseconds);
            foreach(var pair in result.Pairs.Take(180))Program.Trace($"similar {pair.Score:F2} [{pair.Regions.Length}] tone={pair.ToneDirection} matte={pair.DifferentMatte} fine={pair.Detail?.Mask.Count(x=>x>0)??0} {OwnerTitle(pair.First)}/{pair.First.NameOnDisk}   {OwnerTitle(pair.Second)}/{pair.Second.NameOnDisk}");
            Check(result.Prints.Count+result.Skipped.Count==library!.All.Count(Comparable),"cover every supported artwork and template once");
            Check(result.Pairs.All(p=>p.First!=p.Second&&result.Marked.Contains(p.First)&&result.Marked.Contains(p.Second)),"every pair has both marks");
            var best=BestMatches(result.Pairs);
            Check(best.SelectMany(pair=>new[]{pair.First,pair.Second}).ToHashSet().SetEquals(result.Marked),"compact review covers all marks");
            Program.Trace($"similar best={best.Length} exact={result.Pairs.Count(p=>p.SameContent)} quiet={result.Pairs.Count(p=>!p.HasLocations&&!p.SameContent&&!p.DifferentMatte&&p.ToneDirection==0)}");
            T[] Controls<T>() where T:FrameworkElement=>VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                .SelectMany(p=>FindControls<T>(p.Child)).ToArray();
            if(view=="similar-cards")
            {
                var m=result.Marked.FirstOrDefault(m=>m.Owner!=null);
                if(m?.Owner is Person role)
                {
                    EnterPerson(role);await Task.Delay(420);
                    if(body.Children.FirstOrDefault() is GridView grid)
                        grid.ScrollIntoView(grid.Items[VisibleFiles().IndexOf(m)]);
                }
            }
            else if(view is "similar-zoom" or "similar-fine" or "similar-first" or "similar-local" or "similar-last" or "similar-qa")
            {
                _=ShowSimilar();
                await Task.Delay(510);
                Check(await PreviewsReady(),"comparison has two actual previews");
                if(view is "similar-zoom" or "similar-local" or "similar-last" or "similar-fine")
                {
                    var picker=Controls<ComboBox>().First();
                    picker.SelectedIndex=view=="similar-fine"?picker.Items.IndexOf("细线或纹理"):picker.Items.Count-1;
                    await Task.Delay(380);
                    Check(await PreviewsReady(),"selected comparison fully loaded");
                    if(view=="similar-last")
                    {
                        Invoke(Controls<Button>().First(b=>AutomationProperties.GetName(b)=="上一对"));
                        await Task.Delay(400);
                    }
                    var toggle=Controls<CheckBox>().First();
                    var peer=FrameworkElementAutomationPeer.CreatePeerForElement(toggle);
                    (peer?.GetPattern(PatternInterface.Toggle) as IToggleProvider)?.Toggle();
                    await Task.Delay(280);
                    Check(toggle.IsChecked==true,"local differences selected");
                    if(view=="similar-zoom")
                    {
                        Check(Controls<TextBlock>().Any(t=>t.Text=="右图局部略暗"),"detect subtle local darkening on a small region");
                        Invoke(Controls<Button>().First(b=>b.Content as string=="同步放大"));await Task.Delay(380);
                        var stages=Controls<Grid>().Where(grid=>grid.RenderTransform is CompositeTransform {ScaleX:>2.99}).ToArray();
                        Check(stages.Length==2,"zoom both panels in lockstep");
                        var t0=(CompositeTransform)stages[0].RenderTransform;
                        var t1=(CompositeTransform)stages[1].RenderTransform;
                        Check(t0.TranslateX< -100&&t0.TranslateY< -15&&Math.Abs(t0.TranslateX-t1.TranslateX)<3&&
                            Math.Abs(t0.TranslateY-t1.TranslateY)<3,"center the tiny patch in matching coordinates");
                        Program.Trace("zoomed both panels");
                        await Task.Delay(1700);
                        Invoke(Controls<Button>().First(b=>b.Content as string=="还原预览"));await Task.Delay(300);
                        Check(t0.ScaleX==1&&t1.ScaleX==1&&t0.TranslateX==0&&t1.TranslateY==0,"restore both panes");
                        Invoke(Controls<Button>().First(b=>b.Content as string=="同步放大"));await Task.Delay(100);
                        Invoke(Controls<Button>().First(b=>AutomationProperties.GetName(b)=="下一对"));await Task.Delay(420);
                        Check(Controls<Button>().Any(b=>b.Content as string=="同步放大")&&
                            Controls<TextBlock>().Any(t=>t.Text=="右图局部略亮"),"new pair resets zoom and reverses brightness direction");
                    }
                    if(view=="similar-fine")
                    {
                        Check(Controls<TextBlock>().Any(t=>t.Text=="检测到细线或纹理差异"&&AutomationProperties.GetName(t)==t.Text),
                            "screen-reader label matches the texture result");
                        Check(Controls<Image>().Count(i=>!i.IsHitTestVisible&&i.Visibility==Visibility.Visible&&i.Source!=null)>=2,
                            "registered overlays on both previews");
                    }
                }
                if(view!="similar-qa")EnterPerson(library!.People.MaxBy(p=>p.ArtCount)!);
            if(view=="similar-qa")
                {
                    Check(result.Marked.Count==10&&result.Skipped.Count==1&&result.Skipped[0].NameOnDisk=="broken.png"&&
                        result.Marked.All(m=>m.NameOnDisk!="different.png"),"ten re-encoded variants across two owners and a template");
                    var before=Controls<TextBlock>().Select(t=>t.Text).ToArray();
                    Invoke(Controls<Button>().First(b=>AutomationProperties.GetName(b)=="下一对"));await Task.Delay(410);
                    Check(!before.SequenceEqual(Controls<TextBlock>().Select(t=>t.Text)),"next pair replaces the preview");
                    Invoke(Controls<Button>().First(b=>b.Content as string=="重新检查"));
                    await Task.Delay(850);
                    Check(dialogOpen&&matching==null&&similarities!=result&&Controls<Image>().Count(image=>image.Source!=null)>=2,"re-scan dialog without reparenting controls");
                    Invoke(Controls<Button>().First(b=>b.Content as string=="关闭"));
                    await Task.Delay(480);
                    Check(!dialogOpen&&IsPeople,"close review and keep home");
                    var current=similarities;
                    var scan=ScanPictures(true);matching!.Cancel();await scan;
                    Check(matching==null&&similarities==current,"cancel keeps previous results");
                    EnterPerson(library.People.First(p=>p.ArtCount>4));await Task.Delay(450);
                    var badge=FindControls<Button>(body).First(b=>AutomationProperties.GetName(b)=="对照相似图片");
                    Invoke(badge);await Task.Delay(510);
                    Check(dialogOpen&&Controls<TextBlock>().Any(t=>t.Text.StartsWith("与 ")),"click badge to focus a specific file");
                    Invoke(Controls<Button>().First(b=>b.Content as string=="关闭"));
                    await Task.Delay(440);
                }
            }
            Program.Trace("PASS all similarity interactions");
        }
        catch(Exception ex){Program.Trace("FAIL "+ex);}
    }
}
#endif
