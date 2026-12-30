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
