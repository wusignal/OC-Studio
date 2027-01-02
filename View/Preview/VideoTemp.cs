namespace OCStudio;

// Used only when a decoder needs a seekable file on disk. A live lease protects
// this directory from cleanup by a second instance or a subsequent launch.
internal sealed class VideoTemp : IDisposable
{
    const string Prefix="OCStudio.Video.",Marker=".ocstudio-preview-v1.lease";
    readonly FileStream lease;
    readonly string folder;
    readonly Location identity;
    bool disposed;
    public string SourcePath {get;}
    public string PreviewPath {get;}

    VideoTemp(string directory,FileMode mode,string extension)
    {
        folder=directory;
        SafeIO.CheckAncestors(folder);
        identity=Location.Read(folder);
        SourcePath=Path.Join(folder,"source"+extension);
        PreviewPath=Path.Join(folder,"preview.mp4");
        lease=new FileStream(Path.Join(folder,Marker),mode,FileAccess.ReadWrite,FileShare.None);
    }

    public static Task<VideoTemp> CreateAsync(Media item,CancellationToken stop)=>Task.Run(()=>{
        stop.ThrowIfCancellationRequested();
        if(!item.IsVideo)throw new InvalidDataException("请选择视频稿件。");
        var folder=Directory.CreateDirectory(Path.Join(Path.GetTempPath(),Prefix+Guid.NewGuid().ToString("N"))).FullName;
        var temp=new VideoTemp(folder,FileMode.CreateNew,item.Ext);
        try
        {
            using var input=new StudioWindow.VideoStream(item,stop);
            using var output=new FileStream(temp.SourcePath,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan);
            var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(256*1024);
            try
            {
                while(true)
                {
                    stop.ThrowIfCancellationRequested();
                    int n=input.Read(buffer);
                    if(n==0)break;
                    output.Write(buffer,0,n);
                }
                if(output.Position!=item.Size)throw new IOException("视频原件读取不完整。");
                return temp;
            }
            finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,true);}
        }
        catch{temp.Dispose();throw;}
    },stop);

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        try
        {
            using(lease)
            {
                identity.Check(folder);
                foreach(var file in Directory.EnumerateFiles(folder,"source.*"))
                    if(VideoFormats.IsVideo(file)&&Path.GetFileNameWithoutExtension(file)=="source")File.Delete(file);
                File.Delete(PreviewPath);
            }
            identity.Check(folder);
            File.Delete(Path.Join(folder,Marker));
            Directory.Delete(folder,false);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            // Media Foundation can retain the preview briefly; retry at next startup.
            Program.Trace("Video cleanup: "+ex.Message);
        }
    }

    public static void CleanupAbandoned()
    {
        try
        {
            foreach(var path in Directory.EnumerateDirectories(Path.GetTempPath(),Prefix+"*"))
            {
                if(!Guid.TryParseExact(Path.GetFileName(path).AsSpan(Prefix.Length),"N",out _))continue;
                try{using var stale=new VideoTemp(path,FileMode.Open,"");}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Program.Trace("Video cleanup: "+ex.Message);}
    }
}
