using System.Text;

namespace OCStudio.Core;

internal static partial class Psd
{
    internal readonly record struct Bounds(int Left,int Top,int Width,int Height)
    {
        internal bool Empty=>Width==0||Height==0;
    }
    internal sealed record LayerChannel(int Id,long Bytes)
    {
        internal long Offset;
        internal int Compression;
    }
    internal sealed record LayerMask(Bounds Rect,byte Default,int Flags);
    internal sealed class Layer(int id,Bounds bounds,LayerChannel[] channels)
    {
        public int Id {get;}=id;
        public Bounds Rect {get;}=bounds;
        public LayerChannel[] Channels {get;}=channels;
        public string Name {get;set;}="";
        public string Blend {get;set;}="norm";
        public bool Visible {get;set;}
        public bool Clipped {get;set;}
        public int Opacity {get;set;}
        public int Fill {get;set;}=255;
        public int Divider {get;set;}
        public bool IsGroup=>Divider is 1 or 2;
        public Layer[] Children {get;set;}=[];
        public LayerMask? Mask {get;set;}
        public bool Effects {get;set;}
        public bool Drawable=>IsGroup||!Rect.Empty&&Channels.Any(c=>c.Id==0);
        public IEnumerable<Layer> Tree()
        {
            yield return this;
            foreach(var child in Children.Reverse())foreach(var node in child.Tree())yield return node;
        }
    }
    internal sealed record LayerDocument(int Width,int Height,int Depth,int Mode,Layer[] Roots,Layer[] Items)
    {
        public bool Supported=>Mode is 1 or 3&&Depth is 8 or 16;
        public bool Approximate=>Items.Any(x=>x.Effects||!x.Drawable||x.Blend is not
            ("norm" or "pass" or "colr" or "mul " or "scrn" or "over" or "dark" or "lite" or "diff" or "smud" or "lddg" or "lbrn" or "div " or "idiv" or "hLit" or "sLit"));
    }
    static string Four(Stream s)
    {
        Span<byte> bytes=stackalloc byte[4];s.ReadExactly(bytes);
        return Encoding.ASCII.GetString(bytes);
    }
    static Bounds Rectangle(Stream s)
    {
        int top=unchecked((int)Dword(s)),left=unchecked((int)Dword(s));
        long bottom=unchecked((int)Dword(s)),right=unchecked((int)Dword(s));
        Require(bottom-top is >=0 and <=300000&&right-left is >=0 and <=300000,"图层范围异常。");
        return new(left,top,(int)(right-left),(int)(bottom-top));
    }
    static long SectionEnd(Stream s,long end)
    {
        Require(end-s.Position>=4);
        long length=Dword(s);
        Require(length<=end-s.Position);
        return s.Position+length;
    }

