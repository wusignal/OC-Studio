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
    public static byte[] Document(int compression,bool clipping=false)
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
            records.AddRange([.."8BIMnorm"u8,255,(byte)(title=="剪辑层"?1:0),0,0,..Data(extra)]);
        }
        Add("背景",[20,20,20,20],[90,90,90,90],[148,148,148,148],[255,255,255,255]);
        Add("边界",[],[],[],[],3);
        Add("前景",[220,220,220,220],[214,214,214,214],[81,81,81,81],[255,0,128,255]);
        if(clipping)Add("剪辑层",[45,45,45,45],[190,190,190,190],[88,88,88,88],[128,0,128,255]);
        Add("色样",[],[],[],[],1);
        byte[] table=[..Word(clipping?5:4),..records,..rasters];
        if((table.Length&1)!=0)table=[..table,0];
        return [.."8BPS"u8,..Word(1),..new byte[6],..Word(3),..Int(2),..Int(2),..Word(8),..Word(3),
            ..Int(0),..Int(0),..Data([..Data(table),..Int(0)]),..Word(0),
            220,20,120,220,214,90,152,214,81,148,114,81];
    }
    internal static void Run(Action<bool,string> test)
    {
        Clipping(test);
        AlternateLayers(test);
        ReducedPreview(test);
        MaskChannels(test);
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
            using var reduced=new Psd.LayerCanvas(doc,1);
            var thumb=reduced.Render(input,new HashSet<int>(),top);
            test(thumb.Bgra.SequenceEqual(new byte[]{51,134,138,160}),$"PSD {kind} reduced preview uses alpha coverage");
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

    static void MaskChannels(Action<bool,string> check)
    {
        // Layer is 2x2, the user mask covers 1x2, and the optional real
        // mask covers 2x1. Their row tables must use their own rectangles.
        static byte[] FileBytes(bool second,bool damaged)
        {
            byte[] mask=[..Int(0),..Int(0),..Int(2),..Int(1),0,0];
            if(second)mask=[..mask,0,0,..Int(0),..Int(0),..Int(1),..Int(2)];
            else mask=[..mask,0,0];
            byte[] values=[0,1,0,2,0,2,0,255,0,128];
            byte[] real=[0,1,0,3,1,200,100];
            if(damaged){if(second)real[4]=16;else values[6]=16;}
            byte[] extra=second?[..Word(-3),..Int(real.Length)]:[];
            byte[] pixels=second?[..values,..real]:values;
            byte[] table=[..Word(1),..Int(0),..Int(0),..Int(2),..Int(2),..Word(second?3:2),
                ..Word(0),..Int(6),..Word(-2),..Int(values.Length),..extra,
                .."8BIMnorm"u8,255,0,0,0,..Data([..Data(mask),..Int(0),..Int(0)]),0,0,255,255,255,255,..pixels];
            if((table.Length&1)!=0)table=[..table,0];
            return [.."8BPS"u8,..Word(1),..new byte[6],..Word(3),..Int(2),..Int(2),..Word(8),..Word(3),
                ..Int(0),..Int(0),..Data([..Data(table),..Int(0)]),..Word(0),..new byte[12]];
        }
        foreach(var paired in new[]{false,true})
        {
            using var good=new MemoryStream(FileBytes(paired,false));
            Psd.Check(good,true);
            using var board=new Psd.LayerCanvas(Psd.ReadLayers(good));
            var data=board.Render(good,new HashSet<int>(),null).Bgra;
            check(data[3]==255&&data[7]==0&&data[11]==128&&data[15]==0,
                $"independent mask rectangle with a second mask = {paired}");
            using var bad=new MemoryStream(FileBytes(paired,true));
            bool rejected=false;
            try{Psd.Check(bad,true);}catch(InvalidDataException){rejected=true;}
            check(rejected&&bad.Position==0,$"invalid RLE in a {(paired?"real":"user")} mask is rejected on import");
        }
    }

    static void Clipping(Action<bool,string> check)
    {
        var rect=new Psd.Bounds(0,0,1,1);
        Psd.Layer Pixel(int id,bool clipped)=>new(id,rect,
            [new(0,1){Offset=id*2},new(-1,1){Offset=id*2+1}]){Opacity=255,Clipped=clipped};
        Psd.Layer[] layers=[Pixel(0,false),Pixel(1,true),Pixel(2,true)];
        using var raw=new MemoryStream([160,128,30,255,90,255]);
        using var board=new Psd.LayerCanvas(new(1,1,8,3,layers,layers));
        byte[] Draw(params int[] hidden)=>board.Render(raw,hidden.ToHashSet(),null).Bgra;
        check(Draw().SequenceEqual(new byte[]{0,0,45,128})&&Draw(2)[3]==128&&Draw(1,2)[2]==80,
            "clipped paint changes color without increasing base coverage");
        check(Draw(0).All(b=>b==0)&&Draw()[3]==128&&board.Render(raw,new HashSet<int>(),2).Bgra[3]==255,
            "a hidden clipping base suppresses the stack, without mutating solo or cached pixels");
        layers[0].Opacity=128;
        check(Draw()[3]==64,"clipping group applies base opacity only once");
    }

    static void AlternateLayers(Action<bool,string> check)
    {
        List<byte> channels=[],planes=[];
        foreach(var (id,value) in new[]{(-1,128),(0,255),(1,0),(2,0)})
        {
            channels.AddRange([..Word(id),..Int(4)]);
            planes.AddRange([..Word(0),(byte)value,(byte)value]);
        }
        byte[] table=[..Word(-1),..Int(0),..Int(0),..Int(1),..Int(1),..Word(4),..channels,
            .."8BIMnorm"u8,255,0,0,0,..Data(new byte[12]),..planes];
        byte[] raw=[.."8BPS"u8,..Word(1),..new byte[6],..Word(4),..Int(1),..Int(1),..Word(16),..Word(3),
            ..Int(0),..Int(0),..Data([..Int(0),..Int(0),.."8BIMLr16"u8,..Data(table)]),
            ..Word(0),255,255,127,127,127,127,128,128];
        using var input=new MemoryStream(raw,false);
        Psd.Check(input,true);
        var layers=Psd.ReadLayers(input);
        using var board=new Psd.LayerCanvas(layers);
        var merged=Psd.Preview(input,8);
        check(merged.Bgra[3]==128&&merged.Bgra.SequenceEqual(board.Render(input,new HashSet<int>(),null).Bgra),
            "16-bit alternate layer tables carry their composite transparency flag");
        var channel=layers.Items.Single().Channels[0];
        raw[(int)channel.Offset-1]=7;
        bool blocked=false;
        try{Psd.Check(input,true);}catch(InvalidDataException){blocked=true;}
        check(blocked,"full validation reads the actual channels of a high-depth layer table");
    }

    static void ReducedPreview(Action<bool,string> check)
    {
        Psd.Layer[] layers=[new(0,new(0,0,1,4),[new(0,4)]){Opacity=255}];
        using var input=new MemoryStream([255,255,255,255]);
        using var board=new Psd.LayerCanvas(new(4,4,8,3,layers,layers),2);
        var bytes=board.Render(input,new HashSet<int>(),0).Bgra;
        check(bytes[2]==128&&bytes[3]==128&&bytes[7]==0&&bytes[11]==128,
            "a one-pixel stroke remains visible when the layer preview is reduced");
        Psd.Layer[] cutout=[new(1,new(0,0,2,2),[new(0,4),new(-1,4){Offset=4}]){Opacity=255}];
        using var sparse=new MemoryStream([255,0,255,0,255,0,255,0]);
        using var reduced=new Psd.LayerCanvas(new(2,2,8,3,cutout,cutout),1);
        var dot=reduced.Render(sparse,new HashSet<int>(),1).Bgra;
        check(dot[2]==128&&dot[3]==128,"transparent pixels do not darken thin strokes in a reduced layer");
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
            updated.SetAvatar(updated.Files.Single(),new());
        }
        finally{File.Delete(src);}
        db.Verify();
    }
}
