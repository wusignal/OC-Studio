namespace OCStudio.Core;

internal static partial class Psd
{
    internal sealed partial class LayerCanvas
    {
        // Intermediate surfaces use straight alpha. Only the final WriteableBitmap
        // buffer is premultiplied. Solo previews deliberately ignore the backdrop.
        public Pixels Render(Stream input,IReadOnlySet<int> hidden,int? solo,CancellationToken stop=default)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            stop.ThrowIfCancellationRequested();
            var target=Surface();
            try
            {
                if(solo is int id)
                {
                    var item=doc.Items.FirstOrDefault(i=>i.Id==id)??throw new ArgumentException("找不到图层。");
                    Paint(input,[item],hidden,target,stop,0,true);
                }
                else Paint(input,doc.Roots,hidden,target,stop,0,false);
                for(int i=0;i<target.Data.Length;i+=4)
                {
                    int alpha=target.Data[i+3];
                    if(alpha==255)continue;
                    for(int c=0;c<3;c++)target.Data[i+c]=(byte)((target.Data[i+c]*alpha+127)/255);
                }
                return new(width,height,target.Data,doc.Width,doc.Height);
            }
            catch{target.Clear();throw;}
        }
        Tile Surface()=>new(new Bounds(0,0,width,height),new byte[width*height*4]);

        void Paint(Stream input,Layer[] layers,IReadOnlySet<int> hidden,Tile dest,CancellationToken stop,int depth,bool isolate)
        {
            Require((long)(depth+1)*width*height*4<=128*1024*1024,"此图层组超出分层预览的内存上限。");
            Tile? clipping=null;
            int groupOpacity=255;
            string groupBlend="norm";
            void FlushClip()
            {
                if(clipping==null)return;
                Over(clipping,dest,groupBlend,groupOpacity,false,stop);
                clipping.Clear();
                clipping=null;
            }
            try
            {
                for(int i=0;i<layers.Length;i++)
                {
                    stop.ThrowIfCancellationRequested();
                    var layer=layers[i];
                    bool clipped=layer.Clipped&&!isolate;
                    bool isBase=!clipped&&i+1<layers.Length&&layers[i+1].Clipped;
                    if(!clipped)FlushClip();
                    if(!isolate&&hidden.Contains(layer.Id)||!layer.Drawable||layer.Opacity==0||layer.Fill==0)continue;
                    if(clipped&&clipping==null)continue;
                    int opacity=(layer.Opacity*layer.Fill+127)/255;
                    if(isBase)
                    {
                        // Composite the clipping stack once. The clipped layers
                        // change color inside the base, never its coverage.
                        Require((long)(depth+2)*width*height*4<=128*1024*1024,"此图层组超出分层预览的内存上限。");
                        clipping=Surface();groupOpacity=opacity;groupBlend=layer.Blend;
                    }
                    if(layer.IsGroup&&!clipped&&!isBase&&layer.Mask==null&&layer.Blend=="pass"&&opacity==255)
                    {
                        Paint(input,layer.Children,hidden,dest,stop,depth,false);
                        continue;
                    }
                    var src=layer.IsGroup?Surface():GetPixels(input,layer,stop);
                    try
                    {
                        if(layer.IsGroup)
                        {
                            Paint(input,layer.Children,hidden,src,stop,depth+(clipping==null?1:2),false);
                            ApplyMask(input,layer,src,stop);
                        }
                        Over(src,clipping??dest,isolate||isBase?"norm":layer.Blend,isBase?255:opacity,clipped,stop);
                    }
                    finally{if(!cached.ContainsKey(layer.Id))src.Clear();}
                }
                FlushClip();
            }
            finally{clipping?.Clear();}
        }

