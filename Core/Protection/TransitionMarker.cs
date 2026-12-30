using System.Buffers.Binary;
using System.Security.Cryptography;

namespace OCStudio.Core;

internal sealed partial class LibraryDatabase
{
    // Updating even a single SQLite field changes the file header. A signed source
    // must remain byte-for-byte intact until a successful switch, including on
    // cancellation. Keep its resumable target envelope outside the signed file.
    const int LegacyPrefix=84,MarkerPrefix=LegacyPrefix+CatalogIdLength;
    const int MaxHeaderBytes=2097152,TagBytes=16,FrameOverhead=40;
    static string MarkerPath(string path,byte[] source)=>
        path+".oc-task-"+Convert.ToHexString(SHA256.HashData(source).AsSpan(0,16));
    // Only the temporary task envelope is duplicated, within the same file.
    // The checksum chooses an intact frame before unlock. Authentication of
    // the chosen record is still mandatory before any resume or rollback.
    static ReadOnlySpan<byte> Frame(ReadOnlySpan<byte> file,bool tail)
    {
        int length=BinaryPrimitives.ReadInt32LittleEndian(tail?file[^4..]:file);
        if(length is <MarkerPrefix+64+TagBytes or >MarkerPrefix+MaxHeaderBytes+TagBytes||
            length+FrameOverhead>file.Length||file.Length>2*(length+FrameOverhead))return [];
        int start=tail?file.Length-length-FrameOverhead:0;
        var frame=file.Slice(start,length+FrameOverhead);
        if(BinaryPrimitives.ReadInt32LittleEndian(frame)!=length||
            BinaryPrimitives.ReadInt32LittleEndian(frame[^4..])!=length)return [];
        var value=frame.Slice(4,length);
        if(!value.StartsWith("OC-STUDIO-02"u8)||!SHA256.HashData(value).AsSpan().SequenceEqual(frame.Slice(4+length,32)))return [];
        return value;
    }

    static byte[]? ReadMarker(string path,byte[] source,long revision,byte[]? catalogId,LibraryProtection? access=null)
    {
        var marker=MarkerPath(path,source);
        if(!Path.Exists(marker))return null;
        var info=new FileInfo(marker);
        if((info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new IOException("保护任务文件不能是链接。");
        using var stream=new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <LegacyPrefix+64+TagBytes or >2*(MarkerPrefix+MaxHeaderBytes+TagBytes+FrameOverhead))
            throw new InvalidDataException("保护任务记录不完整，原资料库已保留。");
        byte[] file=new byte[(int)stream.Length];
        stream.ReadExactly(file);
        ReadOnlySpan<byte> bytes=file;
        bool legacy=bytes.StartsWith("OC-STUDIO-01"u8);
        if(!legacy)
        {
            var first=Frame(file,false);
            var last=Frame(file,true);
            if(first.IsEmpty&&last.IsEmpty||!first.IsEmpty&&!last.IsEmpty&&!first.SequenceEqual(last))
                throw new InvalidDataException("保护任务记录损坏，原资料库已保留。");
            bytes=first.IsEmpty?last:first;
        }
        int prefix=legacy?LegacyPrefix:MarkerPrefix;
        if(bytes.Length>prefix+MaxHeaderBytes+TagBytes||
           !bytes.Slice(12,32).SequenceEqual(SHA256.HashData(source))||
           BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(44,8))!=revision||
           !legacy&&!bytes.Slice(LegacyPrefix,CatalogIdLength).SequenceEqual(catalogId))
            throw new InvalidDataException("任务与资料库版本不匹配。");
        if(access!=null)
        {
            using var cipher=access.Cipher(bytes.Slice(52,32),true,access.Segment);
            cipher.Decrypt(new byte[12],ReadOnlySpan<byte>.Empty,bytes[^TagBytes..],Span<byte>.Empty,bytes[..^TagBytes]);
        }
        return bytes[prefix..^TagBytes].ToArray();
    }

    void WriteMarker(DbSnapshot source,LockHeader target)
    {
        var raw=target.Encode();
        if(raw.Length>MaxHeaderBytes)throw new IOException("保护任务信息过长。");
        var bytes=new byte[MarkerPrefix+raw.Length+TagBytes];
        "OC-STUDIO-02"u8.CopyTo(bytes);
        SHA256.HashData(header,bytes.AsSpan(12,32));
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(44,8),source.Revision);
        RandomNumberGenerator.Fill(bytes.AsSpan(52,32));
        source.CatalogId.Span.CopyTo(bytes.AsSpan(LegacyPrefix,CatalogIdLength));
        raw.CopyTo(bytes,MarkerPrefix);
        using var cipher=Access.Cipher(bytes.AsSpan(52,32),true,Access.Segment);
        cipher.Encrypt(new byte[12],ReadOnlySpan<byte>.Empty,Span<byte>.Empty,
            bytes.AsSpan(bytes.Length-TagBytes),bytes.AsSpan(0,bytes.Length-TagBytes));
        var frame=new byte[bytes.Length+FrameOverhead];
        BinaryPrimitives.WriteInt32LittleEndian(frame,bytes.Length);
        bytes.CopyTo(frame,4);
        SHA256.HashData(bytes,frame.AsSpan(bytes.Length+4,32));
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(frame.Length-4),bytes.Length);
        var path=MarkerPath(FilePath,header);
        var tmp=path+"-"+Guid.NewGuid().ToString("N")+".tmp";
        bool mine=false;
        try
        {
            using(var stream=new FileStream(tmp,new FileStreamOptions{
                Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None,Options=FileOptions.WriteThrough}))
            {
                mine=true;
                stream.Write(frame);
                stream.Write(frame);
                stream.Flush(true);
            }
            Volume.Check(Root);
            File.SetAttributes(tmp,File.GetAttributes(tmp)|PrivateFile);
            File.Move(tmp,path);
            mine=false;
        }
        finally{if(mine){Volume.Check(Root);File.Delete(tmp);}}
    }

    void RemoveMarker(DbSnapshot source,LockHeader expected)
    {
        Volume.Check(Root);
        var raw=ReadMarker(FilePath,header,source.Revision,source.CatalogId.ToArray(),Access);
        if(raw==null||!raw.AsSpan().SequenceEqual(expected.Encode()))throw new IOException("保护任务已变化。");
        File.Delete(MarkerPath(FilePath,header));
    }
}
