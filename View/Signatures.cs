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
        if(!await Decision("清理中断的签名副本？","清理副本",
            "副本可能含有完整原件。清理不会更改当前资料库。"))return;
        if(!closed&&db==storage)await RunJob("正在清理临时副本…",()=>db.CleanInterruptedSignatures(copies),
            "已清理签名临时副本",reload:false,changes:false);
    }

    Task ShowSignatureComplete()=>Inform("签名完成",button:"完成",requireClick:true);

    async Task SignDatabase()
    {
        if(library?.Database is not {} snapshot||storage==null||closed||busy||dialogOpen||locked)return;
        using var lease=RequireWindow().ReserveChange();
        var db=storage;
        PivProtection.Identity device;
        Busy("正在读取 YubiKey…");
        try{device=await PivProtection.SigningDevice(lifetime.Token);}
        finally{if(!closed)Busy(null);}
        if(closed)return;

        var pin=new PasswordBox{Header="YubiKey PIN",MaxLength=8,PasswordRevealMode=PasswordRevealMode.Hidden};
        AutomationProperties.SetName(pin,"YubiKey PIN");
        PivProtection.SigningPin? secret=null;
        try
        {
            bool accepted=await Ask("签名资料库","签名并退出",Stack(0,pin),
                ()=>{secret?.Dispose();secret=new(pin.Password);pin.Password="";},null,pin);
            if(!accepted||secret==null||closed)return;
            ResetMatches(true);CancelPreviews();StopFlight();
            Busy("正在准备签名…");
            var label=Txt("正在签名",24,Text,true);
            var panel=Stack(16,label,new ProgressBar{IsIndeterminate=true});
            panel.Width=410;
            LockScreen(panel);
            var dispatcher=DispatcherQueue;
            try
            {
                await Task.Run(()=>db.SignDatabase(snapshot,device.PublicKey,
                    digest=>PivProtection.Sign(device,secret,digest,lifetime.Token).GetAwaiter().GetResult(),lifetime.Token,
                    line=>dispatcher.TryEnqueue(()=>{
                        if(!closed&&busy&&locked)label.Text=line.Contains("触摸")?"如有闪烁，请触摸 YubiKey":"正在签名";
                    })));
            }
            catch
            {
                if(!closed){Busy(null);LeaveLock();DrawSidebar();ShowPage();}
                throw;
            }
            secret.Dispose();secret=null;
            if(closed)return;
            Busy(null);
            Depart(panel,0,-5,120);
            securityPage.Children.Clear();
            // A successful signature changes the file identity. This session
            // must never resume editing the pre-signing snapshot.
            try{await ShowSignatureComplete();}
            finally{if(!closed)Close();}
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
        var result=await Question(dialog,r=>r==ContentDialogResult.Secondary);
        if(closed)return;
        if(result==ContentDialogResult.Primary&&!valid){await SignDatabase();return;}
        if(result!=ContentDialogResult.Secondary)return;
        if(!await Decision("移除签名？","移除签名","移除后将无法再验证这次签名。"))return;
        await RunJob("正在移除签名…",()=>db.RemoveSignature(snapshot),"已移除签名",changes:false);
    }
}
