using System.Diagnostics;
using OCStudio;
using OCStudio.Core;

static class InstanceChecks
{
    public static int Child(string token)
    {
        if(!Guid.TryParseExact(token,"N",out var id))throw new ArgumentException();
        string parent=Path.Join(Path.GetTempPath(),"OCStudio-tests-"+id.ToString("N"));
        SafeIO.CheckAncestors(parent);
        using var instance=new StudioInstance(SafeIO.Child(parent,"instance"));
        return instance.Primary?22:23;
    }

    public static void Run(string tmp,Action<bool,string> check)
    {
        var folder=SafeIO.Child(tmp,"instance",true);
        int Start()
        {
            var start=new ProcessStartInfo(Environment.ProcessPath!){CreateNoWindow=true,UseShellExecute=false};
            if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(InstanceChecks).Assembly.Location);
            start.ArgumentList.Add("--instance-fixture");
            start.ArgumentList.Add(Path.GetFileName(tmp)["OCStudio-tests-".Length..]);
            using var child=Process.Start(start)??throw new InvalidOperationException();
            if(!child.WaitForExit(30000)){child.Kill();child.WaitForExit();throw new TimeoutException();}
            return child.ExitCode;
        }

        using(var first=new StudioInstance(folder))
        using(var signal=new AutoResetEvent(false))
        {
            check(first.Primary&&Start()==23,"second process for this library yields during startup");
            first.Listen(()=>signal.Set());
            check(signal.WaitOne(5000),"activation before WinUI loads is delivered");
            check(Start()==23&&signal.WaitOne(5000),"repeat launch signals the active window");
            using var second=new StudioInstance(tmp);
            check(second.Primary,"separate directories have independent instance locks");
        }
        check(Start()==22&&!Directory.EnumerateFileSystemEntries(folder).Any(),"exiting releases instance lock without creating a sidecar");
        foreach(var kind in Enum.GetValues<AdaptiveLayout.Kind>())
        {
            foreach(double dpi in new[]{1,1.25,1.5,1.75,2,2.5,3})
            foreach(double scale in new[]{1,1.5,2.25})
            for(int w=300;w<=5000;w+=7)
            {
                var size=AdaptiveLayout.Grid(w,kind,dpi,scale);
                if(size.Columns<=0||size.Width*size.Columns>w-9.99||size.Width<248||size.Height<180||
                    kind==AdaptiveLayout.Kind.Sheets&&size.Columns!=1)
                    throw new InvalidOperationException($"Unexpected geometry {w} {kind} {dpi} {size}");
            }
            check(true,"adaptive columns fit available pixels: "+kind);
        }
        using var sample=new MemoryStream(LayerSamples.Document(1,true));
        Psd.Check(sample,true);sample.Position=0;
        var doc=Psd.ReadLayers(sample);
        var group=doc.Items.Single(i=>i.IsGroup);
        check(group.Children.Length==2&&group.Children[1].Clipped&&!group.Children[0].Clipped,"PSD preserves group and clipping order");
        using var canvas=new Psd.LayerCanvas(doc,88);
        check(doc.Items.All(item=>canvas.Render(sample,new HashSet<int>(),item.Id).Bgra.Any(x=>x!=0)),"group, base and clipped layer thumbnails");
    }
}
