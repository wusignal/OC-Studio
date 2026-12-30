namespace OCStudio;

sealed partial class StudioWindow
{
    // Footer entries perform actions. Leave navigation selection on the current section.
    Button NavigationAction(string label,string glyph,Action action)
    {
        var row=Columns(40,-1);
        var caption=new TextBlock{Text=label,VerticalAlignment=V.Center,Margin=new(4,0,4,0),
            TextTrimming=TextTrimming.CharacterEllipsis,IsTextScaleFactorEnabled=true};
        Put(row,new FontIcon{Glyph=glyph,FontSize=16,HorizontalAlignment=H.Center,VerticalAlignment=V.Center});
        Put(row,caption,1);
        var button=new Button{Style=(Style)Application.Current.Resources["SubtleButtonStyle"],
            Content=row,HorizontalAlignment=H.Stretch,HorizontalContentAlignment=H.Stretch,MinWidth=0,
            Height=36,Padding=new(0),BorderThickness=new(0),Margin=new(4,2,4,2)};
        button.SizeChanged+=(_,e)=>caption.Visibility=e.NewSize.Width>=96?Visibility.Visible:Visibility.Collapsed;
        Wire(button,label,action);
        return button;
    }
}
