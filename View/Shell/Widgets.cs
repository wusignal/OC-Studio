global using Microsoft.UI.Xaml;
global using Microsoft.UI.Xaml.Controls;
global using Microsoft.UI.Xaml.Controls.Primitives;
global using Microsoft.UI.Xaml.Media;
global using Microsoft.UI.Xaml.Input;
global using Microsoft.UI.Xaml.Media.Imaging;
global using Microsoft.UI.Xaml.Media.Animation;
global using Microsoft.UI.Xaml.Automation;
global using Microsoft.UI;
global using OCStudio.Core;
global using Windows.Foundation;
global using Windows.UI;
global using Windows.UI.Text;
global using VirtualKey = Windows.System.VirtualKey;
global using H = Microsoft.UI.Xaml.HorizontalAlignment;
global using V = Microsoft.UI.Xaml.VerticalAlignment;
global using MColors = Microsoft.UI.Colors;

namespace OCStudio;

internal static class Glyph
{
    public const string Add="\uE710", People="\uE716", Video="\uE714", Play="\uE768",
        Album="\uEB9F", Folder="\uE8B7", Open="\uE838", Doc="\uE8A5", Drive="\uE977", Search="\uE721",
        Refresh="\uE72C", Back="\uE72B", Left="\uE76B", Right="\uE76C", Down="\uE70D", Up="\uE70E",
        Grid="\uF0E2", List="\uE8FD", Edit="\uE70F", Delete="\uE74D", Download="\uE896",
        Upload="\uE898", Save="\uE74E", More="\uE712", Close="\uE711", Info="\uE946", Shield="\uEA18",
        Settings="\uE713", Star="\uE735", StarOutline="\uE734", Contact="\uE77B", Sun="\uE706", Moon="\uE708", Tag="\uE8EC", Sort="\uE8CB",
        Check="\uE73E", Multi="\uE762", Box="\uE739", Checked="\uE73A", Share="\uE8A7", Group="\uF168",
        Store="\uE719", Copy="\uE8C8", Link="\uE8A7", Move="\uE8DE", Fit="\uE9A6",
        Minus="\uE738", Photo="\uEB9F", Pin="\uE718", Key="\uE8D7", Expand="\uE740", Arrow="\uE8A7", Zoom="\uE71E",
        Layers="\uE81E", ImageError="\uEA39", Home="\uE80F", Filter="\uE71C", FolderAdd="\uE8F4";
}

