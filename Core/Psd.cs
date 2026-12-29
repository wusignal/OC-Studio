using System.Buffers.Binary;
using System.IO.Compression;

namespace OCStudio.Core;

internal sealed record Pixels(int Width,int Height,byte[] Bgra,int OriginalWidth=0,int OriginalHeight=0);

// Read the embedded composite first. Validation walks every channel and checks the
// declared byte boundaries without loading the layer stack into memory.
internal static partial class Psd
{
    private static int Word(Stream s)
    {
        Span<byte> buf=stackalloc byte[2];s.ReadExactly(buf);
        return BinaryPrimitives.ReadUInt16BigEndian(buf);
    }
    private static uint Dword(Stream s)
    {
        Span<byte> buf=stackalloc byte[4];s.ReadExactly(buf);
        return BinaryPrimitives.ReadUInt32BigEndian(buf);
    }
    private static void Require(bool ok,string message="PSD 数据不完整或格式无效。")
    { if(!ok) throw new InvalidDataException(message); }

    private sealed record Header(int Width,int Height,int Depth,int Mode,int Channels,int Colors,int Row,int Compression,bool Alpha,ushort[] Lengths);

    static Header Parse(Stream s,bool fullLayers=false)
    {
        s.Position=0;
        Require(s.Length is >=40 and <=2147483648);
        Span<byte> buf=stackalloc byte[12];s.ReadExactly(buf);
        Require(buf.SequenceEqual("8BPS\0\u0001\0\0\0\0\0\0"u8),"只接受标准 PSD 文件，不能通过修改扩展名导入。");
        int channels=Word(s),h=checked((int)Dword(s)),w=checked((int)Dword(s)),depth=Word(s),mode=Word(s);
        int colors=mode switch {3 or 9=>3,4=>4,_=>1};
        Require(channels>=colors && channels<=56 && w is >=1 and <=30000 && h is >=1 and <=30000
            && depth is 1 or 8 or 16 or 32 && mode is 0 or 1 or 2 or 3 or 4 or 7 or 8 or 9
            && ((depth==1)==(mode==0)) && (mode!=2||depth==8),"PSD 画布或颜色模式超出支持范围。");
        bool alpha=false;
        long size=Dword(s);
        Require(s.Position+size+10<=s.Length&&(mode!=2||size==768));
        s.Position+=size;
        size=Dword(s);
        long end=s.Position+size;
        Require(end+6<=s.Length);
        while(s.Position<end)
        {
            Require(s.Position+12<=end);
            uint sig=Dword(s);
            Require(sig is 0x3842494D or 0x4D655361 or 0x50485554 or 0x41674867 or 0x44435352,"PSD 图像资源段无效。");
            s.Position+=2;
            int name=s.ReadByte();Require(name>=0);
            s.Position+=name+((name+1)&1);
            long len=Dword(s);
            s.Position+=len+(len&1);
            Require(s.Position<=end);
        }
        size=Dword(s);end=s.Position+size;
        Require(end+2<=s.Length);
        if(size>0)
        {
            Require(size>=4);
            long layer=Dword(s);
            Require(layer<=size-4&&layer!=1,"PSD 图层段长度无效。");
            if(layer>=2)
            {
                var layerEnd=s.Position+layer;
                int count=unchecked((short)Word(s));
                alpha=channels>colors&&count<0;
                count=Math.Abs(count);
                Require(34L*count<=layerEnd-s.Position,"PSD 声明的图层记录不完整。");
                if(fullLayers)CheckLayers(s,layerEnd,count,depth);
            }
        }
        s.Position=end;
        int method=Word(s);
        int row=(w*depth+7)/8, rows=channels*h;
        long decoded=(long)row*rows;
        Require(decoded<=1_610_612_736,"PSD 合并图过大。");
        ushort[] lengths=[];
        switch(method)
        {
            case 0:Require(s.Length-s.Position==decoded);break;
            case 1:
                Require(s.Length-s.Position>=2L*rows);
                lengths=new ushort[rows];
                long sum=0;
                var table=new byte[2*rows];s.ReadExactly(table);
                for(int n=0;n<rows;n++)
                {
                    int len=BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(2*n));
                    Require(len>0);
                    lengths[n]=(ushort)len;sum+=len;
                }
                Require(sum==s.Length-s.Position,"PSD 压缩行表与数据不符。");break;
            case 2:case 3:Require(s.Length-s.Position>=6);break;
            default:throw new InvalidDataException("PSD 压缩标记无效。");
        }
        return new(w,h,depth,mode,channels,colors,row,method,alpha,lengths);
    }

    // Standard PSD (not PSB). Parse layer boundaries without allocating the layer rasters.
    // Additional layer effects are opaque and remain byte-for-byte intact.
    static void CheckLayers(Stream s,long end,int count,int depth)
    {
        const string error="PSD 图层记录或通道数据不完整。";
        List<(uint Length,int MinRows,long MinBytes)> spans=[];
        long reserved=0;
        for(int i=0;i<count;i++)
        {
            Require(s.Position+34<=end-reserved,error);
            long top=unchecked((int)Dword(s)),left=unchecked((int)Dword(s));
            long bottom=unchecked((int)Dword(s)),right=unchecked((int)Dword(s));
            long h=bottom-top,w=right-left;
            Require(h is >=0 and <=300000&&w is >=0 and <=300000,error);
            int channels=Word(s);
            Require(channels<=56&&s.Position+6L*channels+16<=end-reserved,error);
            for(int c=0;c<channels;c++)
            {
                int type=unchecked((short)Word(s));
                uint len=Dword(s);
                Require(len>=2,error);
                reserved+=len;
                // Mask channels have an independent rectangle in the extra data.
                spans.Add((len,type< -1?0:(int)h,type< -1?0:((w*depth+7)/8)*h));
            }
            Require(s.Position+16<=end-reserved&&Dword(s)==0x3842494D,error);
            s.Position+=8; // blend key, opacity, clipping, flags and padding
            long extra=Dword(s);
            long stop=s.Position+extra;
            Require(extra>=12&&stop<=end-reserved,error);
            long mask=Dword(s);
            Require(s.Position+mask+8<=stop,error);s.Position+=mask;
            long blend=Dword(s);
            Require(s.Position+blend+4<=stop,error);s.Position+=blend;
            int name=s.ReadByte();
            Require(name>=0&&s.Position-1+((name+4)&~3)<=stop,error);
            s.Position=stop;
        }
        Require(s.Position+reserved<=end&&end-(s.Position+reserved)<=3,error);
        byte[] packed=new byte[65536],line=[];
        long work=0;
        foreach(var (length,rows,raw) in spans)
        {
            long stop=s.Position+length;
            Require(stop<=end,error);
            int compression=Word(s);
            Require(compression switch{
                0=>length-2>=raw,1=>length-2>=2L*rows,
                2 or 3=>length>=8||raw==0,_=>false},error);
            if(raw>0&&rows>0)
            {
                if(compression!=0)
                {
                    work+=raw;
                    Require(work<=12L*1024*1024*1024,"PSD 图层解码量超出上限。");
                }
                int width=checked((int)(raw/rows));
                if(compression==0)Require(length-2-raw<=1,error);
                if(compression==1)
                {
                    var lengths=new byte[rows*2];s.ReadExactly(lengths);
                    if(line.Length<width)line=new byte[width];
                    for(int y=0;y<rows;y++)
                    {
                        int bytes=BinaryPrimitives.ReadUInt16BigEndian(lengths.AsSpan(y*2));
                        Require(bytes!=0&&s.Position+bytes<=stop,error);
                        s.ReadExactly(packed.AsSpan(0,bytes));
                        Unpack(packed.AsSpan(0,bytes),line.AsSpan(0,width));
                    }
                    Require(stop-s.Position<=1,error);
                }
                if(compression>=2)
                {
                    using var zip=new ZLibStream(new Slice(s,length-2),CompressionMode.Decompress);
                    long remaining=raw;
                    while(remaining>0)
                    {
                        int bytes=(int)Math.Min(remaining,packed.Length);
                        zip.ReadExactly(packed.AsSpan(0,bytes));remaining-=bytes;
                    }
                    Require(zip.ReadByte()==-1,error);
                }
            }
            s.Position=stop;
        }
        Array.Clear(packed);Array.Clear(line);
    }

    static void Unpack(ReadOnlySpan<byte> data,Span<byte> output)
    {
        int i=0,j=0;
        while(i<data.Length)
        {
            byte tag=data[i++];if(tag==128)continue;
            int n=tag<128?tag+1:257-tag;
            Require(j+n<=output.Length && i+(tag<128?n:1)<=data.Length);
            if(tag<128){data.Slice(i,n).CopyTo(output.Slice(j));i+=n;}
            else output.Slice(j,n).Fill(data[i++]);
            j+=n;
        }
        Require(j==output.Length);
    }

    public static void Check(Stream file,bool full)
    {
        try
        {
            var h=Parse(file,full);
            if(!full||h.Compression==0)return;
            var row=new byte[h.Row];
            if(h.Compression==1)
            {
                var compressed=new byte[65536];
                foreach(var n in h.Lengths)
                {
                    file.ReadExactly(compressed.AsSpan(0,n));
                    Unpack(compressed.AsSpan(0,n),row);
                }
            }
            else
            {
                // A truncated trailer must not be accepted merely because the last row decoded.
                var start=file.Position;file.Position=file.Length-4;uint expected=Dword(file);file.Position=start;
                uint a=1,b=0;
                using var z=new ZLibStream(file,CompressionMode.Decompress,true);
                for(int i=0;i<h.Height*h.Channels;i++)
                {
                    z.ReadExactly(row);
                    for(int j=0;j<row.Length;j++){a+=row[j];b+=a;if((j&4095)==4095){a%=65521;b%=65521;}}
                    a%=65521;b%=65521;
                }
                Require(z.ReadByte()==-1 && (b<<16|a)==expected,"PSD 的 ZIP 像素流不完整。");
            }
        }
        finally{file.Position=0;}
    }

    public static Pixels Preview(Stream source,int edge,CancellationToken ct=default)
    {
        var h=Parse(source);
        Require(h.Depth is 8 or 16 && h.Mode is 1 or 3 or 4,"此 PSD 可保留原件，请用图像软件查看。");
        double scale=Math.Min(1,Math.Clamp(edge,1,4096)/(double)Math.Max(h.Width,h.Height));
        int w=Math.Max(1,(int)Math.Round(h.Width*scale)),height=Math.Max(1,(int)Math.Round(h.Height*scale));
        byte[] pixels=new byte[w*height*4];
        for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        byte[] data=new byte[h.Row],compressed=new byte[65536];
        long[] sums=new long[w];
        using var zipped=h.Compression>=2?new ZLibStream(source,CompressionMode.Decompress,true):null;
        int step=h.Depth/8;
        int[] bounds=Enumerable.Range(0,w+1).Select(i=>i*h.Width/w).ToArray();
        for(int channel=0;channel<h.Colors+(h.Alpha?1:0);channel++)
        {
            for(int y=0;y<height;y++)
            {
                ct.ThrowIfCancellationRequested();
                Array.Clear(sums);
                int y0=y*h.Height/height,y1=(y+1)*h.Height/height;
                for(int line=y0;line<y1;line++)
                {
                    if(h.Compression==1)
                    {
                        int len=h.Lengths[channel*h.Height+line];
                        source.ReadExactly(compressed.AsSpan(0,len));
                        Unpack(compressed.AsSpan(0,len),data);
                    }
                    else (zipped??source).ReadExactly(data);
                    if(h.Compression==3)
                    {
                        if(step==1){for(int x=1;x<data.Length;x++)data[x]+=data[x-1];}
                        else for(int x=2;x<data.Length;x+=2)
                        {
                            var prev=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(x-2));
                            var next=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(x));
                            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(x),unchecked((ushort)(prev+next)));
                        }
                    }
                    for(int x=0;x<w;x++)
                    {
                        int sum=0;
                        for(int j=bounds[x];j<bounds[x+1];j++)sum+=data[j*step];
                        sums[x]+=sum;
                    }
                }
                for(int x=0;x<w;x++)
                {
                    int n=(bounds[x+1]-bounds[x])*(y1-y0),idx=(y*w+x)*4;
                    byte v=(byte)((sums[x]+n/2)/n);
                    if(channel==h.Colors)pixels[idx+3]=v;
                    else if(h.Mode==1)pixels[idx]=pixels[idx+1]=pixels[idx+2]=v;
                    else if(channel==3){for(int k=0;k<3;k++)pixels[idx+k]=(byte)((pixels[idx+k]*v+127)/255);}
                    else pixels[idx+2-channel]=v;
                }
            }
        }
        if(h.Alpha)
        {
            for(int i=0;i<pixels.Length;i+=4)
                for(int c=0;c<3;c++)pixels[i+c]=(byte)Math.Max(0,pixels[i+c]+pixels[i+3]-255);
        }
        return new(w,height,pixels,h.Width,h.Height);
    }
}
