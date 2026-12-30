using System.Diagnostics;
using System.Security.Cryptography;

namespace OCStudio;

sealed partial class StudioWindow
{
    static LibraryDatabase OpenBasic(string root)=>new(LibraryDatabase.PathAt(root),LibraryProtection.Unlock(LibraryDatabase.Inspect(root).Header));

    Button LocateTool(Media item,bool current=false)
    {
        Media File()=>current?previewFiles[slide]:item;
        return item.InDatabase?Tool(Glyph.Download,"导出原件",()=>_=ExportMedia(File())):
            Tool(Glyph.Open,"在文件夹中显示",()=>Open(File().FilePath,true));
    }
    Task<bool> ConfirmPlainExport()=>Decision("导出未加密的原件？","导出");
    async Task ExportMedia(Media item,bool open=false)
    {
        try
        {
            var folder=await PickDestination();
            if(folder==null)return;
            if(storage?.Access.Protected==true&&!await ConfirmPlainExport())return;
            var output=SafeIO.Unique(folder,item.Area==Area.Art?ArtworkNumbers.OutputName(item.Label,item.Ext):item.NameOnDisk);
            await RunJob("正在导出原件…",()=>{
                if(item.Area==Area.Templates)Core.Archive.ExportPsd(item,output);
                else Core.Archive.ExportOriginal(item,output);
            },"已导出至 "+output,()=>{
                if(open&&(Rules.RightsFiles.Contains(item.Ext)||item.Ext==".psd"))
                    Process.Start(new ProcessStartInfo(output){UseShellExecute=true,Verb="open"})?.Dispose();
            },false,changes:false);
        }
        catch(Exception e){Fail(e);}
    }
    async Task ExportArchive(Person? owner=null)
    {
        if(library?.Database is not DbSnapshot snapshot||storage==null)return;
        try
        {
            var folder=await PickDestination();
            if(folder==null)return;
            if(!await Decision("导出未加密的资料和原件？","导出"))return;
            string output="";
            await RunJob("正在导出资料…",()=>output=storage.Export(snapshot,folder,owner?.FolderName,
                (n,total)=>DispatcherQueue.TryEnqueue(()=>{if(busy&&!closed)Busy($"正在导出   {n} / {total}");})),
                "",()=>Notice("已导出至 "+output),false,changes:false);
        }
        catch(Exception e){Fail(e);}
    }

    static string SafeMessage(Exception ex)=>ex switch{
        CryptographicException=>"凭据不正确，或资料库内容未通过校验。原始资料未被覆盖。",
        Microsoft.Data.Sqlite.SqliteException{SqliteErrorCode:5 or 6}=>"资料库正被其他程序占用，请稍后重试。",
        Microsoft.Data.Sqlite.SqliteException{SqliteErrorCode:8}=>"暂时无法写入，请检查文件占用、写入权限或存储卡写保护后重试。",
        Microsoft.Data.Sqlite.SqliteException{SqliteErrorCode:13}=>"存储空间不足。请腾出空间后重试。",
        Microsoft.Data.Sqlite.SqliteException{SqliteErrorCode:10 or 14}=>"暂时无法访问资料库。请检查设备连接及文件权限后重试。",
        Microsoft.Data.Sqlite.SqliteException=>"无法读取或更新资料库，请检查文件后重新打开。",
        IOException io when (io.HResult&0xffff) is 32 or 33=>"文件正被其他程序占用，请关闭占用它的程序后重试。",
        IOException io when (io.HResult&0xffff) is 39 or 112=>"存储空间不足。请腾出空间后重试。",
        IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException=>ex.Message,
        _=>"操作未能完成，请检查凭据、文件位置或设备连接。"};
    Button LocalButton(string glyph,string label,Action execute,bool primary=false)
    {
        var button=new Button{Content=Row(10,new FontIcon{Glyph=glyph,FontSize=16},new TextBlock{Text=label}),VerticalAlignment=V.Center};
        if(primary)button.Style=(Style)Application.Current.Resources["AccentButtonStyle"];
        AutomationProperties.SetName(button,label);
        button.Click+=(_,_)=>{if(!closed)Try(execute);};
        return button;
    }

    bool settingsOpen;
    double settingsReturnOffset;
    bool Signed=>library?.Database?.Index.SigningPublicKey!=null;
    const string SignedWarning="文件受签名保护，若未移除签名则可能受到警告";
    async Task<bool> AllowSignedChange(bool returnToEditor=false)=>!Signed||
        await Decision("继续修改？","继续",SignedWarning,returnToEditor:returnToEditor);

