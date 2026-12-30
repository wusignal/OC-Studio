using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace OCStudio.Core;

internal static partial class Psd
{
    // Bound the ZIP decoder to its channel, so it cannot consume the next record.
    sealed class Slice:Stream
    {
        readonly Stream input;
        readonly long length;
        long left;
        public Slice(Stream input,long length){this.input=input;this.length=left=length;}
        public override bool CanRead=>true;
        public override bool CanSeek=>false;
        public override bool CanWrite=>false;
        public override long Length=>length;
        public override long Position{get=>length-left;set=>throw new NotSupportedException();}
        public override int Read(Span<byte> destination)
        {
            var count=input.Read(destination[..(int)Math.Min(left,destination.Length)]);
            left-=count;return count;
        }
        public override int Read(byte[] buffer,int offset,int count)=>Read(buffer.AsSpan(offset,count));
        public override void Flush(){}
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }

    internal sealed partial class LayerCanvas:IDisposable
    {
        sealed record Tile(Bounds Box,byte[] Data)
        {
            public int Index(int x,int y)=>4*((y-Box.Top)*Box.Width+x-Box.Left);
            public byte Alpha(int x,int y)=>x<Box.Left||y<Box.Top||x>=Box.Left+Box.Width||y>=Box.Top+Box.Height?
                (byte)0:Data[Index(x,y)+3];
            public void Clear()=>CryptographicOperations.ZeroMemory(Data);
        }
        readonly LayerDocument doc;
        readonly int width,height;
        readonly Dictionary<int,Tile> cached=[];
        const int CacheLimit=96*1024*1024;
        int held;
        bool disposed;

        public LayerCanvas(LayerDocument document,int maxEdge=2048)
        {
            doc=document;
            if(!document.Supported)throw new NotSupportedException("此颜色模式暂不支持分层预览。");
            var scale=Math.Min(1,Math.Clamp(maxEdge,1,2560)/(double)Math.Max(doc.Width,doc.Height));
            width=Math.Max(1,(int)Math.Round(doc.Width*scale));
            height=Math.Max(1,(int)Math.Round(doc.Height*scale));
        }

