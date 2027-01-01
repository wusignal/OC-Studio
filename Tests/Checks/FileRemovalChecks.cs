using OCStudio.Core;

internal static class FileRemovalChecks
{
    public static void Run(string root,string psd,string png,Action<bool,string> check)
    {
        var directory=SafeIO.Child(root,"removal-checks",true);
        var gif=Path.Join(root,"animated.gif");
        var bytes=Convert.FromHexString("47494638396102000100800000000000FFFFFF21FF0B4E45545343415045322E30030100000021F904000F0000002C0000000002000100000202040A0021F904000F0000002C00000000020001000002024C0A003B");
        File.WriteAllBytes(gif,bytes);
        LibraryDatabase.CreateIfMissing(directory);
        using var db=new LibraryDatabase(LibraryDatabase.PathAt(directory),LibraryProtection.Unlock(LibraryDatabase.Inspect(directory).Header));
        Archive Read()=>new(directory,db);
        Read().CreatePerson(new("测试"));
        var a=Read();
        a.Import(a.People.Single(),Area.Art,[png,psd,gif,gif],new(Group:"合集"));
        a=Read();var p=a.People.Single();
        var face=p.Files[2];var art=p.Files[1];
        p.SetAvatar(face,new(.6,.6,2));p.SetView(face,true);p.SetView(art,true);
        p.Edit(new Dictionary<Media,PictureInfo>{{face,face.Info with{Starred=true,Artist="画师"}}});
        var before=Read();
        try{a.RemoveFile(face);throw new Exception("portrait deleted");}catch(InvalidOperationException){}
        check(Read().People.Single().ArtCount==4&&face.NameOnDisk=="00003.GIF","GIF preserved and portrait protected");
        a.RemoveFile(art);
        try{before.RemoveFile(before.People.Single().Files.First());throw new Exception("stale deletion");}catch(IOException){}
        a=Read();p=a.People.Single();
        check(p.ArtCount==3&&p.Avatar!.NameOnDisk=="00002.GIF"&&p.Avatar.Info.Starred&&p.Avatar.Info.Group=="合集"&&
            p.Avatar.Info.Artist=="画师"&&p.Avatar.IsView&&p.Profile.Views!.Length==1&&p.Profile.Crop?.Zoom==2,
            "compact mixed extensions while preserving crop, group, star and view");
        var current=p.Avatar!;
        using(var stream=current.OpenCurrent())
        {
            var output=new byte[stream.Length];stream.ReadExactly(output);
            check(bytes.SequenceEqual(output),"animated GIF byte roundtrip");
        }
        a.RemoveFile(p.Files[0]);
        a=Read();p=a.People.Single();
        check(p.Avatar!.NameOnDisk=="00001.GIF"&&p.Files[1].NameOnDisk=="00002.GIF","consecutive GIF keys move without collision");
        p.SetAvatar(p.Files[1],new());a.RemoveFile(p.Files[0]);
        a=Read();p=a.People.Single();
        check(p.ArtCount==1&&p.Avatar!.NameOnDisk=="00001.GIF"&&!p.Avatar.IsView&&!p.Avatar.Info.Starred,"deleted flags cannot transfer to next item");
        File.WriteAllBytes(gif,bytes[..^1]);
        try{a.Import(p,Area.Art,[psd,gif],new());throw new Exception("bad GIF");}catch(InvalidDataException){}
        check(Read().People.Single().ArtCount==1,"reject damaged GIF and roll back batch");
        var note=Path.Join(root,"rights-item.txt");File.WriteAllText(note,"rights");
        a.Import(p,Area.Rights,[note],new());a=Read();
        a.RemoveFile(a.People.Single().Files.Single(m=>m.Area==Area.Rights));
        check(Read().People.Single().RightsCount==0,"rights removal");
        Read().SaveProvider(null,"画室");
        Read().ImportTemplates([psd],"画室");
        a=Read();a.RemoveFile(a.Templates.Single());a=Read();
        check(a.Templates.Count==0&&a.MissingTemplates.Count==0&&a.Providers.Contains("画室")&&db.Load().Index.Files.Count==1,
            "template removal clears source mapping and leaves provider");
        db.Verify();
    }
}
