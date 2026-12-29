using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OCStudio.Core;

internal static class LayerSamples
{
    static byte[] Int(int number){byte[] b=new byte[4];BinaryPrimitives.WriteInt32BigEndian(b,number);return b;}
    static byte[] Word(int number){byte[] b=new byte[2];BinaryPrimitives.WriteUInt16BigEndian(b,unchecked((ushort)number));return b;}
    static byte[] Data(byte[] data)=>[..Int(data.Length),..data];
    static byte[] Channel(int kind,byte[] values)
    {
        if(kind==0)return [0,0,..values];
        if(kind==1)return [0,1,0,3,0,3,1,values[0],values[1],1,values[2],values[3]];
        if(kind==3){values[1]-=values[0];values[3]-=values[2];}
        using var bytes=new MemoryStream();
        using(var zip=new ZLibStream(bytes,CompressionLevel.Fastest,true))zip.Write(values);
        return [..Word(kind),..bytes.ToArray()];
    }
    public static byte[] Document(int compression)
    {
        List<byte> records=[],rasters=[];
        void Add(string title,byte[] red,byte[] green,byte[] blue,byte[] alpha,int group=0)
        {
            bool divider=group>0;
            records.AddRange([..Int(0),..Int(0),..Int(divider?0:2),..Int(divider?0:2),..Word(divider?0:4)]);
            if(!divider)
            {
                foreach(var (id,data) in new[]{(-1,alpha),(0,red),(1,green),(2,blue)})
                {
                    var bytes=Channel(compression,data);
                    records.AddRange([..Word(id),..Int(bytes.Length)]);rasters.AddRange(bytes);
                }
            }
            byte[] unicode=[..Int(title.Length),..Encoding.BigEndianUnicode.GetBytes(title)];
            byte[] section=divider?[.."8BIMlsct"u8,..Int(4),..Int(group)]:[];
            byte[] extra=[..Int(0),..Int(0),..Int(0),.."8BIMluni"u8,..Data(unicode),..section];
            records.AddRange([.."8BIMnorm"u8,255,0,0,0,..Data(extra)]);
        }
        Add("背景",[20,20,20,20],[90,90,90,90],[148,148,148,148],[255,255,255,255]);
        Add("边界",[],[],[],[],3);
        Add("前景",[220,220,220,220],[214,214,214,214],[81,81,81,81],[255,0,128,255]);
        Add("色样",[],[],[],[],1);
        byte[] table=[..Word(4),..records,..rasters];
        if((table.Length&1)!=0)table=[..table,0];
        return [.."8BPS"u8,..Word(1),..new byte[6],..Word(3),..Int(2),..Int(2),..Word(8),..Word(3),
            ..Int(0),..Int(0),..Data([..Data(table),..Int(0)]),..Word(0),
            220,20,120,220,214,90,152,214,81,148,114,81];
    }
    internal static void Run(Action<bool,string> test)
    {
        for(int kind=0;kind<=3;kind++)
        {
            byte[] raw=Document(kind);
            using var input=new MemoryStream(raw,false);
            Psd.Check(input,true);
            var doc=Psd.ReadLayers(input);
            test(doc.Items.Length==3&&doc.Items.First().Name=="色样"&&doc.Items.First().Children.Single().Name=="前景",
                $"PSD {kind} Unicode name and nested groups");
            if(kind==1)
            {
                var broken=raw.ToArray();
                int pos=checked((int)doc.Items.First(l=>l.Drawable&&!l.IsGroup).Channels[0].Offset);
                broken[pos+4]=0x7F;
                bool rejected=false;
                try{Psd.Check(new MemoryStream(broken),true);}
                catch(InvalidDataException){rejected=true;}
                test(rejected,"PSD rejects a damaged RLE layer even when the merged image is valid");
            }
            using var board=new Psd.LayerCanvas(doc,16);
            int top=doc.Items.Single(i=>i.Name=="前景").Id;
            var all=board.Render(input,new HashSet<int>(),null);
            test(all.Bgra.AsSpan(0,8).SequenceEqual(new byte[]{81,214,220,255,148,90,20,255})&&
                 all.Bgra[10]==120&&all.Bgra[11]==255,$"PSD {kind} alpha and color composition");
            var hidden=board.Render(input,new HashSet<int>{doc.Items.First().Id},null);
            test(hidden.Bgra[0]==148&&hidden.Bgra[2]==20,$"PSD {kind} hidden group suppresses children");
            var solo=board.Render(input,new HashSet<int>{top},top);
            test(solo.Bgra[0]==81&&solo.Bgra[7]==0&&solo.Bgra[10]==110&&solo.Bgra[11]==128,
                $"PSD {kind} solo overrides visibility, premultiplied alpha");
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            bool stopped=false;
            try{board.Render(input,new HashSet<int>(),null,cancelled.Token);}
            catch(OperationCanceledException){stopped=true;}
            test(stopped&&raw.SequenceEqual(Document(kind)),$"PSD {kind} cancellation and preview never change input");
        }
    }

    // A strictly synthetic fixture for UI automation. Do not populate an
    // existing folder or derive any data from the actual user library.
    internal static void Prepare(string destination)
    {
        var path=Path.GetFullPath(destination);
        if(!Path.GetFileName(path).StartsWith("ui3-run-layer",StringComparison.Ordinal)||Path.Exists(path))
            throw new IOException("A new UI test directory is required.");
        SafeIO.CheckAncestors(Path.GetDirectoryName(path)!);
        Directory.CreateDirectory(path);
        LibraryDatabase.CreateIfMissing(path);
        using var db=new LibraryDatabase(LibraryDatabase.PathAt(path),LibraryProtection.Unlock(LibraryDatabase.Inspect(path).Header));
        Archive Read()=>new(path,db);
        var lib=Read();
        lib.CreatePerson(new("纸样"));
        lib.SaveProvider(null,"色彩工作室");
        lib.SaveProvider(null,"青色工作室");
        lib.CreateTemplateFolder("色彩工作室","四季");
        lib.CreateTemplateFolder("色彩工作室/四季","夏日");
        var src=Path.Join(path,"色卡.psd");
        using(var file=new FileStream(src,FileMode.CreateNew,FileAccess.Write))file.Write(Document(1));
        try
        {
            lib=Read();
            lib.ImportTemplates([src,src,src,src],"色彩工作室");
            lib.ImportTemplates([src],"色彩工作室/四季");
            lib.ImportTemplates([src],"青色工作室");
            var person=lib.People.Single();
            lib.Import(person,Area.Art,[src],new("潮汐","示例画师","35.5","2026-01-02","夏日"));
            var updated=Read().People.Single();
            updated.SetAvatar(updated.Files.Single());
        }
        finally{File.Delete(src);}
        db.Verify();
    }
}
