using OCStudio.Core;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

internal static class ConsistencyChecks
{
    static LibraryDatabase Open(string folder)=>new(LibraryDatabase.PathAt(folder),
        LibraryProtection.Unlock(LibraryDatabase.Inspect(folder).Header));

    static bool Rejected<T>(Action change) where T:Exception
    {
        try{change();return false;}
        catch(T){return true;}
    }

    public static void Run(string root,string psd,Action<bool,string> check)
    {
        var failed=new List<string>();
        void Test(bool condition,string name)
        {
            if(condition)check(true,name);
            else failed.Add(name);
        }
        Branches(root,Test);
        DocumentIsolation(root,Test);
        ScopedExport(root,psd,Test);
        InterruptedExport(root,Test);
        Mapping(root,psd,Test);
        TemplateChecks.Run(root,psd,Test);
        Journals(root,Test);
        Integrity(Test);
        Exchange(root,Test);
        Rollback(root,Test);
        if(failed.Count>0)throw new Exception(string.Join(" | ",failed));
    }

    static void Branches(string root,Action<bool,string> test)
    {
        string a=SafeIO.Child(root,"branch-a",true),b=SafeIO.Child(root,"branch-b",true);
        LibraryDatabase.CreateIfMissing(a);
        var left=LibraryDatabase.PathAt(a);
        var right=LibraryDatabase.PathAt(b);
        File.Copy(left,right);
        using var first=Open(a);
        using var second=Open(b);
        new Archive(a,first).CreatePerson(new("甲"));
        new Archive(b,second).CreatePerson(new("乙"));
        var window=new Archive(a,first);
        var saved=window.Database!;
        test(saved.Revision==second.Load().Revision,"the forked test libraries have equal revision numbers");
        File.Copy(right,left,true);
        var bytes=File.ReadAllBytes(left);
        test(Rejected<CatalogChangedException>(saved.Check),"a swapped same-revision library invalidates a cached snapshot");
        var original=window.People.Single();
        test(Rejected<CatalogChangedException>(()=>original.Save(original.Profile with{Alias="未提交"}))&&
            File.ReadAllBytes(left).SequenceEqual(bytes)&&new Archive(a,first).People.Single().Profile.Name=="乙",
            "a stale window cannot replace a sibling branch even at equal revision");
        var fresh=new Archive(a,first).People.Single();
        fresh.Save(fresh.Profile with{Alias="已更新"});
        fresh.Save(fresh.Profile with{Bio="第二次提交"});
        fresh.Database!.Check();
        test(new Archive(a,first).People.Single().Profile.Bio=="第二次提交","successive commits advance the active snapshot");
    }

    static void DocumentIsolation(string root,Action<bool,string> test)
    {
        string dir=SafeIO.Child(root,"document-isolation",true);
        LibraryDatabase.CreateIfMissing(dir);
        using var store=Open(dir);
        new Archive(dir,store).CreatePerson(new("独立草稿"));
        var person=new Archive(dir,store).People.Single();
        var snapshot=person.Database!;
        var key=snapshot.Key(person.Info.FilePath);
        var doc=person.Info.Data.DeepClone().AsObject();
        doc["扩展"]=new JsonObject{["状态"]="已提交"};
        person.Info.Save(doc);
        string Status(LibraryCatalog catalog)=>catalog.Documents[key]["扩展"]!["状态"]!.GetValue<string>();
        doc["扩展"]!["状态"]="调用方编辑";
        test(Status(snapshot.Index)=="已提交"&&person.Info.Data["扩展"]!["状态"]!.GetValue<string>()=="已提交",
            "the submitted JSON object cannot mutate a saved document");
        person.Info.Data["扩展"]!["状态"]="放弃的草稿";
        test(Status(snapshot.Index)=="已提交","editing a nested form field cannot change the active catalog before save");
        person.Config.Save(person.Config.Data);
        test(Status(store.Load().Index)=="已提交","saving a different document never commits an unrelated draft");

        var current=store.Load();
        var prior=Status(current.Index);
        test(Rejected<IOException>(()=>current.Write(w=>{
            w.Index.Documents[key]["扩展"]!["状态"]="不应生效";
            throw new IOException("intentional rollback");
        }))&&Status(current.Index)==prior,"failed transaction discards nested edits in the in-memory snapshot");
        current.Write(w=>w.Add(Rules.Rights+"/独立/样本.txt",new MemoryStream([1])));
        test(Status(store.Load().Index)==prior,"later writes cannot resurrect a rolled-back JSON change");
    }