        static int Mul(int a,int b)=>(a*b+127)/255;
        static int Overlay(int a,int b)=>a<128?Mul(2*a,b):255-Mul(2*(255-a),255-b);
        static int Soft(int b,int s)
        {
            double d=b/255d,t=s/255d;
            double light=d<=.25?((16*d-12)*d+4)*d:Math.Sqrt(d);
            return (int)Math.Round(255*(t<=.5?d-(1-2*t)*d*(1-d):d+(2*t-1)*(light-d)));
        }
        static int Mix(string mode,int d,int s)=>mode switch
        {
            "mul "=>Mul(d,s),"scrn"=>255-Mul(255-d,255-s),
            "over"=>Overlay(d,s),"hLit"=>Overlay(s,d),"sLit"=>Soft(d,s),
            "dark"=>Math.Min(d,s),"lite"=>Math.Max(d,s),
            "lddg"=>Math.Min(255,d+s),"lbrn"=>Math.Max(0,d+s-255),
            "div "=>d==0?0:s==255?255:Math.Min(255,(d*255+(255-s)/2)/(255-s)),
            "idiv"=>d==255?255:s==0?0:255-Math.Min(255,((255-d)*255+s/2)/s),
            "diff"=>Math.Abs(d-s),"smud"=>d+s-2*Mul(d,s),_=>s
        };
        static void ColorBlend(ReadOnlySpan<byte> d,ReadOnlySpan<byte> s,Span<byte> output)
        {
            static double Lum(ReadOnlySpan<byte> x)=>.11*x[0]+.59*x[1]+.30*x[2];
            double target=Lum(d),delta=target-Lum(s);
            double min=Math.Min(s[0],Math.Min(s[1],s[2]))+delta;
            double max=Math.Max(s[0],Math.Max(s[1],s[2]))+delta;
            double scale=min<0?target/(target-min):max>255?(255-target)/(max-target):1;
            for(int c=0;c<3;c++)output[c]=(byte)Math.Clamp(Math.Round(target+(s[c]+delta-target)*scale),0,255);
        }
        static void Over(Tile source,Tile dest,string mode,int opacity,bool clipped,CancellationToken stop)
        {
            var r=source.Box;var s=source.Data;var d=dest.Data;
            bool normal=mode is "norm" or "pass";
            Span<byte> rgb=stackalloc byte[3];
            for(int y=0;y<r.Height;y++)
            {
                stop.ThrowIfCancellationRequested();
                int n=dest.Index(r.Left,y+r.Top),m=y*r.Width*4;
                for(int x=0;x<r.Width;x++,n+=4,m+=4)
                {
                    int sa=Mul(s[m+3],opacity);
                    if(sa==0)continue;
                    int da=d[n+3];
                    if(clipped)
                    {
                        if(da==0)continue;
                        if(mode=="colr")ColorBlend(d.AsSpan(n,3),s.AsSpan(m,3),rgb);
                        for(int c=0;c<3;c++)
                        {
                            int bottom=d[n+c],top=s[m+c];
                            int color=normal?top:mode=="colr"?rgb[c]:Mix(mode,bottom,top);
                            d[n+c]=(byte)((color*sa+bottom*(255-sa)+127)/255);
                        }
                        continue;
                    }
                    if(da==0||normal&&sa==255)
                    {
                        d[n]=s[m];d[n+1]=s[m+1];d[n+2]=s[m+2];d[n+3]=(byte)sa;continue;
                    }
                    int under=Mul(da,255-sa),alpha=sa+under;
                    if(mode=="colr")ColorBlend(d.AsSpan(n,3),s.AsSpan(m,3),rgb);
                    for(int c=0;c<3;c++)
                    {
                        int top=s[m+c],baseValue=d[n+c];
                        if(!normal)
                        {
                            var blend=mode=="colr"?rgb[c]:Mix(mode,baseValue,top);
                            top=((255-da)*top+da*blend+127)/255;
                        }
                        d[n+c]=(byte)((sa*top+under*baseValue+alpha/2)/alpha);
                    }
                    d[n+3]=(byte)alpha;
                }
            }
        }
    }
}
