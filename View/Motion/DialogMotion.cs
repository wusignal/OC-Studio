namespace OCStudio;

sealed partial class StudioWindow
{
    Grid? nextDialogShade;

    // Between two adjacent dialogs WinUI destroys and recreates its popup.
    // Hold one themed shade across that gap. If the next step is cancelled,
    // remove it on the next UI turn. It never intercepts keyboard or pointer input.
    void HoldDialogShade(Grid shade)
    {
        nextDialogShade=shade;
        void Release()
        {
            if(nextDialogShade!=shade)return;
            nextDialogShade=null;
            if(closed)return;
            Depart(shade,0,0,120);
            root.Children.Remove(shade);
        }
        if(!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,Release))Release();
    }

    // Leave popup input, animation and dismissal with WinUI. A compositor-only
    // fade on BackgroundElement can make a visible dialog fail XAML hit tests.
    async Task<ContentDialogResult> ShowDialog(ContentDialog dialog,Func<ContentDialogResult,bool>? follows=null)
    {
        if(!Animations)return await dialog.ShowAsync();
        FrameworkElement? surface=null,shade=null;
        Grid? backdrop=nextDialogShade;
        nextDialogShade=null;
        double originalOpacity=1;
        bool leaving=false,carry=false;
        static FrameworkElement? Part(DependencyObject? node,string name)
        {
            if(node==null)return null;
            if(node is FrameworkElement e&&e.Name==name)return e;
            int n=VisualTreeHelper.GetChildrenCount(node);
            for(int i=0;i<n;i++)
                if(Part(VisualTreeHelper.GetChild(node,i),name) is {} match)return match;
            return null;
        }
        void Enter()
        {
            if(surface!=null||leaving||closed||!Animations)return;
            var layout=Part(dialog,"LayoutRoot");
            if(layout==null)
            {
                foreach(var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot))
                {
                    var candidate=Part(popup.Child,"LayoutRoot");
                    if(candidate==null||Part(candidate,"DialogSpace")==null)continue;
                    layout=candidate;break;
                }
            }
            if(layout==null||Part(layout,"BackgroundElement") is not {} card)return;
            surface=card;
            shade=Part(layout,"SmokeLayerBackground");
            if(shade==null)
            {
                // Some WinUI versions move the rectangle into its own popup
                // directly below the dialog. Never animate an unrelated popup.
                var popups=VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot);
                for(int i=0;i+1<popups.Count;i++)
                {
                    if(popups[i].Child!=dialog)continue;
                    if(popups[i+1].Child is Microsoft.UI.Xaml.Shapes.Rectangle {Name:"SmokeLayerBackground"} mask)shade=mask;
                    break;
                }
            }
            if(shade is Microsoft.UI.Xaml.Shapes.Rectangle {Fill: {} fill})
            {
                originalOpacity=shade.Opacity;
                shade.Opacity=0;
                if(backdrop==null)
                {
                    backdrop=new Grid{Name="DialogShade",Background=fill,IsHitTestVisible=false};
                    Grid.SetRowSpan(backdrop,root.RowDefinitions.Count);
                    Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(backdrop,100);
                    Put(root,backdrop);
                    Appear(backdrop,0,0,205,.04f);
                }
                else backdrop.Background=fill;
            }
            Program.Trace("modal enter");
        }
        void Loaded(object sender,RoutedEventArgs args)=>Enter();
        void Opened(ContentDialog sender,ContentDialogOpenedEventArgs args)
        {
            Enter();
            if(surface==null)DispatcherQueue.TryEnqueue(Enter);
        }
        void Closing(ContentDialog sender,ContentDialogClosingEventArgs args)
        {
            if(args.Cancel)return;
            leaving=true;
            carry=backdrop!=null&&follows?.Invoke(args.Result)==true;
        }
        dialog.Loaded+=Loaded;dialog.Opened+=Opened;dialog.Closing+=Closing;
        try{return await dialog.ShowAsync();}
        finally
        {
            leaving=true;
            dialog.Loaded-=Loaded;dialog.Opened-=Opened;dialog.Closing-=Closing;
            // A declined warning can present the same form again.
            if(!closed)
            {
                if(shade!=null)shade.Opacity=originalOpacity;
                if(backdrop!=null)
                {
                    if(carry)HoldDialogShade(backdrop);
                    else {Depart(backdrop,0,0,120);root.Children.Remove(backdrop);}
                }
            }
        }
    }

    async Task<ContentDialogResult> Question(ContentDialog dialog,Func<ContentDialogResult,bool>? follows=null)
    {
        if(dialog.Content==null)
        {
            // Let title-only results take their natural height, including
            // wrapped titles when Windows text scaling is enabled.
            dialog.Resources["ContentDialogTitleMargin"]=new Thickness(0);
            dialog.Resources["ContentDialogMinHeight"]=0d;
        }
        var previous=dialogOpen;dialogOpen=true;
        try{return await ShowDialog(dialog,follows);}
        finally{dialogOpen=previous;}
    }

    async Task<bool> Decision(string title,string accept,string? message=null,string cancel="取消",bool returnToEditor=false)
    {
        var dialog=new ContentDialog{XamlRoot=root.XamlRoot,Title=title,Content=message,
            PrimaryButtonText=accept,CloseButtonText=cancel,DefaultButton=ContentDialogButton.None};
        return await Question(dialog,r=>returnToEditor&&r!=ContentDialogResult.Primary)==ContentDialogResult.Primary&&!closed;
    }
    async Task Inform(string title,string? message=null,string button="确定",bool requireClick=false)
    {
        var dialog=new ContentDialog{XamlRoot=root.XamlRoot,Title=title,Content=message,
            PrimaryButtonText=button,DefaultButton=ContentDialogButton.Primary};
        if(requireClick)dialog.Closing+=(_,e)=>{if(!closed&&e.Result!=ContentDialogResult.Primary)e.Cancel=true;};
        await Question(dialog);
    }
}
