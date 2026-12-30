namespace OCStudio.Core;

// A thin line covering only a fraction of a coarse sample can vanish completely in
// the 48x48 comparison. Revisit ambiguous pairs at a larger scale and look for
// coherent detail on an otherwise smooth background. All coordinates are preview-only.
internal sealed record FineDetail(int Width,int Height,byte[] Mask)
{
    static int Distance(byte[] a,int p,byte[] b,int q)
        =>Math.Max(Math.Max(Math.Abs(a[p]-b[q]),Math.Abs(a[p+1]-b[q+1])),
           Math.Max(Math.Abs(a[p+2]-b[q+2]),Math.Abs(a[p+3]-b[q+3])));

    public static FineDetail? Find(Pixels first,Pixels second,CancellationToken token)
    {
        int w=first.Width,h=first.Height;
        if(w!=second.Width||h!=second.Height||w<32||h<32||w>1024||h>1024)return null;
        var a=first.Bgra;var b=second.Bgra;
        if(a.Length!=4*w*h||b.Length!=a.Length||a.AsSpan().SequenceEqual(b))return null;
        int stride=w*4;
        int size=Math.Max(1,(Math.Max(w,h)+255)/256);
        int mw=(w+size-1)/size,mh=(h+size-1)/size;
        var left=new byte[mw*mh];var right=new byte[mw*mh];
        int extraA=0,extraB=0;
        ReadOnlySpan<int> around=[-stride,stride,-4,4,-stride-4,-stride+4,stride-4,stride+4];
        for(int y=2;y<h-2;y++)
        {
            token.ThrowIfCancellationRequested();
            for(int x=2;x<w-2;x++)
            {
                int i=y*stride+x*4;
                if(Distance(a,i,b,i)<13)continue;
                int ea=0,eb=0,support=0;
                foreach(int d in around)
                {
                    ea=Math.Max(ea,Distance(a,i,a,i+d));
                    eb=Math.Max(eb,Distance(b,i,b,i+d));
                    if(Distance(a,i+d,b,i+d)>=8)support++;
                }
                if(support<2||Math.Max(ea,eb)<10||Math.Min(ea,eb)>4)continue;
                // Ringing adjacent to an existing edge must not be marked as a new line.
                var plain=ea<eb?a:b;
                bool smooth=true;
                foreach(int d in around)
                    if(Distance(plain,i,plain,i+2*d)>6){smooth=false;break;}
                if(!smooth)continue;
                // JPEG block ringing can reach well beyond the immediate neighbors.
                // Count only detail independently visible away from the source contour.
                for(int row=Math.Max(0,y-10);smooth&&row<=Math.Min(h-1,y+10);row+=2)
                for(int col=Math.Max(0,x-10);col<=Math.Min(w-1,x+10);col+=2)
                    if(Distance(plain,i,plain,row*stride+4*col)>17){smooth=false;break;}
                if(!smooth)continue;
                int index=y/size*mw+x/size;
                if(ea>eb){left[index]++;extraA++;}
                else{right[index]++;extraB++;}
            }
        }
        int major=Math.Max(extraA,extraB),minor=Math.Min(extraA,extraB);
        // A single long one-pixel line scales with the edge, not the area.
        int minimum=Math.Max(22,Math.Min(w*h/600,Math.Max(w,h)/2));
        if(major<minimum||minor*3>major)return null;
        var cells=extraA>extraB?left:right;
        int count=0;
        var mask=new byte[cells.Length];
        for(int y=0;y<mh;y++)
        for(int x=0;x<mw;x++)
        {
            int i=y*mw+x;
            if(cells[i]==0)continue;
            int near=0;
            for(int row=Math.Max(0,y-1);row<=Math.Min(mh-1,y+1);row++)
            for(int col=Math.Max(0,x-1);col<=Math.Min(mw-1,x+1);col++)near+=cells[row*mw+col];
            // At 1:1 a single-pixel diagonal has exactly two neighbors and its center.
            if(near<(size==1?3:4))continue;
            mask[i]=1;count++;
        }
        return count>=Math.Max(12,mw*mh/370)?new(mw,mh,mask):null;
    }
}