    static void ScopedExport(string root,string psd,Action<bool,string> test)
    {
        string dir=SafeIO.Child(root,"scoped-export",true);
        LibraryDatabase.CreateIfMissing(dir);
        using var store=Open(dir);
        var app=new Archive(dir,store);
        string ok=Path.GetFileName(app.CreatePerson(new("甲方")));
        string other=Path.GetFileName(app.CreatePerson(new("乙方")));
        app=new Archive(dir,store);
        var person=app.People.Single(p=>p.FolderName==ok);
        app.Import(person,Area.Art,[psd],new("春日"));
        string first=Rules.Characters+"/"+ok+"/"+Rules.Collection+"/";
        string second=Rules.Characters+"/"+other+"/"+Rules.Config;
        var snap=store.Load();
        snap.Write(w=>w.Add(first+"春日.psd/保留.txt",new MemoryStream([7,8,9])));
        try
        {
            var path=store.Export(snap,dir,ok);
            test(File.Exists(Path.Join(path,first,"春日 (2).psd"))&&File.ReadAllBytes(Path.Join(path,first,"春日.psd/保留.txt")).SequenceEqual(new byte[]{7,8,9}),
                "mapped artwork names avoid directories occupied by nested attachments");
        }
        catch(IOException){test(false,"an attachment folder blocks a mapped artwork export");}
        catch(UnauthorizedAccessException){test(false,"a mapped name collides with an attachment directory");}
        snap.Write(w=>w.Index.Documents[second]=new JsonObject{["图片"]=new JsonArray("invalid record")});
        try
        {
            string path=store.Export(snap,dir,ok);
            test(Directory.Exists(Path.Join(path,Rules.Characters,ok))&&!Directory.Exists(Path.Join(path,Rules.Characters,other)),
                "exporting one role ignores malformed image records belonging to other roles");
        }
        catch(Exception ex) when(ex is InvalidOperationException or InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException)
        {test(false,"a fault in an unrelated role blocks exporting a healthy one");}
        test(!Directory.EnumerateDirectories(dir,".oc-export-*").Any(),"failed exports leave no partially published directories");
    }

    static void InterruptedExport(string root,Action<bool,string> test)
    {
        var dir=SafeIO.Child(root,"interrupted-export",true);
        LibraryDatabase.CreateIfMissing(dir);
        using var db=Open(dir);
        var snapshot=db.Load();
        const string prefix=Rules.Rights+"/示例/";
        snapshot.Write(w=>{
            w.Add(prefix+"a.txt",new MemoryStream([1]));
            w.Add(prefix+"b.txt",new MemoryStream([2]));
        });
        string Stage()=>Directory.GetDirectories(dir,".oc-export-*").Single();
        test(Rejected<IOException>(()=>db.Export(snapshot,dir,progress:(n,_)=>{
            if(n==1)throw new IOException("stop");
        }))&&!Directory.EnumerateDirectories(dir).Any(),"failed export removes the files it created");
        string changed="",untouched="";
        bool message=false;
        try
        {
            db.Export(snapshot,dir,progress:(n,_)=>{
                if(n!=2)return;
                string stage=Stage();
                changed=Path.Join(stage,prefix,"a.txt");
                untouched=Path.Join(stage,prefix,"b.txt");
                File.WriteAllText(changed,"external edit");
                throw new IOException("stop");
            });
        }
        catch(IOException ex){message=ex.Message.Contains(".oc-export-");}
        test(File.Exists(changed)&&File.ReadAllText(changed)=="external edit"&&!File.Exists(untouched),
            "aborting an export keeps externally changed files and removes the remaining originals");
        test(message,"an incomplete cleanup identifies the remaining plaintext export folder");
        db.Verify();
    }

