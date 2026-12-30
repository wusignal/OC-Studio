namespace OCStudio.Core;

internal sealed partial class PicturePrint
{
    // Retain only brightness for the denser pass. Decisions about original file identity
    // never use these samples. The second pass is reserved for visually similar pairs.
    const int Side=Edge*2;
    readonly ushort[] tones;
    static ushort[] ReadTones(Pixels source)
    {
        var samples=Sample(source.Bgra,source.Width,source.Height,Side);
        var values=new ushort[Side*Side];
        for(int i=0,j=0;i<values.Length;i++,j+=4)
            values[i]=(ushort)(19*samples[j]+183*samples[j+1]+54*samples[j+2]);
        return values;
    }

    public bool HasDifferentMatte(PicturePrint other)=>transparent!=other.transparent;

    // +/- describes the second preview relative to the first. Count a small brightness
    // change only when adjacent samples agree in direction. Reject mottled compression
    // noise, alpha-only changes and single isolated pixels.
    public (int Direction,Difference[] Boxes) ToneShift(PicturePrint other)
    {
        if(HasDifferentMatte(other)||tones.AsSpan().SequenceEqual(other.tones))return (0,[]);
        // Small chroma shifts spread over the whole image are common after JPEG/WebP
        // conversion. Do not draw a box for incidental rounding in one color channel.
        int colored=0,visible=0;
        for(int j=0;j<fine.Length;j+=4)
        {
            if(fine[j+3]<40||fine[j+3]!=other.fine[j+3])continue;
            visible++;
            int db=fine[j]-other.fine[j],dg=fine[j+1]-other.fine[j+1],dr=fine[j+2]-other.fine[j+2];
            if(db!=dg||dr!=dg)colored++;
        }
        bool varyingColor=colored>visible*.08;
        var field=new sbyte[Side*Side];
        int valid=0,up=0,down=0,strong=0,weight=0;
        for(int y=0,i=0;y<Side;y++)
        for(int x=0;x<Side;x++,i++)
        {
            // Even 255 -> 254 changes premultiplied RGB. The coarser matte
            // flag intentionally tolerates it, but exposure estimates must not.
            int p=4*((y/2)*Edge+x/2);
            if(fine[p+3]<40||fine[p+3]!=other.fine[p+3])continue;
            valid++;
            // Subtract *before* rounding. Two equal-brightness colors can straddle an
            // integer boundary even when their weighted difference is less than 0.5.
            int raw=other.tones[i]-tones[i];
            if(Math.Abs(raw)<=128)continue;
            int blue=other.fine[p]-fine[p],green=other.fine[p+1]-fine[p+1],red=other.fine[p+2]-fine[p+2];
            if(!ConsistentChannels(blue,green,red))continue;
            int diff=Math.Sign(raw)*((Math.Abs(raw)+128)>>8);
            if(diff is >20 or <-20){strong++;continue;}
            weight+=Math.Abs(diff);
            field[i]=(sbyte)diff;
            if(diff>0)up++;else down++;
        }
        if(valid<32||Math.Max(up,down)<9)return (0,[]);
        // A global one-level shift remains meaningful even though no single region stands out.
        if(Math.Max(up,down)>=valid*.72&&Math.Min(up,down)+strong<=valid*.015&&
            (!varyingColor||weight>=3*(up+down)))
            return (up>down?1:-1,[]);
        bool noisy=varyingColor||Math.Min(up,down)+strong>valid*.025||Width!=other.Width||Height!=other.Height;
        return Regions(field,Side,Side,noisy,weight,up+down,default);
    }

    static bool ConsistentChannels(int b,int g,int r)
    {
        int low=Math.Min(b,Math.Min(g,r)),high=Math.Max(b,Math.Max(g,r));
        return (low>=0||high<=0)&&high-low<=3&&(b==0?1:0)+(g==0?1:0)+(r==0?1:0)<2;
    }

