#if STUDIO_PROBE
namespace OCStudio;

sealed partial class StudioWindow
{
    // Run --preview-window --view gallery with OC_VIDEO_FIXTURE pointing to
    // synthetic H.264 MP4, WebM and FFV1 MKV clips (at least two seconds each).
    async Task ExerciseVideos(WorkflowFixture fixture,string inputs)
    {
        Check(storage!=null&&library?.Root==fixture.Folder&&library.People.Count==0,"isolated video test library");
        string[] samples=["direct.mp4","sample.webm","fallback.mkv"];
        var files=samples.Select(name=>Path.Join(inputs,name)).ToArray();
        Check(files.All(File.Exists),"video fixtures present");
        await RunJob("测试",()=>{
            Core.Archive Read()=>new(fixture.Folder,storage);
            Read().CreatePerson(new("示例"));
            var a=Read();
            a.Import(a.People.Single(),Area.Art,[fixture.Png,..files],new());
        },"");
        var owner=library!.People.Single();
        EnterPerson(owner);
        await Task.Delay(750);
        Check(VisibleFiles().Count==4,"mixed video and image gallery");
        foreach(var sample in samples)
        {
            var movie=owner.Files.Single(m=>m.Ext==Path.GetExtension(sample));
            Inspect(movie);
            var screen=stage!;
            Check(previewFiles.Count==4&&zoomTools?.Visibility==Visibility.Collapsed,"movie viewer hides zoom "+sample);
            bool Running()=>screen.Children.OfType<MediaPlayerElement>().Any(e=>e.Opacity==1&&
                e.MediaPlayer.PlaybackSession.NaturalVideoWidth>0&&e.MediaPlayer.PlaybackSession.Position.TotalMilliseconds>80);
            for(int i=0;i<600&&!Running()&&loadLabel?.Text.StartsWith("无法")!=true;i++)await Task.Delay(50);
            Program.Trace($"Video status {sample} {loadLabel?.Text}");
            Check(Running(),"playing "+sample);
            if(movie.Ext==".mp4")Check(loadLabel?.Text=="正在打开视频…","original MP4 without transcoding");
            if(movie.Ext==".mkv")Check(loadLabel?.Text=="正在打开临时预览…","unsupported FFV1 plays via temporary MP4");
            CloseViewer();
            await Task.Delay(350);
            Check(!screen.Children.OfType<MediaPlayerElement>().Any(),"player detached "+sample);
        }
        await Task.Run(()=>storage!.Verify());
        Program.Trace("PASS all video interactions");
    }
}
#endif