        // Use the same integer source bins as the merged preview. A narrow stroke
        // can cover only part of a bin and must not disappear between sample points.
        Bounds Crop(Bounds region)
        {
            if(region.Empty)return default;
            static int First(int p,int src,int dst)=>(int)Math.Clamp(((p+1L)*dst-1)/src,0,dst);
            static int End(long p,int src,int dst)=>(int)Math.Clamp((p*dst+src-1)/src,0,dst);
            int x=First(region.Left,doc.Width,width),y=First(region.Top,doc.Height,height);
            int x2=End((long)region.Left+region.Width,doc.Width,width),y2=End((long)region.Top+region.Height,doc.Height,height);
            return new(x,y,x2-x,y2-y);
        }
        readonly record struct Bin(int Start,int End,int Full)
        {
            public int Count=>End-Start;
        }
        static Bin[] Ranges(int offset,int count,int src,int dst,int origin,int size)
        {
            var result=new Bin[count];
            for(int i=0;i<count;i++)
            {
                int a=(offset+i)*src/dst,b=(offset+i+1)*src/dst;
                int first=(int)Math.Max(0,(long)a-origin),end=(int)Math.Min(size,(long)b-origin);
                Require(first>=0&&end<=size&&end>first,"图层像素范围异常。");
                result[i]=new(first,end,b-a);
            }
            return result;
        }
        void OpaqueCoverage(Bounds source,Tile tile)
        {
            var r=tile.Box;
            var columns=Ranges(r.Left,r.Width,doc.Width,width,source.Left,source.Width);
            var rows=Ranges(r.Top,r.Height,doc.Height,height,source.Top,source.Height);
            int k=3;
            foreach(var y in rows)
            foreach(var x in columns)
            {
                int area=x.Full*y.Full;
                tile.Data[k]=(byte)((255L*x.Count*y.Count+area/2)/area);
                k+=4;
            }
        }
        void Plane(Stream input,LayerChannel ch,Bounds source,Tile tile,int component,CancellationToken stop,
            byte outside=0,byte[]? alpha=null)
        {
            if(source.Empty||tile.Box.Empty)return;
            const string invalid="图层像素数据不完整。";
            var r=tile.Box;
            int channels=doc.Depth/8,bytes=source.Width*channels;
            var columns=Ranges(r.Left,r.Width,doc.Width,width,source.Left,source.Width);
            var rows=Ranges(r.Top,r.Height,doc.Height,height,source.Top,source.Height);
            input.Position=ch.Offset;
            int compression=ch.Compression;
            long[]? offsets=null;
            if(compression==0)Require((long)bytes*source.Height<=ch.Bytes,invalid);
            if(compression==1)
            {
                int len=source.Height*2;
                Require(ch.Bytes>=len,invalid);
                var table=new byte[len];input.ReadExactly(table);
                offsets=new long[source.Height+1];offsets[0]=input.Position;
                for(int i=0;i<source.Height;i++)
                    offsets[i+1]=offsets[i]+BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(2*i));
                Require(offsets[^1]<=ch.Offset+ch.Bytes,invalid);
            }
            if(compression>=2)Require((long)bytes*source.Height<=536870912,"ZIP 图层超过预览上限。");
            using var zip=compression>=2?new ZLibStream(new Slice(input,ch.Bytes),CompressionMode.Decompress):null;
            int decoded=-1;
            var row=ArrayPool<byte>.Shared.Rent(bytes);
            var compressed=compression==1?ArrayPool<byte>.Shared.Rent(65536):null;
            var sums=new long[r.Width];
            var weights=component!=3&&alpha!=null?new long[r.Width]:null;
            try
            {
                for(int dy=0;dy<r.Height;dy++)
                {
                    var vertical=rows[dy];
                    Array.Clear(sums);
                    if(weights!=null)Array.Clear(weights);
                    for(int y=vertical.Start;y<vertical.End;y++)
                    {
                        stop.ThrowIfCancellationRequested();
                        var line=row.AsSpan(0,bytes);
                        if(compression==0)
                        {
                            long position=ch.Offset+(long)y*bytes;
                            if(input.Position!=position)input.Position=position;
                            input.ReadExactly(line);
                        }
                        else if(offsets!=null)
                        {
                            int n=checked((int)(offsets[y+1]-offsets[y]));
                            if(input.Position!=offsets[y])input.Position=offsets[y];
                            var block=compressed.AsSpan(0,n);input.ReadExactly(block);
                            Unpack(block,line);
                        }
                        else
                        {
                            while(decoded<y){stop.ThrowIfCancellationRequested();zip!.ReadExactly(line);decoded++;}
                            if(compression==3)
                            {
                                if(channels==1)for(int i=1;i<bytes;i++)line[i]+=line[i-1];
                                else for(int i=2;i<bytes;i+=2)
                                    BinaryPrimitives.WriteUInt16BigEndian(line[i..],unchecked((ushort)(
                                        BinaryPrimitives.ReadUInt16BigEndian(line[(i-2)..])+BinaryPrimitives.ReadUInt16BigEndian(line[i..]))));
                            }
                        }
                        if(width==doc.Width&&height==doc.Height)
                        {
                            int src=columns[0].Start*channels;
                            for(int x=0,k=dy*r.Width*4+component;x<r.Width;x++,k+=4,src+=channels)
                                tile.Data[k]=line[src];
                            continue;
                        }
                        int rowIndex=alpha==null?0:y*source.Width;
                        for(int x=0;x<r.Width;x++)
                        {
                            var col=columns[x];
                            int sum=0,weight=0;
                            for(int j=col.Start;j<col.End;j++)
                            {
                                byte sample=line[j*channels];
                                if(weights!=null)
                                {
                                    int a=alpha![rowIndex+j];
                                    sum+=sample*a;weight+=a;
                                }
                                else
                                {
                                    sum+=sample;
                                    if(alpha!=null)alpha[rowIndex+j]=sample;
                                }
                            }
                            sums[x]+=sum;
                            if(weights!=null)weights[x]+=weight;
                        }
                    }
                    if(width==doc.Width&&height==doc.Height)continue;
                    for(int x=0,k=dy*r.Width*4+component;x<r.Width;x++,k+=4)
                    {
                        var horizontal=columns[x];
                        long covered=horizontal.Count*vertical.Count;
                        long count=component==3?horizontal.Full*vertical.Full:weights?[x]??covered;
                        long sum=sums[x]+(component==3?(count-covered)*outside:0);
                        tile.Data[k]=count==0?(byte)0:(byte)((sum+count/2)/count);
                    }
                }
            }
            finally
            {
                Array.Clear(sums);
                if(weights!=null)Array.Clear(weights);
                ArrayPool<byte>.Shared.Return(row,true);
                if(compressed!=null)ArrayPool<byte>.Shared.Return(compressed,true);
            }
        }

