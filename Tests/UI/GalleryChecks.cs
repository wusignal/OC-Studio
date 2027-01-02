#if STUDIO_PROBE
namespace OCStudio;

sealed partial class StudioWindow
{
    async Task ExerciseGallery()
    {
        var test=WorkflowFixture.Current!;
        if(test.Folder!=Program.Root||library?.Root!=test.Folder)return;
        try
        {
            if(Environment.GetEnvironmentVariable("OC_VIDEO_FIXTURE") is {Length:>0} folder)
            {
                await ExerciseVideos(test,folder);
                return;
            }
            async Task Wait(Func<bool> ready,string name)
            {
                for(int i=0;i<120&&!ready();i++)await Task.Delay(50);
                Check(ready(),name);await Task.Delay(220);
            }
            bool Playing(DependencyObject host)=>FindControls<Image>(host)
                .Any(i=>i.Source is BitmapImage {IsAnimatedBitmap:true,IsPlaying:true});
            async Task Respond(Task work,string button)
            {
                Button? Find()=>VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                    .SelectMany(p=>FindControls<Button>(p.Child)).FirstOrDefault(b=>b.Content as string==button);
                await Wait(()=>Find()!=null,"prompt "+button);
                Invoke(Find()!);await work.WaitAsync(TimeSpan.FromSeconds(8));await Task.Delay(310);
            }
            await Task.Delay(420);
            var path=Path.Combine(test.Folder,"演示.gif");
            File.WriteAllBytes(path,Convert.FromHexString("47494638396102000100800000000000FFFFFF21FF0B4E45545343415045322E30030100000021F904000F0000002C0000000002000100000202040A0021F904000F0000002C00000000020001000002024C0A003B"));
            await RunJob("测试",()=>{
                Core.Archive Read()=>new(test.Folder,storage);
                Read().CreatePerson(new("示例"));
                var a=Read();
                a.Import(a.People.Single(),Area.Art,[test.Png,path],new(Group:"春天"));
                a=Read();
                a.Import(a.People.Single(),Area.Art,[test.Psd],new());
                var p=Read().People.Single();p.SetAvatar(p.Files[1],new(.35,.5,1.5));
            },"");
            await Wait(()=>Playing(body),"animated home portrait");
            var owner=library!.People.Single();
            EnterPerson(owner);
            await Wait(()=>Playing(header)&&Playing(body),"animated portrait and artwork");
            Check(!InExplorer&&VisibleFiles().Count==3,"quick preview unchanged");
            SwitchBrowse(true);await Task.Delay(380);
            Check(InExplorer&&!listMode&&VisibleFiles().Count==1&&((GridView)body.Children[0]).Items.Count==2,
                "one folder and one ungrouped artwork");
            SwitchLayout(true);await Task.Delay(380);
            Check(InExplorer&&listMode&&body.Children[0] is ListView,"independent list mode");
            Invoke((FrameworkElement)((ListView)body.Children[0]).ContainerFromIndex(0));
            await Wait(()=>groupFilter=="春天"&&Playing(body),"open animated group in list");
            SwitchLayout(false);await Task.Delay(320);
            Check(InExplorer&&!listMode&&VisibleFiles().Count==2,"independent grid inside folder");
            Back();await Task.Delay(300);
            Check(groupFilter==null&&person==owner,"back to artwork root");
            SwitchBrowse(false);await Task.Delay(360);
            var gif=owner.Avatar!;
            Inspect(gif);
            await Wait(()=>playingGif is {IsAnimatedBitmap:true,IsPlaying:true},"animated large viewer");
            await Respond(RemoveFile(gif),"确定");
            Check(owner.ArtCount==3&&viewer!=null,"current portrait deletion blocked");
            CloseViewer();await Task.Delay(300);
            await Respond(RemoveFile(owner.Files[0]),"取消");
            Check(owner.ArtCount==3,"cancel does not delete");
            await Respond(RemoveFile(owner.Files[0]),"删除");
            await Wait(()=>Playing(header)&&Playing(body),"play after renumber");
            Check(person?.Avatar?.NameOnDisk=="00001.GIF"&&person.ArtCount==2&&person.Files[1].NameOnDisk=="00002.PSD","renumber in UI");
            await Task.Run(()=>storage!.Verify());
            Program.Trace("PASS all gallery interactions");
        }
        catch(Exception ex){Program.Trace("FAIL "+ex);}
        finally{if(!closed){if(busy||dialogOpen)Application.Current.Exit();else Close();}}
    }
}
#endif
