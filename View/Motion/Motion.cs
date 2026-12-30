using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;

namespace OCStudio;

sealed partial class StudioWindow
{
    readonly Grid backSlot=new(){Width=0,Height=32,VerticalAlignment=V.Center,HorizontalAlignment=H.Left};
    Button? navBack;
    Storyboard? backMotion;
    bool backWanted;
    bool Animations=>!closed&&(
#if STUDIO_PROBE
        (Program.Probe&&Program.View.Contains("motion-"))||
#endif
        settings.AnimationsEnabled);
    int Duration(int normal)
    {
#if STUDIO_PROBE
        if(Program.Probe&&Program.View.Contains("motion-")&&!Program.View.EndsWith("-speed")&&!Program.View.EndsWith("-burst"))return normal*4;
#endif
        return normal;
    }

    void SetupNavigationButtons()
    {
        // The native title bar lays out LeftHeader immediately AFTER the pane toggle.
        caption.Resources["TitleBarExpandedHeight"]=32d;
        caption.IsBackButtonVisible=false;
        navBack=new Button{Style=(Style)Application.Current.Resources["TitleBarBackButtonStyle"],
            Width=40,Height=28,Margin=new(2),HorizontalAlignment=H.Left,IsTabStop=false,IsEnabled=false};
        Wire(navBack,"返回  Esc",Back);
        var translate=new TranslateTransform();
        navBack.RenderTransform=translate;
        var clip=new RectangleGeometry();
        backSlot.Clip=clip;
        backSlot.SizeChanged+=(_,e)=>{
            var size=e.NewSize;
            clip.Rect=new Rect(0,0,Math.Max(0,size.Width),Math.Max(0,size.Height));
            double t=Math.Clamp(size.Width/44,0,1);
            translate.X=-20*(1-t);
            navBack.Opacity=Math.Min(1,t*1.5);
            // The native title bar caches its passthrough rectangles. Update the hit area
            // with the layout slot, including the final zero-width frame on return.
            if(!closed&&caption.IsLoaded)caption.RecomputeDragRegions();
        };
        Put(backSlot,navBack);caption.LeftHeader=backSlot;
        caption.PaneToggleRequested+=(_,_)=>{
            if(busy||dialogOpen||locked)return;
            if(viewer!=null)AfterEditing(()=>{CloseViewer();frame.IsPaneOpen=true;});
            else frame.IsPaneOpen=!frame.IsPaneOpen;
        };
    }

