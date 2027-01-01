using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation.Peers;

namespace OCStudio;

sealed partial class StudioWindow
{
    Button? moveSelected;

    // Only realized slots own UI. The native ListView handles spacebar, range
    // selection, focus and UI automation, and the checkbox reflects that state.
    static void MarkSelected(object item,bool value)
    {
        if(item is Grid slot&&slot.Children.LastOrDefault() is Grid {Tag:Action<bool> apply})
            apply(value);
    }

    void SelectionSurface(Grid tile,Media file,bool rows)
    {
        bool chosen=selected.Contains(file),over=false;
        var check=new CheckBox{MinWidth=0,MinHeight=0,Width=24,Height=32,Padding=new(0),
            IsHitTestVisible=false,IsTabStop=false,HorizontalAlignment=H.Center,VerticalAlignment=V.Center};
        AutomationProperties.SetAccessibilityView(check,AccessibilityView.Raw);
        var host=new Border{Child=check,Width=32,Height=32,IsHitTestVisible=false,
            Background=rows?null:Fill(Canvas),CornerRadius=new(6),Margin=rows?new Thickness(10,0,0,0):new Thickness(0,9,9,0),
            HorizontalAlignment=rows?H.Left:H.Right,VerticalAlignment=rows?V.Center:V.Top};
        var normal=Fill(Panel);var hover=Fill(Tint);var stroke=Fill(Line);
        var accent=Fill(AccentFill);var active=Fill(Color.FromArgb(30,AccentFill.R,AccentFill.G,AccentFill.B));
        void Draw()
        {
            tile.Background=chosen?active:over?hover:normal;
            tile.BorderBrush=chosen?accent:stroke;
        }
        void Apply(bool value)
        {
            chosen=value;check.IsChecked=value;
            Draw();
        }
        tile.PointerEntered+=(_,_)=>{over=true;Draw();};
        tile.PointerExited+=(_,_)=>{over=false;Draw();};
        tile.Tag=(Action<bool>)Apply;
        Put(tile,host);
        Apply(chosen);
    }

    Action<bool> RevealEditNear(Grid tile,Button edit,bool marked=false,Border? plate=null)
    {
        // Keep layout stable while the cursor approaches. No global pointer hook
        // and no extra per-frame work for cards outside the pointer's path.
        edit.Opacity=marked?1:0;
        if(plate!=null)plate.Background=Fill(MColors.Transparent);
        if(marked&&edit.Content is FontIcon small){small.FontSize=13;small.Foreground=Fill(Accent);}
        if(Animations)edit.OpacityTransition=new ScalarTransition{Duration=TimeSpan.FromMilliseconds(82)};
        bool keyboard=false,touch=false;
        double proximity=0;
        void Paint()
        {
            var value=keyboard||touch?1:proximity;
            if(plate!=null)
            {
                bool compact=marked&&value<.12;
                plate.Background=Fill(compact||value>.12?Canvas:MColors.Transparent);
                plate.CornerRadius=new(compact?12:5);
                if(plate.RenderTransform is not ScaleTransform scale)
                {
                    plate.RenderTransformOrigin=new(.5,.5);
                    plate.RenderTransform=scale=new ScaleTransform();
                }
                scale.ScaleX=scale.ScaleY=marked?.76+.24*value:1;
            }
            if(marked)
            {
                if(edit.Content is FontIcon icon)icon.FontSize=13+value*3;
                return;
            }
            if(Math.Abs(value-edit.Opacity)>.015||value is 0 or 1&&edit.Opacity!=value)edit.Opacity=value;
        }
        void Track(object sender,PointerRoutedEventArgs args)
        {
            if(!edit.IsLoaded)return;
            touch=args.Pointer.PointerDeviceType!=PointerDeviceType.Mouse;
            if(edit.ActualWidth<=0||edit.ActualHeight<=0)return;
            var p=args.GetCurrentPoint(edit).Position;
            double x=Math.Max(0,Math.Abs(p.X-edit.ActualWidth/2)-edit.ActualWidth/2);
            double y=Math.Max(0,Math.Abs(p.Y-edit.ActualHeight/2)-edit.ActualHeight/2);
            double t=Math.Clamp(1-Math.Sqrt(x*x+y*y)/88,0,1);
            proximity=t*t*(3-2*t);
            Paint();
        }
        tile.PointerMoved+=Track;tile.PointerEntered+=Track;
        tile.PointerExited+=(_,_)=>{proximity=0;touch=false;Paint();};
        edit.PointerEntered+=(_,_)=>{proximity=1;Paint();};
        edit.GotFocus+=(_,_)=>{keyboard=edit.FocusState==FocusState.Keyboard;Paint();};
        edit.LostFocus+=(_,_)=>{keyboard=false;Paint();};
        Paint();
        return on=>{marked=on;edit.Opacity=on?1:0;Paint();};
    }
}
