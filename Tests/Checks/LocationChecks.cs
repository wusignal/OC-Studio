using OCStudio.Core;

internal static class LocationChecks
{
    public static void Run(string root,string psd,string sourceImage,Action<bool,string> test)
    {
        void Reject(Action action,string name)
        {
            try{action();}
            catch(Exception e)when(e is IOException or ArgumentException or InvalidDataException){test(true,name);return;}
            throw new Exception("Expected rejection: "+name);
        }
        var original=SafeIO.Child(root,"source-layout",true);
        var target=SafeIO.Child(root,"db-layout",true);
        var legacy=new Archive(original);
        var dir=legacy.CreatePerson(new Profile("映射检查",Avatar:"00003.PNG",Views:["00001.PNG","00003.PNG"]));
        var old=new Document(dir,Rules.Info);
        var legacyData=old.Data.DeepClone().AsObject();
        legacyData["双视图"]=legacyData["设定例图"]!.DeepClone();
        legacyData.Remove("设定例图");old.Save(legacyData);
        var collection=Path.Join(dir,Rules.Collection);
        using(var converter=new Converter())
        using(var input=SafeIO.Read(sourceImage))
        using(var output=File.Create(Path.Join(collection,"00001.PNG")))converter.ToPng(input,output);
        File.Copy(Path.Join(collection,"00001.PNG"),Path.Join(collection,"00003.PNG"));
        legacy.SaveProvider(null,"原作");legacy.ImportTemplates([psd],"原作");
        LibraryDatabase.Migrate(original,target);
        using var store=new LibraryDatabase(LibraryDatabase.PathAt(target),LibraryProtection.Unlock(LibraryDatabase.Inspect(target).Header));
        Archive Read()=>new(target,store);
        var app=Read();
        var prior=app.Templates.Single().Digest;
        test(app.NeedsTemplateLayout,"recognize a version 3.0 PSD location");
        app.NormalizeTemplateLayout();
        app=Read();
        test(!app.NeedsTemplateLayout&&app.Templates.Single().Digest==prior&&app.Templates.Single().Relative.StartsWith("原作/"),"upgrade PSD paths without recoding originals");
        var incoming=Path.Join(root,"冬夜.jpg");
        File.Copy(sourceImage,incoming);
        app.Import(app.People.Single(),Area.Art,[incoming],new());
        var person=Read().People.Single();
        var winter=person.Files.Single(f=>f.NameOnDisk=="00002.PNG");
        test(winter.Label=="冬夜"&&person.ArtCount==3,"fill a number gap, using the imported stem for display");
        person.Edit(person.Files.ToDictionary(m=>m,m=>new PictureInfo("雪夜")));
        app=Read();person=app.People.Single();
        test(person.Files.All(m=>m.Label=="雪夜")&&person.Avatar?.NameOnDisk=="00003.PNG"&&person.Files.Count(m=>m.IsView)==2,
            "editing artwork names changes mappings and keeps numbered files");
        var originalAssets=app.Database!.Index.Files.Values.Select(a=>a.Sha256).Order().ToArray();
        person.Save(person.Profile with{Starred=true});
        person.SetAvatar(person.Avatar!,new(.45,.66,3));
        var favorite=person.Files.Single(m=>m.NameOnDisk=="00001.PNG");
        person.Edit(new Dictionary<Media,PictureInfo>{{favorite,favorite.Info with{Starred=true}}});
        app=Read();person=app.People.Single();
        test(person.Profile.Starred&&person.Files.Single(m=>m.Info.Starred).NameOnDisk=="00001.PNG"&&
            person.Avatar?.NameOnDisk=="00003.PNG"&&person.Profile.Crop==new PortraitCrop(.45,.66,3)&&
            person.Files.Count(m=>m.IsView)==2,"legacy references, stars and independent crop round trip");
        test(app.Database!.Index.Files.Values.Select(a=>a.Sha256).Order().SequenceEqual(originalAssets),
            "stars and cropping do not create or rewrite any assets");
        var export=store.Export(app.Database!,root,person.FolderName);
        var mapped=new Archive(export).People.Single();
        test(mapped.Avatar?.NameOnDisk=="雪夜 (3).png"&&mapped.Files.Count(m=>m.IsView)==2&&
            mapped.Files.Any(m=>m.NameOnDisk=="雪夜 (2).png")&&mapped.Config.Data["图片"]!.AsArray().All(n=>n!["存储文件名"]!=null),
            "export disambiguates titles and rewrites avatar, dual views and JSON together");
        test(Read().People.Single().Avatar?.NameOnDisk=="00003.PNG","export does not modify original mapping");
        test(mapped.Profile.Crop==person.Profile.Crop&&mapped.Profile.Starred&&mapped.Files.Single(m=>m.Info.Starred).NameOnDisk=="雪夜.png"
            &&mapped.Info.Data["设定例图"]!=null,"export maps examples, favorites and crop");
        person.Save(person.Profile with{Starred=false});
        favorite=person.Files.Single(m=>m.Info.Starred);
        person.Edit(new Dictionary<Media,PictureInfo>{{favorite,favorite.Info with{Starred=false}}});
        app=Read();person=app.People.Single();
        test(!person.Profile.Starred&&!person.Files.Any(m=>m.Info.Starred)&&person.ArtCount==3&&person.Avatar!=null,
            "unstar never deletes artwork or portrait");
        test(new PortraitCrop().Square(500,300)==(100,0,300)&&new PortraitCrop().Square(300,500)==(0,100,300)
            &&new PortraitCrop(1,1,2).Square(300,500)==(150,350,150)&&new PortraitCrop(0,0,6).Square(1,100)==(0,0,1),
            "crop center, boundaries and subpixel edge cases");

        app.SaveProvider(null,"新店");
        app.CreateTemplateFolder("原作","图包");
        app.CreateTemplateFolder("原作/图包","上册");
        app.CreateTemplateFolder("原作/图包","空目录");
        app=Read();
        test(app.ChildrenOf("原作/图包").Count()==2,"multi-level folders survive reopening");
        Reject(()=>app.CreateTemplateFolder("原作","图包"),"no duplicate folder");
        Reject(()=>app.CreateTemplateFolder("原作",".."),"reject relative folder name");
        Reject(()=>app.MoveTemplateFolder("原作/图包","原作/图包/上册","循环"),"no recursive folder move");
        Reject(()=>app.RemoveTemplateFolder("原作/图包"),"keep nonempty folder");
        app.MoveTemplates(app.Templates,"原作/图包/上册");
        app=Read();
        app.RenameTemplate(app.Templates.Single(),"稿纸");
        app=Read();
        var item=app.Templates.Single();
        test(item.Relative.Equals("原作/图包/上册/稿纸.psd",StringComparison.OrdinalIgnoreCase)&&item.Digest==prior,
            "true PSD rename keeps its bytes and folder");
        Reject(()=>app.RenameTemplate(item,@"..\外部.psd"),"refuse directory traversal on rename");
        Reject(()=>app.RenameTemplate(item,".psd"),"refuse a missing PSD stem");
        app.MoveTemplateFolder("原作/图包","新店","系列");
        app=Read();
        test(app.Templates.Single().Source=="新店"&&app.Templates.Single().TemplatePath=="新店/系列/上册"&&app.HasTemplateFolder("新店/系列/空目录"),
            "move an entire folder between providers including empty descendants");
        app.ImportTemplates([psd],"新店/系列");
        app=Read();
        app.RenameTemplate(app.Templates.Single(m=>m.TemplatePath=="新店/系列"),"稿纸");
        app=Read();
        Reject(()=>app.MoveTemplates([app.Templates.Single(m=>m.TemplatePath=="新店/系列")],"新店/系列/上册"),"refuse destination conflict");
        test(Read().Templates.Select(t=>t.Relative).SequenceEqual(app.Templates.Select(t=>t.Relative)),"failed move commits nothing");
        app.SaveProvider("新店","新版");
        app=Read();
        var outputFolder=app.ExportBundle(app.Templates,root,"新版");
        var locations=new Origins(outputFolder);
        test(locations.Files.Count==2&&locations.Files.All(p=>File.Exists(Path.Join(outputFolder,p.Key))&&p.Value.StartsWith("新版/系列"))&&
             Directory.Exists(Path.Join(outputFolder,"系列","空目录")),"provider export keeps nested folders and location mapping");
        var full=store.Export(app.Database!,root);
        var rebuilt=new Archive(full);
        test(Directory.Exists(Path.Join(full,Rules.Templates,"新版","系列","空目录"))&&
            rebuilt.Templates.Count==2&&rebuilt.Templates.All(m=>m.Source=="新版")&&rebuilt.Warnings.Count==0,
            "whole-library export materializes nested and empty folders");
        app.RemoveTemplateFolder("新版/系列/空目录");
        test(!Read().HasTemplateFolder("新版/系列/空目录"),"remove empty folder only");
        store.Verify();
    }
}
