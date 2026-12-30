using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OCStudio.Core;

internal enum LockMode { None, Password, YubiKey }
internal sealed record KeySegment(string Method,byte[] Wrapped,byte[] Verify,byte[] Rescue);
internal sealed record LockHeader(int Format,Guid Id,LockMode Mode,byte[] Salt,
    byte[] PublicKey, byte[] RecoveryPublic, KeySegment[] Segments)
{
    public static LockHeader New(LockMode mode)=>new(1,Guid.NewGuid(),mode,RandomNumberGenerator.GetBytes(32),[],[],[]);
    public void Validate()
    {
        if(Format!=1||Id==Guid.Empty||Salt is not {Length:32}||!Enum.IsDefined(Mode)||Segments==null||
            PublicKey==null||RecoveryPublic==null||PublicKey.Length>1024||RecoveryPublic.Length>1024||
            (Mode==LockMode.YubiKey)!=(PublicKey.Length>0)||(Mode!=LockMode.None)!=(RecoveryPublic.Length>0)||
            (Mode==LockMode.None&&Segments.Length!=0)||(Mode==LockMode.Password&&Segments.Length!=1)||
            (Mode==LockMode.YubiKey&&Segments.Length is <1 or >1024))
            throw new InvalidDataException("资料库保护信息异常，或版本不受支持。");
        foreach(var part in Segments)
        {
            if(part==null||part.Verify is not {Length:32}||part.Wrapped is not {Length:<=1024}||
                part.Rescue is not {Length:>0 and <=1024}||
                (Mode==LockMode.Password?part.Method!="Password":part.Method is not ("RSA" or "P256" or "P384")))
                throw new InvalidDataException("资料库密钥信息异常。");
        }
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
    const int Iterations=650000;
    readonly byte[] primary;
    readonly byte[][] secrets;
    bool disposed;
    public LockHeader Header {get;}
    public bool Protected=>Header.Mode!=LockMode.None;
    public int Segment=>Header.Segments.Length-1;
    public bool CanReadAll=>!disposed&&secrets.All(k=>k.Length==32);

    internal LibraryProtection(LockHeader header,params byte[][] keys)
    {
        header.Validate();
        if(keys.Length!=header.Segments.Length)throw new CryptographicException("密钥段数不符。");
        for(int i=0;i<keys.Length;i++)
            if(keys[i].Length!=0)CheckSecret(header,i,keys[i]);
        secrets=keys;Header=header;
        primary=HKDF.DeriveKey(HashAlgorithmName.SHA256,Convert.FromBase64String(BuiltIn),32,
            header.Salt,"OCStudio 3 base key"u8.ToArray());
        try
        {
            SessionMemory.Protect(primary);
            foreach(var key in secrets)SessionMemory.Protect(key);
        }
        catch{Dispose();throw;}
    }
    static byte[] Confirmation(LockHeader h,byte[] key)=>HMACSHA256.HashData(key.AsSpan(),
        [..h.Id.ToByteArray(),..h.Salt,..h.PublicKey,..h.RecoveryPublic]);
    internal static void CheckSecret(LockHeader h,int segment,byte[] secret)
    {
        if(secret.Length!=32||!CryptographicOperations.FixedTimeEquals(Confirmation(h,secret),h.Segments[segment].Verify))
            throw new UnauthorizedAccessException("凭据不正确或资料库保护信息已损坏。");
    }
    internal static LockHeader Append(LockHeader h,string method,byte[] wrapped,byte[] key)
    {
        var part=new KeySegment(method,wrapped,Confirmation(h,key),RecoveryKit.Seal(h,key));
        return h with{Segments=[..h.Segments,part]};
    }
    static byte[] Derive(string password,byte[] salt)
    {
        if(password.Length is 0 or >512)throw new ArgumentException("请输入资料库密码。");
        var bytes=Encoding.UTF8.GetBytes(password);
        try{return Rfc2898DeriveBytes.Pbkdf2(bytes,salt,Iterations,HashAlgorithmName.SHA256,32);}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    public static LibraryProtection Basic()=>new(LockHeader.New(LockMode.None));
    public static LibraryProtection Create(LockMode mode,string credential,byte[] recoveryPublic)
    {
        if(mode==LockMode.None)return Basic();
        if(recoveryPublic.Length==0)throw new IOException("请先确认已妥善保存恢复密钥。");
        var header=LockHeader.New(mode) with{RecoveryPublic=recoveryPublic};
        if(mode==LockMode.YubiKey)return PivProtection.Use(header,credential,true);
        if(credential.Length<8||string.IsNullOrWhiteSpace(credential))throw new ArgumentException("密码至少需要 8 个字符，请妥善保存。");
        var key=Derive(credential,header.Salt);
        try{return new(Append(header,"Password",[],key),key);}
        catch{CryptographicOperations.ZeroMemory(key);throw;}
    }
    public static LibraryProtection Unlock(LockHeader header,string credential="")
    {
        header.Validate();
        if(header.Mode==LockMode.None)return new(header);
        if(header.Mode==LockMode.YubiKey)return PivProtection.Use(header,credential,false);
        var key=Derive(credential,header.Salt);
        try{return new(header,key);}
        catch{CryptographicOperations.ZeroMemory(key);throw;}
    }

    // Independent keys for both layers. Catalog keys are one-time keys derived from
    // random salts. A file's random salt and chunk sequence never repeat on rewrite.
    public AesGcm Cipher(ReadOnlySpan<byte> salt,bool catalog,int segment=-1)
    {
        Span<byte> key=stackalloc byte[32],material=stackalloc byte[32];
        try
        {
            lock(primary)
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                if(segment< -1||segment>=secrets.Length||segment>=0&&secrets[segment].Length!=32)
                    throw new UnauthorizedAccessException("此密钥只能继续写入，不能读取之前加密的内容。");
                SessionMemory.Read(segment<0?primary:secrets[segment],material);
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
            foreach(var secret in secrets)CryptographicOperations.ZeroMemory(secret);
        }
    }
}