    // PSD channel data is stored layer by layer after all the records. Only
    // offsets and small names are retained here. Pixels are decoded on demand.
    internal static LayerDocument ReadLayers(Stream source,CancellationToken stop=default)
    {
        stop.ThrowIfCancellationRequested();
        var h=Parse(source);
        source.Position=26;
        source.Position=SectionEnd(source,source.Length);
        source.Position=SectionEnd(source,source.Length);
        var section=SectionEnd(source,source.Length);
        LayerDocument Empty()=>new(h.Width,h.Height,h.Depth,h.Mode,[],[]);
        if(section==source.Position)return Empty();
        long end=SectionEnd(source,section);
        if(end==source.Position)
        {
            // High-depth PSDs can store the complete layer table in Lr16/Lr32.
            if(section-source.Position<4)return Empty();
            source.Position=SectionEnd(source,section);
            var expected=h.Depth switch{16=>"Lr16",32=>"Lr32",_=>"Layr"};
            while(section-source.Position>=12)
            {
                stop.ThrowIfCancellationRequested();
                var sig=Four(source);
                if(sig!="8BIM")break;
                string key=Four(source);
                long next=SectionEnd(source,section);
                if(key==expected){end=next;break;}
                long size=next-source.Position;
                source.Position=next+((4-size%4)%4);
            }
            if(end<=source.Position)return Empty();
        }
        int count=Math.Abs((int)unchecked((short)Word(source)));
        Require(count<=8192&&count*34L<=end-source.Position,"PSD 图层数量过大。");
        var records=new Layer[count];
        long dataBytes=0;
        for(int i=0;i<count;i++)
        {
            stop.ThrowIfCancellationRequested();
            Require(source.Position+34<=end-dataBytes);
            var bounds=Rectangle(source);
            int channelCount=Word(source);
            Require(channelCount<=56&&source.Position+channelCount*6L+16<=end-dataBytes);
            var channels=new LayerChannel[channelCount];
            for(int c=0;c<channelCount;c++)
            {
                int id=unchecked((short)Word(source));
                long bytes=Dword(source);
                Require(bytes>=2);
                channels[c]=new(id,bytes-2);
                dataBytes+=bytes;
            }
            Require(source.Position+16<=end-dataBytes&&Four(source)=="8BIM");
            var layer=records[i]=new(i,bounds,channels)
            {
                Blend=Four(source),Opacity=source.ReadByte(),Clipped=source.ReadByte()==1,
                Visible=(source.ReadByte()&2)==0
            };
            source.Position++;
            long extra=SectionEnd(source,end-dataBytes);
            long mask=SectionEnd(source,extra);
            if(mask-source.Position>=18)
            {
                var rectangle=Rectangle(source);
                int background=source.ReadByte(),flags=source.ReadByte();
                if((flags&2)==0)layer.Mask=new(rectangle,(byte)background,flags);
            }
            source.Position=mask;
            source.Position=SectionEnd(source,extra);
            var nameStart=source.Position;
            int length=source.ReadByte();
            Require(length>=0&&nameStart+((length+4)&~3)<=extra);
            var ascii=new byte[length];source.ReadExactly(ascii);
            layer.Name=Encoding.UTF8.GetString(ascii);
            source.Position=nameStart+((length+4)&~3);
            while(extra-source.Position>=12)
            {
                if(Four(source)!="8BIM")break;
                var key=Four(source);
                long next=SectionEnd(source,extra);
                long size=next-source.Position;
                switch(key)
                {
                    case "luni" when size>=4:
                        uint n=Dword(source);
                        if(n>0&&2L*n<=size-4)
                        {
                            var unicode=new byte[(int)Math.Min(n,512)*2];
                            source.ReadExactly(unicode);
                            layer.Name=Encoding.BigEndianUnicode.GetString(unicode);
                        }
                        break;
                    case "lsct" or "lsdk" when size>=4:
                        layer.Divider=(int)Dword(source);
                        if(size>=12&&Four(source)=="8BIM")layer.Blend=Four(source);
                        break;
                    case "iOpa" when size>0:layer.Fill=source.ReadByte();break;
                    case "lfx2" or "lrFX" or "vmsk" or "vsms" or "brit" or "levl" or "curv" or "hue2" or "blnc" or "SoCo" or "GdFl" or "PtFl":
                        layer.Effects=true;break;
                }
                source.Position=next+(next<extra?size%2:0);
            }
            layer.Name=layer.Name.Trim('\0',' ','\t','\r','\n').Replace('\r',' ').Replace('\n',' ');
            if(layer.Name.Length==0)layer.Name=$"图层 {i+1}";
            source.Position=extra;
        }
        Require(end-source.Position-dataBytes is >=0 and <=3);
        foreach(var layer in records)foreach(var ch in layer.Channels)
        {
            stop.ThrowIfCancellationRequested();
            ch.Compression=Word(source);
            Require(ch.Compression is >=0 and <=3);
            ch.Offset=source.Position;
            source.Position+=ch.Bytes;
        }
        // PSD records are bottom first. A group starts at its invisible boundary
        // record and ends at the folder that owns its name and visibility flag.
        var parents=new Stack<List<Layer>>();
        List<Layer> current=[];
        foreach(var layer in records)
        {
            if(layer.Divider==3)
            {
                Require(parents.Count<64,"图层组嵌套层数过多。");
                parents.Push(current);current=[];continue;
            }
            if(layer.IsGroup&&parents.TryPop(out var parent))
            {
                layer.Children=current.ToArray();current=parent;
            }
            current.Add(layer);
        }
        while(parents.TryPop(out var prior)){prior.AddRange(current);current=prior;}
        return new(h.Width,h.Height,h.Depth,h.Mode,current.ToArray(),current.AsEnumerable().Reverse().SelectMany(l=>l.Tree()).ToArray());
    }
}
