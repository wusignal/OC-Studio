using OCStudio.Core;

internal static class SimilarityChecks
{
    // Synthetic transparency, color and compression cases. No dependency on a user's archive.
    static Pixels Pattern(int edge,int matte=-1,bool alternate=false,int noise=0,bool blank=false)
    {
        var random=new Random(11);
        byte[] bytes=new byte[edge*edge*4];
        for(int i=0;i<edge*edge;i++)
        {
            double x=(i%edge+.5)/edge,y=(i/edge+.5)/edge;
            if(alternate)x=1-x;
            bool foreground=!blank&&((x-.29)*(x-.29)+(y-.42)*(y-.42)<.065||x>.38&&x<.62&&y>.4&&y<.8);
            int alpha=foreground||matte>=0?255:0;
            int ripple=noise==0?0:random.Next(-noise,noise+1);
            for(int c=0;c<3;c++)
            {
                double color=foreground?40+x*96+y*25+36*c:Math.Max(0,matte);
                bytes[i*4+c]=(byte)Math.Clamp((int)color+ripple,0,alpha);
            }
            bytes[i*4+3]=(byte)alpha;
        }
        return new(edge,edge,bytes);
    }

    public static void Run(string folder,Action<bool,string> check)
    {
        var art=new PicturePrint(Pattern(256));
        double Score(Pixels p)=>art.Compare(new PicturePrint(p));
        check(Score(Pattern(256))==100,"same visual content");
        check(Score(Pattern(141,255,noise:9))>=91,"white matte, quantization and resize");
        check(Score(Pattern(193,0,noise:12))>=91,"black matte and resampling");
        check(Score(Pattern(53))>=91,"thumbnail version");
        check(Score(Pattern(256,255,true))==0,"different shapes on the same background");
        check(Score(Pattern(256) with{OriginalWidth=512,OriginalHeight=256})==0,"incompatible aspect");
        var blank=new PicturePrint(Pattern(50,255,blank:true));
        check(blank.Compare(blank)==0,"solid canvas is not evidence");
        var set=new SimilarPictures();
        for(int i=0;i<26;i++)
        {
            string file=Path.Join(folder,$"copy-{i}.png");
            File.WriteAllBytes(file,[i==0?(byte)1:(byte)0]);
            set.Prints.Add(new Media(new FileInfo(file),file,Area.Art),i!=25?art:blank);
        }
        set.Match(default);
        check(set.Marked.Count==25&&set.Pairs.Count<=25*8&&set.Pairs.All(p=>p.First!=p.Second),
            "bounded direct comparisons retain every marked item");
        set.ConfirmCopies(default).GetAwaiter().GetResult();
        check(set.Pairs.Any(p=>p.SameContent)&&set.Pairs.Any(p=>!p.SameContent)
             &&set.Pairs.All(p=>p.SameContent==(p.First.NameOnDisk!="copy-0.png"&&p.Second.NameOnDisk!="copy-0.png")),
             "identical preview and length alone do not prove identical files");
        check(art.Differences(art).Length==0,"identical preview has no marked changes");
        var local=Pattern(256);
        for(int y=91;y<111;y++)
            for(int x=50;x<62;x++)local.Bgra[(y*256+x)*4]=242;
        var variant=new PicturePrint(local);
        check(art.Compare(variant)>=91&&art.Differences(variant).Any(r=>r.Left<=.22&&r.Right>=.22&&r.Top<=.39&&r.Bottom>=.39),
            "preserve a small local variant and indicate its location");
        var spot=Pattern(256);
        for(int y=0;y<92;y++)
            for(int x=172;x<256;x++)spot.Bgra[(y*256+x)*4+3]=255;
        check(art.Compare(new PicturePrint(spot))==0,"opaque black cannot disappear into transparent background");
        var ink=Pattern(125);
        for(int i=0;i<ink.Bgra.Length;i+=4)ink.Bgra[i]=ink.Bgra[i+1]=ink.Bgra[i+2]=0;
        var linework=new PicturePrint(ink);
        check(linework.Compare(new PicturePrint(ink))==100,"black linework on transparent background remains comparable");
        var many=new SimilarPictures();
        for(int n=0;n<12;n++)
        {
            string file=Path.Join(folder,$"variant-{n}.png");
            File.WriteAllBytes(file,[(byte)Math.Min(n,10)]);
            many.Prints.Add(new Media(new FileInfo(file),file,Area.Art),art);
        }
        many.Match(default);
        many.ConfirmCopies(default).GetAwaiter().GetResult();
        check(many.Pairs.Count(p=>p.SameContent)==1&&many.Pairs[0].SameContent
            &&many.Pairs[0].First.NameOnDisk=="variant-10.png"&&many.Pairs[0].Second.NameOnDisk=="variant-11.png",
            "exact copies beyond the visual candidate cap are retained and sorted first");
        var source=Pattern(192,180);
        var reference=new PicturePrint(source);
        var slightTint=(byte[])source.Bgra.Clone();
        for(int y=128;y<144;y++)for(int x=80;x<96;x++)slightTint[(y*192+x)*4+1]--;
        check(reference.ToneShift(new PicturePrint(source with{Bgra=slightTint})).Direction==0,
            "a local single-channel shift is not mistaken for changed brightness");
        PicturePrint Matte(byte alpha)
        {
            var data=new byte[192*192*4];
            for(int y=0;y<192;y++)for(int x=0;x<192;x++)
            {
                int p=(y*192+x)*4;
                int value=(x/32+y/32)%2==0?200:230;
                data[p]=data[p+1]=data[p+2]=(byte)((value*alpha+127)/255);
                data[p+3]=alpha;
            }
            return new PicturePrint(new(192,192,data));
        }
        check(Matte(255).ToneShift(Matte(254)).Direction==0,"near-opaque alpha changes alone do not imply dimming");
        PicturePrint Shift(int amount,bool local=false,bool noise=false)
        {
            var pixels=(byte[])source.Bgra.Clone();var random=new Random(42);
            for(int i=0;i<192*192;i++)
            {
                if(local&&(i%192 is <80 or >105 || i/192 is <130 or >147))continue;
                int change=noise?random.Next(-amount,amount+1):amount;
                for(int c=0;c<3;c++)pixels[4*i+c]=(byte)Math.Clamp(pixels[4*i+c]+change,0,255);
            }
            return new PicturePrint(source with{Bgra=pixels});
        }
        var dim=Shift(-1);
        check(reference.Compare(dim)>=91&&reference.ToneShift(dim) is (-1,{Length:0})&&dim.ToneShift(reference).Direction==1,
             "one-level brightness shift is similar and explicitly distinguished");
        var tiny=Shift(-1,true);
        var region=reference.ToneShift(tiny);
        check(reference.Compare(tiny)>=91&&region.Direction==-1&&region.Boxes.Length==1&&
              region.Boxes.Any(b=>b.Left<=.48&&b.Right>=.48&&b.Top<=.71&&b.Bottom>=.71),
              "one-level local dimming is localized without calling it identical");
        var speckle=Shift(4,noise:true);
        check(reference.Compare(speckle)>=91&&reference.ToneShift(speckle).Direction==0,
            "mixed-sign quantization fluctuations do not produce a false tone warning");
        check(art.ToneShift(new PicturePrint(Pattern(256,255))).Direction==0,"transparent matte is not a brightness change");
        PicturePrint Chroma((int b,int g,int r) first,(int b,int g,int r) second)
        {
            var chips=new byte[192*192*4];
            for(int y=0;y<192;y++)for(int x=0;x<192;x++)
            {
                var color=(x/32+y/32)%2==0?first:second;
                int p=4*(y*192+x);
                chips[p]=(byte)color.b;chips[p+1]=(byte)color.g;chips[p+2]=(byte)color.r;chips[p+3]=255;
            }
            return new PicturePrint(new(192,192,chips));
        }
        var original=Chroma((221,154,114),(90,131,99));
        var jpeg=Chroma((220,154,113),(90,131,98));
        check(original.Compare(jpeg)>=91&&original.ToneShift(jpeg).Direction==0,
            "luma rounding in two JPEG color patches is not a local edit");
        check(Chroma((218,145,108),(87,128,120)).ToneShift(Chroma((216,144,106),(85,127,119))).Direction==0,
            "widespread slight chromatic shifts are not uniform dimming");
        var marked=(byte[])source.Bgra.Clone();
        for(int x=0;x<192;x++)
        for(int y=0;y<192;y++)
            if((x+y)%29==0)marked[(y*192+x)*4+2]-=28;
        var texture=source with{Bgra=marked};
        check(FineDetail.Find(source,texture,default) is { } mask&&mask.Mask.Count(x=>x!=0)>100,
            "fine diagonal marks on a smooth area remain locatable");
        check(FineDetail.Find(source,source,default)==null&&FineDetail.Find(source,Pattern(192,180,noise:5),default)==null,
            "identical previews and slight noise have no fine structure overlay");
        check(FineDetail.Find(source,Pattern(110,180),default)==null,"no pixel alignment claims on different raster sizes");
        var ringing=(byte[])source.Bgra.Clone();
        for(int y=8;y<184;y++)
        for(int x=8;x<184;x++)
        {
            int i=4*(y*192+x);
            if(Math.Abs(source.Bgra[i]-source.Bgra[i-8*4])>25&&(x%4==2||x%4==3))
                ringing[i]-=22;
        }
        check(FineDetail.Find(source,source with{Bgra=ringing},default)==null,"ignore ringing bands close to original contours");
        var large=Pattern(768,180);
        var ruled=(byte[])large.Bgra.Clone();
        for(int x=0;x<768;x++)ruled[(690*768+x)*4+2]-=28;
        check(FineDetail.Find(large,large with{Bgra=ruled},default) is { } single&&
            single.Mask.Count(n=>n>0)>160,"one-pixel line remains visible at the 768-pixel review scale");
        var banner=new Pixels(768,384,large.Bgra.AsSpan(0,768*384*4).ToArray());
        var micro=(byte[])banner.Bgra.Clone();
        for(int y=260;y<268;y++)for(int x=650;x<660;x++)for(int c=0;c<3;c++)
            micro[(y*768+x)*4+c]--;
        var faint=banner with{Bgra=micro};
        var faintResult=PicturePrint.FaintShift(banner,faint,default);
        check(faintResult.Direction==-1&&faintResult.Boxes.Length==1&&
            faintResult.Boxes.Any(b=>b.Left<655d/768&&b.Right>655d/768&&b.Top<264d/384&&b.Bottom>264d/384)&&
            PicturePrint.FaintShift(faint,banner,default).Direction==1,
            "mark a 10 by 8 patch darkened by just one level on a wide preview, in either order");
        var colored=(byte[])banner.Bgra.Clone();
        for(int j=0;j<colored.Length;j+=4)colored[j+1]=(byte)(38+(j/4)%190);
        var adjusted=(byte[])colored.Clone();
        for(int j=0;j<adjusted.Length;j++)if(j%4!=3)adjusted[j]=(byte)Math.Round(adjusted[j]*.99);
        var vivid=banner with{Bgra=colored};
        var lowered=banner with{Bgra=adjusted};
        check(PicturePrint.FaintShift(vivid,lowered,default) is (-1,{Length:0})&&
            PicturePrint.FaintShift(lowered,vivid,default) is (1,{Length:0}),
            "one percent gain change with different RGB amounts remains distinct");
        var flecks=(byte[])banner.Bgra.Clone();
        for(int p=30;p<flecks.Length/4;p+=571)for(int c=0;c<3;c++)flecks[p*4+c]--;
        check(PicturePrint.FaintShift(banner,banner with{Bgra=flecks},default).Direction==0&&
            PicturePrint.FaintShift(source,Pattern(192,180,noise:5),default).Direction==0,
            "reject scattered one-level noise and random compression-like fluctuations in the detail pass");
        var tint=(byte[])banner.Bgra.Clone();
        for(int y=260;y<268;y++)for(int x=650;x<660;x++)tint[(y*768+x)*4+1]--;
        check(PicturePrint.FaintShift(banner,banner with{Bgra=tint},default).Direction==0,
            "single-channel tint is not evidence of local brightness editing");
        bool cancelled=false;
        try{PicturePrint.FaintShift(banner,faint,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"larger detail verification responds to cancellation");
        cancelled=false;
        try{set.Match(new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"cancellable matching");
    }
}
