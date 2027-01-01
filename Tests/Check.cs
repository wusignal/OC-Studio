using OCStudio.Core;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

static void Require(bool ok,string name)
{
    if(!ok)throw new Exception("Failed: "+name);
    Console.WriteLine("PASS  "+name);
}

if(args is ["--instance-fixture",var instanceRun])
{
    Environment.ExitCode=InstanceChecks.Child(instanceRun);
    return;
}
if(args is ["--transfer-stress"])
{
    TransferStress.Run(Require);
    return;
}
if(args is ["--interrupt-fixture",var runId,var activity])
{
    InterruptionChecks.Child(runId,activity);
    return;
}
if(args is ["--signed-sample",var destination])
{
    // This helper refuses nonempty or previously existing destinations.
    LayerSamples.Prepare(destination);
    var file=LibraryDatabase.PathAt(destination);
    using var db=new LibraryDatabase(file,LibraryProtection.Unlock(LibraryDatabase.Inspect(destination).Header));
    using var signer=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    db.SignDatabase(db.Load(),signer.ExportSubjectPublicKeyInfo(),
        hash=>signer.SignHash(hash,DSASignatureFormat.Rfc3279DerSequence));
    Require(db.VerifySignature(db.Load()),"signed UI fixture");
    return;
}
if(args.Length==2&&args[0]=="--layer-sample")
{
    LayerSamples.Prepare(args[1]);
    return;
}
if(args.Length==2&&args[0]=="--audit-layers")
{
    LayerAudit.Check(args[1]);
    return;
}

