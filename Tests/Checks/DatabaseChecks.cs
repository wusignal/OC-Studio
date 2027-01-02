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
        LocationChecks.Run(root,psd,pngSource,test);
        FileRemovalChecks.Run(root,psd,pngSource,test);
        var source=SafeIO.Child(root,"legacy",true);
        var output=SafeIO.Child(root,"db-test",true);
        string dbPath=LibraryDatabase.PathAt(output);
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
        LibraryDatabase Open()=>new(dbPath,new LibraryProtection(LibraryDatabase.Inspect(output)));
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
        var plain=db.ExportPlain(db.Load(),root,default);
        var target=SafeIO.Child(root,"restore-db",true);
        LibraryDatabase.CreateIfMissing(target);
        using var copy=new LibraryDatabase(LibraryDatabase.PathAt(target),new LibraryProtection(LibraryDatabase.Inspect(target)));
        copy.ImportDatabase(copy.Load(),plain,default);
        var restored=new Archive(target,copy);
        test(restored.All.Count()==total&&restored.People.Count==2,"portable database import");
        var baseline=copy.Load();
        using(var edit=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
            DataSource=plain,Pooling=false}.ToString()))
        {
            void Sql(string sql)
            {
                edit.Open();
                using var command=edit.CreateCommand();
                command.CommandText=sql;
                command.ExecuteNonQuery();
                edit.Close();
            }
            Sql("UPDATE assets SET path=path||'.x'");
            Reject<InvalidDataException>(()=>copy.ImportDatabase(baseline,plain,default),"reject mismatched path mapping before replacement");
            Sql("UPDATE assets SET path=substr(path,1,length(path)-2)");
            Sql("UPDATE assets SET payload=zeroblob(length(payload)) WHERE id=(SELECT max(id) FROM assets WHERE length(payload)>0)");
            Reject<InvalidDataException>(()=>copy.ImportDatabase(baseline,plain,default),"bad payload rolls back all asset writes");
            Sql("DELETE FROM assets; UPDATE library SET catalog='{}'");
            Reject<InvalidDataException>(()=>copy.ImportDatabase(baseline,plain,default),"incomplete JSON cannot erase a library");
            baseline.Check();
            copy.Verify();
        }
        copy.ImportDatabase(baseline,db.FilePath,default);
        test(new Archive(target,copy).All.Count()==total,"restore built-in-key working database");
        db.Dispose();
    }
}
