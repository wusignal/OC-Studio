using System.Diagnostics;
using System.Security.Cryptography;

namespace OCStudio.Core;

// Optional compatibility tool. Never look in the program directory, PATH, a
// document, or the imported database for an executable.
internal sealed record ExternalDecoder(string Path,string Digest)
{
    public static ExternalDecoder? Selected {get;set;}
    internal static readonly ExternalDecoder BuiltIn=new("","");

    static FileStream OpenExecutable(string path)
    {
        if(!System.IO.Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||
            !System.IO.Path.GetFileName(path).Equals("ffmpeg.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择本地的 ffmpeg.exe。");
        return SafeIO.Read(path);
    }

    public static ExternalDecoder Select(string path)
    {
        using var file=OpenExecutable(path);
        return new(path,Convert.ToHexString(SHA256.HashData(file)));
    }

    public FileStream Pin()
    {
        var file=OpenExecutable(Path);
        try
        {
            if(!Convert.ToHexString(SHA256.HashData(file)).Equals(Digest,StringComparison.Ordinal))
                throw new IOException("FFmpeg 已更改，请在设置里重新选择。");
            return file;
        }
        catch{file.Dispose();throw;}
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
        var psi=new ProcessStartInfo(Path)
        {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory,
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
        if(ReferenceEquals(this,BuiltIn))psi=VideoCodec.Worker(psi.ArgumentList);
        using var proc=Process.Start(psi)??throw new IOException("无法启动图片解码器。");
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