    Task StorageOptions()
    {
        if(closed||dialogOpen||busy||locked||library==null||settingsOpen)return Task.CompletedTask;
        settingsReturnOffset=scroller?.VerticalOffset??0;
        ClearSelection();LeaveSection(false,false);
        settingsOpen=true;Notice(null);DrawSidebar();ShowPage();EnterSection(false);
        if(frame.DisplayMode!=NavigationViewDisplayMode.Expanded)frame.IsPaneOpen=false;
        return Task.CompletedTask;
    }
    void LeaveSettings()
    {
        LeaveSection(true,false);settingsOpen=false;Notice(null);DrawSidebar();
        ShowPage(offset:settingsReturnOffset);EnterSection(true);
    }
    void StoragePage(double previous)
    {
        filterBar.Visibility=Visibility.Collapsed;
        filterBar.Children.Clear();Put(filterBar,filters,1);
        filters.Children.Clear();roleCards.Clear();
        var title=Txt("资料库与保护",26,Text,true);
        fitHeader=size=>title.FontSize=size.Small?22:26;
        fitHeader(Metrics);
        Replace(header,WithBack(title));
        var list=Stack(9);list.Padding=new(0,5,12,24);
        // The ScrollViewer already constrains the content to its viewport.
        // A separate maximum on its stretched child offsets it on wide screens.
        list.HorizontalAlignment=H.Stretch;
        void Heading(string label)
        {
            var text=Txt(label,14,Sub,true);
            text.Margin=new(0,list.Children.Count==0?1:12,0,1);list.Children.Add(text);
        }
        Button ActionButton(string glyph,string label,string task,bool primary=false)=>
            Btn(glyph,label,()=>_=StorageCommand(task),primary);
        void Item(string icon,string name,string? detail,params UIElement[] actions)
        {
            var row=Columns(34,-1,0);row.ColumnSpacing=12;
            row.RowDefinitions.Add(new(){Height=GridLength.Auto});
            row.RowDefinitions.Add(new(){Height=GridLength.Auto});
            row.MinHeight=42;row.Padding=new(2,0,1,0);
            Put(row,Icon(icon,19,Text));
            var names=Stack(3,Txt(name,15,Text,true));names.VerticalAlignment=V.Center;
            if(!string.IsNullOrEmpty(detail))names.Children.Add(Txt(detail,13,Sub));
            Put(row,names,1);
            var actionsRow=Row(8,actions);actionsRow.VerticalAlignment=V.Center;
            Put(row,actionsRow,2);
            row.SizeChanged+=(_,e)=>{
                bool wrap=e.NewSize.Width<(actions.Length>1?464:320)*TextScale;
                Grid.SetColumnSpan(names,wrap?2:1);
                Grid.SetRow(actionsRow,wrap?1:0);Grid.SetColumn(actionsRow,wrap?0:2);
                Grid.SetColumnSpan(actionsRow,wrap?3:1);
                actionsRow.HorizontalAlignment=H.Right;
                actionsRow.Margin=new(0,wrap?9:0,0,0);
                FitActions(actionsRow,false,actions.Length>1&&e.NewSize.Width<244*TextScale);
            };
            list.Children.Add(Box(row,8,Panel,13));
        }
        if(storage==null)
        {
            list.Children.Add(HintLine("资料库暂时不可用。"));
        }
        else
        {
            Heading("安全");
            var access=storage.Access;
            if(access.Protected)
                Item(Glyph.Shield,"访问保护","已保护",
                    ActionButton(Glyph.Key,"移除保护","remove"),ActionButton("\uE72E","立即锁定","lock",true));
            else Item(Glyph.Shield,"访问保护","未保护",
                ActionButton(Glyph.Add,"增加保护","enroll",true));
            Item("\uE8D7","数字签名",Signed?"已签名":"未签名",
                !Signed?ActionButton("\uEDC6","签名","sign"):ActionButton(Glyph.Check,"验签","verify-sign"));
            Heading("数据");
            Item(Glyph.Drive,"资料库完整性",null,ActionButton(Glyph.Check,"检查完整性","verify"));
            Item(Glyph.Folder,"资料与原件",null,ActionButton(Glyph.Download,"导出全部资料","export"));
        }
        var scroll=Scroll(list);
        if(previous>0)scroll.Loaded+=(_,_)=>{
            if(scroller==scroll)scroll.ChangeView(null,Math.Min(previous,scroll.ScrollableHeight),null,true);
        };
        scroller=scroll;Replace(body,scroll);
    }
    async Task StorageCommand(string command)
    {
        if(closed||dialogOpen||busy||locked||!settingsOpen||storage==null||library==null)return;
        try
        {
            switch(command)
            {
                case "verify":
                    var current=storage;
                    Busy("正在检查完整性…");
                    try
                    {
                        await Task.Run(()=>{
                            if(!Connected())throw new IOException("资料库位置已更改，请刷新后重试。");
                            current.Verify(lifetime.Token);
                        });
                    }
                    finally{if(!closed)Busy(null);}
                    if(!closed)await Inform("完整性检查通过");
                    break;
                case "export":await ExportArchive();break;
                case "enroll":if(await AllowSignedChange())await Enroll();break;
                case "remove":if(await AllowSignedChange())await RemoveProtection();break;
                case "lock":ForgetSession();LockedPage();break;
                case "sign":await SignDatabase();break;
                case "verify-sign":await VerifySignature();break;
            }
        }
        catch(Exception e)
        {
            if(!closed)await Inform(command switch{
                "sign"=>"签名未完成","verify-sign"=>"无法验签","verify"=>"检查未完成",
                "export"=>"导出未完成",_=>"操作未完成"},SafeMessage(e));
        }
    }
}