    void SetBackVisible(bool visible)
    {
        if(navBack==null||visible==backWanted)return;
        backWanted=visible;
        navBack.IsTabStop=navBack.IsEnabled=visible;
        double to=visible?44:0;
        double from=backSlot.Width;
        backMotion?.Stop();backMotion=null;
        backSlot.Width=to;
        if(!Animations||!backSlot.IsLoaded||Math.Abs(from-to)<.2)return;
        // Animate this small layout slot so the real title and hit targets travel together.
        var move=new DoubleAnimation{
            From=from,To=to,EnableDependentAnimation=true,
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},
            Duration=TimeSpan.FromMilliseconds(Duration(visible?245:205)),FillBehavior=FillBehavior.Stop};
        Storyboard.SetTarget(move,backSlot);Storyboard.SetTargetProperty(move,"Width");
        var story=backMotion=new Storyboard();story.Children.Add(move);
        story.Completed+=(_,_)=>{if(backMotion==story)backMotion=null;};
        story.Begin();
    }

    sealed record Landmarks(FrameworkElement Portrait,TextBlock Label);
    readonly Dictionary<string,Landmarks> roleCards=new(StringComparer.OrdinalIgnoreCase);
    Landmarks? identityHeader;

    // The compositor can finish a small outgoing motion after an element is removed from XAML.
    // No timers or navigation delays hold back the next command.
    CompositionAnimationGroup Transition(FrameworkElement element,float x,float y,int milliseconds,bool leaving,float opacity,float hold=0)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element,true);
        var compositor=ElementCompositionPreview.GetElementVisual(element).Compositor;
        var curve=leaving?compositor.CreateCubicBezierEasingFunction(new(.15f,.64f),new(.32f,1)):
            compositor.CreateCubicBezierEasingFunction(new(.12f,.72f),new(.18f,1));
        var duration=TimeSpan.FromMilliseconds(Duration(milliseconds));
        var animation=compositor.CreateAnimationGroup();
        var shift=compositor.CreateVector3KeyFrameAnimation();
        shift.Target="Translation";shift.Duration=duration;
        var delta=new Vector3(x,y,0);
        if(leaving)shift.InsertExpressionKeyFrame(0,"this.StartingValue");
        else
        {
            shift.InsertKeyFrame(0,delta);
            if(hold>0)shift.InsertKeyFrame(hold,delta);
        }
        shift.InsertKeyFrame(1,leaving?delta:Vector3.Zero,curve);animation.Add(shift);
        var fade=compositor.CreateScalarKeyFrameAnimation();fade.Target="Opacity";fade.Duration=duration;
        if(leaving)
        {
            fade.InsertExpressionKeyFrame(0,"this.StartingValue");
            fade.InsertKeyFrame(.65f,.1f);
        }
        else
        {
            fade.InsertKeyFrame(0,opacity);
            if(hold>0)fade.InsertKeyFrame(hold,opacity);
            else if(opacity<.15f)fade.InsertKeyFrame(.2f,.12f);
        }
        fade.InsertKeyFrame(1,leaving?0:1,curve);animation.Add(fade);
        return animation;
    }
    void Appear(FrameworkElement? element,float x=0,float y=7,int ms=185,float opacity=.18f,float hold=0)
    {
        if(!Animations||element==null)return;
        var visual=ElementCompositionPreview.GetElementVisual(element);
        visual.StartAnimationGroup(Transition(element,x,y,ms,false,opacity,hold));
    }
    // A reusable panel can keep the last frame of its implicit hide animation.
    // In particular the library must disappear immediately whenever it locks.
    static void ResetPanelMotion(FrameworkElement element)
    {
        ElementCompositionPreview.SetImplicitHideAnimation(element,null);
        ElementCompositionPreview.SetIsTranslationEnabled(element,true);
        var visual=ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Translation");
        visual.Opacity=(float)element.Opacity;
        visual.Properties.InsertVector3("Translation",Vector3.Zero);
    }
    void Depart(FrameworkElement? element,float x=0,float y=-5,int ms=110)
    {
        if(!Animations||element==null||!element.IsLoaded)return;
        ElementCompositionPreview.SetImplicitHideAnimation(element,Transition(element,x,y,ms,true,0));
    }
    // A card or item container is never animated merely because it scrolls into view.
    void ChangeContent(Grid host,FrameworkElement next,int direction=0,bool animate=true)
    {
        bool play=animate&&Animations&&host.IsLoaded&&viewer==null;
        if(play)Depart(host.Children.FirstOrDefault() as FrameworkElement,-12*direction,direction==0?-2:0,direction==0?80:110);
        Replace(host,next);
        if(play)Appear(next,14*direction,direction==0?5:0,direction==0?145:195,.08f);
    }

    // Width/height is intentional here: surrounding content should make space while the
    // drawer opens. A reversal always picks up the current visible extent.
    sealed class ExtentMotion
    {
        public Storyboard? Running;
        public ExtentMotion(Grid clipHost)
        {
            var clip=new RectangleGeometry();clipHost.Clip=clip;
            void Resize()=>clip.Rect=new Rect(0,0,Math.Max(0,clipHost.ActualWidth),Math.Max(0,clipHost.ActualHeight));
            clipHost.SizeChanged+=(_,_)=>Resize();
            Resize();
        }
    }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Grid,ExtentMotion> extents=new();
    void Reveal(Grid slot,bool show,bool horizontal,bool animate)
    {
        var motion=extents.GetValue(slot,host=>new ExtentMotion(host));
        double start=slot.Visibility==Visibility.Visible?(horizontal?slot.ActualWidth:slot.ActualHeight):0;
        motion.Running?.Stop();motion.Running=null;
        slot.IsHitTestVisible=show;
        slot.Visibility=Visibility.Visible;
        var content=slot.Children.FirstOrDefault() as FrameworkElement;
        void Finish()
        {
            slot.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            if(horizontal)slot.Width=double.NaN;else slot.Height=double.NaN;
        }
        if(content==null||!animate||!Animations||!slot.IsLoaded){Finish();return;}
        double end=0;
        if(show)
        {
            if(horizontal)end=content.Width;
            else
            {
                content.Measure(new(slot.ActualWidth>1?slot.ActualWidth:Inner,double.PositiveInfinity));
                end=content.DesiredSize.Height;
            }
        }
        if(!double.IsFinite(end)||Math.Abs(end-start)<.5){Finish();return;}
        var span=TimeSpan.FromMilliseconds(Duration(show?235:190));
        var length=new DoubleAnimation{From=start,To=end,EnableDependentAnimation=true,Duration=span,
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
        Storyboard.SetTarget(length,slot);Storyboard.SetTargetProperty(length,horizontal?"Width":"Height");
        if(horizontal)slot.Width=end;else slot.Height=end;
        var story=motion.Running=new Storyboard();
        story.Children.Add(length);
        story.Completed+=(_,_)=>{
            if(motion.Running!=story||closed)return;
            motion.Running=null;Finish();
        };
        if(show)Appear(content,horizontal?12:0,horizontal?0:-6,180,.2f);
        story.Begin();
    }

    readonly List<FrameworkElement> profileExtras=[];
    void LeaveSection(bool back,bool connected)
    {
        StopFlight();
        if(!Animations)return;
        // The old header and grid must leave from their original coordinates. Reusing the
        // same rows here would move an outgoing grid to the next page's header baseline.
        Depart(page,connected?0:back?10:-10,0,connected?72:95);
        pageHost.Children.Clear();
        page=new();header=new();filterBar=Columns(0,-1);filters=new();body=new();
        Put(pageHost,page);
    }
    void EnterSection(bool back)
    {
        if(!Animations)return;
        float offset=back?-14:18;
        Appear(header.Children.FirstOrDefault() as FrameworkElement,offset,0,225,0,.26f);
        Appear(filterBar,offset,0,215,0,.26f);
        Appear(body.Children.FirstOrDefault() as FrameworkElement,offset,3,250,0,.26f);
    }

    // Start each region on the portrait's animation clock, after its own bounds
    // are clear. This also covers a card selected near the bottom of a tall window.
    Action<Pose[]?,double> StageRoleSection(bool back)
    {
        var items=new List<(FrameworkElement Element,double Opacity,int Delay,int Fade,bool Cards)>();
        void Stage(FrameworkElement? part,int delay,int fade,bool cards=false)
        {
            if(part==null)return;
            items.Add((part,part.Opacity,delay,fade,cards));part.Opacity=0;
        }
        if(back)Stage(header.Children.FirstOrDefault() as FrameworkElement,72,142);
        else foreach(var element in profileExtras)Stage(element,125,136);
        Stage(filterBar,back?108:128,142);
        Stage(body.Children.FirstOrDefault() as FrameworkElement,back?158:103,164,true);
        static bool Near(Rect area,Rect moving)=>area.Left-8<moving.Right&&area.Right+8>moving.Left&&
            area.Top-8<moving.Bottom&&area.Bottom+8>moving.Top;
        return (samples,span)=>{
            foreach(var (target,opacity,delay,fade,cards) in items)
            {
                target.Opacity=opacity;
                if(samples==null||!Animations||!target.IsLoaded)continue;
                int wait=Math.Min(delay,(int)(span*.60));
                if(back&&cards&&target is GridView)
                {
                    // On very wide grids or an interrupted return, don't fade the
                    // card edges in until the caption is inside its target column.
                    for(int i=samples.Length-2;i>0;i--)
                    {
                        if(Math.Abs(samples[i].Name.Left-samples[^1].Name.Left)<=5)continue;
                        wait=Math.Max(wait,(int)Math.Ceiling(span*(i+1)/(samples.Length-1)));
                        break;
                    }
#if STUDIO_PROBE
                    int at=Math.Clamp((int)Math.Ceiling(wait*(samples.Length-1)/span),0,samples.Length-1);
                    Program.Trace($"motion title offset at reveal={Math.Abs(samples[at].Name.Left-samples[^1].Name.Left):F1}");
#endif
                }
                else if(!back||!cards)
                {
                    var area=RelativeRect(target,pageHost);
                    if(area.Width>0&&area.Height>0)
                    {
                        for(int i=samples.Length-1;i>=0;i--)
                        {
                            if(!Near(area,samples[i].Face)&&!Near(area,samples[i].Name))continue;
                            wait=Math.Max(wait,(int)Math.Ceiling(span*Math.Min(1,(i+1d)/(samples.Length-1))));
                            break;
                        }
                    }
                }
                int duration=wait+fade;
                Appear(target,back?(cards?0:-12):14,cards&&!back?3:0,duration,0,wait/(float)duration);
                Program.Trace($"motion region {target.GetType().Name} delay={wait}ms travel={span:F0}ms");
            }
            items.Clear();
        };
    }
}
