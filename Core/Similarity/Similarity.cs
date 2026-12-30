namespace OCStudio.Core;

// Samples are small area averages of a decoded, oriented, premultiplied BGRA image.
// No names, metadata, file extensions or compressed bytes affect the comparison.
internal sealed partial class PicturePrint
{
    const int Edge=48,Coarse=8;
    readonly byte[] fine,small;
    readonly bool transparent,structured;
    public int SampleKey {get;}
    public int Width {get;}
    public int Height {get;}
    public double Aspect=>Width/(double)Height;

    public PicturePrint(Pixels source)
    {
        int w=source.Width,h=source.Height;
        if(w<1||h<1||(long)w*h>source.Bgra.Length/4)throw new InvalidDataException("预览像素不完整。");
        Width=source.OriginalWidth>0?source.OriginalWidth:w;
        Height=source.OriginalHeight>0?source.OriginalHeight:h;
        fine=Sample(source.Bgra,w,h,Edge);
        small=Sample(fine,Edge,Edge,Coarse);
        tones=ReadTones(source);
        for(int i=3;i<fine.Length;i+=4)if(fine[i]<250){transparent=true;break;}
        var key=new HashCode();key.AddBytes(fine);SampleKey=key.ToHashCode();
        structured=CompareSurface(this,false)>0||transparent&&CompareSurface(this,true)>0;
    }

    // Use fractional coverage so changes in the dimensions don't shift the sample grid.
    static byte[] Sample(byte[] src,int w,int h,int n)
    {
        var dest=new byte[n*n*4];
        long area=(long)w*h;
        for(int y=0;y<n;y++)
        for(int x=0;x<n;x++)
        {
            long b=0,g=0,r=0,a=0;
            int left=x*w,top=y*h,right=left+w,bottom=top+h;
            for(int sy=top/n;sy*n<bottom;sy++)
            {
                int dy=Math.Min(bottom,(sy+1)*n)-Math.Max(top,sy*n);
                for(int sx=left/n;sx*n<right;sx++)
                {
                    int dx=Math.Min(right,(sx+1)*n)-Math.Max(left,sx*n);
                    int i=(sy*w+sx)*4,weight=dx*dy;
                    b+=src[i]*weight;g+=src[i+1]*weight;r+=src[i+2]*weight;a+=src[i+3]*weight;
                }
            }
            int j=(y*n+x)*4;
            dest[j]=(byte)((b+area/2)/area);dest[j+1]=(byte)((g+area/2)/area);
            dest[j+2]=(byte)((r+area/2)/area);dest[j+3]=(byte)((a+area/2)/area);
        }
        return dest;
    }

