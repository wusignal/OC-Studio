using System.Diagnostics;
using System.Security.Cryptography;

namespace OCStudio;

sealed partial class StudioWindow
{
    static LibraryDatabase OpenBasic(string root)=>new(LibraryDatabase.PathAt(root),new LibraryProtection(LibraryDatabase.Inspect(root)));

    Button LocateTool(Media item,bool current=false)
    {
        Media File()=>current?previewFiles[slide]:item;
        return item.InDatabase?Tool(Glyph.Download,"导出原件",()=>_=ExportMedia(File())):
            Tool(Glyph.Open,"在文件夹中显示",()=>Open(File().FilePath,true));
    }
    async Task ExportMedia(Media item,bool open=false)
    {
        try
        {
            var folder=await PickDestination();
            if(folder==null)return;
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
        System.Text.Json.JsonException=>"存档中的 JSON 数据不完整或格式有误。",
        CryptographicException=>"资料库内容未通过校验。原始资料未被覆盖。",
        Microsoft.Data.Sqlite.SqliteException{SqliteErrorCode:5 or 6}=>"资料库正被其他程序占用，请稍后重试。",
        Microsoft.Data.Sqlite.SqliteException{SqliteErrorCode:8}=>"暂时无法写入，请检查文件占用、写入权限或存储卡写保护后重试。",
        Microsoft.Data.Sqlite.SqliteException{SqliteErrorCode:13}=>"存储空间不足。请腾出空间后重试。",
        Microsoft.Data.Sqlite.SqliteException{SqliteErrorCode:10 or 14}=>"暂时无法访问资料库。请检查设备连接及文件权限后重试。",
        Microsoft.Data.Sqlite.SqliteException=>"无法读取或更新资料库，请检查文件后重新打开。",
        IOException io when (io.HResult&0xffff) is 32 or 33=>"文件正被其他程序占用，请关闭占用它的程序后重试。",
        IOException io when (io.HResult&0xffff) is 39 or 112=>"存储空间不足。请腾出空间后重试。",
        IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException=>ex.Message,
        _=>"操作未能完成，请检查文件位置或设备连接。"};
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
    bool reduceMotion;
    static string PreferencesPath=>Path.Join(Program.Root,"settings.json");
    void ReadPreferences()
    {
        if(Program.Probe)return;
        try
        {
            if(new FileInfo(PreferencesPath) is not {Exists:true,Length:<65536})return;
            using var doc=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(PreferencesPath));
            var prefs=doc.RootElement;
            if(prefs.ValueKind!=System.Text.Json.JsonValueKind.Object)return;
            folderMode=prefs.TryGetProperty("Folders",out var a)&&a.ValueKind==System.Text.Json.JsonValueKind.True;
            if(prefs.TryGetProperty("Decoder",out var decoder)&&decoder.ValueKind==System.Text.Json.JsonValueKind.Object&&
                decoder.TryGetProperty("Path",out var path)&&path.ValueKind==System.Text.Json.JsonValueKind.String&&
                decoder.TryGetProperty("Digest",out var hash)&&hash.ValueKind==System.Text.Json.JsonValueKind.String&&hash.GetString()?.Length==64)
                ExternalDecoder.Selected=new(path.GetString()!,hash.GetString()!);
            reduceMotion=prefs.TryGetProperty("ReduceMotion",out var b)&&b.ValueKind==System.Text.Json.JsonValueKind.True;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){}
    }
    void SavePreferences()
    {
        if(Program.Probe)return;
        try
        {
            var json=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {Folders=folderMode,ReduceMotion=reduceMotion,Decoder=ExternalDecoder.Selected});
            SafeIO.Write(PreferencesPath,File.Exists(PreferencesPath),stream=>stream.Write(json),()=>{});
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){Notice("设置仅本次有效。",true);}
    }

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
        var title=Txt("设置",26,Text,true);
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
            // Apply the minimum to the content track. A minimum on the outer grid
            // leaves surplus space below both Auto rows on wide layouts.
            row.RowDefinitions.Add(new(){Height=GridLength.Auto,MinHeight=42});
            row.RowDefinitions.Add(new(){Height=GridLength.Auto});
            row.Padding=new(2,0,1,0);
            Put(row,Icon(icon,19,Text));
            var label=Txt(name,15,Text,true);
            label.TextLineBounds=TextLineBounds.Tight;
            var names=Stack(3,label);names.VerticalAlignment=V.Center;
            if(!string.IsNullOrEmpty(detail))names.Children.Add(Txt(detail,13,Sub));
            Put(row,names,1);
            foreach(var button in actions.OfType<Button>())
            {
                button.VerticalContentAlignment=V.Center;
                button.Padding=Pad(12,6);
                if(button.Content is StackPanel panel)
                {
                    panel.VerticalAlignment=V.Center;
                    foreach(var element in panel.Children.OfType<FrameworkElement>())element.VerticalAlignment=V.Center;
                    foreach(var text in panel.Children.OfType<TextBlock>())text.TextLineBounds=TextLineBounds.Tight;
                }
            }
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
            ToggleSwitch Switch(string label,bool value,Action<bool> change)
            {
                var control=new ToggleSwitch{IsOn=value,OnContent="开",OffContent="关",MinWidth=0,
                    VerticalAlignment=V.Center,VerticalContentAlignment=V.Center};
                AutomationProperties.SetName(control,label);
                control.Toggled+=(_,_)=>{change(control.IsOn);SavePreferences();};
                return control;
            }
            Heading("浏览");
            Item(Glyph.Folder,"按分组浏览稿件",null,Switch("按分组浏览稿件",folderMode,value=>{
                folderMode=value;groupFilter=null;folderScroll=0;folderQuery="";
            }));
            Item("\uE768","减少动画",null,Switch("减少动画",reduceMotion,value=>reduceMotion=value));
            if(ExternalDecoder.Selected==null)
                Item("\uE91B","图片备用解码器","内置 FFmpeg",ActionButton(Glyph.Folder,"自定义","decoder"));
            else
                Item("\uE91B","图片备用解码器","自定义 FFmpeg",ActionButton(Glyph.Folder,"更换","decoder"),
                    ActionButton(Glyph.Close,"移除","clear-decoder"));
            Heading("资料库");
            Item(Glyph.Drive,"存档",null,ActionButton(Glyph.Download,"导出存档","save"),
                ActionButton("\uE8B5","导入存档","load",true));
            Item(Glyph.Folder,"资料与原件",null,ActionButton(Glyph.Download,"导出全部资料","export"));
            Item(Glyph.Check,"资料库完整性",null,ActionButton(Glyph.Check,"检查完整性","verify"));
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
                case "decoder":
                    var selection=await PickFiles([".exe"],1);
                    if(selection.Length!=1||closed)return;
                    if(!await Decision("使用这个 FFmpeg？","使用","仅在系统无法解码时运行。请确认文件来源可信。\n"+selection[0]))return;
                    Busy("正在读取解码器…");
                    try{ExternalDecoder.Selected=await Task.Run(()=>ExternalDecoder.Select(selection[0]));}
                    finally{if(!closed)Busy(null);}
                    if(!closed){SavePreferences();ShowPage(preserveScroll:true);}
                    break;
                case "clear-decoder":
                    ExternalDecoder.Selected=null;
                    SavePreferences();ShowPage(preserveScroll:true);
                    break;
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
                case "save":
                    if(library.Database is not DbSnapshot snapshot)return;
                    var folder=await PickDestination();
                    if(folder==null||closed)return;
                    string output="";
                    await RunJob("正在导出存档…",()=>output=storage.ExportPlain(snapshot,folder,lifetime.Token),
                        "",()=>Notice("已导出至 "+output),false);
                    break;
                case "load":
                    var files=await PickFiles([".db"],1);
                    if(files.Length!=1||closed||library.Database is not DbSnapshot previous)return;
                    if(!await Decision("覆盖当前资料库？","导入",$"将用「{Path.GetFileName(files[0])}」替换所有资料。此操作无法撤销。"))return;
                    ResetMatches(true);DrawScanStatus();CancelPreviews();EndImageSession();
                    if(await RunJob("正在导入存档…",()=>storage.ImportDatabase(previous,files[0],lifetime.Token),"",reload:false))
                    {
                        if(closed)return;
                        ForgetSession();
                        await OpenStorage(false);
                        if(!closed&&!locked)Notice("已导入存档");
                    }
                    break;
            }
        }
        catch(Exception e)
        {
            Program.Report(e,"settings");
            if(!closed)await Inform(command switch{
                "load"=>"导入未完成","save"=>"导出未完成","verify"=>"检查未完成",
                "export"=>"导出未完成",_=>"操作未完成"},SafeMessage(e));
        }
    }
}