if(args.Length==3&&args[0]=="--upgrade-copy")
{
    LayoutMigration.Run(args[1],args[2]);
    return;
}
if(args.Length==3&&args[0]=="--compare")
{
    // Strict, read-only migration audit independent of the importer. Enumerate
    // everything (including ignored files), match every relative path and hash
    // the actual decoded stream, not just the stored reference digest.
    string origin=Path.GetFullPath(args[1]),dest=Path.GetFullPath(args[2]);
    using var storage=new LibraryDatabase(LibraryDatabase.PathAt(dest),
        LibraryProtection.Unlock(LibraryDatabase.Inspect(dest).Header));
    storage.Verify();
    var snapshot=storage.Load();
    var files=new HashSet<string>(snapshot.Index.Files.Keys,StringComparer.Ordinal);
    var docs=new HashSet<string>(snapshot.Index.Documents.Keys,StringComparer.Ordinal);
    int inputs=0,changed=0,configs=0,zones=0;
    long total=0;
    foreach(string category in new[]{Rules.Characters,Rules.Rights,Rules.Templates})
    {
        var folder=Path.Join(origin,category);
        if(!Directory.Exists(folder))continue;
        SafeIO.CheckAncestors(folder);
        var folders=new Stack<string>();folders.Push(folder);
        while(folders.TryPop(out var dir))
        {
            foreach(var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if((entry.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Source contains a link.");
                if(entry is DirectoryInfo){folders.Push(entry.FullName);continue;}
                var key=Path.GetRelativePath(origin,entry.FullName).Replace('\\','/');
                using var input=SafeIO.Read(entry.FullName);
                if(docs.Remove(key))
                {
                    var expected=JsonNode.Parse(input)!.AsObject();
                    if(key.StartsWith(Rules.Characters+"/")&&key.EndsWith("/"+Rules.Config))
                    {
                        foreach(var image in expected["图片"]!.AsArray().Select(n=>n!.AsObject()))
                        {
                            string? label=(string?)image["名称"];
                            string? stem=Path.GetFileNameWithoutExtension((string?)image["文件"]);
                            if(string.IsNullOrWhiteSpace(label)||!image.ContainsKey("存储文件名")&&
                                label==stem&&stem is {Length:>=5}&&stem.All(char.IsAsciiDigit))
                            {if(label!=null)changed++;image["名称"]=null;}
                        }
                    }
                    if(!JsonNode.DeepEquals(expected,snapshot.Index.Documents[key]))
                        throw new IOException("Configuration mismatch: "+key);
                    configs++;
                }
                else if(files.Remove(key))
                {
                    var asset=snapshot.Index.Files[key];
                    using var data=storage.Read(asset);
                    if(asset.Zone>0)zones++;
                    if(DownloadZone.Read(input)!=asset.Zone)throw new IOException("Source zone mismatch: "+key);
                    if(input.Length!=data.Length||!SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(data)))
                        throw new IOException("Decoded original mismatch: "+key);
                    total+=input.Length;
                }
                else throw new IOException("Source entry missing from database: "+key);
                inputs++;
            }
        }
    }
    Require(files.Count+docs.Count==0,"matched all database paths with original source");
    snapshot.Check();
    Console.WriteLine($"Verified {inputs-configs} originals, {total} bytes, {configs} configuration documents, {changed} placeholder labels normalized, {zones} origin zones preserved");
    return;
}

if(args.Length==3&&args[0]=="--migrate")
{
    var root=Path.GetFullPath(args[2]);
    if(!Directory.Exists(root))Directory.CreateDirectory(root);
    var watch=System.Diagnostics.Stopwatch.StartNew();
    LibraryDatabase.Migrate(Path.GetFullPath(args[1]),root,progress:(i,n)=>{if(i%20==0||i==n)Console.WriteLine($"Migrating {i}/{n}");});
    Console.WriteLine($"Verified database in {watch.Elapsed.TotalSeconds:N1} s");
    args=["--audit-db",root];
}
if(args.Length==2 && args[0] is "--audit" or "--audit-db")
{
    var timer=System.Diagnostics.Stopwatch.StartNew();
    using var storage=args[0]=="--audit-db"?new LibraryDatabase(LibraryDatabase.PathAt(args[1]),
        LibraryProtection.Unlock(LibraryDatabase.Inspect(args[1]).Header)):null;
    var lib=new Archive(args[1],storage);
    Console.WriteLine($"Index open {timer.Elapsed.TotalMilliseconds:F1} ms");
    if(storage!=null)
    {
        storage.Verify();
        var catalog=lib.Database!.Index;
        int blank=lib.All.Count(f=>f.Area==Area.Art&&f.Info.Name.Length==0);
        int nulls=catalog.Documents.Values.Where(o=>o["图片"]!=null).SelectMany(o=>o["图片"]!.AsArray())
            .Count(n=>n!.AsObject().ContainsKey("名称")&&n["名称"]==null);
        Require(blank==nulls,"empty remark count matches null records");
        Console.WriteLine($"Assets {catalog.Files.Count} | documents {catalog.Documents.Count} | blank {blank} | bytes {catalog.Files.Values.Sum(f=>f.Length)}");
        foreach(var p in lib.People)Console.WriteLine($"Role {p.FolderName} avatar {p.Avatar?.NameOnDisk}, rights {p.RightsCount}, views {string.Join(",",p.Profile.Views??[])}");
    }
    Require(lib.Warnings.Count==0,string.Join(" / ",lib.Warnings.DefaultIfEmpty("read-only scan")));
    Console.WriteLine($"People {lib.People.Count} | Images {lib.All.Count(m=>m.Area==Area.Art)} | Sheets {lib.All.Count(m=>m.IsView)} | Portraits {lib.People.Count(p=>p.Avatar!=null)} | Rights {lib.All.Count(m=>m.Area==Area.Rights)} | Templates {lib.Templates.Count} | Providers {lib.Providers.Count}");
    foreach(var p in lib.People)Require(!p.NeedsSync && p.Error==null && !p.HasUnresolvedImages,$"{p.Files.Count} files / index ready");
    int count=0;
    foreach(var m in lib.All.Where(m=>m.Ext==".psd"))
    {
        using var f=m.OpenCurrent();
        Psd.Check(f,true);
        var b=Psd.Preview(f,480);
        Require(b.Width>0&&b.Height>0,$"PSD {++count}  {b.Width} x {b.Height}");
    }
    return;
}

static void Deny(Action job,string name)
{
    try{job();}
    catch(Exception e) when(e is ArgumentException or IOException or InvalidDataException or FormatException or OverflowException)
    {Require(true,name);return;}
    throw new Exception("Unexpected success: "+name);
}

if(args.Length!=0)throw new ArgumentException("Use --audit <root>, --audit-db <root>, --migrate <from> <to>, --compare <source> <database directory>, or no arguments for isolated tests.");
string tmp=Path.Join(Path.GetTempPath(),"OCStudio-tests-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmp);
var original=Location.Read(tmp);
try
{
    string dir=SafeIO.Child(tmp,"sample",true);
    string input=SafeIO.Child(tmp,"input",true);
    string dest=SafeIO.Child(tmp,"out",true);
    InstanceChecks.Run(tmp,Require);
    Require(!Directory.EnumerateFileSystemEntries(dir).Any(),"arbitrary empty directory");
    var db=new Archive(dir);
    Require(db.People.Count==0&&db.Templates.Count==0,"read empty archive");
    Require(!Directory.EnumerateFileSystemEntries(dir).Any(),"reading creates no folders or placeholder files");
    var profile=new Profile("新角色","小名","2020-02-29","雪狐","未知","第一行\n第二行","冬季， 星星，冬季");
    var folder=db.CreatePerson(profile);
    Require(Directory.Exists(Path.Join(folder,"image_collection"))&&!Directory.Exists(Path.Join(folder,"双视图"))&&!Directory.Exists(Path.Join(folder,"稿件")),"create character and folders");
    Deny(()=>db.CreatePerson(profile),"no duplicate folders");
    Deny(()=>db.CreatePerson(new("../escape")),"no path traversal");
    Deny(()=>db.CreatePerson(new("CON")),"reserved device names");
    Deny(()=>db.CreatePerson(new("x",Birthday:"2021-02-29")),"validate birthday");
    Deny(()=>new PictureInfo("x",Date:"2024-13-03").Validate(),"validate date");
    Deny(()=>new PictureInfo("x",Price:"-1.25").Validate(),"validate amount");
    var doc=new Document(folder,Rules.Info);
    Require(!doc.Data.ContainsKey("收藏"),"new profile leaves legacy favorites field untouched");
    doc.Data["备注"]="外部补充";doc.Data["收藏"]="old data";doc.Save(doc.Data);
    db=new Archive(dir);
    var p=db.People.Single();
    Require(p.Profile.Tags=="冬季，星星"&&p.Profile.Bio==profile.Bio,"read Unicode and deduplicate tags");
    var concurrent=new Archive(dir).People.Single();
    p.Save(p.Profile with{Alias="更名"});
    Deny(()=>concurrent.Save(profile),"reject concurrent profile edit");
    Require(new Document(folder,Rules.Info).Data["备注"]!.ToString()=="外部补充","preserve unknown profile fields");

    byte[] psd=Convert.FromHexString("3842505300010000000000000003000000010000000100080003"+new string('0',28)+"2080F0");
    var pix=Psd.Preview(new MemoryStream(psd),100);
    Require(pix.Bgra.SequenceEqual(new byte[]{240,128,32,255}),"raw PSD colors");
    using(var rle=new MemoryStream([..psd[..38],0,1,0,2,0,2,0,2,0,32,0,128,0,240]))
    {
        Psd.Check(rle,true);
        Require(Psd.Preview(rle,100).Bgra.SequenceEqual(pix.Bgra),"RLE PSD colors");
    }
    using(var z=new MemoryStream())
    {
        z.Write(psd.AsSpan(0,38));z.Write([0,2]);
        using(var zip=new System.IO.Compression.ZLibStream(z,System.IO.Compression.CompressionMode.Compress,true))zip.Write(psd.AsSpan(40));
        Psd.Check(z,true);
        Require(Psd.Preview(z,100).Bgra.SequenceEqual(pix.Bgra),"ZIP PSD colors");
        z.SetLength(z.Length-1);
        Deny(()=>Psd.Check(z,true),"reject truncated ZIP");
    }
    Deny(()=>Psd.Check(new MemoryStream(psd[..^1]),true),"reject truncated PSD");
    Deny(()=>Psd.Check(new MemoryStream([..psd[..38],0,1,0,2,0,2,0,2,0,32,0,128,6,240]),true),"reject corrupt RLE");
    string real=Path.Join(input,"分层原件.PSD");
    string wrong=Path.Join(input,"改了后缀.psd");
    string ppm=Path.Join(input,"样图.ppm");
    File.WriteAllBytes(real,psd);
    File.WriteAllBytes(wrong,new byte[60]);
    File.WriteAllBytes(ppm,[.."P6\n2 1\n255\n"u8,16,130,240,60,44,240]);
    var metadata=new PictureInfo("头像","示例画师","66.50","2026-12-25","立绘");
    var observed=new List<int>();
    db.Import(p,Area.Art,[ppm,real],metadata,observed.Add);
    Require(observed.SequenceEqual([1,2]),"multi-import commit order");
    db=new Archive(dir);p=db.People.Single();
    var art=p.Files.Where(f=>f.Area==Area.Art).ToArray();
    Require(art.Select(f=>f.NameOnDisk).SequenceEqual(["00001.PNG","00002.PSD"]),"five digit serial numbers across formats");
    Require(art[0].Info==metadata with{Name=""}&&art[1].Info==metadata with{Name=""}&&art.All(m=>m.Label=="未命名"&&m.Matches("未命名")),
        "no implicit filename remark, preserve artist, price, date and group per file");
    Require(p.Config.Data["图片"]!.AsArray().All(n=>n!.AsObject().ContainsKey("名称")&&n["名称"]==null),
        "unmapped remarks persist as a JSON null, never a display string");
    Require(File.ReadAllBytes(art[1].FilePath).SequenceEqual(psd),"unaltered artwork PSD bytes");
    byte[] png=File.ReadAllBytes(art[0].FilePath);
    ConversionChecks.Run(png,Require);
    Require(png.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})&&png[25]==6,"embedded FFmpeg outputs RGBA PNG");
    var withComment=Path.Join(input,"注释.png");
    File.WriteAllBytes(withComment,[..png[..^12],..Convert.FromHexString("0000000e74455874436f6d6d656e7400456469746f72f355d940"),..png[^12..]]);
    db.Import(p,Area.Views,[withComment,real],metadata);
    db=new Archive(dir);p=db.People.Single();
    var views=p.Files.Where(f=>f.IsView).ToArray();
    Require(views.Length==2&&views.Single(f=>f.Ext==".png").NameOnDisk=="00003.PNG"&&views[1].NameOnDisk=="00004.PSD"&&views.All(f=>f.Area==Area.Art),"first and following dual views");
    Require(File.ReadAllBytes(views.Single(f=>f.Ext==".png").FilePath).SequenceEqual(png),"PNG input re-encoded, metadata removed");
    Require(File.ReadAllBytes(views.Single(f=>f.Ext==".psd").FilePath).SequenceEqual(psd),"unaltered view PSD");
    Deny(()=>db.Import(p,Area.Art,[wrong],metadata),"block fake artwork PSD");
    string notImage=Path.Join(input,"文本.png");File.WriteAllText(notImage,"not a real picture");
    Deny(()=>db.Import(p,Area.Views,[notImage],metadata),"FFmpeg rejects fake image");
    Require(new Archive(dir).People.Single().Files.Count==4,"failed imports left no media files");
    Require(p.Avatar==null,"missing portrait does not substitute a dual view");
    var avatar=p.Files.First(f=>f.Area==Area.Art);
    p.SetAvatar(avatar,new(.6,.4,2));
    var withAvatar=new Archive(dir).People.Single();
    Require(withAvatar.Avatar?.FilePath==avatar.FilePath&&withAvatar.Profile.Avatar==avatar.NameOnDisk&&
        !withAvatar.NeedsSync&&withAvatar.Files.Count==4,"avatar references the existing image by filename");
    Deny(()=>withAvatar.SetAvatar(avatar,new()),"reject stale or unrelated avatar selection");
    var portrait=withAvatar.Avatar!;
    var realName=portrait.NameOnDisk;
    var originalBytes=File.ReadAllBytes(portrait.FilePath);
    var initialInfo=File.ReadAllBytes(withAvatar.Info.FilePath);
    var renamed=portrait.Info with{Name="海边 / 雨后：纸飞机",Group="旅行草图"};
    withAvatar.Edit(new Dictionary<Media,PictureInfo>{{portrait,renamed}});
    Require(portrait.Label==renamed.Name&&withAvatar.ArtGroups.Contains(renamed.Group)&&
        withAvatar.Draft()[portrait.Relative]["名称"]!.ToString()==renamed.Name,
        "editing updates the in-memory card, group picker and next transaction");
    withAvatar=new Archive(dir).People.Single();
    Require(withAvatar.Avatar!.NameOnDisk==realName&&withAvatar.Avatar.Label==renamed.Name&&
        File.ReadAllBytes(portrait.FilePath).SequenceEqual(originalBytes)&&File.ReadAllBytes(withAvatar.Info.FilePath).SequenceEqual(initialInfo),
        "remark keeps the original file, its bytes, profile and portrait reference");
    var mapping=withAvatar.Config.Data["图片"]!.AsArray().Single(n=>n!["文件"]!.ToString()==portrait.Relative)!;
    Require(mapping["名称"]!.ToString()==renamed.Name&&mapping["所属分组"]!.ToString()==renamed.Group&&
        withAvatar.Avatar.Matches("纸飞机")&&withAvatar.Avatar.Matches(realName),"index maps remark and group to the same file");
    Require(withAvatar.ArtGroups.Order().SequenceEqual(new[]{"旅行草图","立绘"}.Order()),"new group listed once for the character");
    var second=withAvatar.Files.Single(f=>f.NameOnDisk=="00002.PSD");
    withAvatar.Edit(new Dictionary<Media,PictureInfo>{{second,second.Info with{Group=renamed.Group}}});
    withAvatar=new Archive(dir).People.Single();
    Require(withAvatar.Files.Count(f=>f.Info.Group==renamed.Group)==2&&withAvatar.ArtGroups.Length==2,
        "choose existing group, keep both pictures separate");
    withAvatar.SetView(withAvatar.Files.First(f=>f.IsView),false);
    var singleView=new Archive(dir).People.Single();
    Require(singleView.Info.Data["设定例图"]!.GetValue<string>()=="00004.PSD"&&singleView.Avatar!=null,"one view stored by complete filename");
    singleView.SetView(singleView.Files.First(f=>f.IsView),false);
    var noViews=new Archive(dir).People.Single();
    Require(noViews.Profile.Views?.Length==0&&noViews.Files.Count==4,"removing view marker retains the artwork");
    Deny(()=>noViews.Save(noViews.Profile with{Avatar=null,Crop=null}),"cannot clear an assigned portrait");
    Deny(()=>noViews.SetAvatar(noViews.Avatar!,new(double.NaN,0,2)),"invalid crop rejected");
    Require(new Archive(dir).People.Single().Profile.Crop==new PortraitCrop(.6,.4,2),"crop survives later edits");
    p=new Archive(dir).People.Single();
    var conflict=new Archive(dir).People.Single();
    p.Edit(p.Files.Where(f=>f.Area==Area.Art).ToDictionary(f=>f,f=>f.Info with{Group="",Artist="新画师"}));
    Deny(()=>conflict.Edit(new Dictionary<Media,PictureInfo>()),"do not replace concurrent index edits");
    db=new Archive(dir);p=db.People.Single();
    Require(p.Files.Where(f=>f.Area==Area.Art).All(f=>f.Info.Group==""&&f.Info.Artist=="新画师"),"batch ungroup keeps editable artist");
    Require(p.ArtGroups.Length==0,"empty groups disappear automatically");
    string rights=Path.Join(input,"版权信息.txt");File.WriteAllText(rights,"测试");
    db.Import(p,Area.Rights,[rights,rights],new());
    Require(new Archive(dir).All.Count(f=>f.Area==Area.Rights)==2,"rights association and unique filenames");

    var only=SafeIO.Child(tmp,"only-templates",true);
    new Archive(only).SaveProvider(null,"only");
    Require(!Directory.Exists(Path.Join(only,Rules.Characters))&&new Archive(only).Providers.Single()=="only","create only requested provider storage");
    db.SaveProvider(null,"甲");
    db.SaveProvider(null,"乙");
    Require(new Archive(dir).Providers.Count==2,"empty providers persist");
    Deny(()=>db.SaveProvider(null,"甲"),"prevent duplicate providers");
    Deny(()=>db.ImportTemplates([ppm],"甲"),"PSD extension required");
    Deny(()=>db.ImportTemplates([real,wrong],"甲"),"strict validation before batch import");
    Require(new Archive(dir).Templates.Count==0,"invalid batch produced no templates");
    Deny(()=>db.ImportTemplates([real],"不存在"),"provider required");
    db.ImportTemplates([real,real],"甲");
    db=new Archive(dir);
    Require(db.Templates.Count==2&&db.Templates.All(m=>m.Source=="甲"),"provider source map and collision handling");
    Deny(()=>db.RemoveEmpty("甲"),"protect nonempty providers");
    db.SaveProvider("甲","工作室");
    Deny(()=>db.Assign(db.Templates,"乙"),"reject stale source changes");
    db=new Archive(dir);
    Require(db.Templates.All(t=>t.Source=="工作室"),"provider rename updates file sources");
    db.Assign(db.Templates,"乙");
    db.RemoveEmpty("工作室");
    db=new Archive(dir);
    Require(db.Providers.Single()=="乙"&&db.Templates.All(m=>m.Source=="乙"),"bulk reassignment and remove empty");
    var result=db.ExportBundle(db.Templates,dest,"乙");
    var origins=new Origins(result);
    Require(origins.Names.SetEquals(["乙"])&&origins.Files.Count==2&&origins.Files.Keys.All(file=>
        File.ReadAllBytes(Path.Join(result,file)).SequenceEqual(psd)),"bundle contains unaltered PSD files and source JSON");
    string single=Path.Join(dest,"单份.psd");
    Archive.ExportPsd(db.Templates[0],single);
    Deny(()=>Archive.ExportPsd(db.Templates[0],single),"export does not overwrite");
    Require(File.ReadAllBytes(single).SequenceEqual(psd),"single PSD extraction");
    db.Assign([db.Templates.First()],"");
    Require(new Archive(dir).Providers.Contains(""),"unassigned templates remain visible");
    string src=Path.Join(dir,Rules.Templates,Rules.Config);
    var data=JsonNode.Parse(File.ReadAllText(src))!.AsObject();
    data.Remove("providers");data["extra"]="keep";File.WriteAllText(src,data.ToJsonString());
    db=new Archive(dir);
    Require(db.Providers.Contains("乙"),"read templates-only mapping without providers");
    db.SaveProvider(null,"新来源");
    Require(JsonNode.Parse(File.ReadAllText(src))!["extra"]!.ToString()=="keep","preserve external template fields");
    File.WriteAllText(src,"{ \"broken\"");
    db=new Archive(dir);
    Deny(()=>db.SaveProvider(null,"blocked"),"protect invalid source JSON");
    Require(File.ReadAllText(src)=="{ \"broken\""&&db.ProviderError!=null,"no rewrite on damaged source");
    File.WriteAllText(p.Config.FilePath,"{\"图片\":[],\"图片\":[]}");
    var invalid=new Archive(dir).People.Single();
    Require(invalid.Config.Error!=null,"protect duplicate keys");
    Deny(()=>invalid.Edit(new Dictionary<Media,PictureInfo>()),"block writes to malformed index");
    var companion=db.CreatePerson(new Profile("另一个角色"));
    var unowned=SafeIO.Child(Path.Join(dir,Rules.Rights),"未对应的角色",true);
    File.WriteAllText(Path.Join(unowned,"未对应.txt"),"原样保留");
    File.WriteAllText(Path.Join(dir,Rules.Rights,"无归属.txt"),"原样保留");
    var scoped=new Archive(dir);
    var originalOwner=scoped.People.Single(role=>role.Folder==folder);
    var otherOwner=scoped.People.Single(role=>role.Folder==companion);
    Require(scoped.All.Count(m=>m.Area==Area.Rights)==2&&originalOwner.RightsCount==2&&otherOwner.RightsCount==0&&
        scoped.All.Where(m=>m.Area==Area.Rights).All(m=>m.Owner==originalOwner),"rights only under the matching role");
    Require(!Directory.Exists(Path.Join(dir,Rules.Rights,otherOwner.FolderName))&&File.Exists(Path.Join(unowned,"未对应.txt")),
        "no rights folder created on read and unrelated documents untouched");
    scoped.Import(otherOwner,Area.Rights,[rights],new());
    scoped=new Archive(dir);
    Require(scoped.People.Single(role=>role.Folder==companion).RightsCount==1&&
        scoped.People.Single(role=>role.Folder==folder).RightsCount==2,"first import creates only this role's rights folder");
    LayerSamples.Run(Require);
    OCStudio.ClipboardApi.Run(Require);
    DatabaseChecks.Run(tmp,real,ppm,Require);
    InterruptionChecks.Run(tmp,Require);
    SimilarityChecks.Run(tmp,Require);
    Regression.Run(tmp,real,Require);
    ReviewCases.Run(tmp,real,Require,Deny);
    Require(Directory.GetFiles(dir,"*.tmp",SearchOption.AllDirectories).Length==0,"no temporary debris");
}
finally
{
    original.Check(tmp);
    if(Path.GetDirectoryName(Path.GetFullPath(tmp))==Path.TrimEndingDirectorySeparator(Path.GetTempPath())
        &&Path.GetFileName(tmp).StartsWith("OCStudio-tests-",StringComparison.Ordinal)) Directory.Delete(tmp,true);
}
