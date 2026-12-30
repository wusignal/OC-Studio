using System.Security.Cryptography;
using System.Text.Json.Nodes;
using OCStudio.Core;

internal static class LayoutMigration
{
    // For an operator-prepared staging folder only. Never edit the original in place.
    public static void Run(string stage,string expected)
    {
        string root=Path.GetFullPath(stage);
        if(!Path.GetFileName(root).StartsWith(".oc-migrate-",StringComparison.Ordinal)||
           Directory.GetFileSystemEntries(root).Length!=1)throw new IOException("Expected an isolated copy.");
        SafeIO.CheckAncestors(root);
        var file=LibraryDatabase.PathAt(root);
        using(var f=SafeIO.Read(file))
            if(Convert.ToHexString(SHA256.HashData(f))!=expected)throw new IOException("Source digest mismatch.");
        var state=LibraryDatabase.Inspect(root);
        if(state.Job!=null||state.Header.Mode!=LockMode.None)throw new IOException("Protected or unfinished library.");
        using var db=new LibraryDatabase(file,LibraryProtection.Unlock(state.Header));
        db.Verify();
        var source=new Archive(root,db);
        var before=source.Database!.Index.Clone();
        if(source.Warnings.Count>0||before.SigningPublicKey!=null||source.People.Any(p=>p.HasUnresolvedImages))
            throw new IOException("Review warnings, unresolved images or signature before upgrade.");
        var prefix=Rules.Templates+"/";
        var moved=source.Templates.ToDictionary(m=>before.Files[prefix+m.Relative].Id,m=>(m.NameOnDisk,m.TemplatePath));
        bool needed=source.NeedsTemplateLayout;
        source.NormalizeTemplateLayout();
        db.Verify();
        var final=new Archive(root,db);
        var after=final.Database!.Index;
        bool linked=final.Templates.Count==moved.Count&&final.Templates.All(m=>
            moved[after.Files[prefix+m.Relative].Id]==(m.NameOnDisk,m.TemplatePath));
        bool intact=after.People.SequenceEqual(before.People)&&final.Warnings.Count==0&&
            !final.NeedsTemplateLayout&&!final.People.Any(p=>p.HasUnresolvedImages)&&
            before.Files.Values.OrderBy(f=>f.Id).SequenceEqual(after.Files.Values.OrderBy(f=>f.Id))&&
            before.Files.All(e=>moved.ContainsKey(e.Value.Id)||after.Files.GetValueOrDefault(e.Key)==e.Value)&&
            before.Documents.Count==after.Documents.Count&&before.Documents.All(e=>e.Key==prefix+Rules.Config?
                e.Value.All(pair=>pair.Key is "providers" or "templates" or "folders"||
                    JsonNode.DeepEquals(pair.Value,after.Documents[e.Key][pair.Key])):
                JsonNode.DeepEquals(e.Value,after.Documents[e.Key]))&&
            source.Providers.SequenceEqual(final.Providers)&&source.TemplateFolders.SetEquals(final.TemplateFolders);
        if(!linked||!intact)throw new IOException("Logical or binary verification failed.");
        Console.WriteLine($"PASS layout changed={needed} / {moved.Count} templates, {after.Files.Count} assets, {after.Documents.Count} documents, {after.People.Count} people verified");
    }
}
