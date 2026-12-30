using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;

namespace OCStudio.Core;

internal sealed class LibraryCatalog
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? SigningPublicKey {get;set;}
    public List<string> People {get;set;}=[];
    public Dictionary<string,JsonObject> Documents {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,Asset> Files {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    // Payload descriptors are immutable. JsonObject is mutable, including its
    // nested nodes, so a transaction needs its own document graph for rollback.
    public LibraryCatalog Clone(bool isolateDocuments=false)=>new(){
        SigningPublicKey=SigningPublicKey?.ToArray(),People=[..People],
        Documents=isolateDocuments?Documents.ToDictionary(p=>p.Key,p=>p.Value.DeepClone().AsObject(),StringComparer.OrdinalIgnoreCase):
            new(Documents,StringComparer.OrdinalIgnoreCase),
        Files=new(Files,StringComparer.OrdinalIgnoreCase)
    };

    internal static readonly JsonSerializerOptions Json=new(){
        Encoder=JavaScriptEncoder.Create(UnicodeRanges.All),AllowDuplicateProperties=false,MaxDepth=64
    };
    public const int MaxLength=64*1024*1024;
    public static void PathCheck(string key)
    {
        if(string.IsNullOrWhiteSpace(key)||key.Length>32700||key.Contains('\\')||Path.IsPathRooted(key))
            throw new InvalidDataException("资料库包含无效的文件路径。");
        string[] parts=key.Split('/');
        if(parts.Length<2||parts[0] is not (Rules.Characters or Rules.Rights or Rules.Templates))
            throw new InvalidDataException("资料库文件超出目录范围。");
        foreach(var part in parts)
            if(part.Length is 0 or >255||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
                part.EndsWith(' ')||part.EndsWith('.')||SafeIO.Reserved(part))
                throw new InvalidDataException("资料库内的文件名无效。");
    }
    public void Validate()
    {
        if(SigningPublicKey is { Length:<48 or >1024 })throw new InvalidDataException("签名公钥长度异常。");
        if(People==null||Documents==null||Files==null||People.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=People.Count)
            throw new InvalidDataException("资料库目录记录异常。");
        foreach(var name in People)
        {
            if(name==null||name.Contains('/'))throw new InvalidDataException("角色路径无效。");
            PathCheck(Rules.Characters+"/"+name);
        }
        var seen=new HashSet<long>();
        foreach(var (path,file) in Files)
        {
            PathCheck(path);
            if(file==null||file.Length is <0 or >AssetStream.MaxStoredSize||file.Id<=0||!seen.Add(file.Id)||
                file.Zone is not (0 or 3 or 4)||file.Salt==Guid.Empty||file.Sha256 is not {Length:64}||!file.Sha256.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("资料库文件索引无效。");
        }
        foreach(var (path,doc) in Documents)
        {
            PathCheck(path);
            var parts=path.Split('/');
            if(doc==null||Files.ContainsKey(path)||!(path==Rules.Templates+"/"+Rules.Config||
                parts.Length==3&&parts[0]==Rules.Characters&&parts[2] is Rules.Config or Rules.Info))
                throw new InvalidDataException("资料库配置路径无效。");
        }
    }

    static byte[] Context(byte[] header,long revision)
    {
        var bytes=new byte[40];
        SHA256.HashData(header,bytes.AsSpan(0,32));
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(32),revision);
        return bytes;
    }
    public byte[] Encode(LibraryProtection access,byte[] header,long revision)
    {
        Validate();
        var data=JsonSerializer.SerializeToUtf8Bytes(this,Json);
        try
        {
            if(data.Length>MaxLength-64)throw new IOException("资料库索引过大。");
            var output=new byte[data.Length+(access.Protected?64:48)];
            var salt=output.AsSpan(0,32);
            RandomNumberGenerator.Fill(salt);
            using var cipher=new RecordCipher(access,salt,true,access.Segment);
            // Each write derives a fresh per-catalog key from a 256-bit random salt.
            cipher.Encode(new byte[12],data,output.AsSpan(32),Context(header,revision));
            return output;
        }
        finally{CryptographicOperations.ZeroMemory(data);}
    }
    public static LibraryCatalog Decode(LibraryProtection access,byte[] header,long revision,byte[] blob)
    {
        if(blob.Length>MaxLength||blob.Length<(access.Protected?65:49))throw new InvalidDataException("资料库索引长度异常。");
        using var cipher=new RecordCipher(access,blob.AsSpan(0,32),true,access.Segment);
        var data=new byte[blob.Length-32-cipher.Overhead];
        try
        {
            cipher.Decode(new byte[12],blob.AsSpan(32),data,Context(header,revision));
            var catalog=JsonSerializer.Deserialize<LibraryCatalog>(data,Json)??throw new InvalidDataException("无法读取资料库索引。");
            catalog=catalog.Clone();
            catalog.Validate();
            return catalog;
        }
        finally{CryptographicOperations.ZeroMemory(data);}
    }
}
