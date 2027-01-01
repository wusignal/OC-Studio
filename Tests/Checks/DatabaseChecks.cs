using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OCStudio.Core;

internal static class DatabaseChecks
{
    static bool ContainsSequence(this Span<byte> source,ReadOnlySpan<byte> value)=>source.IndexOf(value)>=0;
    public static void Run(string root,string psd,string pngSource,Action<bool,string> test)
    {
        void Reject<T>(Action f,string label) where T:Exception
        {
            try{f();}
            catch(T){test(true,label);return;}
            throw new Exception("Not rejected: "+label);
        }

        ConsistencyChecks.Run(root,psd,test);
        SignatureChecks.Run(root,test);
        LocationChecks.Run(root,psd,pngSource,test);
        FileRemovalChecks.Run(root,psd,pngSource,test);
        var source=SafeIO.Child(root,"legacy",true);
        var output=SafeIO.Child(root,"db-test",true);
        string dbPath=LibraryDatabase.PathAt(output);
        var location=Location.Read(output);
        using(var started=new ManualResetEventSlim())
        {
            Task<WindowLease> joining;
            using(var gate=new LibraryLock(location))
            {
                joining=Task.Run(()=>{started.Set();return new WindowLease(location);});
                test(started.Wait(4000)&&!joining.Wait(80),"reader tolerates a brief registration overlap");
            }
            using var joined=joining.GetAwaiter().GetResult();
            using var exclusive=joined.ReserveChange();
            test(true,"reader can reserve after startup contention clears");
        }
        var empty=SafeIO.Child(root,"simultaneous-open",true);
        Parallel.For(0,6,_=>LibraryDatabase.CreateIfMissing(empty));
        using(var check=new LibraryDatabase(LibraryDatabase.PathAt(empty),LibraryProtection.Unlock(LibraryDatabase.Inspect(empty).Header)))
        {
            check.Verify();
            test(check.Load().Index.Files.Count==0&&Directory.EnumerateFileSystemEntries(empty).Count()==1,
                "six simultaneous first opens share a single valid empty database");
        }
        using(var first=new WindowLease(location))
        {
            using(var second=new WindowLease(location))
            {
                Reject<IOException>(()=>first.ReserveChange(),"another open window prevents changing protection");
                Reject<IOException>(()=>second.ReserveChange(),"rejected transition keeps both readers registered");
            }
            using(first.ReserveChange())
            {
                Reject<IOException>(()=>new WindowLease(location),"second window stays out during credential setup");
                using var elsewhere=new WindowLease(Location.Read(source));
                using var other=elsewhere.ReserveChange();
                test(true,"another folder can independently change its protection");
            }
            using var again=new WindowLease(location);
            Reject<IOException>(()=>first.ReserveChange(),"cancelling setup allows another window to join");
        }
        using(var resumed=new WindowLease(location))
        using(resumed.ReserveChange())
            test(Directory.GetFileSystemEntries(output).Length==0,"window leases leave no lock file after closing");
        var folder=new Archive(source).CreatePerson(new Profile("临时星盘",Avatar:"00001.PSD",Views:["00001.PSD"]));
        var originals=Path.Join(folder,Rules.Collection);
        string tagged=Path.Join(originals,"00001.PSD");
        File.Copy(psd,tagged);
        using(var original=SafeIO.Read(tagged))
        {
            if(DownloadZone.Supported(original))
                File.WriteAllText(tagged+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.invalid/private\r\n");
        }
        int expectedZone;
        using(var input=SafeIO.Read(tagged))
        {
            expectedZone=DownloadZone.Supported(input)?3:0;
            test(DownloadZone.Read(input)==expectedZone,"read Windows source zone without retaining origin URLs");
        }
        var payload=RandomNumberGenerator.GetBytes(256*1024*3+193);
        File.WriteAllBytes(Path.Join(folder,"extra.bin"),payload);
        File.WriteAllBytes(Path.Join(folder,"blank.txt"),[]);
        var missing=new Archive(source).People.Single();
        test(missing.Avatar?.Label=="未命名"&&missing.NeedsSync&&missing.Draft().Values.Single()["名称"]==null,
            "missing JSON mapping reads unnamed and has a null draft");
        var legacy=new Archive(source);
        legacy.SaveProvider(null,"原画坊");
        legacy.ImportTemplates([psd],"原画坊");
        LibraryDatabase.Migrate(source,output);
        test(Directory.GetFileSystemEntries(output).Length==1&&File.Exists(dbPath),"migrate into a single DB");
        Reject<IOException>(()=>LibraryDatabase.Migrate(source,output),"normal migration cannot overwrite a DB");
        LibraryDatabase Open(string password="")=>new(dbPath,LibraryProtection.Unlock(LibraryDatabase.Inspect(output).Header,password));
        var db=Open();
        var arch=new Archive(output,db);
        test(arch.People.Count==1&&arch.People[0].Avatar?.IsView==true&&arch.Templates[0].Source=="原画坊"&&arch.All.Count()==4,
            "read profile/dual role/ownership/unknown binary from catalog");
        test(arch.People.Single().Avatar!.Zone==expectedZone,"migrated zone persisted on the asset");
        var raw=File.ReadAllBytes(dbPath);
        test(!raw.AsSpan().ContainsSequence(Encoding.UTF8.GetBytes("临时星盘"))&&!raw.AsSpan().ContainsSequence(payload.AsSpan(0,129)),
            "baseline layer protects both metadata and binary from direct plain-text inspection");
        void InspectData(LibraryDatabase store)
        {
            store.Verify();
            var current=new Archive(output,store);
            using var stream=current.All.Single(m=>m.NameOnDisk=="extra.bin").OpenCurrent();
            var bytes=new byte[530];
            foreach(int start in new[]{0,261843,524275,payload.Length-bytes.Length,111})
            {
                stream.Position=start;stream.ReadExactly(bytes);
                if(!bytes.SequenceEqual(payload.AsSpan(start,bytes.Length).ToArray()))throw new Exception("cross-chunk mismatch");
            }
            test(stream.CanSeek&&stream.Length==payload.Length,"read across encrypted block boundaries and seek backwards");
        }
        InspectData(db);
        var stale=new Archive(output,db).People.Single();
        var owner=arch.People.Single();
        var avatar=owner.Avatar!;
        string single=Path.Join(root,"export-check.psd");
        Archive.ExportOriginal(avatar,single);
        using(var file=SafeIO.Read(single))
            test(DownloadZone.Read(file)==expectedZone&&(expectedZone==0||!File.ReadAllText(single+":Zone.Identifier").Contains("HostUrl")),
                "isolated export keeps zone and omits private URL");
        using(var input=SafeIO.Read(tagged))
            Reject<IOException>(()=>SafeIO.Write(Path.Join(root,"bad-copy.psd"),false,
                f=>SafeIO.Copy(input,f,null,new string('0',64)),()=>{}),"bad export hash rejects unverified file");
        test(!File.Exists(Path.Join(root,"bad-copy.psd")),"no mismatched export published");
        owner.Edit(new Dictionary<Media,PictureInfo>{{avatar,new("","画师","18","2026-01-01","相册分组")}});
        Reject<IOException>(()=>stale.Save(stale.Profile with{Alias="过时"}),"reject stale database writer");
        arch=new Archive(output,db);
        owner=arch.People.Single();
        test(owner.Avatar?.Label=="未命名"&&owner.ArtGroups.SequenceEqual(["相册分组"])&&owner.Config.Data["图片"]![0]!["名称"]==null,
            "null remark and new group survive reopen");
        owner.SetView(owner.Avatar!,false);owner.SetAvatar(owner.Avatar!,new(.45,.35,2.5));
        owner.Save(owner.Profile with{Alias="星"});
        arch.Import(owner,Area.Views,[psd],new("副视图"));
        arch.Import(owner,Area.Art,[pngSource],new());
        var document=Path.Join(root,"copyright.txt");File.WriteAllText(document,"Rights");
        arch.Import(owner,Area.Rights,[document,document],new());
        arch.SaveProvider(null,"新来源");
        arch.Assign(arch.Templates,"新来源");
        arch.SaveProvider("新来源","工作室");
        arch.RemoveEmpty("原画坊");
        arch.ImportTemplates([psd],"工作室");
        arch=new Archive(output,db);owner=arch.People.Single();
        test(owner.Profile.Alias=="星"&&owner.ArtCount==3&&owner.RightsCount==2&&owner.Profile.Views!.Single()=="00002.PSD"&&
            owner.Files.Single(m=>m.NameOnDisk=="00003.PNG").Label==ArtworkNumbers.Name(pngSource)&&owner.Avatar?.NameOnDisk=="00001.PSD"&&
            owner.Profile.Crop==new PortraitCrop(.45,.35,2.5),"database imports and portrait updates");
        test(arch.Templates.Count==2&&arch.Templates.All(m=>m.Source=="工作室")&&arch.Providers.Single()=="工作室","database provider membership and PSD import");
        int total=arch.All.Count();
        Reject<IOException>(()=>arch.Import(owner,Area.Art,[psd,document],new()),"database batch refuses bad second image");
        test(new Archive(output,db).All.Count()==total,"failed batch rolls back its first BLOB too");
        arch.CreatePerson(new Profile("第二个角色"));
        Reject<IOException>(()=>arch.CreatePerson(new Profile("第二个角色")),"database duplicate character");
        arch=new Archive(output,db);
        var bundle=arch.ExportBundle(arch.Templates,root,"模板输出");
        test(new Origins(bundle).Files.Count==2,"export provider from database with source mappings");
        var rebuilt=new Archive(db.Export(arch.Database!,root));
        using(var file=SafeIO.Read(rebuilt.All.Single(m=>m.NameOnDisk=="未命名.psd").FilePath))
            test(DownloadZone.Read(file)==expectedZone,"full export preserves Windows source zone");
        test(rebuilt.People.Count==2&&rebuilt.Templates.Count==2&&rebuilt.All.Count()==total,"complete database to directory round trip");
        using var kit=new RecoveryKit();
        var code=kit.Reveal();
        test(code==kit.Reveal()&&code==kit.TakeOnce(),"dismiss warning and reveal the very same recovery value");
        test(code.Length==55&&code.Split('-') is { Length:8 } groups&&groups.All(g=>g.Length==6&&g.All(char.IsAsciiDigit)&&
            int.Parse(g)<=720885&&int.Parse(g)%11==0),"eight groups of six with validated checksum and upper bound");
        test(RecoveryKit.Normalize(code.Replace("-",""))==code&&RecoveryKit.Normalize(code.Replace('-',' '))==code,
            "accept separated and compact recovery formats");
        test(RecoveryKit.Normalize("00000000000")=="00000000000","retain 11-digit compatibility");
        Reject<ArgumentException>(()=>RecoveryKit.Normalize("720896"+code[6..]),"reject recovery group outside allowed range");
        Reject<ArgumentException>(()=>RecoveryKit.Normalize("000001"+code[6..]),"reject incorrect numerical group checksum");
        Reject<ArgumentException>(()=>RecoveryKit.Normalize("000000:"+code[7..]),"reject malformed separators");
        Reject<InvalidOperationException>(()=>kit.TakeOnce(),"never display a recovery code a second time");
        string pw=Convert.ToBase64String(RandomNumberGenerator.GetBytes(28))+"中文";
        var enc=LibraryProtection.Create(LockMode.Password,pw,kit.Envelope);
        var locked=enc.Header;
        CheckFailures(db,output,enc,pw,test);
        db.BeginChange(db.Load(),enc);
        Reject<IOException>(()=>db.Load(),"pending change locks normal library access");
        Reject<UnauthorizedAccessException>(()=>LibraryProtection.Unlock(locked,pw+"wrong"),"wrong password denied");
        using(var halt=new CancellationTokenSource())
            Reject<OperationCanceledException>(()=>db.ProcessChange(locked,enc,p=>{if(p.Done==2)halt.Cancel();},halt.Token),
                "interrupt after two committed assets");
        db.Dispose();enc.Dispose();db=Open();
        test(LibraryDatabase.Inspect(output).Job!.Id==locked.Id,"pending marker persists across process boundary");
        using(var bad=LibraryProtection.Basic())
            Reject<UnauthorizedAccessException>(()=>db.CancelChange(locked,bad),"cannot cancel with a baseline key");
        using(var good=LibraryProtection.Unlock(locked,pw))
            db.CancelChange(locked,good);
        InspectData(db);
        test(Directory.GetFiles(output).Length==1,"verified cancel removes only task staging files");
        using(var go=LibraryProtection.Unlock(locked,pw))
        {
            db.BeginChange(db.Load(),go);
            using var halt=new CancellationTokenSource();
            Reject<OperationCanceledException>(()=>db.ProcessChange(locked,go,p=>{if(p.Done>=3)halt.Cancel();},halt.Token),
                "interrupt before resume");
        }
        db.Dispose();db=Open();
        using(var go=LibraryProtection.Unlock(db.LatestTarget(locked),pw))
        {
            int checkedCount=0;
            db.ProcessChange(locked,go,p=>{if(p.Text.Contains("已完成"))checkedCount++;},default);
            test(checkedCount==3,"resume checks all three completed BLOBs");
        }
        db.Dispose();db=Open(pw);InspectData(db);
        test(db.Access.Protected&&LibraryDatabase.Inspect(output).Job==null,"atomic switch finalizes protection");
        raw=File.ReadAllBytes(dbPath);
        test(!raw.AsSpan().ContainsSequence(Encoding.UTF8.GetBytes(code))&&!raw.AsSpan().ContainsSequence(Encoding.UTF8.GetBytes(pw)),
            "no stored password or recovery digits");
        Reject<CryptographicException>(()=>RecoveryKit.Open(locked,(code.StartsWith("000000")?"000011":"000000")+code[6..]),"wrong recovery code denied");
        db.Dispose();db=new LibraryDatabase(dbPath,RecoveryKit.Open(locked,code));InspectData(db);
        using(var restore=LibraryProtection.Basic())
        {
            db.BeginChange(db.Load(),restore);
            db.ProcessChange(restore.Header,restore,_=>{},default);
        }
        db.Dispose();db=Open();InspectData(db);
        test(!db.Access.Protected,"remove extra layer with recovery access");
        test(new Archive(output,db).All.Single(m=>m.NameOnDisk=="00001.PSD").Zone==expectedZone,
            "zone survives interrupted, resumed and removed protection");
        SimulateCard(db,output,kit,code,test);
        db.Dispose();
    }

    static void CheckFailures(LibraryDatabase db,string output,LibraryProtection target,string password,Action<bool,string> test)
    {
        // Test-only files generated under the private regression directory.
        var header=target.Header;
        var before=db.Load();
        using(var alreadyClosed=new LibraryDatabase(db.FilePath,LibraryProtection.Unlock(db.Access.Header)))
        {
            alreadyClosed.Dispose();
            bool stopped=false;
            try{alreadyClosed.Load();}catch(ObjectDisposedException){stopped=true;}
            test(stopped&&!alreadyClosed.Access.CanReadAll,"disposed session is unusable");
        }
        db.BeginChange(before,target);
        using var cancel=new CancellationTokenSource();
        bool reachedCommit=false;
        try
        {
            db.ProcessChange(header,target,step=>{
                if(step.Finalizing){reachedCommit=true;cancel.Cancel();}
            },cancel.Token);
            throw new InvalidOperationException("Unexpected final replacement.");
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        test(reachedCommit&&LibraryDatabase.Inspect(output).Header.Id==db.Access.Header.Id,
            "cancellation during final verification leaves active file unchanged");
        db.Verify(allowJob:true);
        test(db.Load(allowJob:true).Revision==before.Revision,"incomplete transfer keeps source revision");

        var part=Directory.GetFiles(output,".oc-lock-*.part",SearchOption.AllDirectories).Single();
        const FileAttributes hidden=FileAttributes.Hidden|FileAttributes.System;
        test((File.GetAttributes(part)&hidden)==hidden&&(File.GetAttributes(Path.GetDirectoryName(part)!)&hidden)==hidden,
            "work file and journal directory are both hidden and system");
        test((File.GetAttributes(db.FilePath)&hidden)==0,"active DB keeps its original visibility");
        using(var connection=new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=part,Pooling=false,
                Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString()))
        {
            connection.Open();
            using var cmd=connection.CreateCommand();
            cmd.CommandText="UPDATE steps SET digest=zeroblob(32) WHERE source=(SELECT min(source) FROM steps)";
            test(cmd.ExecuteNonQuery()==1,"prepare damaged checkpoint fixture");
        }
        bool refused=false;
        try{db.ProcessChange(header,target,_=>{},default);}
        catch(InvalidDataException){refused=true;}
        test(refused&&LibraryDatabase.Inspect(output).Job?.Id==header.Id,"corrupt checkpoint cannot replace original DB");
        using(var proof=LibraryProtection.Unlock(header,password))
            test(!db.CancelChange(header,proof),"authenticated rollback after damaged checkpoint");
        db.Verify();

        db.BeginChange(db.Load(),target);
        using var stop=new CancellationTokenSource();
        try{db.ProcessChange(header,target,_=>{},stop.Token,()=>stop.Cancel());}
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        test(stop.IsCancellationRequested&&File.Exists(part),"interrupt between chunks");
        using(var edit=File.Open(part,FileMode.Open,FileAccess.Write,FileShare.None))edit.Write(new byte[120]);
        var check=SHA256.HashData(File.ReadAllBytes(part));
        bool removed=false;
        using(var proof=LibraryProtection.Unlock(header,password))
        {
            try{db.CancelChange(header,proof);}
            catch(Exception ex) when(ex is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException){removed=true;}
            test(removed&&LibraryDatabase.Inspect(output).Job!=null,"ordinary cancellation refuses unknown temporary file");
            db.Verify(allowJob:true);
            test(db.CancelChange(header,proof,true),"confirmed rollback leaves unidentified partial file in place");
        }
        test(check.SequenceEqual(SHA256.HashData(File.ReadAllBytes(part)))&&db.Load().Revision==before.Revision,
            "quarantined partial and original verified");
        File.Delete(part);
    }

    static void SimulateCard(LibraryDatabase db,string output,RecoveryKit kit,string digits,Action<bool,string> test)
    {
        // Software stand-in for the token boundary only. No physical device access.
        using var card=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var pub=card.ExportSubjectPublicKeyInfo();
        int checks=0;
        byte[] Agree(byte[] bytes)
        {
            using var peer=ECDiffieHellman.Create();peer.ImportSubjectPublicKeyInfo(bytes,out _);
            return card.DeriveRawSecretAgreement(peer.PublicKey);
        }
        LibraryProtection Access(LockHeader h,bool create=false)=>PivProtection.Bind(h,pub,create,
            ()=>checks++,_=>throw new InvalidOperationException(),Agree);
        using var first=Access(LockHeader.New(LockMode.YubiKey) with{RecoveryPublic=kit.Envelope},true);
        var start=first.Header;
        db.BeginChange(db.Load(),first);
        using var halt=new CancellationTokenSource();
        try{db.ProcessChange(start,first,p=>{if(p.Done>=2)halt.Cancel();},halt.Token);}
        catch(OperationCanceledException){}
        using var resumed=PivProtection.ContinueWithPublicKey(db.LatestTarget(start));
        test(checks==1&&!resumed.CanReadAll,"public-only resume needs no private operation and cannot read prior segments");
        using(var interrupted=new CancellationTokenSource())
        {
            try{db.ProcessChange(start,resumed,_=>interrupted.Cancel(),interrupted.Token);}
            catch(OperationCanceledException){}
            test(db.LatestTarget(start).Segments.Length==start.Segments.Length,"no new reading-only segment after immediate interruption");
        }
        // Simulate a media fault after the last commit, before the final
        // verification. Work only on the disposable test store's checkpoint.
        var part=Directory.GetFiles(output,".oc-lock-*.part",SearchOption.AllDirectories).Single();
        using var checkDb=new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=part,Pooling=false,
                Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString());
        byte[]? saved=null;
        bool detected=false;
        try
        {
            db.ProcessChange(start,resumed,step=>{
                if(step.Text!="正在核对资料和文件索引")return;
                checkDb.Open();
                using var cmd=checkDb.CreateCommand();
                cmd.CommandText="SELECT payload FROM assets WHERE length(payload)>0 ORDER BY id LIMIT 1";
                saved=(byte[])cmd.ExecuteScalar()!;
                cmd.CommandText="UPDATE assets SET payload=zeroblob(length(payload)) WHERE id=(SELECT min(id) FROM assets WHERE length(payload)>0)";
                test(saved.Length>0&&cmd.ExecuteNonQuery()==1,"simulate a post-commit fault in an earlier segment");
                checkDb.Close();
            },default);
        }
        catch(InvalidDataException) when(saved!=null){detected=true;}
        test(detected&&LibraryDatabase.Inspect(output).Job?.Id==start.Id,"public-only final verification refuses damaged media");
        db.Verify(allowJob:true);
        checkDb.Open();
        using(var cmd=checkDb.CreateCommand())
        {
            cmd.CommandText="UPDATE assets SET payload=$saved WHERE id=(SELECT min(id) FROM assets WHERE length(payload)>0)";
            cmd.Parameters.AddWithValue("$saved",saved!);
            test(cmd.ExecuteNonQuery()==1,"restore original bytes in the disposable fixture");
        }
        checkDb.Close();
        db.ProcessChange(start,resumed,_=>{},default);
        var ready=LibraryDatabase.Inspect(output);
        string path=LibraryDatabase.PathAt(output);
        using(var viaCard=new LibraryDatabase(path,Access(ready.Header)))viaCard.Verify();
        using(var viaRescue=new LibraryDatabase(path,RecoveryKit.Open(ready.Header,digits)))viaRescue.Verify();
        test(ready.Header.Segments.Length==2&&ready.Job==null&&checks==3,"card and recovery path read all segments after interruption");
    }
}
