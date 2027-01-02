using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Windows.Graphics.Imaging;

namespace OCStudio.Core;

/// <summary>Normalizes still images to a first-frame, straight-alpha PNG. Caller owns both streams.</summary>
internal sealed class Converter:IDisposable
{
    const int MaxInput=512*1024*1024;
    const int MaxPixels=82_000_000;
    readonly ExternalDecoder? fallback=ExternalDecoder.Selected;
    FileStream? pinned;

    public void Dispose()=>pinned?.Dispose();

    public void ToPng(Stream input,Stream output,TimeSpan? timeout=null)
    {
        if(input.Length is <4 or >MaxInput)throw new InvalidDataException("图片为空或超过 512 MiB。");
        input.Position=0;
        Span<byte> magic=stackalloc byte[4];
        input.ReadExactly(magic);
        if(magic.SequenceEqual("8BPS"u8))throw new InvalidDataException("请使用 PSD 扩展名导入 Photoshop 原件。");
        input.Position=0;
        using var deadline=new CancellationTokenSource(timeout??TimeSpan.FromSeconds(90));
        try
        {
            // No WinUI dispatcher or SQLite handle is used by the async decoder.
            Normalize(input,output,deadline.Token).GetAwaiter().GetResult();
        }
        catch(OperationCanceledException e){throw new IOException("图片转码超时。",e);}
        catch(Exception ex) when(ex is COMException or ArgumentException or NotSupportedException)
        {
            pinned??=fallback?.Pin();
            input.Position=0;output.SetLength(0);output.Position=0;
            (fallback??ExternalDecoder.BuiltIn).ToPng(input,output,timeout);
        }
        if(output.Length is <45 or >402_653_184)throw new InvalidDataException("PNG 输出大小超出限制。");
        output.Position=0;
    }

    // Runtime stream adapters own the stream they wrap. Keep the caller's handles
    // open for source-zone propagation and for the final SQLite transaction.
    sealed class Borrowed(Stream stream):Stream
    {
        public override bool CanRead=>stream.CanRead;
        public override bool CanWrite=>stream.CanWrite;
        public override bool CanSeek=>stream.CanSeek;
        public override long Length=>stream.Length;
        public override long Position{get=>stream.Position;set=>stream.Position=value;}
        public override int Read(byte[] b,int i,int n)=>stream.Read(b,i,n);
        public override void Write(byte[] b,int i,int n)=>stream.Write(b,i,n);
        public override long Seek(long offset,SeekOrigin origin)=>stream.Seek(offset,origin);
        public override void SetLength(long size)=>stream.SetLength(size);
        public override void Flush()=>stream.Flush();
    }

    static void CheckSize(uint w,uint h)
    {
        if(w is 0 or >32000||h is 0 or >32000||(long)w*h>MaxPixels)
            throw new InvalidDataException("图片尺寸过大，请先缩小。");
    }

    static async Task Normalize(Stream source,Stream output,CancellationToken token)
    {
        byte[]? copy=null;
        byte[]? pixels=null;
        try
        {
            // Avoid a second full-size copy for the ordinary file import path.
            if(source is not FileStream)
            {
                copy=GC.AllocateUninitializedArray<byte>((int)source.Length);
                await source.ReadExactlyAsync(copy.AsMemory(),token).ConfigureAwait(false);
                source=new MemoryStream(copy,false);
            }
            uint width,height;
            int a=source.ReadByte(),b=source.ReadByte();
            if(a=='P'&&b is '5' or '6')
                (width,height,pixels)=PortableMap(source,b=='6',token);
            else
            {
                source.Position=0;
                using var stream=new Borrowed(source).AsRandomAccessStream();
                var decoder=await BitmapDecoder.CreateAsync(stream).AsTask(token).ConfigureAwait(false);
                width=decoder.OrientedPixelWidth;height=decoder.OrientedPixelHeight;
                CheckSize(width,height);
                var frame=await decoder.GetPixelDataAsync(BitmapPixelFormat.Rgba8,BitmapAlphaMode.Straight,
                    new BitmapTransform(),ExifOrientationMode.RespectExifOrientation,ColorManagementMode.ColorManageToSRgb)
                    .AsTask(token).ConfigureAwait(false);
                pixels=frame.DetachPixelData();
            }
            if(pixels.Length!=(long)width*height*4)throw new InvalidDataException("图片像素不完整。");
            using var target=new Borrowed(output).AsRandomAccessStream();
            var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,target).AsTask(token).ConfigureAwait(false);
            encoder.SetPixelData(BitmapPixelFormat.Rgba8,BitmapAlphaMode.Straight,width,height,96,96,pixels);
            await encoder.FlushAsync().AsTask(token).ConfigureAwait(false);
        }
        finally
        {
            if(pixels!=null)CryptographicOperations.ZeroMemory(pixels);
            if(copy!=null)CryptographicOperations.ZeroMemory(copy);
        }
    }

    static (uint,uint,byte[]) PortableMap(Stream input,bool rgb,CancellationToken stop)
    {
        int ReadNumber()
        {
            int c;
            do
            {
                c=input.ReadByte();
                if(c=='#')while(c>=0&&c!='\n')c=input.ReadByte();
            }while(c is 9 or 10 or 13 or 32);
            if(c<'0'||c>'9')throw new InvalidDataException("灰度图或像素图头信息无效。");
            int n=0;
            while(c>='0'&&c<='9')
            {
                n=n*10+c-'0';
                if(n>65535)throw new InvalidDataException("像素图数值过大。");
                c=input.ReadByte();
            }
            if(c is not (9 or 10 or 13 or 32))throw new InvalidDataException("像素图缺少分隔符。");
            if(c==13&&input.ReadByte()!=10)input.Position--;
            return n;
        }
        int w=ReadNumber(),h=ReadNumber(),max=ReadNumber();
        CheckSize((uint)w,(uint)h);
        if(max!=255)throw new NotSupportedException("仅支持 8 位灰度图和像素图。");
        int channels=rgb?3:1;
        if(input.Length-input.Position<(long)w*h*channels)throw new InvalidDataException("像素图数据不完整。");
        var data=new byte[w*h*4];var row=new byte[w*channels];
        for(int y=0;y<h;y++)
        {
            stop.ThrowIfCancellationRequested();
            input.ReadExactly(row);
            for(int x=0;x<w;x++)
            {
                int i=4*(y*w+x),s=x*channels;
                data[i]=row[s];data[i+1]=row[rgb?s+1:s];data[i+2]=row[rgb?s+2:s];data[i+3]=255;
            }
        }
        return ((uint)w,(uint)h,data);
    }
}
