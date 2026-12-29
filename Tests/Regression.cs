using System.Text.Json.Nodes;
using OCStudio.Core;

// These tests run on throw-away, local records. FileShare.Read simulates an index locked by an editor.
internal static class Regression
{
    public static void Run(string tmp,string psd,Action<bool,string> check)
    {
        List<string> failures=[];
        void Expect(bool ok,string label)
        {
            if(ok)check(true,label);
            else {failures.Add(label);Console.WriteLine("ISSUE "+label);}
        }

        static int Attempt(Action operation)
        {
            try{operation();return -1;}
            catch(ImportException ex){return ex.Saved;}
            catch(IOException){return 0;}
        }
        static FileStream Hold(string file)=>new(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        var dir=SafeIO.Child(tmp,"regression",true);
        new Archive(dir).CreatePerson(new("小行星"));
        var db=new Archive(dir);
        var p=db.People.Single();
        var pictures=Path.Join(p.Folder,Rules.Collection);
        var info=new PictureInfo("星星","白露","24","2026-11-03","测试");
        var sourceBytes=File.ReadAllBytes(psd);
        db.Import(p,Area.Views,[psd],info);
        db.Import(p,Area.Views,[psd],info with{Name="第二张"});
        var reloaded=new Archive(dir).People.Single();
        Expect(reloaded.Files.Count==2&&!reloaded.NeedsSync&&reloaded.Files[0].Info==info&&
            reloaded.Files[1].Info.Name=="第二张","second import on same instance retains previous index entries");
        Expect(reloaded.Files.Count(f=>f.IsView)==2,"second import retains previous sheet markers");

        var locked=SafeIO.Child(tmp,"locks",true);
        new Archive(locked).CreatePerson(new("山雀"));
        db=new Archive(locked);p=db.People.Single();
        pictures=Path.Join(p.Folder,Rules.Collection);
        var initial=File.ReadAllBytes(p.Config.FilePath);
        int n;
        using(Hold(p.Config.FilePath))n=Attempt(()=>db.Import(p,Area.Art,[psd],info));
        Expect(n==0&&!Directory.EnumerateFiles(pictures).Any()&&File.ReadAllBytes(p.Config.FilePath).SequenceEqual(initial),
            "locked artwork index leaves no unindexed picture and no false success");

        var sheets=SafeIO.Child(tmp,"locked-info",true);
        new Archive(sheets).CreatePerson(new("鲸"));
        db=new Archive(sheets);p=db.People.Single();
        initial=File.ReadAllBytes(p.Config.FilePath);
        using(Hold(p.Info.FilePath))n=Attempt(()=>db.Import(p,Area.Views,[psd],info));
        Expect(n==0&&new Archive(sheets).People.Single().Files.Count==0&&File.ReadAllBytes(p.Config.FilePath).SequenceEqual(initial),
            "locked profile leaves index and sheet collection unchanged");

        var providers=SafeIO.Child(tmp,"source-lock",true);
        db=new Archive(providers);db.SaveProvider(null,"星河");
        var origins=Path.Join(providers,Rules.Templates,Rules.Config);
        using(Hold(origins))n=Attempt(()=>db.ImportTemplates([psd],"星河"));
        Expect(n==0&&new Archive(providers).Templates.Count==0,"locked origins leave no unassigned template");
        var win=SafeIO.Child(tmp,"case",true);
        db=new Archive(win);db.SaveProvider(null,"雾");
        db.ImportTemplates([psd],"雾");
        var original=new Archive(win).Templates.Single();
        var mapping=Path.Join(win,Rules.Templates,Rules.Config);
        var json=JsonNode.Parse(File.ReadAllText(mapping))!.AsObject();
        json["templates"]=new JsonObject{[original.Relative.ToLowerInvariant()]="雾"};
        File.WriteAllText(mapping,json.ToJsonString());
        db=new Archive(win);
        Expect(db.Templates.Single().Source=="雾","Windows casing of PSD extension preserves linked provider");
        Expect(sourceBytes.SequenceEqual(File.ReadAllBytes(psd)),"import failure never touches the original");
        if(failures.Count!=0)throw new Exception($"{failures.Count} regression checks failed");
    }
}
