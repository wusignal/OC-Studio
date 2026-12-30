using System.Diagnostics;
using System.Security.Cryptography;

namespace OCStudio;

sealed partial class StudioWindow
{
    const string RecoveryNotice="请确认密钥已经妥善保管，若忘记密码/凭证丢失则必须通过该恢复密钥恢复数据，后续不再展示";

    async Task<bool> DisplayRecovery(RecoveryKit kit)
    {
        dialogOpen=true;
        var dialog=new ContentDialog{XamlRoot=root.XamlRoot,Title="保存恢复密钥",PrimaryButtonText="完成",CloseButtonText="取消"};
        dialog.Resources["ContentDialogMaxWidth"]=668d;
        var area=new Grid{Width=Math.Clamp(root.ActualWidth-130,200,600)};
        void FitCode(object sender,SizeChangedEventArgs e)=>area.Width=Math.Clamp(e.NewSize.Width-130,200,600);
        var clipboard=new RecoveryClipboard(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var value=new TextBox{IsReadOnly=true,AcceptsReturn=false,TextWrapping=TextWrapping.NoWrap,
            IsSpellCheckEnabled=false,IsTextScaleFactorEnabled=false,FontSize=18,
            FontFamily=new FontFamily("Consolas"),TextAlignment=TextAlignment.Center,
            HorizontalAlignment=H.Stretch,VerticalContentAlignment=V.Center,Visibility=Visibility.Collapsed};
        AutomationProperties.SetName(value,"恢复密钥");
        var hidden=Txt(string.Join("-",Enumerable.Repeat("••••••",8)),18,Sub);
        hidden.FontFamily=value.FontFamily;hidden.TextAlignment=TextAlignment.Center;
        hidden.IsTextScaleFactorEnabled=false;hidden.TextWrapping=TextWrapping.NoWrap;
        hidden.HorizontalAlignment=H.Center;hidden.VerticalAlignment=V.Center;
        var host=new Grid{Height=50};Put(host,hidden);Put(host,value);
        // Keep all 55 monospaced characters visible and selectable as one line.
        host.SizeChanged+=(_,e)=>{
            double size=Math.Clamp((e.NewSize.Width-36)/31,5,18);
            value.FontSize=hidden.FontSize=size;
        };
        var status=HintLine("");status.Visibility=Visibility.Collapsed;
        var eye=new ToggleButton{HorizontalAlignment=H.Stretch,VerticalAlignment=V.Center};
        var copy=new Button{Content=Row(8,Icon(Glyph.Copy),new TextBlock{Text="复制"}),HorizontalAlignment=H.Stretch,IsEnabled=false};
        AutomationProperties.SetName(copy,"复制恢复密钥");
        var view=Stack(12,host,Pair(eye,copy),status);
        var warning=Txt(RecoveryNotice,15,Text,false,true);
        var clipboardNote=Txt("确定后将清除剪贴板中本次复制的恢复密钥。",12,Alert,false,true);
        var caution=Stack(11,warning,clipboardNote);
        void Show(bool reveal)
        {
            if(!reveal){value.Select(0,0);value.Text="";}
            else value.Text=kit.Reveal();
            copy.IsEnabled=reveal;
            value.Visibility=reveal?Visibility.Visible:Visibility.Collapsed;
            hidden.Visibility=reveal?Visibility.Collapsed:Visibility.Visible;
            value.IsTabStop=reveal;
            string label=reveal?"隐藏恢复密钥":"显示恢复密钥";
            eye.Content=Row(8,Icon(reveal?"\uF78D":"\uE7B3"),new TextBlock{Text=reveal?"隐藏":"显示"});
            AutomationProperties.SetName(eye,label);
            status.Visibility=Visibility.Collapsed;
        }
        void Copy(string text)
        {
            if(eye.IsChecked!=true||string.IsNullOrEmpty(text))return;
            try{clipboard.Copy(text);status.Text="已复制";status.Foreground=Fill(Good);}
            catch{status.Text="剪贴板暂时不可用，请重试。";status.Foreground=Fill(Alert);}
            status.Visibility=Visibility.Visible;
        }
        value.CopyingToClipboard+=(_,e)=>{e.Handled=true;Copy(value.SelectedText);};
        copy.Click+=(_,_)=>Copy(value.Text);
        eye.Click+=(_,_)=>Show(eye.IsChecked==true);
        var watch=new Stopwatch();
        var timer=DispatcherQueue.CreateTimer();
        timer.Interval=TimeSpan.FromMilliseconds(100);
        bool confirming=false,finished=false;
        void Tick()
        {
            if(!confirming)return;
            double remaining=10-watch.Elapsed.TotalSeconds;
            dialog.PrimaryButtonText=remaining>0?$"确定（{(int)Math.Ceiling(remaining)}）":"确定";
            if(remaining<=0){timer.Stop();dialog.IsPrimaryButtonEnabled=true;}
        }
        void ShowCode(bool animate)
        {
            timer.Stop();watch.Reset();confirming=false;
            dialog.Title="保存恢复密钥";
            dialog.IsPrimaryButtonEnabled=true;dialog.PrimaryButtonText="完成";
            eye.IsChecked=false;Show(false);
            Replace(area,view);if(animate)Appear(view,-10,0,190);
        }
        timer.Tick+=(_,_)=>Tick();
        dialog.Content=area;ShowCode(false);
        dialog.PrimaryButtonClick+=(_,e)=>{
            e.Cancel=true;
            if(confirming)
            {
                if(watch.Elapsed.TotalSeconds<10)return;
                if(!clipboard.ClearOwnCopy())
                {
                    clipboardNote.Text="剪贴板暂时被占用，请再点一次确定。";return;
                }
                finished=true;kit.Dispose();e.Cancel=false;
                return;
            }
            confirming=true;
            eye.IsChecked=false;Show(false);
            dialog.Title="确认已妥善保管";
            Replace(area,caution);Appear(caution,10,0,190);
            dialog.IsPrimaryButtonEnabled=false;
            watch.Restart();Tick();timer.Start();
        };
        dialog.Closing+=(_,e)=>{
            if(confirming&&!finished){e.Cancel=true;ShowCode(true);}
        };
        root.SizeChanged+=FitCode;
        try
        {
            var result=await ShowDialog(dialog);
            return !closed&&result==ContentDialogResult.Primary&&finished;
        }
        finally
        {
            root.SizeChanged-=FitCode;
            timer.Stop();watch.Stop();dialogOpen=false;
            value.Text="";area.Children.Clear();dialog.Content=null;
            kit.Dispose();
            if(!clipboard.ClearOwnCopy())Notice("剪贴板正忙，请手动清除复制的恢复密钥。",true);
        }
    }
    sealed record Grant(LibraryProtection Access,bool Recovered);

    async Task<Grant?> Credential(LockMode mode,string title,string primary,LockHeader? header=null,
        RecoveryKit? setup=null,bool allowRecovery=false)
    {
        bool recovery=false,hardware=mode==LockMode.YubiKey;
        dialogOpen=true;
        try
        {
            do
            {
                string label=recovery?"恢复密钥":hardware?"YubiKey PIN":"资料库密码";
                PasswordBox Input(string caption)
                {
                    var box=new PasswordBox{Header=caption,MaxLength=recovery?64:hardware?8:512,
                        PasswordRevealMode=hardware||recovery?PasswordRevealMode.Hidden:PasswordRevealMode.Peek,
                        HorizontalAlignment=H.Stretch};
                    AutomationProperties.SetName(box,caption);return box;
                }
                var dialog=new ContentDialog{XamlRoot=root.XamlRoot,Title=recovery?"通过恢复密钥解锁":title,
                    CloseButtonText="取消",PrimaryButtonText=recovery?"恢复访问":primary,
                    DefaultButton=ContentDialogButton.Primary};
                if(allowRecovery)dialog.SecondaryButtonText=recovery?"返回":"使用恢复密钥";
                var main=Input(label);
                var repeated=setup!=null?Input("确认密码"):null;
                var fields=Stack(13);fields.Width=AdaptiveLayout.DialogWidth(root.ActualWidth,406);
                void Fit(object sender,SizeChangedEventArgs args)=>fields.Width=AdaptiveLayout.DialogWidth(args.NewSize.Width,406);
                var progress=Txt("",13,Sub,false,true);
                var error=Txt("",13,Alert,false,true);error.Visibility=Visibility.Collapsed;
                AutomationProperties.SetLiveSetting(error,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
                using var probe=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                PivProtection.Identity? device=null;
                var retry=new Button{Content="重新读取",Visibility=Visibility.Collapsed};
                var tabs=new SelectorBar();
                var passwordTab=new SelectorBarItem{Text="密码",Icon=new FontIcon{Glyph=Glyph.Shield}};
                var keyTab=new SelectorBarItem{Text="YubiKey",Icon=new FontIcon{Glyph=Glyph.Key}};
                if(setup!=null)
                {
                    tabs.Items.Add(passwordTab);tabs.Items.Add(keyTab);
                    tabs.SelectedItem=hardware?keyTab:passwordTab;
                    fields.Children.Add(tabs);
                }
                progress.Visibility=hardware&&!recovery?Visibility.Visible:Visibility.Collapsed;
                fields.Children.Add(progress);
                fields.Children.Add(retry);
                if(hardware&&!recovery)main.IsEnabled=dialog.IsPrimaryButtonEnabled=false;
                if(setup!=null&&!hardware)main.PlaceholderText="至少 8 个字符";
                fields.Children.Add(main);
                if(repeated!=null)fields.Children.Add(repeated);
                fields.Children.Add(error);
                dialog.Content=fields;
                Grant? result=null;
                bool submitting=false;
                int generation=0;
                async Task InspectDevice()
                {
                    if(probe.IsCancellationRequested||submitting||!hardware||recovery)return;
                    int request=++generation;
                    device=null;
                    retry.Visibility=Visibility.Collapsed;
                    main.IsEnabled=dialog.IsPrimaryButtonEnabled=false;
                    progress.Text="正在读取 YubiKey…";progress.Visibility=Visibility.Visible;
                    error.Visibility=Visibility.Collapsed;
                    try
                    {
                        var found=await PivProtection.Describe(header,probe.Token);
                        if(probe.IsCancellationRequested||request!=generation||!dialog.IsLoaded)return;
                        device=found;progress.Text="";progress.Visibility=Visibility.Collapsed;
                        main.IsEnabled=dialog.IsPrimaryButtonEnabled=true;
                        main.Focus(FocusState.Programmatic);
                    }
                    catch(Exception ex)
                    {
                        if(probe.IsCancellationRequested||request!=generation||!dialog.IsLoaded)return;
                        progress.Visibility=Visibility.Collapsed;
                        error.Text=SafeMessage(ex);error.Visibility=Visibility.Visible;
                        retry.Visibility=Visibility.Visible;
                    }
                }
                tabs.SelectionChanged+=async (_,_)=>{
                    if(submitting||setup==null||probe.IsCancellationRequested||tabs.SelectedItem==null)return;
                    var useKey=tabs.SelectedItem==keyTab;
                    if(useKey==hardware)return;
                    generation++;device=null;hardware=useKey;mode=hardware?LockMode.YubiKey:LockMode.Password;
                    main.Password="";repeated!.Password="";
                    string fieldName=hardware?"YubiKey PIN":"资料库密码";
                    main.Header=fieldName;AutomationProperties.SetName(main,fieldName);
                    main.MaxLength=hardware?8:512;
                    main.PasswordRevealMode=hardware?PasswordRevealMode.Hidden:PasswordRevealMode.Peek;
                    main.PlaceholderText=hardware?"":"至少 8 个字符";
                    repeated.Visibility=hardware?Visibility.Collapsed:Visibility.Visible;
                    progress.Visibility=hardware?Visibility.Visible:Visibility.Collapsed;
                    retry.Visibility=error.Visibility=Visibility.Collapsed;
                    main.IsEnabled=dialog.IsPrimaryButtonEnabled=!hardware;
                    Appear(main,hardware?9:-9,0,170);
                    if(hardware)await InspectDevice();
                    else main.Focus(FocusState.Programmatic);
                };
                retry.Click+=async (_,_)=>await InspectDevice();
                dialog.Opened+=async (_,_)=>{
                    if(hardware&&!recovery)await InspectDevice();
                    else main.Focus(FocusState.Programmatic);
                };
                dialog.Closing+=(_,e)=>{if(submitting)e.Cancel=true;};
                dialog.PrimaryButtonClick+=async (_,e)=>{
                    if(submitting||hardware&&!recovery&&device==null){e.Cancel=true;return;}
                    var deferral=e.GetDeferral();
                    submitting=true;error.Visibility=Visibility.Collapsed;
                    string input=main.Password;
                    string? again=hardware?null:repeated?.Password;
                    tabs.IsEnabled=false;main.Password="";if(repeated!=null)repeated.Password="";
                    main.IsEnabled=false;if(repeated!=null)repeated.IsEnabled=false;
                    if(hardware&&!recovery)
                    {
                        progress.Text="如有闪烁，请触摸 YubiKey";
                        progress.Visibility=Visibility.Visible;
                    }
                    try
                    {
                        if(again!=null&&again!=input)throw new ArgumentException("两次输入的密码不一致。");
                        var access=hardware&&!recovery?
                            await PivProtection.Authenticate(header??(LockHeader.New(mode) with{RecoveryPublic=setup!.Envelope}),
                                input,setup!=null,device!,probe.Token):
                            await Task.Run(()=>setup!=null?LibraryProtection.Create(mode,input,setup.Envelope):
                                recovery?RecoveryKit.Open(header!,input):LibraryProtection.Unlock(header!,input));
                        result=new(access,recovery);
                    }
                    catch(Exception ex)
                    {
                        e.Cancel=true;
                        progress.Visibility=Visibility.Collapsed;
                        if(hardware&&!recovery&&ex is not ArgumentException)
                        {
                            device=null;dialog.IsPrimaryButtonEnabled=false;
                            retry.Visibility=Visibility.Visible;
                        }
                        else
                        {
                            main.IsEnabled=true;main.Focus(FocusState.Programmatic);
                        }
                        error.Text=SafeMessage(ex);error.Visibility=Visibility.Visible;
                        if(repeated!=null)repeated.IsEnabled=true;
                    }
                    finally
                    {
                        input="";again=null;main.Password="";
                        if(repeated!=null)repeated.Password="";
                        tabs.IsEnabled=true;submitting=false;deferral.Complete();
                    }
                };
                ContentDialogResult chosen;
                root.SizeChanged+=Fit;
                try
                {
                    chosen=await ShowDialog(dialog,r=>r==ContentDialogResult.Secondary||
                        r==ContentDialogResult.Primary&&setup!=null);
                }
                finally{root.SizeChanged-=Fit;probe.Cancel();main.Password="";if(repeated!=null)repeated.Password="";}
                if(closed){result?.Access.Dispose();return null;}
                if(chosen==ContentDialogResult.Primary)return result;
                result?.Access.Dispose();
                if(chosen!=ContentDialogResult.Secondary||!allowRecovery)return null;
                recovery=!recovery;
            }
            while(!closed);
            return null;
        }
        finally{dialogOpen=false;}
    }
}
