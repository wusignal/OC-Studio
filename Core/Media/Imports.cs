using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace OCStudio.Core;

internal sealed class ImportException(int count,string message, Exception inner) :
    IOException($"已写入 {count} 项 · {message}",inner)
{
    public int Saved=>count;
}

// One converter per import batch. The child gets only pipes, never the user's path.
internal sealed class Converter : IDisposable
{
    const string Expected="3AB4A9C404504EBFF6662D6A48661DB952F88EE7FB7D5949A711CAD7A763B2CF";
    readonly string folder=Path.Combine(Path.GetTempPath(),"OCStudio-"+Guid.NewGuid().ToString("N"));
    readonly string exe;
    FileStream? guard;

    public Converter()
    {
        exe=Path.Combine(folder,"ffmpeg.exe");
        Directory.CreateDirectory(folder);
        try
        {
            using var input=Assembly.GetExecutingAssembly().GetManifestResourceStream("OCStudio.ffmpeg.zst")??throw new IOException("未找到内嵌转码程序。");
            using(var output=new FileStream(exe,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var z=new ZstdSharp.DecompressionStream(input))
            {
                var block=new byte[256*1024];
                int n;
                while((n=z.Read(block))!=0)
                {
                    if(output.Length+n>300*1024*1024)throw new InvalidDataException("转码程序大小异常。");
                    output.Write(block,0,n);
                }
            }
            guard=SafeIO.Read(exe);
            if(!Convert.ToHexString(SHA256.HashData(guard)).Equals(Expected,StringComparison.Ordinal))
                throw new InvalidDataException("内嵌 FFmpeg 校验失败。");
        }
        catch{ Dispose();throw; }
    }

    public void Dispose()
    {
        guard?.Dispose();
        try {File.Delete(exe);Directory.Delete(folder);}catch(IOException){}catch(UnauthorizedAccessException){}
    }

    static async Task Pump(Stream from,Stream to,bool intoDecoder,CancellationToken stop)
    {
        var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(64*1024);
        long expected=intoDecoder?from.Length:0,received=0;
        try
        {
            while(true)
            {
                // A faulty source must never be confused with the decoder
                // intentionally closing its input after the first frame.
                int n=await from.ReadAsync(buffer.AsMemory(),stop).ConfigureAwait(false);
                if(n==0)break;
                received+=n;
                try{await to.WriteAsync(buffer.AsMemory(0,n),stop).ConfigureAwait(false);}
                catch(IOException e)when(intoDecoder&&(e.HResult&65535) is 109 or 232 or 233){return;}
            }
            if(intoDecoder&&received!=expected)throw new EndOfStreamException("图片读取不完整。");
        }
        finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,true);}
    }

    public void ToPng(Stream input,Stream output,TimeSpan? timeout=null)
    {
        if(input.Length is 0 or >536_870_912) throw new IOException("图片为空或超过 512 MiB。");
        Span<byte> magic=stackalloc byte[4];input.ReadExactly(magic);
        if(magic.SequenceEqual("8BPS"u8))throw new InvalidDataException("请使用 PSD 扩展名导入 Photoshop 原件。");
        input.Position=0;
        var psi=new ProcessStartInfo(exe)
        {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=folder,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        psi.Environment.Remove("FFREPORT");
        psi.Environment["PATH"]=Environment.SystemDirectory;
        psi.Environment.Remove("AV_LOG_FORCE_COLOR");
        string[] options=["-hide_banner","-v","error","-nostdin","-xerror","-max_alloc","536870912",
            "-threads","2","-max_pixels","82000000","-protocol_whitelist","pipe",
            "-format_whitelist","png_pipe,jpeg_pipe,webp_pipe,webp_anim,bmp_pipe,gif,tiff_pipe,ico,apng,exr_pipe,dds_pipe,ppm_pipe,pam_pipe,pgm_pipe,pbm_pipe,jpegls_pipe,jpegxl_pipe,j2k_pipe,qoi_pipe,hdr_pipe,avif,image2pipe,mov",
            "-i","pipe:0","-map","0:v:0","-map_metadata","-1","-frames:v","1","-an","-sn","-dn",
            "-threads","2","-c:v","png","-pix_fmt","rgba","-compression_level","5","-f","image2pipe","pipe:1"];
        // Some image demuxers need to know the full frame size on a non-seekable pipe.
        // Select them by signature, leaving extension mismatches to FFmpeg's normal probe.
        string? demux=magic switch{
            // Embedded thumbnails can confuse format probing on a pipe.
            [0xFF,0xD8,0xFF,..]=>"jpeg_pipe",
            [0x49,0x49,42,0] or [0x4D,0x4D,0,42]=>"tiff_pipe",
            [0x76,0x2F,0x31,1]=>"exr_pipe",
            [0x50,0x37,0x0A or 0x0D,..]=>"pam_pipe",
            [0x44,0x44,0x53,0x20]=>"dds_pipe",
            [0xFF,0x0A,..]=>"jpegxl_pipe",
            _=>null
        };
        if(magic is [0,0,0,12]&&input.Length>=12)
        {
            Span<byte> header=stackalloc byte[12];input.ReadExactly(header);input.Position=0;
            if(header is [0,0,0,12,0x4A,0x58,0x4C,0x20,13,10,0x87,10])demux="jpegxl_pipe";
        }
        foreach(var arg in options)
        {
            if(arg=="-i"&&demux!=null)
            {
                psi.ArgumentList.Add("-f");psi.ArgumentList.Add(demux);
                psi.ArgumentList.Add("-frame_size");psi.ArgumentList.Add(input.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            psi.ArgumentList.Add(arg);
        }
        using var proc=Process.Start(psi)??throw new IOException("无法启动内嵌 FFmpeg。");
        using var deadline=new CancellationTokenSource(timeout??TimeSpan.FromSeconds(90));
        void Abort()
        {
            try{proc.Kill();}
            catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
        }
        using var registration=deadline.Token.Register(Abort);
        var write=Task.Run(async ()=>{
            try{await Pump(input,proc.StandardInput.BaseStream,true,deadline.Token).ConfigureAwait(false);}
            catch{Abort();throw;}
            finally{try{proc.StandardInput.Close();}catch(IOException){}}
        });
        var read=Task.Run(async ()=> {
            try{await Pump(proc.StandardOutput.BaseStream,output,false,deadline.Token).ConfigureAwait(false);}
            catch{Abort();throw;}
        });
        var log=proc.StandardError.BaseStream.CopyToAsync(Stream.Null,deadline.Token);
        try{Task.WhenAll(write,read,log,proc.WaitForExitAsync()).GetAwaiter().GetResult();}
        catch(Exception e)when(deadline.IsCancellationRequested&&e is OperationCanceledException or IOException)
        {throw new IOException("图片转码超时。",e);}
        if(deadline.IsCancellationRequested)throw new IOException("图片转码超时。");
        if(proc.ExitCode!=0||output.Length is <45 or >402_653_184)
            throw new InvalidDataException("FFmpeg 无法解码此图片，原文件已保留。");
        output.Position=0;
        Span<byte> bytes=stackalloc byte[12];
        output.ReadExactly(bytes[..8]);
        if(!bytes[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))throw new InvalidDataException("转码结果不是 PNG。");
        output.Position=output.Length-12;
        output.ReadExactly(bytes);
        if(!bytes.SequenceEqual(new byte[]{0,0,0,0,73,69,78,68,174,66,96,130}))throw new InvalidDataException("PNG 数据不完整。");
    }
}

internal sealed partial class Archive
{
    public void Import(Person person,Area area,IReadOnlyList<string> files,PictureInfo details,Action<int>? progress=null,bool useFileName=true)
    {
        if(!People.Contains(person)||area is not (Area.Art or Area.Views or Area.Rights)||files.Count is 0 or >500)
            throw new ArgumentException("请选择同一个角色的 1 至 500 个文件。");
        Volume.Check(Root);
        if(Database!=null){ImportData(Database,person,area,files,details,progress,useFileName);return;}
        person.Id.Check(person.Folder);
        using var hold=new LibraryLock(person.Id);
        bool rights=area==Area.Rights;
        if(!rights)
        {
            details.Validate();
            person.Config.Check();
        }
        string section=Rules.Collection;
        var views=(person.Profile.Views??[]).ToList();
        if(area==Area.Views)person.Info.Check();
        var dest=rights?SafeIO.Child(SafeIO.Child(Root,Rules.Rights,true),person.FolderName,true)
            :SafeIO.Child(person.Folder,section,true);
        var id=Location.Read(dest);
        var index=person.Draft();
        var existing=index.Keys.Where(s=>s.StartsWith(section+"/",StringComparison.OrdinalIgnoreCase)).ToArray();
        long next=Directory.EnumerateFiles(dest).Concat(existing)
            .Select(s=>long.TryParse(Path.GetFileNameWithoutExtension(s),out var n)?Math.Max(0,n):0).DefaultIfEmpty(0).Max();
        Converter? converter=null;
        int done=0;
        try
        {
            foreach(var file in files)
            {
                Volume.Check(Root);person.Id.Check(person.Folder);id.Check(dest);
                string ext=Path.GetExtension(file).ToLowerInvariant();
                using var input=SafeIO.Read(file);
                string target;
                string? key=null;
                bool gif=false;
                Profile? newProfile=null;
                List<Document.Change> changes=[];
                if(rights)
                {
                    if(!Rules.RightsFiles.Contains(ext))throw new InvalidDataException("仅接受受支持的图片或文档。");
                    target=SafeIO.Unique(dest,Path.GetFileName(file));
                }
                else
                {
                    person.Config.Check();
                    if(area==Area.Views)person.Info.Check();
                    if(ext==".psd")Psd.Check(input,true);
                    else if(!Rules.Imports.Contains(ext))throw new IOException("不支持此图片格式。");
                    else if(!(gif=GifData.Check(input,ext)))converter??=new Converter();
                    string name=checked(++next).ToString("D5")+(ext==".psd"?".PSD":gif?".GIF":".PNG");
                    target=Path.Combine(dest,name);
                    key=section+"/"+name;
                    var info=details with{Name=files.Count==1?details.Name.Trim():""};
                    if(!index.TryAdd(key,info.Merge(key)))throw new IOException("编号已被占用，请刷新。");
                    changes.Add(new(person.Config,person.BuildIndex(index)));
                    if(area==Area.Views)
                    {
                        views.Add(name);
                        newProfile=person.Profile with{Views=views.ToArray()};
                        changes.Add(new(person.Info,newProfile.Merge(person.Info.Data)));
                    }
                }
                SafeIO.Write(target,false,output=>{
                    if(rights||ext==".psd"||gif)SafeIO.Copy(input,output);
                    else{converter!.ToPng(input,output);DownloadZone.Write(output,DownloadZone.Read(input));}
                },()=>{
                    Volume.Check(Root);person.Id.Check(person.Folder);id.Check(dest);
                },changes.ToArray());
                done++;
                if(key!=null)person.Indexed(key,index[key],newProfile);
                progress?.Invoke(done);
            }
        }
        catch(Exception e){throw new ImportException(done,e.Message,e);}
        finally {converter?.Dispose();}
    }
}
