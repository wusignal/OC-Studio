using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OCStudio.Core;

// Preserve the field order of v3 basic libraries. The serialized header is authenticated.
internal enum LockMode { None }
internal sealed record LockHeader(int Format,Guid Id,LockMode Mode,byte[] Salt,
    byte[] PublicKey,byte[] RecoveryPublic,object[] Segments)
{
    public static LockHeader New()=>new(1,Guid.NewGuid(),LockMode.None,RandomNumberGenerator.GetBytes(32),[],[],[]);
    public void Validate()
    {
        if(Mode!=LockMode.None)throw new InvalidDataException("请先在旧版中移除保护，再导入该库。");
        if(Format!=1||Id==Guid.Empty||Salt is not {Length:32}||PublicKey is not {Length:0}||
            RecoveryPublic is not {Length:0}||Segments is not {Length:0})
            throw new InvalidDataException("资料库头信息异常。");
    }
    public byte[] Encode()=>JsonSerializer.SerializeToUtf8Bytes(this,LibraryCatalog.Json);
    public static LockHeader Parse(byte[] raw)
    {
        if(raw.Length is <64 or >2_097_152)throw new InvalidDataException("资料库保护信息大小异常。");
        var h=JsonSerializer.Deserialize<LockHeader>(raw,LibraryCatalog.Json)??throw new InvalidDataException();
        h.Validate();
        return h;
    }
}

internal sealed class LibraryProtection:IDisposable
{
    // This embedded value deliberately supplies format-level obfuscation only.
    // It is publicly recoverable from the program. It is never an unlock factor.
    const string BuiltIn="Iq7LLoE4jVCWU4B0jTSDamlsq6tqXQkdlVNiSj2U8j/I3o0QhwxNvEJYdkKlTPc2g9PRRk3W49IKj3l4Etfu6yMsy/XXM2PBt5oRUjDWSLe1HACRyijArmmrNFrXAkZ+L8TLqT5P0i/NWwG1dmPvfBlTQM0pREW/gx5CXGWCj7aAuKyZt0STQXmQPePcgIRUemGNgccXVtQkYBpjAPeGxFVa3e6TQI0gYXlRjUVf7D+1WUsPMoMtQqJxzrwS1CI+";
    readonly byte[] primary;
    bool disposed;
    public LockHeader Header {get;}
    internal LibraryProtection(LockHeader header)
    {
        header.Validate();
        Header=header;
        primary=HKDF.DeriveKey(HashAlgorithmName.SHA256,Convert.FromBase64String(BuiltIn),32,
            header.Salt,"OCStudio 3 base key"u8.ToArray());
        try{SessionMemory.Protect(primary);}
        catch{Dispose();throw;}
    }
    public static LibraryProtection Basic()=>new(LockHeader.New());
    public AesGcm Cipher(ReadOnlySpan<byte> salt,bool catalog)
    {
        Span<byte> key=stackalloc byte[32],material=stackalloc byte[32];
        try
        {
            lock(primary)
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                SessionMemory.Read(primary,material);
            }
            HKDF.DeriveKey(HashAlgorithmName.SHA256,material,key,salt,
                catalog?"OCStudio 3 catalog"u8:"OCStudio 3 object"u8);
            return new AesGcm(key,16);
        }
        finally{CryptographicOperations.ZeroMemory(material);CryptographicOperations.ZeroMemory(key);}
    }
    public void Dispose()
    {
        lock(primary)
        {
            if(disposed)return;
            disposed=true;
            CryptographicOperations.ZeroMemory(primary);
        }
    }
}