sealed partial class StudioWindow
{
    // Use the same resources as the built-in controls, including high contrast.
    ResourceDictionary? resolvedTheme;
    void UpdateResources()
    {
        string name=new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast?"HighContrast":
            root.ActualTheme==ElementTheme.Light?"Light":root.ActualTheme==ElementTheme.Dark?"Default":
            Application.Current.RequestedTheme==ApplicationTheme.Light?"Light":"Default";
        var resources=Application.Current.Resources.MergedDictionaries.OfType<XamlControlsResources>().FirstOrDefault();
        resolvedTheme=resources!=null&&resources.ThemeDictionaries.TryGetValue(name,out var found)?found as ResourceDictionary:null;
        Program.Trace($"theme {name}: {resources?.ThemeDictionaries.Count} / {resolvedTheme?.Count}");
    }
    Color ResourceColor(string key)
    {
        key+="Brush";
        if(resolvedTheme!=null&&resolvedTheme.TryGetValue(key,out var value)&&value is SolidColorBrush brush)return brush.Color;
        return ((SolidColorBrush)Application.Current.Resources[key]).Color;
    }
    Color Canvas=>ResourceColor("SolidBackgroundFillColorBase");
    Color Rail=>ResourceColor("SolidBackgroundFillColorBase");
    Color Panel=>ResourceColor("CardBackgroundFillColorDefault");
    Color Mat=>ResourceColor("LayerFillColorDefault");
    Color Line=>ResourceColor("CardStrokeColorDefault");
    Color Text=>ResourceColor("TextFillColorPrimary");
    Color Sub=>ResourceColor("TextFillColorSecondary");
    Color Hint=>ResourceColor("TextFillColorSecondary");
    Color Accent=>ResourceColor("AccentTextFillColorPrimary");
    Color Tint=>ResourceColor("SubtleFillColorSecondary");
    Color AccentFill=>ResourceColor("AccentFillColorDefault");
    Color Ink=>ResourceColor("TextOnAccentFillColorPrimary");
    Color Alert=>ResourceColor("SystemFillColorCritical");
    Color Good=>ResourceColor("SystemFillColorSuccess");
    readonly Dictionary<Color,SolidColorBrush> brushes=new();
    SolidColorBrush Fill(Color c)
    {
        if(!brushes.TryGetValue(c,out var b))brushes[c]=b=new(c);
        return b;
    }
    static Thickness Pad(double x,double y)=>new(x,y,x,y);
    static StackPanel Stack(double spacing=0,params UIElement[] children)
    {
        StackPanel panel=new(){Spacing=spacing};
        foreach(var child in children)panel.Children.Add(child);
        return panel;
    }
    static StackPanel Row(double spacing=0,params UIElement[] children)
    {
        var p=Stack(spacing,children);
        p.Orientation=Orientation.Horizontal;p.VerticalAlignment=V.Center;
        return p;
    }
    static GridLength Unit(double value)=>value<0 ? new GridLength(-value,GridUnitType.Star)
        : value==0?GridLength.Auto : new GridLength(value);
    static Grid Columns(params double[] widths)
    {
        var g=new Grid();
        foreach(double width in widths)g.ColumnDefinitions.Add(new(){Width=Unit(width)});
        return g;
    }
    static Grid Rows(params double[] heights)
    {
        var g=new Grid();
        foreach(double height in heights)g.RowDefinitions.Add(new(){Height=Unit(height)});
        return g;
    }
    static void Put(Grid grid,UIElement element,int col=0,int row=0)
    {
        Grid.SetColumn((FrameworkElement)element,col);Grid.SetRow((FrameworkElement)element,row);grid.Children.Add(element);
    }
    static void Replace(Grid g,UIElement e)
    {
        g.Children.Clear();Put(g,e);
    }
    static void Tip(DependencyObject e,string text)
    {
        if(string.IsNullOrWhiteSpace(text))return;
        ToolTipService.SetToolTip(e,text);
        AutomationProperties.SetName(e,text);
    }
    TextBlock Txt(string value,double size=14,Color? color=null,bool bold=false,bool wrap=false)
        =>new(){Text=value,FontSize=size,Foreground=Fill(color??Text),FontWeight=bold?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal,
            VerticalAlignment=V.Center,TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap,
            TextTrimming=wrap?TextTrimming.None:TextTrimming.CharacterEllipsis,IsTextSelectionEnabled=false};
    FontIcon Icon(string glyph,double size=16,Color? color=null)
        =>new(){Glyph=glyph,FontSize=size,Foreground=Fill(color??Sub),VerticalAlignment=V.Center,HorizontalAlignment=H.Center,
            FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),IsTextScaleFactorEnabled=false};
    Border Capsule(string text,bool active=true)
    {
        var t=Txt(text,12,active?Accent:Sub,true);
        t.HorizontalAlignment=H.Center;
        return new(){Child=t,Background=Fill(active?Tint:Mat),Padding=Pad(9,3),CornerRadius=new(8),VerticalAlignment=V.Center};
    }
    Border Box(UIElement child,double radius=8,Color? bg=null,double padding=0)
        =>new(){Background=Fill(bg??Panel),CornerRadius=new(Math.Min(radius,8)),Padding=new(padding),Child=child,
            BorderThickness=new(1),BorderBrush=Fill(Line)};

    T Wire<T>(T b,string label,Action click) where T:ButtonBase
    {
        Tip(b,label);
        b.Click+=(_,_)=>{if(!busy&&!dialogOpen)Try(click);};
        return b;
    }
    Button Btn(string glyph,string label,Action action,bool primary=false,string? tip=null)
    {
        var b=new Button{Content=Row(8,new FontIcon{Glyph=glyph,FontSize=15},new TextBlock{Text=label}),
            VerticalAlignment=V.Center};
        if(primary)b.Style=(Style)Application.Current.Resources["AccentButtonStyle"];
        return Wire(b,tip??label,action);
    }
    Button Tool(string glyph,string tip,Action action,bool active=false,double dim=34)
    {
        var b=new Button{Style=(Style)Application.Current.Resources["SubtleButtonStyle"],
            Content=new FontIcon{Glyph=glyph,FontSize=16},Width=dim,Height=dim,MinWidth=0,MinHeight=0,
            Padding=new(0),VerticalAlignment=V.Center};
        if(active){b.Background=Fill(Tint);b.Foreground=Fill(Accent);}
        return Wire(b,tip,action);
    }
    Button Pill(string glyph,string title,Action action,bool active=false)
    {
        var b=Btn(glyph,title,action,active);
        if(!active)b.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
        return b;
    }
    static void CompactLabel(Button b,bool iconOnly)
    {
        if(b.Content is not StackPanel p||p.Children.LastOrDefault() is not TextBlock label)return;
        var desired=iconOnly?Visibility.Collapsed:Visibility.Visible;
        if(label.Visibility==desired)return;
        label.Visibility=desired;
        if(iconOnly){b.MinWidth=0;b.Width=34;b.Padding=new(0);}
        else{b.ClearValue(FrameworkElement.MinWidthProperty);b.ClearValue(FrameworkElement.WidthProperty);b.ClearValue(Control.PaddingProperty);}
    }
    static void FitActions(StackPanel bar,bool compact,bool all=false)
    {
        foreach(var button in bar.Children.OfType<Button>())
            CompactLabel(button,all||compact&&button.Style!=(Style)Application.Current.Resources["AccentButtonStyle"]);
    }
    ScrollViewer Scroll(UIElement child)=>new(){Content=child,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollMode=ScrollMode.Disabled,
        VerticalScrollMode=ScrollMode.Auto,HorizontalContentAlignment=H.Stretch,IsTabStop=false};
    FrameworkElement Empty(string icon,string title,string? subtitle=null)
    {
        var b=new Border{Background=Fill(Panel),Width=59,Height=59,Child=Icon(icon,27,Accent),CornerRadius=new(8),HorizontalAlignment=H.Center,Margin=new(0,0,0,7)};
        var head=Txt(title,17,Text,true);head.HorizontalAlignment=H.Center;
        var p=Stack(9,b,head);
        if(!string.IsNullOrEmpty(subtitle))
        {
            var desc=Txt(subtitle,13,Sub,false,true);desc.TextAlignment=TextAlignment.Center;
            p.Children.Add(desc);
        }
        p.HorizontalAlignment=H.Center;p.Margin=new(25,64,25,24);p.MaxWidth=480;
        return p;
    }

}