    static void Mapping(string root,string psd,Action<bool,string> test)
    {
        var dir=SafeIO.Child(root,"mapped-refs",true);
        LibraryDatabase.CreateIfMissing(dir);
        using var store=Open(dir);
        new Archive(dir,store).CreatePerson(new("数字备注",Avatar:"封面.psd",Views:["封面.psd","备用.PSD"]));
        var app=new Archive(dir,store);
        var p=app.People.Single();
        foreach(string title in new[]{"封面","备用","20261226"})
            app.Import(p,Area.Art,[psd],new(title));
        var folder=store.Export(store.Load(),root);
        var exported=new Archive(folder).People.Single();
        test(exported.Avatar==null&&!exported.Files.Any(m=>m.IsView)&&
             exported.Files.Any(m=>m.NameOnDisk=="封面 (2).psd")&&exported.Files.Any(m=>m.NameOnDisk=="备用 (2).psd"),
             "an exported title cannot silently take over unresolved portrait or view references");
        var back=SafeIO.Child(root,"roundtrip-mapping",true);
        LibraryDatabase.Migrate(folder,back);
        using var migrated=Open(back);
        var reopened=new Archive(back,migrated).People.Single();
        test(reopened.Files.Single(m=>m.NameOnDisk=="20261226.psd").Label=="20261226",
            "a numeric title on a mapped export survives import");
        test(new Archive(dir,store).People.Single().Avatar==null,"remapping preserves the live library");
    }

    static void Journals(string root,Action<bool,string> test)
    {
        string source=SafeIO.Child(root,"journal-source",true);
        foreach(var ext in new[]{"-journal","-wal","-shm"})
        {
            string target=SafeIO.Child(root,"migration"+ext,true);
            string file=LibraryDatabase.PathAt(target);
            File.WriteAllText(file+ext,"previous side file");
            test(Rejected<IOException>(()=>LibraryDatabase.Migrate(source,target))&&!File.Exists(file)&&
                File.ReadAllText(file+ext)=="previous side file","migration leaves a pre-existing "+ext+" untouched");
        }
    }

