using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace OCStudio.Core;

// The FFmpeg front end owns global state. Run exactly one invocation per child,
// before starting XAML, acquiring the instance lease or opening a library.
internal static class VideoCodec
{
    const string Switch="--oc-media-worker";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ConvertMedia(int argc,IntPtr argv);

    internal static bool TryRunWorker(string[] args,out int status)
    {
        status=1;
        if(args.Length==0||args[0]!=Switch)return false;
        if(args.Length<3||args[^1]!="pipe:1"||!Console.IsOutputRedirected)return true;
        try
        {
            // IncludeAllContentForSelfExtract puts this assembly and its native
            // dependency together. Never search the caller's working directory.
#pragma warning disable IL3000
            var folder=Path.GetDirectoryName(typeof(VideoCodec).Assembly.Location);
#pragma warning restore IL3000
            if(string.IsNullOrEmpty(folder))return true;
            var dll=NativeLibrary.Load(Path.Combine(folder,"OCStudio.Media.dll"),typeof(VideoCodec).Assembly,DllImportSearchPath.System32);
            var call=Marshal.GetDelegateForFunctionPointer<ConvertMedia>(NativeLibrary.GetExport(dll,"oc_convert"));
            args[0]="ffmpeg";
            var argv=Marshal.AllocHGlobal((args.Length+1)*IntPtr.Size);
            // The native front end may reorder pointers; the worker exits immediately afterwards.
            for(int i=0;i<args.Length;i++)Marshal.WriteIntPtr(argv,i*IntPtr.Size,Marshal.StringToCoTaskMemUTF8(args[i]));
            Marshal.WriteIntPtr(argv,args.Length*IntPtr.Size,IntPtr.Zero);
            status=call(args.Length,argv);
        }
        catch(Exception e){Console.Error.WriteLine(e.GetType().Name);}
        return true;
    }

    internal static ProcessStartInfo Worker(IEnumerable<string> args)
    {
        var exe=Environment.ProcessPath??throw new IOException("无法定位媒体组件。");
        var psi=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,
            WorkingDirectory=Environment.SystemDirectory,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
        {
#pragma warning disable IL3000
            psi.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
#pragma warning restore IL3000
        }
        psi.Environment.Remove("FFREPORT");
        psi.ArgumentList.Add(Switch);
        foreach(var arg in args)psi.ArgumentList.Add(arg);
        return psi;
    }

    public static byte[] Cover(Stream input,CancellationToken token)=>CoverCore(input,null,token);
    public static byte[] Cover(string path,CancellationToken token=default)=>CoverCore(null,path,token);
    static byte[] CoverCore(Stream? source,string? path,CancellationToken token)
    {
        using var output=new MemoryStream();
        Run(source,path,output,true,token).GetAwaiter().GetResult();
        if(output.Length<45||!output.GetBuffer().AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))
            throw new InvalidDataException("无法生成视频封面。");
        return output.ToArray();
    }

    public static async Task TranscodeAsync(string inputPath,string outputMp4Path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var output=new FileStream(outputMp4Path,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
        try
        {
            await using(output.ConfigureAwait(false))
            {
                await Run(null,inputPath,output,false,token).ConfigureAwait(false);
                if(output.Length<128)throw new InvalidDataException("视频预览为空。");
            }
        }
        catch{try{File.Delete(outputMp4Path);}catch(IOException){}throw;}
    }

    static async Task Run(Stream? source,string? path,Stream output,bool cover,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string[] options=["-hide_banner","-loglevel","error","-nostdin","-max_alloc","536870912",
            "-threads","4","-max_pixels","82000000","-protocol_whitelist",path==null?"pipe":"file",
            "-format_whitelist","mov,matroska,webm,avi,asf,flv,live_flv,mpeg,mpegts,mpegvideo,m4v,ogg,rm,rmvb,mxf,dv,h264,hevc,av1,ivf,vob,nut,3gp,3g2,mjpeg,vc1,amv,yuv4mpegpipe,smk,bink,flic,roq,wtv,gxf,avs,apng,gif",
            "-i",path==null?"pipe:0":Path.GetFullPath(path),"-map","0:V:0","-map_metadata","-1","-map_chapters","-1","-sn","-dn","-threads","2"];
        string[] encoding=cover?
            ["-an","-frames:v","1","-vf","scale=640:640:force_original_aspect_ratio=decrease,setsar=1","-c:v","png","-pix_fmt","rgb24","-f","image2pipe","pipe:1"]:
            ["-map","0:a:0?","-vf","scale=w='min(iw,1920)':h='min(ih,1080)':force_original_aspect_ratio=decrease:force_divisible_by=2,format=nv12",
             "-c:v","h264_mf","-b:v","4500k","-g","60","-c:a","aac","-ac","2","-ar","48000","-b:a","160k",
             "-movflags","frag_keyframe+empty_moov+default_base_moof","-f","mp4","pipe:1"];
        using var child=Process.Start(Worker(options.Concat(encoding)))??throw new IOException("无法启动视频解码器。");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(cover?TimeSpan.FromSeconds(25):TimeSpan.FromHours(6));
        void Abort(){try{child.Kill();}catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}}
        using var registration=stop.Token.Register(Abort);
        async Task Feed()
        {
            try
            {
                if(source==null)return;
                var buffer=new byte[65536];
                for(int left=32*1024*1024;left>0;)
                {
                    int n=await source.ReadAsync(buffer.AsMemory(0,Math.Min(left,buffer.Length)),stop.Token).ConfigureAwait(false);
                    if(n==0)break;
                    left-=n;
                    try{await child.StandardInput.BaseStream.WriteAsync(buffer.AsMemory(0,n),stop.Token).ConfigureAwait(false);}
                    catch(IOException){break;} // Decoder has the first frame.
                }
            }
            catch{Abort();throw;}
            finally{try{child.StandardInput.Close();}catch(IOException){}}
        }
        async Task Drain()
        {
            try{await child.StandardOutput.BaseStream.CopyToAsync(output,131072,stop.Token).ConfigureAwait(false);}
            catch{Abort();throw;}
        }
        try
        {
            await Task.WhenAll(Drain(),child.StandardError.BaseStream.CopyToAsync(Stream.Null),child.WaitForExitAsync(),Task.Run(Feed)).ConfigureAwait(false);
        }
        catch(Exception e)when(stop.IsCancellationRequested&&!token.IsCancellationRequested){throw new IOException("视频处理超时。",e);}
        token.ThrowIfCancellationRequested();
        if(stop.IsCancellationRequested)throw new IOException("视频处理超时。");
        if(child.ExitCode!=0)throw new InvalidDataException(cover?"无法提取视频封面。":"无法生成兼容预览，请导出原件后播放。");
    }
}
