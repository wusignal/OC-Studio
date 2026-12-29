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

    void RevealEditNear(Grid tile,Button edit)
    {
        // Keep layout stable while the cursor approaches. No global pointer hook
        // and no extra per-frame work for cards outside the pointer's path.
        edit.Opacity=0;
        if(Animations)edit.OpacityTransition=new ScalarTransition{Duration=TimeSpan.FromMilliseconds(82)};
        bool keyboard=false,touch=false;
        double proximity=0;
        void Paint()
        {
            var value=keyboard||touch?1:proximity;
            if(Math.Abs(value-edit.Opacity)>.015||value is 0 or 1&&edit.Opacity!=value)edit.Opacity=value;
        }
        void Track(object sender,PointerRoutedEventArgs args)
        {
            if(!edit.IsLoaded)return;
            touch=args.Pointer.PointerDeviceType!=PointerDeviceType.Mouse;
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
    }
}