    // Return the bounds of local changes on the normalized preview, not in the source artwork.
    public Difference[] Differences(PicturePrint other)
    {
        if(SampleKey==other.SampleKey&&fine.AsSpan().SequenceEqual(other.fine))return [];
        bool whites=(transparent||other.transparent)&&CompareSurface(other,true)>CompareSurface(other,false);
        var error=new byte[Edge*Edge];
        int sum=0;
        for(int i=0;i<error.Length;i++)
        {
            int j=4*i,alpha=other.fine[j+3]-fine[j+3],peak=0;
            for(int k=j;k<j+3;k++)
            {
                int diff=fine[k]-other.fine[k];
                peak=Math.Max(peak,Math.Abs(diff+(whites?alpha:0)));
                if(transparent&&other.transparent)peak=Math.Max(peak,Math.Abs(diff+(whites?0:alpha)));
            }
            sum+=error[i]=(byte)Math.Min(255,peak);
        }
        // Ignore isolated, faint encoding noise and prefer coherent regions with a clear peak.
        int threshold=Math.Max(14,3*sum/error.Length);
        var regions=new List<(Difference Box,int Weight)>();
        var queue=new Queue<int>();
        for(int i=0;i<error.Length;i++)
        {
            if(error[i]<threshold)continue;
            int top=Edge,bottom=0,left=Edge,right=0,peak=0,energy=0,count=0;
            void Visit(int pos)
            {
                var v=error[pos];
                if(v<threshold)return;
                peak=Math.Max(v,peak);energy+=v;count++;
                error[pos]=0;queue.Enqueue(pos);
            }
            Visit(i);
            while(queue.TryDequeue(out int next))
            {
                int x=next%Edge,y=next/Edge;
                left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);
                for(int yy=Math.Max(y-1,0);yy<=Math.Min(y+1,Edge-1);yy++)
                    for(int xx=Math.Max(x-1,0);xx<=Math.Min(x+1,Edge-1);xx++)Visit(yy*Edge+xx);
            }
            if(peak<26||count==1&&peak<48)continue;
            var rect=new Difference(left/(double)Edge,top/(double)Edge,(right+1d)/Edge,(bottom+1d)/Edge);
            regions.Add((rect,energy));
        }
        return regions.OrderByDescending(r=>r.Weight).Take(5).Select(r=>r.Box).ToArray();
    }

    public const double MaxAspectChange=1.035;
    public double Compare(PicturePrint other)
    {
        if(Aspect>other.Aspect*MaxAspectChange||other.Aspect>Aspect*MaxAspectChange)return 0;
        if(SampleKey==other.SampleKey&&fine.AsSpan().SequenceEqual(other.fine))return structured?100:0;
        // Transparent PNG/PSD can also have been flattened onto white or black when saved as JPEG.
        // For two transparent images retain the alpha silhouette as an independent measurement.
        double score=CompareSurface(other,false);
        if(transparent||other.transparent)score=Math.Max(score,CompareSurface(other,true));
        if(score>0&&transparent&&other.transparent)
        {
            // A dark background alone hides the difference between opaque black and fully
            // transparent pixels. Check the alpha silhouette on its own as well.
            int energy=0;
            for(int i=3;i<fine.Length;i+=4){int d=fine[i]-other.fine[i];energy+=d*d;}
            double rms=Math.Sqrt(energy/(double)(Edge*Edge));
            if(rms>20)return 0;
            score-=rms*.12;
        }
        return Math.Max(0,score);
    }

    double CompareSurface(PicturePrint other,bool white)
    {
        var a=small;var b=other.small;
        int coarse=0;
        for(int i=0;i<a.Length;i+=4)
        {
            int alpha=b[i+3]-a[i+3],matte=white?alpha:0;
            if(transparent&&other.transparent)coarse+=Math.Abs(alpha);
            for(int c=i;c<i+3;c++)coarse+=Math.Abs(a[c]-b[c]+matte);
            if(coarse>Coarse*Coarse*3*11)return 0;
        }
        a=fine;b=other.fine;
        long delta=0,squared=0,edges=0,edgeError=0;
        for(int i=0;i<a.Length;i+=4)
        {
            int matte=white?b[i+3]-a[i+3]:0;
            for(int k=0;k<3;k++)
            {
                int j=i+k,d=a[j]-b[j]+matte;
                delta+=Math.Abs(d);squared+=d*d;
                if(i%(4*Edge)!=0)
                {
                    int u=a[j]-a[j-4],v=b[j]-b[j-4];
                    if(white){u+=a[i-1]-a[i+3];v+=b[i-1]-b[i+3];}
                    edges+=u*u+v*v;edgeError+=(u-v)*(u-v);
                }
                if(i>=4*Edge)
                {
                    int u=a[j]-a[j-4*Edge],v=b[j]-b[j-4*Edge];
                    if(white){u+=a[i+3-4*Edge]-a[i+3];v+=b[i+3-4*Edge]-b[i+3];}
                    edges+=u*u+v*v;edgeError+=(u-v)*(u-v);
                }
            }
        }
        const int samples=3*Edge*Edge;
        // Blank canvases and near-uniform backgrounds have no reliable subject to match.
        if(edges<samples*12)return 0;
        double mean=delta/(double)samples,rms=Math.Sqrt(squared/(double)samples);
        double lost=edgeError/(double)edges;
        if(mean>10||rms>19||lost>.165)return 0;
        // This is a ranking for the review UI, never a probability or proof that files are equal.
        return Math.Clamp(100-.28*mean-.22*rms-25*lost,0,100);
    }
}

internal readonly record struct Difference(double Left,double Top,double Right,double Bottom);

internal sealed record PicturePair(Media First,Media Second,double Score)
{
    public Difference[] Regions {get;set;}=[];
    public bool SameContent {get;set;}
    public int ToneDirection {get;set;}
    public bool DifferentMatte {get;set;}
    public FineDetail? Detail {get;set;}
    public bool HasLocations=>Regions.Length!=0||Detail!=null;
    public bool Includes(Media file)=>file==First||file==Second;
}

