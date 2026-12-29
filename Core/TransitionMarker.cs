using System.Buffers.Binary;
using System.Security.Cryptography;

namespace OCStudio.Core;

internal sealed partial class LibraryDatabase
{
    // Updating even a single SQLite field changes the file header. A signed source
    // must remain byte-for-byte intact until a successful switch, including on
    // cancellation. Keep its resumable target envelope outside the signed file.
    const int MarkerPrefix=84;
    static string MarkerPath(string path,byte[] source)=>
        path+".oc-task-"+Convert.ToHexString(SHA256.HashData(source).AsSpan(0,16));
    static byte[]? ReadMarker(string path,byte[] source,long revision,LibraryProtection? access=null)
    {
        var marker=MarkerPath(path,source);
        if(!Path.Exists(marker))return null;
        var info=new FileInfo(marker);
        if((info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new IOException("保护任务文件不能是链接。");
        using var stream=new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <MarkerPrefix+64+16 or >MarkerPrefix+2097152+16)throw new InvalidDataException("任务文件长度异常。");
        byte[] bytes=new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if(!bytes.AsSpan(0,12).SequenceEqual("OC-STUDIO-01"u8)||
           !bytes.AsSpan(12,32).SequenceEqual(SHA256.HashData(source))||
           BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(44,8))!=revision)
            throw new InvalidDataException("任务与资料库版本不匹配。");
        if(access!=null)
        {
            using var cipher=access.Cipher(bytes.AsSpan(52,32),true,access.Segment);
            cipher.Decrypt(new byte[12],ReadOnlySpan<byte>.Empty,bytes.AsSpan(bytes.Length-16),
                Span<byte>.Empty,bytes.AsSpan(0,bytes.Length-16));
        }
        return bytes[MarkerPrefix..^16];
    }

    void WriteMarker(long revision,LockHeader target)
    {
        var raw=target.Encode();
        var bytes=new byte[MarkerPrefix+raw.Length+16];
        "OC-STUDIO-01"u8.CopyTo(bytes);
        SHA256.HashData(header,bytes.AsSpan(12,32));
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(44,8),revision);
        RandomNumberGenerator.Fill(bytes.AsSpan(52,32));
        raw.CopyTo(bytes,MarkerPrefix);
        using var cipher=Access.Cipher(bytes.AsSpan(52,32),true,Access.Segment);
        cipher.Encrypt(new byte[12],ReadOnlySpan<byte>.Empty,Span<byte>.Empty,
            bytes.AsSpan(bytes.Length-16),bytes.AsSpan(0,bytes.Length-16));
        var path=MarkerPath(FilePath,header);
        var tmp=path+"-"+Guid.NewGuid().ToString("N")+".tmp";
        bool mine=false;
        try
        {
            using(var stream=new FileStream(tmp,new FileStreamOptions{
                Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None,Options=FileOptions.WriteThrough}))
            {
                mine=true;
                stream.Write(bytes);
                stream.Flush(true);
            }
            Volume.Check(Root);
            File.SetAttributes(tmp,File.GetAttributes(tmp)|PrivateFile);
            File.Move(tmp,path);
            mine=false;
        }
        finally{if(mine){Volume.Check(Root);File.Delete(tmp);}}
    }

    void RemoveMarker(long revision,LockHeader expected)
    {
        Volume.Check(Root);
        var raw=ReadMarker(FilePath,header,revision,Access);
        if(raw==null||!raw.AsSpan().SequenceEqual(expected.Encode()))throw new IOException("保护任务已变化。");
        File.Delete(MarkerPath(FilePath,header));
    }
}
