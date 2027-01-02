using System.Security.Cryptography;
using OCStudio.Core;

internal static class VideoStorageChecks
{
    static LibraryDatabase Create(string root)
    {
        LibraryDatabase.CreateIfMissing(root);
        return new(LibraryDatabase.PathAt(root),new LibraryProtection(LibraryDatabase.Inspect(root)));
    }
    public static void Run(string root,string picture,Action<bool,string> check,Action<Action,string> deny)
    {
        var folder=SafeIO.Child(root,"video-tests",true);
        using var db=Create(folder);
        Archive Read()=>new(folder,db);
        Read().CreatePerson(new("影片"));
        var a=Read();var owner=a.People.Single();
        string video=Path.Join(folder,"特殊格式.MkV"),empty=Path.Join(folder,"空.mp4");
        var bytes=RandomNumberGenerator.GetBytes(530013);
        File.WriteAllBytes(video,bytes);File.WriteAllBytes(empty,[]);
        deny(()=>a.Import(owner,Area.Views,[video],new()),"no video view import");
        deny(()=>a.Import(owner,Area.Rights,[video],new()),"no video rights import");
        deny(()=>a.Import(owner,Area.Art,[picture,empty],new()),"empty video aborts mixed batch");
        check(Read().All.Count()==0,"mixed video rollback");
        a.Import(owner,Area.Art,[picture,video],new(Group:"合辑",Starred:true));
        a=Read();owner=a.People.Single();
        var movie=owner.Files.Single(f=>f.IsVideo);
        var collision=a.Database!.Index.Clone();
        var first=collision.Files.MinBy(p=>p.Value.Id);
        collision.Files[first.Key]=first.Value with{Length=PayloadBlob.PlainPart+1};
        deny(collision.Validate,"overlapping multi-row originals rejected");
        check(owner.ArtCount==2&&!movie.IsImage&&movie.Area==Area.Art&&movie.NameOnDisk=="00002.MKV"&&
            movie.Info.Starred&&movie.Info.Group=="合辑"&&movie.Label=="特殊格式","mixed video classification, numbering, group and star");
        deny(()=>owner.SetAvatar(movie,new()),"video cannot be an avatar");
        deny(()=>owner.SetView(movie,true),"video cannot be a setting example");
        deny(()=>a.RemoveArt(new Dictionary<Media,Media?>{{owner.Files[0],movie}}),"video cannot replace an image during deduplication");
        a.RemoveFile(owner.Files[0]);
        a=Read();movie=a.All.Single();
        check(movie.IsVideo&&movie.NameOnDisk=="00001.MKV","video survives image deletion and compaction");
        var output=db.Export(a.Database!,folder);
        var saved=Directory.EnumerateFiles(output,"特殊格式.mkv",SearchOption.AllDirectories).Single();
        check(bytes.SequenceEqual(File.ReadAllBytes(saved)),"video full library export preserves bytes and extension");
        var plain=db.ExportPlain(a.Database!,folder,default);
        a.RemoveFile(movie);db.Verify();
        db.ImportDatabase(db.Load(),plain,default);
        var target=Path.Join(folder,"output.mkv");
        Archive.ExportOriginal(Read().All.Single(),target);
        check(bytes.SequenceEqual(File.ReadAllBytes(target)),"portable database and direct video export preserve bytes");
        db.Verify();
    }

    // Explicit opt-in; this test needs several GiB of temporary disk space.
    public static void Large(string root,Action<bool,string> check)
    {
        var folder=SafeIO.Child(root,"large-video",true);
        using var db=Create(folder);
        Archive Read()=>new(folder,db);
        Read().CreatePerson(new("大文件"));
        var a=Read();
        var path=Path.Join(root,"movie.mp4");
        const long split=PayloadBlob.PlainPart;
        byte[] marker=RandomNumberGenerator.GetBytes(150007);
        using(var file=File.Create(path))
        {
            foreach(long boundary in new[]{split,split*2,1L<<31})
            {
                file.Position=boundary-37;
                file.Write(marker);
            }
        }
        a.Import(a.People.Single(),Area.Art,[path],new());
        db.Verify();
        a=Read();
        using(var stream=a.All.Single().OpenCurrent())
        {
            stream.Seek(-1,SeekOrigin.End);
            check(stream.ReadByte()==marker[^1],"seek to last part");
            foreach(long boundary in new[]{1L<<31,split,split*2})
            {
                stream.Position=boundary-37;
                var bytes=new byte[marker.Length];stream.ReadExactly(bytes);
                check(bytes.SequenceEqual(marker),$"read across boundary {boundary}");
            }
        }
        string plain=db.ExportPlain(a.Database!,root,default);
        a.RemoveFile(a.All.Single());db.Verify();
        check(!Read().All.Any(),"deletion leaves no orphaned rows");
        db.ImportDatabase(db.Load(),plain,default);
        db.Verify();
        string exported=Path.Join(root,"export.mp4");
        Archive.ExportOriginal(Read().All.Single(),exported);
        using var first=File.OpenRead(path);
        using var second=File.OpenRead(exported);
        check(SHA256.HashData(first).SequenceEqual(SHA256.HashData(second)),"large video portable database and direct export SHA-256");
    }
}
