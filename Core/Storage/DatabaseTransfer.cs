using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace OCStudio.Core;

internal sealed partial class LibraryDatabase
{
    static void CheckSideFiles(string target)
    {
        if(new[]{"-journal","-shm","-wal"}.Any(ext=>Path.Exists(target+ext)))
            throw new IOException("发现未完成的数据库日志。请先恢复原资料库。");
    }

    // The SQLite stores are closed before a physical file exchange. Do not
    // publish under a name still belonging to another journal or WAL.
    void CheckExchange(LibraryDatabase stage)
    {
        Volume.Check(Root);
        stage.Volume.Check(stage.Root);
        foreach(var path in new[]{FilePath,stage.FilePath})
        {
            CheckSideFiles(path);
            if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                throw new IOException("资料库文件已改变，原文件已保留。");
        }
    }

    // First launch is database-only. Other files and legacy folders are never
    // considered inputs here. A bad existing database is left for recovery.
    public static void CreateIfMissing(string root)
    {
        var location=Location.Read(root);
        using var hold=new LibraryLock(location,1500);
        var target=PathAt(root);
        if(Path.Exists(target))return;
        CheckSideFiles(target);
        var path=Path.Join(root,$".oc-initial-{Guid.NewGuid():N}.tmp");
        using var stage=new LibraryDatabase(path,LibraryProtection.Basic());
        bool created=false;
        try
        {
            using(var db=stage.Connect(true,true))
            {
                created=true;
                using var tx=db.BeginTransaction();
                stage.SaveCatalog(db,tx,new LibraryCatalog(),1);
                tx.Commit();
            }
            stage.Verify();
            location.Check(root);
            CheckSideFiles(target);
            File.Move(path,target);created=false;
        }
        finally
        {
            if(created)try{location.Check(root);File.Delete(path);}catch(IOException){}
        }
    }

    // Keep folder-format interchange lossless. Only automatic number labels from
    // pre-3.0 app versions are normalized, not user-written titles or actual paths.
    static LibraryCatalog ImportCatalog(Archive source,out Document? sourceMap)
    {
        if(source.Database!=null)throw new InvalidOperationException("这已经是数据库资料库。");
        if(source.Warnings.Count>0)throw new IOException(string.Join(" · ",source.Warnings));
        var catalog=new LibraryCatalog();sourceMap=null;
        foreach(var p in source.People)
        {
            catalog.People.Add(p.FolderName);
            var prefix=Rules.Characters+"/"+p.FolderName+"/";
            p.Info.Check();p.Config.Check();
            catalog.Documents.Add(prefix+Rules.Info,p.Info.Data.DeepClone().AsObject());
            var doc=p.BuildIndex(p.Draft());
            foreach(var node in doc["图片"]!.AsArray())
            {
                var record=node!.AsObject();
                string original=Path.GetFileNameWithoutExtension(Rules.Text(record,"文件"));
                string label=Rules.Text(record,"名称");
                // A mapped export can have an intentional title like "20261226".
                if(string.IsNullOrWhiteSpace(label)||!record.ContainsKey("存储文件名")&&
                    label==original&&label.Length>=5&&label.All(char.IsAsciiDigit))record["名称"]=null;
            }
            catalog.Documents.Add(prefix+Rules.Config,doc);
        }
        var dir=Path.Combine(source.Root,Rules.Templates);
        if(Directory.Exists(dir))
        {
            var origins=new Origins(dir);
            origins.Doc.Check();sourceMap=origins.Doc;
            // Migration must preserve existing provider order and custom source fields.
            catalog.Documents.Add(Rules.Templates+"/"+Rules.Config,origins.Doc.Blank?origins.Build():origins.Doc.Data.DeepClone().AsObject());
        }
        return catalog;
    }

