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

    private sealed record Header(int Width,int Height,int Depth,int Mode,int Channels,int Colors,int Row,int Compression,bool Alpha,ushort[] Lengths,
        long LayerStart,long LayerEnd);

    // The composite, import validator and interactive preview must agree on
    // which layer record contains the transparency flag and channel lengths.
    static (long Start,long End) LocateLayers(Stream input,long section,int depth,CancellationToken stop)
    {
        if(input.Position==section)return default;
        var primaryEnd=SectionEnd(input,section);
        if(primaryEnd>input.Position)return (input.Position,primaryEnd);
        if(section-input.Position<4)return default;
        input.Position=SectionEnd(input,section); // global mask
        var expected=depth switch{16=>"Lr16",32=>"Lr32",_=>"Layr"};
        while(section-input.Position>=12)
        {
            stop.ThrowIfCancellationRequested();
            if(Four(input)!="8BIM")break;
            string key=Four(input);
            long next=SectionEnd(input,section);
            if(key==expected&&next>input.Position)return (input.Position,next);
            long bytes=next-input.Position;
            input.Position=Math.Min(section,next+((4-bytes%4)%4));
        }
        return default;
    }

    static Header Parse(Stream s,bool fullLayers=false,CancellationToken stop=default)
    {
        stop.ThrowIfCancellationRequested();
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
            stop.ThrowIfCancellationRequested();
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
        var (layerStart,layerEnd)=LocateLayers(s,end,depth,stop);
        if(layerEnd>layerStart)
        {
            Require(layerEnd-layerStart>=2,"PSD 图层段长度无效。");
            int count=unchecked((short)Word(s));
            alpha=channels>colors&&count<0;
            count=Math.Abs(count);
            Require(34L*count<=layerEnd-s.Position,"PSD 声明的图层记录不完整。");
            if(fullLayers)CheckLayers(s,layerEnd,count,depth,stop);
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
        return new(w,h,depth,mode,channels,colors,row,method,alpha,lengths,layerStart,layerEnd);
    }

    // Standard PSD (not PSB). Parse layer boundaries without allocating the layer rasters.
    // Additional layer effects are opaque and remain byte-for-byte intact.
    static void CheckLayers(Stream s,long end,int count,int depth,CancellationToken token)
    {
        const string error="PSD 图层记录或通道数据不完整。";
        List<(uint Length,int MinRows,long MinBytes)> spans=[];
        long reserved=0;
        for(int i=0;i<count;i++)
        {
            token.ThrowIfCancellationRequested();
            Require(s.Position+34<=end-reserved,error);
            var rect=Rectangle(s);
            int userMask=-1,realMask=-1;
            int channels=Word(s);
            Require(channels<=56&&s.Position+6L*channels+16<=end-reserved,error);
            for(int c=0;c<channels;c++)
            {
                int type=unchecked((short)Word(s));
                uint len=Dword(s);
                Require(len>=2&&type>=-3,error);
                reserved+=len;
                if(type==-2){Require(userMask<0,error);userMask=spans.Count;}
                if(type==-3){Require(realMask<0,error);realMask=spans.Count;}
                spans.Add((len,rect.Height,((long)rect.Width*depth+7)/8*rect.Height));
            }
            Require(s.Position+16<=end-reserved&&Dword(s)==0x3842494D,error);
            s.Position+=8; // blend key, opacity, clipping, flags and padding
            long extra=Dword(s);
            long stop=s.Position+extra;
            Require(extra>=12&&stop<=end-reserved,error);
            long maskEnd=SectionEnd(s,stop);
            Require(maskEnd+8<=stop,error);
            // Mask channels have independent rectangles and independent RLE
            // row counts. The real mask follows the optional mask parameters.
            if(userMask>=0||realMask>=0)
            {
                Require(maskEnd-s.Position>=18,error);
                var mask=Rectangle(s);
                if(userMask>=0)spans[userMask]=(spans[userMask].Length,mask.Height,((long)mask.Width*depth+7)/8*mask.Height);
                if(realMask>=0)
                {
                    s.Position++;
                    int flags=s.ReadByte();
                    if((flags&16)!=0)
                    {
                        Require(s.Position<maskEnd,error);
                        int p=s.ReadByte();
                        s.Position+=(p&1)+((p&2)!=0?8:0)+((p&4)!=0?1:0)+((p&8)!=0?8:0);
                    }
                    Require(maskEnd-s.Position>=18,error);
                    s.Position+=2;
                    var actual=Rectangle(s);
                    spans[realMask]=(spans[realMask].Length,actual.Height,((long)actual.Width*depth+7)/8*actual.Height);
                }
            }
            s.Position=maskEnd;
            long blend=Dword(s);
            Require(s.Position+blend+4<=stop,error);s.Position+=blend;
            int name=s.ReadByte();
            Require(name>=0&&s.Position-1+((name+4)&~3)<=stop,error);
            s.Position=stop;
        }
        Require(s.Position+reserved<=end&&end-(s.Position+reserved)<=3,error);
        byte[] packed=new byte[65536],line=[];
        try
        {
            long work=0;
            foreach(var (length,rows,raw) in spans)
            {
                token.ThrowIfCancellationRequested();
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
                        if(line.Length<width){Array.Clear(line);line=new byte[width];}
                        for(int y=0;y<rows;y++)
                        {
                            token.ThrowIfCancellationRequested();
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
                            token.ThrowIfCancellationRequested();
                            int bytes=(int)Math.Min(remaining,packed.Length);
                            zip.ReadExactly(packed.AsSpan(0,bytes));remaining-=bytes;
                        }
                        Require(zip.ReadByte()==-1,error);
                    }
                }
                s.Position=stop;
            }
        }
        finally{Array.Clear(packed);Array.Clear(line);}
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

    public static void Check(Stream file,bool full,CancellationToken token=default)
    {
        byte[] row=[],compressed=[];
        try
        {
            var h=Parse(file,full,token);
            if(!full||h.Compression==0)return;
            row=new byte[h.Row];
            if(h.Compression==1)
            {
                compressed=new byte[65536];
                foreach(var n in h.Lengths)
                {
                    token.ThrowIfCancellationRequested();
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
                    token.ThrowIfCancellationRequested();
                    z.ReadExactly(row);
                    for(int j=0;j<row.Length;j++){a+=row[j];b+=a;if((j&4095)==4095){a%=65521;b%=65521;}}
                    a%=65521;b%=65521;
                }
                Require(z.ReadByte()==-1 && (b<<16|a)==expected,"PSD 的 ZIP 像素流不完整。");
            }
        }
        finally{Array.Clear(row);Array.Clear(compressed);file.Position=0;}
    }

    public static Pixels Preview(Stream source,int edge,CancellationToken ct=default)
    {
        var h=Parse(source,stop:ct);
        Require(h.Depth is 8 or 16 && h.Mode is 1 or 3 or 4,"此 PSD 可保留原件，请用图像软件查看。");
        double scale=Math.Min(1,Math.Clamp(edge,1,4096)/(double)Math.Max(h.Width,h.Height));
        int w=Math.Max(1,(int)Math.Round(h.Width*scale)),height=Math.Max(1,(int)Math.Round(h.Height*scale));
        byte[] pixels=new byte[w*height*4];
        for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        byte[] data=new byte[h.Row],compressed=new byte[65536];
        long[] sums=new long[w];
        try
        {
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
                        ct.ThrowIfCancellationRequested();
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
        catch{Array.Clear(pixels);throw;}
        finally{Array.Clear(data);Array.Clear(compressed);Array.Clear(sums);}
    }
}
