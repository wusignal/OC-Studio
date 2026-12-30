#if STUDIO_PROBE
using System.Diagnostics;
namespace OCStudio;

// Read-only timing scenario. Run the same foreground-free window and library for each comparison.
sealed partial class StudioWindow
{
    int decodeStarts;
    readonly Stopwatch loadClock=Stopwatch.StartNew();
    async Task MeasureBrowsing()
    {
        try
        {
            Program.Trace($"PERF load {loadClock.ElapsedMilliseconds}ms");
            await Task.Delay(900);
            var target=library!.People.MaxBy(p=>p.Files.Count(m=>m.Area==Area.Art))!;
            using var process=Process.GetCurrentProcess();
            process.Refresh();
            long allocated=GC.GetTotalAllocatedBytes(true);
            double cpu=process.TotalProcessorTime.TotalMilliseconds;
            decodeStarts=0;
            var run=Stopwatch.StartNew();
            var time=Stopwatch.StartNew();
            EnterPerson(target);
            Program.Trace($"PERF build {time.ElapsedMilliseconds}ms");
            var waits=new List<long>();
            foreach(var fraction in new[]{0d,.4,.72,1d,.72,.4,0d,1d})
            {
                time.Restart();
                if(waits.Count!=0)scroller!.ChangeView(null,scroller.ScrollableHeight*fraction,null,true);
                int visible=0,ready=0;
                do
                {
                    await Task.Delay(32);
                    if(scroller==null||body.Children.FirstOrDefault() is not GridView view)continue;
                    if(Math.Abs(scroller.ScrollableHeight*fraction-scroller.VerticalOffset)>5)continue;
                    visible=ready=0;
                    foreach(var child in view.Items.Cast<FrameworkElement>())
                    {
                        if(!child.IsLoaded)continue;
                        var y=child.TransformToVisual(scroller).TransformPoint(new Point()).Y;
                        if(y>=scroller.ActualHeight-6||y+child.ActualHeight<6)continue;
                        visible++;
                        if(Descendant<Image>(child)?.Source!=null)ready++;
                    }
                }while((visible==0||visible!=ready)&&time.ElapsedMilliseconds<6500);
                waits.Add(time.ElapsedMilliseconds);
                Program.Trace($"PERF frame {waits.Count} wait={time.ElapsedMilliseconds} visible={visible} loaded={ready} started={decodeStarts}");
                await Task.Delay(140);
            }
            process.Refresh();
            Program.Trace($"PERF browse wall_ms={run.ElapsedMilliseconds} waits_ms={waits.Sum()} cpu_ms={process.TotalProcessorTime.TotalMilliseconds-cpu:F0} starts={decodeStarts} allocated_MiB={(GC.GetTotalAllocatedBytes(true)-allocated)/1048576} private_MiB={process.PrivateMemorySize64/1048576}");
            Back();await Task.Delay(300);
            EnterPerson(target);
            await Task.Delay(260);
            time.Restart();
            allocated=GC.GetTotalAllocatedBytes(true);
            for(int n=0;n<12;n++)
            {
                query=n%3==0?"0001":n%3==1?"000":"";
                ShowResults();body.UpdateLayout();
            }
            Program.Trace($"PERF filter_ms={time.ElapsedMilliseconds} allocated_MiB={(GC.GetTotalAllocatedBytes(true)-allocated)/1048576}");
            await Task.Delay(550);
            var first=VisibleFiles().First();
            Inspect(first);
            await Task.Delay(250);
            time.Restart();
            for(int n=0;n<12;n++){Step(1);await Task.Delay(28);}
            for(int n=0;n<150&&fullPhoto?.Source==null;n++)await Task.Delay(32);
            Program.Trace($"PERF step_ms={time.ElapsedMilliseconds} displayed={fullPhoto?.Source!=null}");
            Back();Back();await Task.Delay(400);
            Program.Trace("PASS performance complete");
        }
        catch(Exception ex){Program.Trace("FAIL "+ex);}
    }
}
#endif
