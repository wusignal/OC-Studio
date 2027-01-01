using System.Buffers.Binary;
using System.Text.Json.Nodes;
using OCStudio.Core;

internal static class ReviewCases
{
    public static void Run(string tmp,string psd,Action<bool,string> check,Action<Action,string> deny)
    {
        string dir=SafeIO.Child(tmp,"review",true);
        new Archive(dir).CreatePerson(new("初名"));
        var stale=new Archive(dir);
        var db=new Archive(dir);
        var p=db.People.Single();
        p.Save(p.Profile with{Name="新名"});
        deny(()=>stale.CreatePerson(new("新名")),"check live duplicate role name after external rename");
        var snapshot=File.ReadAllBytes(p.Info.FilePath);
        deny(()=>p.Save(p.Profile with{Avatar="../test.PNG"}),"validate new profile before writing it");
        deny(()=>db.CreatePerson(new("坏引用",Views:["../test.PNG"])),"reject invalid view name before creating a role");
        check(snapshot.SequenceEqual(File.ReadAllBytes(p.Info.FilePath)),"bad profile change preserves original bytes");
        db.Import(p,Area.Art,[psd],new PictureInfo("初稿","作者"));
        db.SaveProvider(null,"星光");db.ImportTemplates([psd],"星光");
        db=new Archive(dir);p=db.People.Single();
        var item=p.Files.Single();
        var template=db.Templates.Single();
        foreach(var file in new[]{item,template})File.SetLastWriteTimeUtc(file.FilePath,DateTime.UtcNow.AddHours(-2));
        deny(()=>p.Edit(new Dictionary<Media,PictureInfo>{{item,new("误改")}}),"stale artwork cannot receive new metadata");
        deny(()=>p.SetAvatar(item,new()),"stale portrait refused");
        deny(()=>p.SetView(item,true),"stale sheet refused");
        deny(()=>db.Assign([template],""),"stale provider reassignment refused");
        deny(()=>db.ExportBundle([template],tmp,"changed"),"stale template export refused");
        check(db.IsTemplateDirectory(Path.Join(dir,Rules.Templates,"副本"))&&!db.IsTemplateDirectory(dir),
            "warn only for exports inside the template collection");
        File.Delete(template.FilePath);File.Delete(item.FilePath);
        db=new Archive(dir);
        check(db.People.Single().MissingPictures==1&&db.MissingTemplates.GetValueOrDefault("星光")==1,
            "warn for absent originals without removing their metadata");
        db.ImportTemplates([psd],"星光");
        db=new Archive(dir);
        check(db.Templates.Single().NameOnDisk!=template.NameOnDisk&&new Origins(Path.Join(dir,Rules.Templates)).Files.Count==2,
            "new import skips names held by missing originals");
        var origins=Path.Join(dir,Rules.Templates,Rules.Config);
        var json=JsonNode.Parse(File.ReadAllText(origins))!.AsObject();
        json["templates"]![db.Templates.Single().Relative]="  ";
        File.WriteAllText(origins,json.ToJsonString());
        db=new Archive(dir);
        db.Assign(db.Templates,"星光");
        check(new Archive(dir).Templates.Single().Source=="星光","whitespace source is assignable");

        var isolated=SafeIO.Child(tmp,"revision",true);
        var doc=new Document(isolated,"a.json");
        doc.Save(new(){["v"]=1});
        using(var c=new Document.Change(doc,new(){["v"]=2}))
        {
            c.Prepare();doc.Save(new(){["v"]=3});
            deny(c.Apply,"an old prepared write cannot clobber a newer save");
        }
        using(var c=new Document.Change(doc,new(){["v"]=4}))
        {
            c.Prepare();c.Apply();doc.Save(new(){["v"]=5});
            deny(c.Revert,"rollback refuses a later revision");
        }
        check(new Document(isolated,"a.json").Data["v"]!.GetValue<int>()==5,"latest revision stays readable");

        var original=File.ReadAllBytes(psd);
        byte[] WithLayers(byte[] payload)
        {
            byte[] len=new byte[4],section=new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(len,payload.Length);
            BinaryPrimitives.WriteInt32BigEndian(section,payload.Length+8);
            return [..original[..34],..section,..len,..payload,0,0,0,0,..original[38..]];
        }
        deny(()=>Psd.Check(new MemoryStream(WithLayers([0,1])),true),"declared but absent PSD layers");
        deny(()=>Psd.Check(new MemoryStream(WithLayers([1])),true),"incomplete layer count");
        var layer=Convert.FromHexString("0001"+"00000000000000000000000100000001"+"0003"+
            "000000000003000100000003000200000003"+"3842494D6E6F726D"+"FF000000"+"0000000C"+
            "000000000000000000000000"+"0000200000800000F000");
        Psd.Check(new MemoryStream(WithLayers(layer)),true);
        check(Psd.Preview(new MemoryStream(WithLayers(layer)),16).Width==1,"valid layered PSD accepted");
        var damaged=layer.ToArray();damaged[38]=0;
        deny(()=>Psd.Check(new MemoryStream(WithLayers(damaged)),true),"invalid layer signature");
        damaged=layer.ToArray();damaged[25]=63;
        deny(()=>Psd.Check(new MemoryStream(WithLayers(damaged)),true),"layer channel exceeds section");
        damaged=layer.ToArray();damaged[^9]=7;
        deny(()=>Psd.Check(new MemoryStream(WithLayers(damaged)),true),"invalid layer channel compression");
    }
}