    // The 96x96 pass can average out a tiny but coherent change. Check only aligned,
    // otherwise very clean previews at the larger size already decoded for linework.
    public static (int Direction,Difference[] Boxes) FaintShift(Pixels first,Pixels second,CancellationToken token)
    {
        int w=first.Width,h=first.Height;
        if(w!=second.Width||h!=second.Height||w<32||h<32||w>1024||h>1024)return (0,[]);
        var a=first.Bgra;var b=second.Bgra;
        if(a.Length!=w*h*4||b.Length!=a.Length||a.AsSpan().SequenceEqual(b))return (0,[]);
        var field=new sbyte[w*h];
        int up=0,down=0,other=0,visible=0,total=0;
        for(int y=0;y<h;y++)
        {
            token.ThrowIfCancellationRequested();
            for(int i=y*w;i<(y+1)*w;i++)
            {
                int p=i*4;
                if(a[p+3]!=b[p+3]){other++;continue;}
                if(a[p+3]<40)continue;
                visible++;
                int db=b[p]-a[p],dg=b[p+1]-a[p+1],dr=b[p+2]-a[p+2];
                if((db|dg|dr)==0)continue;
                int low=Math.Min(db,Math.Min(dg,dr)),high=Math.Max(db,Math.Max(dg,dr));
                // Require an actual brightness change, with agreement in at least two channels.
                int raw=19*db+183*dg+54*dr;
                if(!ConsistentChannels(db,dg,dr)||low< -8||high>8||Math.Abs(raw)<=128)
                {
                    other++;continue;
                }
                int diff=Math.Sign(raw)*((Math.Abs(raw)+128)>>8);
                field[i]=(sbyte)diff;total+=Math.Abs(diff);
                if(diff>0)up++;else down++;
            }
        }
        int changes=up+down;
        if(changes<16||Math.Min(up,down)>changes*.01||other>changes*.12)return (0,[]);
        if(changes>=visible*.68&&FitsExposure(a,b,up>down,token))return (up>down?1:-1,[]);
        if(changes>visible*.12)return (0,[]);
        return Regions(field,w,h,false,total,changes,token);
    }

    // A one-percent exposure adjustment changes different colors by different amounts.
    // Accept only a single gain that explains many levels across all three channels.
    static bool FitsExposure(byte[] a,byte[] b,bool brighter,CancellationToken token)
    {
        if(brighter)(a,b)=(b,a);
        long norm=0,loss=0;
        Span<bool> levels=stackalloc bool[256];levels.Clear();
        int distinct=0;
        for(int p=0;p<a.Length;p+=4)
        {
            if(a[p+3]<40||a[p+3]!=b[p+3])continue;
            for(int c=p;c<p+3;c++)
            {
                int v=a[c];norm+=v*v;loss+=v*(v-b[c]);
                if(!levels[v]){levels[v]=true;distinct++;}
            }
        }
        token.ThrowIfCancellationRequested();
        if(distinct<24||norm==0||loss<=0)return false;
        double gain=loss/(double)norm;
        int channels=0,missed=0;
        for(int p=0;p<a.Length;p+=4)
        {
            if(a[p+3]<40||a[p+3]!=b[p+3])continue;
            for(int c=p;c<p+3;c++)
            {
                channels++;
                if(Math.Abs((a[c]-b[c])-a[c]*gain)>.65)missed++;
            }
        }
        return missed<=channels*.025;
    }

    static (int Direction,Difference[] Boxes) Regions(sbyte[] field,int w,int h,bool noisy,int weight,int changes,CancellationToken token)
    {
        var mask=new sbyte[field.Length];
        int radius=noisy?2:1,required=noisy?23:8;
        for(int y=radius;y<h-radius;y++)
        {
            token.ThrowIfCancellationRequested();
            for(int x=radius;x<w-radius;x++)
            {
                int pos=y*w+x,sign=Math.Sign(field[pos]);
                if(sign==0)continue;
                int same=0,opposite=0,energy=0;
                for(int dy=-radius;dy<=radius;dy++)
                for(int dx=-radius;dx<=radius;dx++)
                {
                    int amount=field[pos+dy*w+dx]*sign;
                    if(amount>0){same++;energy+=amount;}
                    else if(amount<0)opposite++;
                }
                if(same>=required&&opposite==0&&(!noisy||energy>=same*4))
                    mask[pos]=(sbyte)sign;
            }
        }
        int dominant=0,largest=0;
        var found=new List<(int Area,int Sign,Difference Box)>();
        var pending=new Queue<int>();
        for(int i=0;i<mask.Length;i++)
        {
            int sign=mask[i];
            if(sign==0)continue;
            int left=w,top=h,right=0,bottom=0,count=0;
            pending.Enqueue(i);mask[i]=0;
            while(pending.TryDequeue(out int p))
            {
                int x=p%w,y=p/w;count++;
                left=Math.Min(x,left);right=Math.Max(x,right);
                top=Math.Min(y,top);bottom=Math.Max(y,bottom);
                for(int yy=y-1;yy<=y+1;yy++)
                for(int xx=x-1;xx<=x+1;xx++)
                {
                    int next=yy*w+xx;
                    if(mask[next]!=sign)continue;
                    mask[next]=0;pending.Enqueue(next);
                }
            }
            if(count<(noisy?16:4))continue;
            if(count>largest){largest=count;dominant=sign;}
            var box=new Difference((left-radius)/(double)w,(top-radius)/(double)h,
                (right+radius+1d)/w,(bottom+radius+1d)/h);
            found.Add((count,sign,box));
        }
        if(largest==0)return (0,[]);
        if(!noisy&&weight<3*changes&&largest*6<changes)return (0,[]);
        return (dominant,found.Where(r=>r.Sign==dominant).OrderByDescending(r=>r.Area).Take(5).Select(r=>r.Box).ToArray());
    }
}
