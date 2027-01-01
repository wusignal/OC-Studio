namespace OCStudio;

sealed partial class StudioWindow
{
    sealed record Pose(Rect Face,Rect Name,double TypeSize);
    sealed record Route(Pose Card,Pose Header,double Position);
    sealed record Transfer(Pose From,ImageSource Image,string Text,string Folder,Route? Path=null);
    Func<Transfer>? currentFlight;
    Action? stopFlight;
    void StopFlight()=>stopFlight?.Invoke();

    static Rect RelativeRect(FrameworkElement node,FrameworkElement root)
        =>node.TransformToVisual(root).TransformBounds(new Rect(0,0,node.ActualWidth,node.ActualHeight));
    Pose MeasurePose(Landmarks pair)=>new(RelativeRect(pair.Portrait,pageHost),
        RelativeRect(pair.Label,pageHost),pair.Label.FontSize);

    Transfer? PrepareRole(Person p,bool back)
    {
        // Read the WinUI clock before removing the previous overlay. A reversal
        // must not snap the picture and caption to the abandoned destination.
        var handoff=currentFlight?.Invoke();
        StopFlight();
        if(!Animations)return null;
        var start=back?identityHeader:roleCards.GetValueOrDefault(p.Folder);
        if(start==null||!start.Portrait.IsLoaded||start.Portrait.ActualWidth<=0||
            (start.Portrait as PersonPicture??Descendant<PersonPicture>(start.Portrait)) is not {ProfilePicture:ImageSource image})return null;
        if(handoff?.Folder==p.Folder)
        {
            start.Portrait.Opacity=start.Label.Opacity=0;
            Program.Trace($"motion handoff position={handoff.Path?.Position:F3} x={handoff.From.Face.X:F1} y={handoff.From.Face.Y:F1}");
            return handoff;
        }
        var position=MeasurePose(start);
        if(position.Face.Bottom<0||position.Face.Top>pageHost.ActualHeight)return null;
        start.Portrait.Opacity=start.Label.Opacity=0;
        return new(position,image,start.Label.Text,p.Folder);
    }

    // Grid captions start below an avatar and must arrive to its right.
    // Slide around the lower edge first, then move up once the right edge is clear.
    // The return path is the same curve sampled in reverse.
    static Pose PathPose(Pose card,Pose profile,double p)
    {
        static double L(double a,double b,double t)=>a+(b-a)*t;
        static double Smooth(double t){t=Math.Clamp(t,0,1);return t*t*(3-2*t);}
        if(p<=0)return card;if(p>=1)return profile;
        var a=card.Face;var b=profile.Face;var u=card.Name;var v=profile.Name;
        double d=L(a.Width,b.Width,p);
        var face=new Rect(L(a.X,b.X,p),L(a.Y,b.Y,p),d,d);
        double x=L(u.X,v.X,p),y=L(u.Y,v.Y,p);
        if(u.Y>=a.Bottom-1)
        {
            double along=Smooth((p-.27)/.43);
            double rise=Smooth((p-.70)/.30);
            // Settle the caption over its own column before the grid fades back.
            // On entry it lifts from the card first, then arcs around the portrait.
            double slide=p*Smooth((p-.10)/.42);
            x=L(L(u.X,v.X,slide),face.Right+(v.X-b.Right),along);
            y=L(face.Bottom+L(u.Y-a.Bottom,11,p),face.Y+(v.Y-b.Y),rise);
        }
        return new(face,new Rect(x,y,L(u.Width,v.Width,p),L(u.Height,v.Height,p)),L(card.TypeSize,profile.TypeSize,p));
    }