    static List<FileInfo> InputFiles(Archive source)
    {
        List<FileInfo> files=[];
        foreach(string root in new[]{Rules.Characters,Rules.Rights,Rules.Templates})
        {
            string folder=Path.Combine(source.Root,root);
            if(!Directory.Exists(folder))continue;
            SafeIO.CheckAncestors(folder);
            files.AddRange(Archive.Walk(folder));
        }
        return files.OrderBy(f=>f.FullName,StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void Migrate(string sourceFolder,string destination,CancellationToken stop=default,Action<int,int>? progress=null)
    {
        if(Exists(sourceFolder))throw new IOException("源目录已有数据库，请直接复制已关闭的数据库，或从程序导出全部资料。");
        var source=new Archive(sourceFolder);
        var inventory=ImportCatalog(source,out var sourceMap);
        foreach(var doc in inventory.Documents.Values)_=Document.Encode(doc);
        var input=InputFiles(source);
        if(source.People.Any(p=>File.Exists(Path.Join(p.Folder,Rules.Collection))))throw new IOException("image_collection 必须是目录。");
        var root=Path.GetFullPath(destination);
        var location=Location.Read(root);
        var target=PathAt(root);
        using var hold=new LibraryLock(location);
        if(Path.Exists(target))throw new IOException("目标文件夹已有 OC Studio.db。");
        CheckSideFiles(target);
        string work=Path.Join(root,$".oc-initial-{Guid.NewGuid():N}.tmp");
        using var stage=new LibraryDatabase(work,LibraryProtection.Basic());
        bool owned=false;
        try
        {
            using(var db=stage.Connect(true,true))
            {
                owned=true;
                using var tx=db.BeginTransaction();
                int n=0;
                foreach(var file in input)
                {
                    stop.ThrowIfCancellationRequested();
                    string key=Path.GetRelativePath(source.Root,file.FullName).Replace('\\','/');
                    LibraryCatalog.PathCheck(key);
                    if(inventory.Documents.ContainsKey(key))continue;
                    using var stream=SafeIO.Read(file.FullName);
                    if(stream.Length!=file.Length||File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks!=file.LastWriteTimeUtc.Ticks)
                        throw new IOException("源文件已更改，请重新迁移。");
                    if(file.Extension.Equals(".psd",StringComparison.OrdinalIgnoreCase))Psd.Check(stream,true,stop);
                    inventory.Files.Add(key,AssetStream.Add(db,tx,stage.Access,stream,file.LastWriteTimeUtc.Ticks,stop));
                    progress?.Invoke(++n,source.All.Count());
                }
                stage.SaveCatalog(db,tx,inventory,1);
                tx.Commit();
            }
            stage.Verify(stop);
            var snapshot=stage.Load();
            if(snapshot.Index.Documents.Count!=inventory.Documents.Count||
                inventory.Documents.Any(kv=>!JsonNode.DeepEquals(kv.Value,snapshot.Index.Documents[kv.Key])))
                throw new IOException("迁移后配置核对失败。");
            var after=InputFiles(source);
            if(!input.Select(f=>(f.FullName,f.Length,f.LastWriteTimeUtc)).SequenceEqual(after.Select(f=>(f.FullName,f.Length,f.LastWriteTimeUtc))))
                throw new IOException("迁移期间源资料已改变，请再试一次。");
            foreach(var p in source.People){p.Info.Check();p.Config.Check();}
            sourceMap?.Check();source.Volume.Check(source.Root);
            stop.ThrowIfCancellationRequested();
            location.Check(root);
            CheckSideFiles(target);
            File.Move(work,target);owned=false;
        }
        finally
        {
            if(owned)try{location.Check(root);File.Delete(work);}catch(IOException){}
        }
    }

    public string Export(DbSnapshot snapshot,string parent,string? person=null,Action<int,int>? progress=null)
    {
        if(snapshot.Storage!=this)throw new IOException("请刷新后再试。");
        var index=Archive.MapArtworkNames(snapshot.Index);
        if(person!=null&&!index.People.Contains(person))throw new IOException("找不到角色记录。");
        SafeIO.CheckAncestors(parent);
        var pid=Location.Read(parent);
        string target=SafeIO.Unique(parent,person==null?"OC Studio 资料":SafeIO.ExportName(person.Trim('\''))+" 资料",true);
        string stage=Path.Join(parent,$".oc-export-{Guid.NewGuid():N}");
        if(Path.Exists(stage))throw new IOException("临时文件夹已存在。");
        Directory.CreateDirectory(stage);
        var sid=Location.Read(stage);
        var written=new List<string>();
        var folders=new List<string>();
        bool Include(string key)=>person==null||key.StartsWith(Rules.Characters+"/"+person+"/",StringComparison.OrdinalIgnoreCase)||
            key.StartsWith(Rules.Rights+"/"+person+"/",StringComparison.OrdinalIgnoreCase);
        string Place(string key,bool folder=false)
        {
            LibraryCatalog.PathCheck(key);sid.Check(stage);
            string current=stage;
            var parts=key.Split('/');
            foreach(var part in parts.Take(parts.Length-(folder?0:1)))
            {
                var next=Path.Join(current,part);
                if(!Directory.Exists(next))folders.Add(next);
                current=SafeIO.Child(current,part,true);
            }
            return folder?current:Path.Join(current,parts[^1]);
        }
        try
        {
            snapshot.Check();
            foreach(var name in index.People.Where(n=>person==null||person==n))
                Place(Rules.Characters+"/"+name+"/"+Rules.Collection,true);
            if(person==null&&index.Documents.ContainsKey(Rules.Templates+"/"+Rules.Config))
            {
                var layout=new Origins(Path.Join(Root,Rules.Templates),snapshot);
                foreach(var path in Archive.MapTemplateExport(index,layout))
                    Place(Rules.Templates+"/"+path,true);
            }
            foreach(var (key,doc) in index.Documents.Where(e=>Include(e.Key)))
            {
                string file=Place(key);
                SafeIO.Write(file,false,f=>{
                    var data=Document.Encode(doc);
                    try{f.Write(data);}
                    finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(data);}
                },()=>sid.Check(stage));
                written.Add(file);
            }
            int n=0,total=index.Files.Keys.Count(Include);
            foreach(var (key,item) in index.Files.Where(e=>Include(e.Key)))
            {
                var path=Place(key);
                using var source=Read(item);
                SafeIO.Write(path,false,f=>SafeIO.Copy(source,f,item.Zone,item.Sha256),()=>sid.Check(stage));
                written.Add(path);
                progress?.Invoke(++n,total);
            }
            snapshot.Check();pid.Check(parent);sid.Check(stage);
            Directory.Move(stage,target);
            return target;
        }
        catch
        {
            try
            {
                pid.Check(parent);sid.Check(stage);
                foreach(var path in written){SafeIO.CheckAncestors(Path.GetDirectoryName(path)!);File.Delete(path);}
                foreach(var dir in folders.AsEnumerable().Reverse()){SafeIO.CheckAncestors(dir);Directory.Delete(dir);}
                Directory.Delete(stage);
            }
            catch(IOException){}
            throw;
        }
    }
}