    static void Integrity(Action<bool,string> test)
    {
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:;Pooling=False");
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            CREATE TABLE sample (n INTEGER PRIMARY KEY, item INTEGER NOT NULL UNIQUE);
            WITH RECURSIVE rows(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM rows WHERE i<4096)
            INSERT INTO sample SELECT i, i+1 FROM rows;
            """;
        cmd.ExecuteNonQuery();
        int calls=0;
        LibraryDatabase.CheckIntegrity(db,default,()=>calls++);
        test(calls>3,"integrity verification offers pause points during a long SQLite statement");
        calls=0;
        var callbackError=new IOException("fixture");
        bool received=false;
        try{LibraryDatabase.CheckIntegrity(db,default,()=>{if(++calls==3)throw callbackError;});}
        catch(IOException e) when(ReferenceEquals(e,callbackError)){received=true;}
        test(received,"a progress callback failure reaches the caller only after leaving SQLite");
        using var stop=new CancellationTokenSource();
        calls=0;
        test(Rejected<OperationCanceledException>(()=>LibraryDatabase.CheckIntegrity(db,stop.Token,
            ()=>{if(++calls==3)stop.Cancel();})),"cancellation during integrity verification preserves the cancellation status");
        LibraryDatabase.CheckIntegrity(db,default);
        test(calls==3,"the cancelled progress handler is detached before reusing a connection");
    }

    static void Exchange(string root,Action<bool,string> test)
    {
        string folder=SafeIO.Child(root,"exchange-journal",true);
        LibraryDatabase.CreateIfMissing(folder);
        using var store=Open(folder);
        using var kit=new RecoveryKit();
        string password=Guid.NewGuid().ToString("N");
        using var target=LibraryProtection.Create(LockMode.Password,password,kit.Envelope);
        store.BeginChange(store.Load(),target);
        var original=File.ReadAllBytes(store.FilePath);
        foreach(bool source in new[]{true,false})
        {
            string? journal=null;
            bool rejected=Rejected<IOException>(()=>store.ProcessChange(target.Header,target,p=>{
                if(!p.Finalizing)return;
                string file=source?store.FilePath:Directory.EnumerateFiles(folder,"*.part",SearchOption.AllDirectories).Single();
                journal=file+"-journal";
                using var output=new FileStream(journal,FileMode.CreateNew,FileAccess.Write);
                output.WriteByte(55);
            },default));
            test(rejected&&journal!=null&&File.ReadAllBytes(journal).SequenceEqual(new byte[]{55})&&
                original.SequenceEqual(File.ReadAllBytes(store.FilePath)),
                $"a late journal on the {(source?"original":"staged")} file prevents replacement");
            if(journal!=null)File.Delete(journal);
        }
        store.ProcessChange(target.Header,target,_=>{},default);
        using var after=new LibraryDatabase(store.FilePath,LibraryProtection.Unlock(LibraryDatabase.Inspect(folder).Header,password));
        after.Verify();
        test(after.Access.Protected&&LibraryDatabase.Inspect(folder).Job==null&&Directory.GetFileSystemEntries(folder).Length==1,
            "a blocked exchange can resume cleanly once both journals are resolved");
    }

    static void Rollback(string root,Action<bool,string> test)
    {
        string dir=SafeIO.Child(root,"rollback-source-read",true);
        LibraryDatabase.CreateIfMissing(dir);
        using var original=Open(dir);
        var before=original.Load();
        before.Write(w=>w.Add(Rules.Rights+"/测试/样本.txt",new MemoryStream([1,2,3])));
        using var kit=new RecoveryKit();
        string password=Guid.NewGuid().ToString("N");
        using var protect=LibraryProtection.Create(LockMode.Password,password,kit.Envelope);
        var limit=original.Load();
        var item=limit.Index.Files.Single();
        const long size=989_900_000;
        limit.Index.Files[item.Key]=item.Value with{Length=size};
        test(AssetStream.StoredSize(size,false)<=AssetStream.MaxStoredSize&&
            AssetStream.StoredSize(size,true)>AssetStream.MaxStoredSize&&
            Rejected<IOException>(()=>original.BeginChange(limit,protect))&&LibraryDatabase.Inspect(dir).Job==null,
            "preflight rejects an oversized target before recording any pending job");
        original.BeginChange(before,protect);
        using var stop=new CancellationTokenSource();
        test(Rejected<OperationCanceledException>(()=>original.ProcessChange(protect.Header,protect,
            p=>{if(p.Finalizing)stop.Cancel();},stop.Token)),"fixture stops before atomic replacement");
        var part=Directory.EnumerateFiles(dir,"*.part",SearchOption.AllDirectories).Single();
        var checkpoint=SHA256.HashData(File.ReadAllBytes(part));
        using(var db=original.Connect(true))
        using(var sql=db.CreateCommand())
        {
            sql.CommandText="DELETE FROM assets";
            sql.ExecuteNonQuery();
        }
        using var proof=LibraryProtection.Unlock(protect.Header,password);
        test(Rejected<InvalidDataException>(()=>original.CancelChange(protect.Header,proof))&&
            File.Exists(part)&&checkpoint.SequenceEqual(SHA256.HashData(File.ReadAllBytes(part)))&&
            LibraryDatabase.Inspect(dir).Job?.Id==protect.Header.Id,
            "cancel keeps the checkpoint if the original can no longer be verified");
    }
}