        void ApplyMask(Stream input,Layer layer,Tile result,CancellationToken stop)
        {
            if(layer.Mask is not {} mask||layer.Channels.FirstOrDefault(c=>c.Id==-2) is not {} channel)return;
            var crop=Crop(mask.Rect);
            var tile=new Tile(crop,new byte[crop.Width*crop.Height*4]);
            try
            {
                Plane(input,channel,mask.Rect,tile,3,stop,mask.Default);
                var r=result.Box;
                for(int y=r.Top;y<r.Top+r.Height;y++)
                {
                    stop.ThrowIfCancellationRequested();
                    for(int x=r.Left;x<r.Left+r.Width;x++)
                    {
                        int amount=x<crop.Left||x>=crop.Left+crop.Width||y<crop.Top||y>=crop.Top+crop.Height?
                            mask.Default:tile.Alpha(x,y);
                        if((mask.Flags&4)!=0)amount=255-amount;
                        int i=result.Index(x,y)+3;
                        result.Data[i]=(byte)((result.Data[i]*amount+127)/255);
                    }
                }
            }
            finally{tile.Clear();}
        }

        Tile GetPixels(Stream input,Layer layer,CancellationToken stop)
        {
            if(cached.TryGetValue(layer.Id,out var hit))return hit;
            var r=Crop(layer.Rect);
            var data=new byte[r.Width*r.Height*4];var tile=new Tile(r,data);
            if(r.Empty||!layer.Drawable)return tile;
            byte[]? alpha=null;
            try
            {
                if(layer.Channels.FirstOrDefault(c=>c.Id==-1) is { } shape)
                {
                    // Bound the original-resolution scratch mask even for huge
                    // cropped layers. Do not retain it with the thumbnail cache.
                    long pixels=(long)layer.Rect.Width*layer.Rect.Height;
                    if((width<doc.Width||height<doc.Height)&&pixels<=32*1024*1024)
                        alpha=ArrayPool<byte>.Shared.Rent((int)pixels);
                    Plane(input,shape,layer.Rect,tile,3,stop,alpha:alpha);
                }
                else OpaqueCoverage(layer.Rect,tile);
                foreach(var channel in layer.Channels)
                {
                    if(channel.Id is <0 or >2)continue;
                    if(doc.Mode==1&&channel.Id>0)continue;
                    Plane(input,channel,layer.Rect,tile,2-channel.Id,stop,alpha:alpha);
                }
                if(doc.Mode==1)for(int i=0;i<data.Length;i+=4)data[i]=data[i+1]=data[i+2];
                ApplyMask(input,layer,tile,stop);
                if(held+data.Length<=CacheLimit){cached.Add(layer.Id,tile);held+=data.Length;}
                return tile;
            }
            catch{tile.Clear();throw;}
            finally{if(alpha!=null)ArrayPool<byte>.Shared.Return(alpha,true);}
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            foreach(var entry in cached.Values)entry.Clear();
            cached.Clear();held=0;
        }
    }
}
