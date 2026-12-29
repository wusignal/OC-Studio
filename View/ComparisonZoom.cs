namespace OCStudio;

sealed partial class StudioWindow
{
    // Use image coordinates, not window coordinates. The same subject stays under
    // the lens on both sides even when the letterboxing or preview dimensions differ.
    sealed class ComparisonZoom(StudioWindow owner,PicturePair pair,Button toggle,CancellationToken token)
    {
        sealed record Pane(Grid Viewport,CompositeTransform Transform,double Aspect,Action Sharpen);
        readonly List<Pane> panes=[];
        Storyboard? motion;
        Point? center;
        const double factor=3;

        public Grid Attach(Image image,FrameworkElement overlay,Media file,PicturePrint print)
        {
            var scale=new CompositeTransform();
            var scene=new Grid{RenderTransform=scale};
            Put(scene,image);Put(scene,overlay);
            var clip=new RectangleGeometry();
            var viewport=new Grid{Clip=clip,Background=owner.Fill(MColors.Transparent)};
            Put(viewport,scene);
            bool loading=false;
            async Task Sharpen()
            {
                const int edge=1600;
                if(loading||token.IsCancellationRequested||Math.Max(print.Width,print.Height)<=900)return;
                if(image.Source is BitmapSource source&&Math.Max(source.PixelWidth,source.PixelHeight)>=edge)return;
                loading=true;
                try
                {
                    var bitmap=await owner.Thumb(file,edge,token);
                    if(!token.IsCancellationRequested&&!owner.closed)image.Source=bitmap;
                }
                catch(OperationCanceledException){}
                catch(Exception ex){Program.Trace("comparison detail unavailable "+ex.Message);}
                finally{loading=false;}
            }
            var pane=new Pane(viewport,scale,print.Aspect,()=>_=Sharpen());
            panes.Add(pane);
            viewport.SizeChanged+=(_,e)=>{
                if(token.IsCancellationRequested)return;
                clip.Rect=new(0,0,e.NewSize.Width,e.NewSize.Height);
                Apply(false);
            };
            viewport.Tapped+=(_,e)=>{
                if(token.IsCancellationRequested||image.Source==null)return;
                e.Handled=true;
                if(center!=null){Set(null);return;}
                var p=e.GetPosition(viewport);
                var rect=ImageBounds(pane);
                if(rect.Width>0&&rect.Height>0&&rect.Contains(p))
                    Set(new((p.X-rect.X)/rect.Width,(p.Y-rect.Y)/rect.Height));
            };
            return viewport;
        }

        public void Toggle()
        {
            if(center!=null){Set(null);return;}
            if(pair.Regions.Length>0)
            {
                var r=pair.Regions[0];
                Set(new((r.Left+r.Right)/2,(r.Top+r.Bottom)/2));return;
            }
            var aim=new Point(.5,.5);
            if(pair.Detail is FineDetail map)
            {
                double nearest=double.MaxValue;
                for(int i=0;i<map.Mask.Length;i++)
                {
                    if(map.Mask[i]==0)continue;
                    double x=(i%map.Width+.5)/map.Width,y=(i/map.Width+.5)/map.Height;
                    double distance=(x-.5)*(x-.5)+(y-.5)*(y-.5);
                    if(distance<nearest){nearest=distance;aim=new(x,y);}
                }
            }
            Set(aim);
        }

        void Set(Point? focus)
        {
            if(token.IsCancellationRequested||owner.closed)return;
            center=focus;
            toggle.Content=center!=null?"还原预览":"同步放大";
            Apply(owner.Animations);
            if(center!=null)foreach(var pane in panes)pane.Sharpen();
        }

        static Rect ImageBounds(Pane pane)
        {
            double width=pane.Viewport.ActualWidth,height=pane.Viewport.ActualHeight;
            double w=Math.Min(width,height*pane.Aspect),h=w/pane.Aspect;
            return new((width-w)*.5,(height-h)*.5,w,h);
        }

        void Apply(bool animate)
        {
            var from=panes.Select(p=>(p.Transform.ScaleX,p.Transform.TranslateX,p.Transform.TranslateY)).ToArray();
            motion?.Stop();motion=null;
            var story=animate?new Storyboard():null;
            var focus=center??new Point(.5,.5);
            double zoom=center!=null?factor:1;
            static double Shift(double point,double length,double available,double zoom)
            {
                var limit=Math.Max(0,(length*zoom-available)*.5);
                return Math.Clamp((.5-point)*length*zoom,-limit,limit);
            }
            for(int i=0;i<panes.Count;i++)
            {
                var pane=panes[i];
                var area=ImageBounds(pane);
                double w=pane.Viewport.ActualWidth,h=pane.Viewport.ActualHeight;
                var t=pane.Transform;
                t.CenterX=w*.5;t.CenterY=h*.5;
                t.ScaleX=t.ScaleY=zoom;
                t.TranslateX=Shift(focus.X,area.Width,w,zoom);
                t.TranslateY=Shift(focus.Y,area.Height,h,zoom);
                if(story==null)continue;
                void Track(string name,double start,double end)
                {
                    if(Math.Abs(start-end)<.0001)return;
                    var move=new DoubleAnimation{From=start,To=end,Duration=TimeSpan.FromMilliseconds(owner.Duration(190)),
                        EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
                    Storyboard.SetTarget(move,t);Storyboard.SetTargetProperty(move,name);
                    story.Children.Add(move);
                }
                Track("ScaleX",from[i].ScaleX,zoom);Track("ScaleY",from[i].ScaleX,zoom);
                Track("TranslateX",from[i].TranslateX,t.TranslateX);Track("TranslateY",from[i].TranslateY,t.TranslateY);
            }
            if(story==null||story.Children.Count==0)return;
            motion=story;
            story.Completed+=(_,_)=>{if(motion==story)motion=null;};
            story.Begin();
        }
    }
}
