using System.Security.Cryptography;
using System.Text;
using Yubico.YubiKey;
using Yubico.YubiKey.Piv;
using Yubico.YubiKey.Cryptography;

namespace OCStudio.Core;

// The signing operation is separate from key management. Never send a signing
// digest to the 9D slot and never provision or replace a credential.
internal static partial class PivProtection
{
    internal sealed class SigningPin:IDisposable
    {
        readonly byte[] block=GC.AllocateArray<byte>(16,pinned:true);
        readonly int length;
        bool used;
        public SigningPin(string value)
        {
            if(value.Length is <6 or >8||value.Any(c=>c<32||c>126))
                throw new ArgumentException("请输入这枚 YubiKey 的 PIV PIN（6 至 8 个 ASCII 字符）。");
            length=Encoding.ASCII.GetBytes(value,block);
            try{SessionMemory.Protect(block);}
            catch{Dispose();throw;}
        }
        public void Submit(PivSession session,CancellationToken token,KeyEntryData? request=null)
        {
            var temp=GC.AllocateArray<byte>(16,pinned:true);
            try
            {
                lock(block)
                {
                    token.ThrowIfCancellationRequested();
                    if(used)throw new InvalidOperationException("请重新输入 PIN。");
                    used=true;
                    SessionMemory.Read(block,temp);
                    CryptographicOperations.ZeroMemory(block);
                }
                token.ThrowIfCancellationRequested();
                if(request!=null){request.SubmitValue(temp.AsSpan(0,length));return;}
                if(!session.TryVerifyPin(temp.AsMemory(0,length),out int? remaining))
                    throw new UnauthorizedAccessException(remaining switch{
                        0=>"PIV PIN 已锁定，程序未做任何重置。",
                        null=>"PIN 验证失败。请先确认 PIN。",
                        _=>$"PIN 不正确，还可尝试 {remaining} 次。"});
            }
            finally{CryptographicOperations.ZeroMemory(temp);Dispose();}
        }
        public void Dispose(){lock(block){used=true;CryptographicOperations.ZeroMemory(block);}}
    }

    static byte[] ReadSigningKey(PivSession session,out PivPinPolicy policy)
    {
        byte[] key=SlotKey(session,out policy,PivSlot.Signing);
        if(policy is PivPinPolicy.MatchAlways or PivPinPolicy.MatchOnce)
            throw new NotSupportedException("此 9C 槽位要求指纹验证。");
        int? left=null;
        try{left=session.GetMetadata(0x80).RetriesRemaining;}catch(Exception ex) when(ex is not OutOfMemoryException){}
        if(left==0)throw new UnauthorizedAccessException("PIV PIN 已锁定。");
        return key;
    }
    public static Task<Identity> SigningDevice(CancellationToken token)=>Request(stop=>{
        using var session=OpenDevice(stop);
        var spki=ReadSigningKey(session,out _);
        using var publicKey=new SigningKey(spki);
        return new Identity(spki,$"PIV 9C   ·   {publicKey.Display}   ·   {Convert.ToHexString(SHA256.HashData(spki))[..12]}");
    },10,token);
    public static Task<byte[]> Sign(Identity expected,SigningPin pin,byte[] digest,CancellationToken token)=>Request(stop=>{
        using var session=OpenDevice(stop);
        var pub=ReadSigningKey(session,out var policy);
        if(!CryptographicOperations.FixedTimeEquals(expected.PublicKey,pub))
            throw new UnauthorizedAccessException("9C 已更换，未尝试 PIN。");
        using var key=new SigningKey(pub);
        byte[] input=key.RsaBits>0?RsaFormat.FormatPkcs1Sign(digest,RsaFormat.Sha256,key.RsaBits):digest;
        stop.ThrowIfCancellationRequested();
        // On an Always-PIN key the SDK can issue its own PIN request immediately
        // before signing. Submit only once and refuse all credential retries.
        bool requested=false,failed=false;
        int? remaining=null;
        session.KeyCollector=entry=>{
            if(entry.Request==KeyEntryRequest.Release)return true;
            if(stop.IsCancellationRequested)return false;
            if(entry.Request==KeyEntryRequest.TouchRequest)return true;
            if(entry.Request!=KeyEntryRequest.VerifyPivPin)return false;
            if(entry.IsRetry){failed=true;remaining=entry.RetriesRemaining;return false;}
            if(requested)return false;
            requested=true;
            pin.Submit(session,stop,entry);
            return true;
        };
        if(policy is PivPinPolicy.Once or PivPinPolicy.Never)
        {
            requested=true;
            pin.Submit(session,stop);
        }
        stop.ThrowIfCancellationRequested();
        byte[] signature;
        try{signature=session.Sign(PivSlot.Signing,input);}
        catch(Exception ex)when(failed)
        {
            throw new UnauthorizedAccessException(remaining switch{
                0=>"PIV PIN 已锁定。",
                null=>"PIN 验证失败，程序没有重试。",
                _=>$"PIN 不正确，还可尝试 {remaining} 次。"},ex);
        }
        if(!requested)throw new UnauthorizedAccessException("9C 未请求 PIN，未保存签名。");
        if(!key.Verify(digest,signature))throw new CryptographicException("9C 返回的签名未通过校验。");
        return signature;
    },75,token);
}

internal sealed class SigningKey:IDisposable
{
    readonly RSA? rsa;
    readonly ECDsa? ec;
    public int RsaBits=>rsa?.KeySize??0;
    public string Display=>rsa!=null?$"RSA {rsa.KeySize}":$"P-{ec!.KeySize}";
    public HashAlgorithmName Hash=>ec?.KeySize==384?HashAlgorithmName.SHA384:HashAlgorithmName.SHA256;
    public SigningKey(byte[] spki)
    {
        if(spki.Length is <48 or >1024)throw new InvalidDataException("签名公钥长度异常。");
        var r=RSA.Create();
        try
        {
            r.ImportSubjectPublicKeyInfo(spki,out int used);
            if(used!=spki.Length||r.KeySize is not (2048 or 3072 or 4096))
                throw new NotSupportedException("9C 仅支持 RSA 2048、3072 或 4096 位。");
            rsa=r;return;
        }
        catch(CryptographicException){r.Dispose();}
        catch{r.Dispose();throw;}
        ec=ECDsa.Create();
        try
        {
            ec.ImportSubjectPublicKeyInfo(spki,out int used);
            if(used!=spki.Length||ec.ExportParameters(false).Curve.Oid.Value is not ("1.2.840.10045.3.1.7" or "1.3.132.0.34"))
                throw new NotSupportedException("请使用 RSA、P-256 或 P-384 签名密钥。");
        }
        catch{ec.Dispose();throw;}
    }
    public bool Verify(byte[] digest,ReadOnlySpan<byte> signature)=>rsa!=null?
        rsa.VerifyHash(digest,signature,Hash,RSASignaturePadding.Pkcs1):
        ec!.VerifyHash(digest,signature,DSASignatureFormat.Rfc3279DerSequence);
    public void Dispose(){rsa?.Dispose();ec?.Dispose();}
}