internal sealed class SimilarPictures
{
    public Dictionary<Media,PicturePrint> Prints {get;}=[];
    public List<Media> Skipped {get;}=[];
    public List<PicturePair> Pairs {get;}=[];
    public HashSet<Media> Marked {get;}=[];
    public HashSet<Media> Copies {get;}=[];

    // Form buckets independently of the bounded visual review list. A pair of identical
    // originals in a large set of re-encodings must still be represented in the UI.
    public async Task ConfirmCopies(CancellationToken token)
    {
        var digests=new Dictionary<Media,string>();
        var present=Pairs.Select(p=>(p.First,p.Second)).ToHashSet();
        foreach(var group in Prints.Where(p=>Marked.Contains(p.Key))
            .GroupBy(p=>(p.Key.Size,p.Value.SampleKey)).Where(group=>group.Count()>1))
        {
            var representatives=new Dictionary<string,Media>();
            foreach(var (file,_) in group)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var stream=file.OpenCurrent();
                    var bytes=await System.Security.Cryptography.SHA256.HashDataAsync(stream,token);
                    var digest=digests[file]=Convert.ToHexString(bytes);
                    if(representatives.TryAdd(digest,file))continue;
                    var first=representatives[digest];
                    if(!present.Contains((first,file))&&!present.Contains((file,first)))
                        Pairs.Add(new(first,file,100));
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                {
                    // A changed or locked file cannot receive an exact-match label.
                }
            }
        }
        Copies.Clear();
        foreach(var p in Pairs)
        {
            p.SameContent=digests.TryGetValue(p.First,out var a)&&digests.TryGetValue(p.Second,out var b)&&a==b;
            if(p.SameContent){Copies.Add(p.First);Copies.Add(p.Second);}
        }
        var ordered=Pairs.OrderByDescending(p=>p.SameContent).ThenByDescending(p=>p.Score).ToArray();
        Pairs.Clear();Pairs.AddRange(ordered);
    }

    public void Match(CancellationToken stop)
    {
        Pairs.Clear();Marked.Clear();Copies.Clear();
        var sorted=Prints.OrderBy(kv=>kv.Value.Aspect).ToArray();
        // Cap the review list for libraries with hundreds of copies of one picture.
        // Keep each file's closest direct matches; never infer A ~ C just from A ~ B and B ~ C.
        const int perFile=8;
        var best=new List<PicturePair>?[sorted.Length];
        void Add(int i,PicturePair pair)
        {
            var list=best[i]??=new(perFile);
            int n=list.Count;
            if(n==perFile&&pair.Score<=list[n-1].Score)return;
            if(n==perFile)list.RemoveAt(--n);
            while(n>0&&list[n-1].Score<pair.Score)n--;
            list.Insert(n,pair);
        }
        for(int i=0;i<sorted.Length;i++)
        {
            stop.ThrowIfCancellationRequested();
            var (first,a)=sorted[i];
            for(int j=i+1;j<sorted.Length;j++)
            {
                if((j&63)==0)stop.ThrowIfCancellationRequested();
                var (second,b)=sorted[j];
                if(b.Aspect>a.Aspect*PicturePrint.MaxAspectChange)break;
                double score=a.Compare(b);
                if(score<91)continue;
                if(best[i] is {Count:perFile} left&&best[j] is {Count:perFile} right&&
                    left[^1].Score>=score&&right[^1].Score>=score)continue;
                var pair=new PicturePair(first,second,score);
                Add(i,pair);Add(j,pair);
                Marked.Add(first);Marked.Add(second);
            }
        }
        Pairs.AddRange(best.OfType<List<PicturePair>>().SelectMany(pairs=>pairs)
            .Distinct().OrderByDescending(pair=>pair.Score));
        foreach(var pair in Pairs)
        {
            stop.ThrowIfCancellationRequested();
            var left=Prints[pair.First];var right=Prints[pair.Second];
            pair.Regions=left.Differences(right);
            pair.DifferentMatte=left.HasDifferentMatte(right);
            if(pair.Regions.Length==0&&!pair.DifferentMatte)
                (pair.ToneDirection,pair.Regions)=left.ToneShift(right);
        }
    }
}
