using System.Text.Json.Nodes;
using OCStudio.Core;

internal static class TemplateChecks
{
    public static void Run(string root,string psd,Action<bool,string> test)
    {
        var dir=SafeIO.Child(root,"template-checks",true);
        LibraryDatabase.CreateIfMissing(dir);
        using var store=new LibraryDatabase(LibraryDatabase.PathAt(dir),LibraryProtection.Unlock(LibraryDatabase.Inspect(dir).Header));
        Archive View()=>new(dir,store);
        void Reject(Action action,string name)
        {
            var rev=store.Load().Revision;
            try{action();}
            catch(Exception e) when(e is IOException or ArgumentException)
            {
                test(rev==store.Load().Revision,name);
                return;
            }
            test(false,name);
        }

        View().SaveProvider(null,"供方");
        View().SaveProvider(null,"空店");
        View().CreateTemplateFolder("供方","书册");
        View().CreateTemplateFolder("供方/书册","目录");
        View().ImportTemplates([psd,psd],"供方");
        var app=View();
        var a=app.Templates[0];var b=app.Templates[1];
        string prefix=Rules.Templates+"/";
        var ids=app.Database!.Index.Files;
        long first=ids[prefix+a.Relative].Id,second=ids[prefix+b.Relative].Id;
        app.RenameTemplate(a,"新名称");
        app.RenameTemplate(b,a.NameOnDisk);
        Reject(()=>app.RenameTemplate(a,"误操作"),"a stale template reference cannot rename a different asset reusing its path");
        test(store.Load().Index.Files.TryGetValue(prefix+a.Relative,out var now)&&now.Id==second&&
            store.Load().Index.Files[prefix+"供方/新名称.psd"].Id==first,"reused template path retains the right owner");
        app=View();
        var item=app.Templates.First();
        app.Assign([item],"");
        string collision=item.NameOnDisk.ToLowerInvariant();
        Reject(()=>View().SaveProvider(null,collision),"provider refuses an unassigned PSD filename, ignoring case");
        Reject(()=>View().SaveProvider("空店",collision),"provider rename refuses an existing loose PSD");
        Reject(()=>View().SaveProvider(null,"CONFIG.json"),"provider avoids conflicting with the export index");
        Reject(()=>View().CreateTemplateFolder("供方","config.JSON"),"a top-level bundle folder cannot replace its index");
        Reject(()=>View().MoveTemplateFolder("供方/书册/目录","供方","Config.json"),"move preserves the bundle index name");

        var snapshot=store.Load();
        string attachment=prefix+"供方/书册/目录/说明.txt";
        snapshot.Write(w=>w.Add(attachment,new MemoryStream([1,2,3])));
        Reject(()=>View().RemoveTemplateFolder("供方/书册/目录"),"an attachment prevents deleting an apparently empty folder");
        View().MoveTemplateFolder("供方/书册","空店","换位置");
        var after=store.Load().Index.Files;
        test(!after.ContainsKey(attachment)&&after.TryGetValue(prefix+"空店/换位置/目录/说明.txt",out var moved)&&
            moved.Id==snapshot.Index.Files[attachment].Id,"legacy attachments move with their template directory");
        View().SaveProvider("空店","更名");
        test(store.Load().Index.Files.ContainsKey(prefix+"更名/换位置/目录/说明.txt"),"provider rename keeps nested attachments");

        // Model a pre-fix, already persisted name collision without creating conflicting physical paths.
        var legacy=SafeIO.Child(root,"template-legacy",true);
        LibraryDatabase.CreateIfMissing(legacy);
        using var old=new LibraryDatabase(LibraryDatabase.PathAt(legacy),LibraryProtection.Unlock(LibraryDatabase.Inspect(legacy).Header));
        using var bytes=SafeIO.Read(psd);
        const string location="Config.JSON/config.json";
        const string relative=location+"/示例.psd";
        old.Load().Write(w=>{
            w.Index.Documents[prefix+Rules.Config]=new JsonObject{
                ["providers"]=new JsonArray("Config.JSON"),
                ["folders"]=new JsonArray(location),
                ["templates"]=new JsonObject{[relative]=location},
                ["自定义"]="保留"
            };
            w.Add(prefix+relative,bytes);
        });
        var previous=new Archive(legacy,old);
        var full=old.Export(previous.Database!,root);
        var folder=Path.Join(full,Rules.Templates);
        var files=new Origins(folder);
        var record=files.Files.Single();
        test(files.Doc.Data["自定义"]!.ToString()=="保留"&&record.Value==location&&File.Exists(Path.Join(folder,record.Key)),
            "whole export disambiguates a legacy provider and JSON while keeping original locations");
        var bundle=previous.ExportBundle(previous.Templates,root,"旧资料");
        var entry=new Origins(bundle).Files.Single();
        test(entry.Value==location&&File.Exists(Path.Join(bundle,entry.Key))&&
            old.Load().Index.Files.ContainsKey(prefix+relative),"bundle export handles a conflicting old subfolder without mutating its source");
        old.Verify();store.Verify();
    }
}
