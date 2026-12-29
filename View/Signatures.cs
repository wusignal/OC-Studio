namespace OCStudio;

sealed partial class StudioWindow
{
    async Task CheckSigningWorkspace(LibraryDatabase db)
    {
        if(closed||locked||db!=storage||busy||dialogOpen)return;
        LibraryDatabase.SigningWorkspace[] copies;
        try{copies=await Task.Run(db.InterruptedSignatures);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return;}
        if(copies.Length==0||closed||locked||db!=storage||busy||dialogOpen)return;
        if(!await Ask("清理中断的签名副本？","清理副本",Stack(8,
            HintLine($"检测到 {copies.Length} 份签名临时资料，可能包含完整原件。清理不会更改当前资料库。"))))return;
        if(!closed&&db==storage)await RunJob("正在清理临时副本…",()=>db.CleanInterruptedSignatures(copies),
            "已清理签名临时副本",reload:false,changes:false);
    }

    async Task SignDatabase()
    {
        if(library?.Database is not {} snapshot||storage==null||closed||busy||dialogOpen||locked)return;
        using var lease=RequireWindow().ReserveChange();
        var db=storage;
        PivProtection.Identity device;
        Busy("正在读取 9C 公钥…");
        try{device=await PivProtection.SigningDevice(lifetime.Token);}
        finally{if(!closed)Busy(null);}
        if(closed)return;

        var pin=new PasswordBox{Header="PIV PIN",MaxLength=8,PasswordRevealMode=PasswordRevealMode.Hidden};
        AutomationProperties.SetName(pin,"PIV PIN");
        PivProtection.SigningPin? secret=null;
        try
        {
            bool accepted=await Ask("签名资料库","签名并退出",Stack(14,
                Txt(device.Description,14,Sub,true),pin,HintLine("签名期间将独占资料库，完成后自动退出。")),
                ()=>{secret?.Dispose();secret=new(pin.Password);pin.Password="";},null,pin);
            if(!accepted||secret==null||closed)return;
            ResetMatches(true);CancelPreviews();StopFlight();
            Busy("正在准备签名…");
            var label=Txt("正在核对资料库…",14,Sub,false,true);
            var panel=Stack(16,Txt("正在签名",24,Text,true),new ProgressBar{IsIndeterminate=true},label);
            panel.Width=410;
            LockScreen(panel);
            var dispatcher=DispatcherQueue;
            try
            {
                await Task.Run(()=>db.SignDatabase(snapshot,device.PublicKey,
                    digest=>PivProtection.Sign(device,secret,digest,lifetime.Token).GetAwaiter().GetResult(),lifetime.Token,
                    line=>dispatcher.TryEnqueue(()=>{
                        if(!closed&&busy&&locked)label.Text=line;
                    })));
            }
            catch
            {
                if(!closed){Busy(null);LeaveLock();DrawSidebar();ShowPage();}
                throw;
            }
            if(!closed){Busy(null);Close();}
        }
        finally{pin.Password="";secret?.Dispose();}
    }

    async Task VerifySignature()
    {
        if(storage==null||library?.Database is not {} snapshot||!Signed)return;
        var db=storage;
        Busy("正在验签…");
        bool valid;
        try{valid=await Task.Run(()=>db.VerifySignature(snapshot,lifetime.Token));}
        finally{if(!closed)Busy(null);}
        if(closed)return;
        var dialog=new ContentDialog{
            XamlRoot=root.XamlRoot,Title=valid?"签名匹配":"签名不匹配，文件可能遭到更改或损坏",
            PrimaryButtonText=valid?"返回":"重新签名",SecondaryButtonText="移除签名",
            DefaultButton=valid?ContentDialogButton.Primary:ContentDialogButton.None
        };
        ContentDialogResult result;
        dialogOpen=true;
        try{result=await dialog.ShowAsync();}
        finally{dialogOpen=false;}
        if(closed)return;
        if(result==ContentDialogResult.Primary&&!valid){await SignDatabase();return;}
        if(result!=ContentDialogResult.Secondary)return;
        if(!await Ask("移除签名？","移除签名",Stack(8,HintLine("移除后将无法再验证这次签名。"))))return;
        await RunJob("正在移除签名…",()=>db.RemoveSignature(snapshot),"已移除签名",changes:false);
    }
}