    void ConnectRole(Transfer flight,Person p,bool back)
    {
        var end=back?roleCards.GetValueOrDefault(p.Folder):identityHeader;
        if(end==null){EnterSection(back);return;}
        var destination=page;
        var reveal=StageRoleSection(back);
        end.Portrait.Opacity=end.Label.Opacity=0;
        var canvas=new Microsoft.UI.Xaml.Controls.Canvas{IsHitTestVisible=false,
            Clip=new RectangleGeometry{Rect=new Rect(0,0,pageHost.ActualWidth,pageHost.ActualHeight)}};
        var faceMove=new CompositeTransform();
        var nameMove=new CompositeTransform();
        var initial=flight.From;
        double large=Math.Max(Math.Max(initial.Face.Width,end.Portrait.Width),flight.Path?.Card.Face.Width??0);
        var portrait=new PersonPicture{Width=large,Height=large,ProfilePicture=flight.Image,RenderTransform=faceMove};
        var name=Txt(flight.Text,Math.Max(initial.TypeSize,end.Label.FontSize),Text,true);
        name.RenderTransform=nameMove;
        name.MaxWidth=Math.Max(20,initial.Name.Width*name.FontSize/initial.TypeSize+2);
        canvas.Children.Add(portrait);canvas.Children.Add(name);
        Put(pageHost,canvas);
        var story=new Storyboard();
        bool disposed=false;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? fallback=null;
#if STUDIO_PROBE
        var elapsed=new System.Diagnostics.Stopwatch();
        var intervals=new List<double>();
        double previous=0;
        bool inspect=Program.View.Contains("layout-motion-");
        int frameIndex=-1;
        double travelMs=0;
        void Frame(object? _,object args)
        {
            double now=elapsed.Elapsed.TotalMilliseconds;
            if(previous>0)intervals.Add(now-previous);
            previous=now;
            if(!inspect||travelMs<=0||disposed||!portrait.IsLoaded||!name.IsLoaded)return;
            var time=(TimeSpan?)story.GetCurrentTime()??TimeSpan.Zero;
            var tick=(int)Math.Clamp(time.TotalMilliseconds*12/travelMs,0,12);
            if(tick<=frameIndex)return;
            frameIndex=tick;
            var face=RelativeRect(portrait,pageHost);
            var label=RelativeRect(name,pageHost);
            var gap=Math.Max(label.Left-face.Right,label.Top-face.Bottom);
            string checkpoint=$"{(back?"out":"in")}-{tick:D2}";
            Program.Trace($"TRANSIT {checkpoint} t={time.TotalMilliseconds/travelMs:F3} gap={gap:F1} avatar={face.X:F1},{face.Y:F1} name={label.X:F1},{label.Y:F1} backWidth={navBack?.ActualWidth??0:F1}");
            _=CheckLayout(checkpoint,0);
        }
#endif
        void Finish()
        {
            if(disposed)return;
            disposed=true;stopFlight=null;currentFlight=null;fallback?.Stop();
            reveal(null,0);
#if STUDIO_PROBE
            if(elapsed.IsRunning)
            {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering-=Frame;
                elapsed.Stop();
                if(intervals.Count!=0)
                {
                    var ordered=intervals.Order().ToArray();
                    Program.Trace($"motion rendered back={back} frames={intervals.Count+1} elapsed={elapsed.Elapsed.TotalMilliseconds:F1}ms median={ordered[ordered.Length/2]:F1}ms p95={ordered[(ordered.Length-1)*95/100]:F1}ms worst={ordered[^1]:F1}ms");
                }
            }
#endif
            end.Portrait.Loaded-=Loaded;
            story.Stop();
            end.Portrait.Opacity=end.Label.Opacity=1;
            pageHost.Children.Remove(canvas);
        }
        stopFlight=Finish;currentFlight=()=>flight;
        void Place(Pose pose)
        {
            faceMove.TranslateX=pose.Face.X;faceMove.TranslateY=pose.Face.Y;
            faceMove.ScaleX=faceMove.ScaleY=pose.Face.Width/large;
            nameMove.TranslateX=pose.Name.X;nameMove.TranslateY=pose.Name.Y;
            nameMove.ScaleX=nameMove.ScaleY=pose.TypeSize/name.FontSize;
        }
        void Begin()
        {
            if(disposed)return;
            if(closed||page!=destination||!end.Portrait.IsLoaded||end.Portrait.ActualWidth<1||!Animations)
            {Finish();return;}
            var last=MeasurePose(end);
            if(last.Face.Top>pageHost.ActualHeight||last.Face.Bottom<0){Finish();return;}
            var card=back?last:flight.Path?.Card??initial;
            var profile=back?flight.Path?.Header??initial:last;
            var start=flight.Path?.Position??(back?1d:0d);
            var distance=(back?0d:1d)-start;
            if(Math.Abs(distance)<.001||initial.Face==last.Face&&initial.Name==last.Name){Finish();return;}
            name.MaxWidth=Math.Max(10,Math.Min(name.MaxWidth,last.Name.Width*name.FontSize/last.TypeSize+2));
            var duration=TimeSpan.FromMilliseconds(Duration(back?300:360)*Math.Max(.34,Math.Sqrt(Math.Abs(distance))));
            double Progress(double t)=>start+distance*(1-Math.Pow(1-Math.Clamp(t,0,1),2.8));
            const int frames=48;
            var samples=new Pose[frames+1];
            double clearance=double.MaxValue;
            for(int i=0;i<=frames;i++)
            {
                double x=i/(double)frames;
                var sample=samples[i]=PathPose(card,profile,Progress(x));
                clearance=Math.Min(clearance,Math.Max(sample.Name.X-sample.Face.Right,sample.Name.Y-sample.Face.Bottom));
            }
            void Add(CompositeTransform target,string property,Func<Pose,double> value,bool curved=false)
            {
                if(!curved)
                {
                    var direct=new DoubleAnimation{From=value(samples[0]),To=value(samples[^1]),Duration=duration,
                        EasingFunction=new PowerEase{Power=2.8,EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.HoldEnd};
                    Storyboard.SetTarget(direct,target);Storyboard.SetTargetProperty(direct,property);
                    story.Children.Add(direct);
                    return;
                }
                var animation=new DoubleAnimationUsingKeyFrames{Duration=duration,FillBehavior=FillBehavior.HoldEnd};
                Storyboard.SetTarget(animation,target);Storyboard.SetTargetProperty(animation,property);
                for(int i=0;i<=frames;i++)
                    animation.KeyFrames.Add(new LinearDoubleKeyFrame{
                        KeyTime=KeyTime.FromTimeSpan(TimeSpan.FromTicks(duration.Ticks*i/frames)),Value=value(samples[i])});
                story.Children.Add(animation);
            }
            Add(faceMove,"TranslateX",s=>s.Face.X);Add(faceMove,"TranslateY",s=>s.Face.Y);
            Add(faceMove,"ScaleX",s=>s.Face.Width/large);Add(faceMove,"ScaleY",s=>s.Face.Width/large);
            bool wrap=card.Name.Top>=card.Face.Bottom-1;
            Add(nameMove,"TranslateX",s=>s.Name.X,wrap);Add(nameMove,"TranslateY",s=>s.Name.Y,wrap);
            Add(nameMove,"ScaleX",s=>s.TypeSize/name.FontSize);Add(nameMove,"ScaleY",s=>s.TypeSize/name.FontSize);
            story.Completed+=(_,_)=>Finish();
#if STUDIO_PROBE
            if(Program.Probe)
            {
                travelMs=duration.TotalMilliseconds;
                elapsed.Start();
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering+=Frame;
            }
#endif
            reveal(samples,duration.TotalMilliseconds/Duration(1));
            story.Begin();
            currentFlight=()=>{
                TimeSpan? clock=story.GetCurrentTime();
                var fraction=(clock??TimeSpan.Zero).TotalMilliseconds/duration.TotalMilliseconds;
                var pos=Progress(fraction);
                return flight with{From=PathPose(card,profile,pos),Path=new Route(card,profile,pos)};
            };
            Program.Trace($"motion hero back={back} avatar=True name=True clearance={clearance:F1}");
        }
        void Loaded(object sender,RoutedEventArgs args)
        {
            end.Portrait.Loaded-=Loaded;
            DispatcherQueue.TryEnqueue(()=>{try{Begin();}catch(Exception e){Program.Trace(e.Message);Finish();}});
        }
        Place(initial);
        if(end.Portrait.IsLoaded)Loaded(end.Portrait,null!);
        else end.Portrait.Loaded+=Loaded;
        // A virtualized or rapidly replaced destination can disappear before Loaded.
        fallback=Once(Duration(560),Finish);fallback.Start();
    }
}
