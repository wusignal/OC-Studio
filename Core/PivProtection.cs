using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Yubico.YubiKey;
using Yubico.YubiKey.Piv;
using Yubico.YubiKey.Cryptography;

namespace OCStudio.Core;

// Existing PIV key-management slot only. No management key, provisioning,
// key export, PIN changes or automatic PIN retries are involved.
internal static partial class PivProtection
{
    const byte Slot=PivSlot.KeyManagement;
    internal sealed record Identity(byte[] PublicKey,string Description);

    // PC/SC can stall when a reader is unplugged or the Windows session changes.
    // Allow just one outstanding hardware request. A timed-out call must never
    // progress to a PIN attempt once a delayed enumeration eventually returns.
    static readonly SemaphoreSlim deviceGate=new(1,1);
    static async Task<T> Request<T>(Func<CancellationToken,T> work,int timeout,CancellationToken cancel)
    {
        if(!await deviceGate.WaitAsync(0,cancel).ConfigureAwait(false))
            throw new IOException("智能卡服务仍在等待响应，请稍后重试。");
        using var timeoutSource=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var token=timeoutSource.Token;
        var running=Task.Run(()=>{
            try{token.ThrowIfCancellationRequested();return work(token);}
            finally{deviceGate.Release();}
        });
        try{return await running.WaitAsync(TimeSpan.FromSeconds(timeout),cancel).ConfigureAwait(false);}
        catch
        {
            timeoutSource.Cancel();
            _=running.ContinueWith(t=>{
                if(t.Status==TaskStatus.RanToCompletion&&t.Result is IDisposable result)result.Dispose();
                if(t.IsFaulted)_=t.Exception;
            },TaskScheduler.Default);
            if(!running.IsCompleted&&!cancel.IsCancellationRequested)
                throw new IOException("智能卡服务未及时响应。请检查连接后重试。");
            throw;
        }
    }

    static PivSession OpenDevice(CancellationToken token)
    {
        var devices=YubiKeyDevice.FindByTransport(Transport.UsbSmartCard).ToArray();
        token.ThrowIfCancellationRequested();
        if(devices.Length!=1)throw new IOException(devices.Length==0?
            "未找到 YubiKey。请检查连接和 Windows 智能卡服务。":"请只连接要使用的那一枚 YubiKey。");
        return new PivSession(devices[0]);
    }

    static byte[] SlotKey(PivSession session,out PivPinPolicy policy,byte slot=Slot)
    {
        policy=PivPinPolicy.Default;
        try
        {
            var meta=session.GetMetadata(slot);
            policy=meta.PinPolicy;
            return meta.PublicKeyParameters?.ExportSubjectPublicKeyInfo()??throw new InvalidDataException($"{slot:X2} 槽位没有密钥。");
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            // Earlier PIV versions provide the public key through the slot certificate.
            try{using var cert=session.GetCertificate(slot);return cert.PublicKey.ExportSubjectPublicKeyInfo();}
            catch(Exception err) when(err is not OutOfMemoryException)
            {throw new IOException($"无法读取 PIV {slot:X2} 的公钥。请确认该槽位已有密钥或对应证书。",err);}
        }
    }

    public static Task<Identity> Describe(LockHeader? header,CancellationToken token)=>Request(stop=>{
        using var session=OpenDevice(stop);
        var pub=SlotKey(session,out var policy);
        if(header!=null&&!CryptographicOperations.FixedTimeEquals(pub,header.PublicKey))
            throw new UnauthorizedAccessException("9D 公钥与资料库不匹配。未尝试 PIN。");
        if(policy is PivPinPolicy.MatchAlways or PivPinPolicy.MatchOnce)
            throw new NotSupportedException("当前 9D 槽位要求指纹验证，不支持 PIN 模式。");
        string type;
        try
        {
            using var rsa=RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(pub,out int n);
            if(n!=pub.Length||rsa.KeySize is not (2048 or 3072 or 4096))
                throw new NotSupportedException("9D 的 RSA 密钥须为 2048、3072 或 4096 位。");
            type="RSA "+rsa.KeySize;
        }
        catch(CryptographicException)
        {
            using var ec=ECDiffieHellman.Create();
            ec.ImportSubjectPublicKeyInfo(pub,out _);
            type=Curve(ec);
        }
        stop.ThrowIfCancellationRequested();
        int? tries=null;
        try{tries=session.GetMetadata(0x80).RetriesRemaining;}catch(Exception ex) when(ex is not OutOfMemoryException){}
        if(tries==0)throw new UnauthorizedAccessException("PIV PIN 已锁定，程序未做任何重置。");
        var hint=tries.HasValue?$"    ·    PIN 剩余 {tries} 次":"";
        return new Identity(pub,$"9D    ·    {type}    ·    {Convert.ToHexString(SHA256.HashData(pub))[..8]}{hint}");
    },9,token);

    public static Task<LibraryProtection> Authenticate(LockHeader header,string pin,bool enroll,Identity seen,CancellationToken token)
        =>Request(stop=>Use(header,pin,enroll,seen,stop),75,token);

    public static LibraryProtection Use(LockHeader saved,string pin,bool enroll,Identity? seen=null,CancellationToken token=default)
    {
        using var session=OpenDevice(token);
        session.KeyCollector=entry=>entry.Request is KeyEntryRequest.TouchRequest or KeyEntryRequest.Release;
        byte[] spki=SlotKey(session,out var policy);
        if(seen!=null&&!CryptographicOperations.FixedTimeEquals(seen.PublicKey,spki))
            throw new UnauthorizedAccessException("YubiKey 已更换。请重新读取 9D 公钥。未尝试 PIN。");
        void Verify()
        {
            token.ThrowIfCancellationRequested();
            if(policy is PivPinPolicy.MatchAlways or PivPinPolicy.MatchOnce)throw new NotSupportedException("当前 9D 槽位要求指纹验证，不支持 PIN 模式。");
            if(pin.Length is <6 or >8||pin.Any(c=>c<32||c>126))
                throw new ArgumentException("请输入这枚 YubiKey 的 PIV PIN（6 至 8 个 ASCII 字符）。");
            var secret=Encoding.ASCII.GetBytes(pin);
            try
            {
                token.ThrowIfCancellationRequested();
                if(!session.TryVerifyPin(secret,out int? left))
                    throw new UnauthorizedAccessException(left switch{
                        0=>"PIV PIN 已锁定，程序未做任何重置。",
                        null=>"PIV PIN 验证失败。请先确认 PIN，程序不会自动重试。",
                        _=>$"PIV PIN 不正确，还可尝试 {left} 次。程序不会自动重试。"});
            }
            finally{CryptographicOperations.ZeroMemory(secret);}
        }
        bool checkedOnce=false;
        void Pin()
        {
            token.ThrowIfCancellationRequested();
            if(!checkedOnce||policy==PivPinPolicy.Always)Verify();
            checkedOnce=true;
            token.ThrowIfCancellationRequested();
        }
        return Bind(saved,spki,enroll,Pin,data=>session.Decrypt(Slot,data),
            data=>session.KeyAgree(Slot,ECPublicKey.CreateFromSubjectPublicKeyInfo(data)));
    }

    static string Curve(ECDiffieHellman ec)=>ec.ExportParameters(false).Curve.Oid.Value switch{
        "1.2.840.10045.3.1.7"=>"P256","1.3.132.0.34"=>"P384",
        _=>throw new NotSupportedException("9D 的椭圆曲线密钥须使用 P-256 或 P-384。")};
    static byte[] Material(byte[] shared,LockHeader header)=>
        HKDF.DeriveKey(HashAlgorithmName.SHA256,shared,32,header.Salt,"OCStudio v1 PIV 9D"u8.ToArray());

    // Generate a fresh segment using only the enrolled public key. Previous segment
    // keys remain unavailable until the device or a recovery credential unlocks them.
    internal static LibraryProtection ContinueWithPublicKey(LockHeader h)
    {
        if(h.Mode!=LockMode.YubiKey||h.PublicKey.Length==0)throw new InvalidDataException("缺少 9D 公钥。");
        if(h.Segments.Length>=1024)throw new IOException("恢复段数已达上限，请验证密钥后重新开始。");
        using var rsa=RSA.Create();
        bool isRsa;
        try{rsa.ImportSubjectPublicKeyInfo(h.PublicKey,out int n);isRsa=n==h.PublicKey.Length;}
        catch(CryptographicException){isRsa=false;}
        byte[]? raw=null,key=null;
        try
        {
            string method;byte[] wrapped;
            if(isRsa)
            {
                if(rsa.KeySize is not (2048 or 3072 or 4096))
                    throw new NotSupportedException("9D 的 RSA 密钥须为 2048、3072 或 4096 位。");
                method="RSA";raw=RandomNumberGenerator.GetBytes(32);
                wrapped=rsa.Encrypt(raw,RSAEncryptionPadding.OaepSHA256);
            }
            else
            {
                using var recipient=ECDiffieHellman.Create();
                recipient.ImportSubjectPublicKeyInfo(h.PublicKey,out int consumed);
                method=Curve(recipient);
                if(consumed!=h.PublicKey.Length)throw new InvalidDataException("9D 公钥格式无效。");
                using var peer=ECDiffieHellman.Create(recipient.ExportParameters(false).Curve);
                raw=peer.DeriveRawSecretAgreement(recipient.PublicKey);
                wrapped=peer.ExportSubjectPublicKeyInfo();
            }
            key=Material(raw,h);
            var next=LibraryProtection.Append(h,method,wrapped,key);
            var keys=Enumerable.Repeat(Array.Empty<byte>(),h.Segments.Length).Append(key).ToArray();
            return new(next,keys);
        }
        catch{if(key!=null)CryptographicOperations.ZeroMemory(key);throw;}
        finally{if(raw!=null)CryptographicOperations.ZeroMemory(raw);}
    }

    // Probe a real private-key operation before enabling the lock. Nothing ever
    // writes to a slot, resets a retry count or provisions an empty device.
    internal static LibraryProtection Bind(LockHeader header,byte[] spki,bool enroll,Action verify,
        Func<byte[],byte[]> decrypt,Func<byte[],byte[]> agree)
    {
        if(enroll)
        {
            using var probe=ContinueWithPublicKey(header with{PublicKey=spki});
            header=probe.Header;
        }
        header.Validate();
        if(header.Mode!=LockMode.YubiKey||!CryptographicOperations.FixedTimeEquals(spki,header.PublicKey))
            throw new UnauthorizedAccessException("这枚 YubiKey 的 9D 公钥与资料库不匹配。未尝试 PIN。");
        var keys=new List<byte[]>();
        try
        {
            foreach(var part in header.Segments)
            {
                byte[]? raw=null,shared=null;
                try
                {
                    if(part.Method=="RSA")
                    {
                        using var rsa=RSA.Create();rsa.ImportSubjectPublicKeyInfo(spki,out _);
                        if(rsa.KeySize is not (2048 or 3072 or 4096)||part.Wrapped.Length!=rsa.KeySize/8)
                            throw new InvalidDataException("密钥封装数据无效。");
                        verify();
                        raw=decrypt(part.Wrapped);
                        if(!RsaFormat.TryParsePkcs1Oaep(raw,RsaFormat.Sha256,out shared)||shared.Length!=32)
                            throw new CryptographicException("9D 解锁校验失败。");
                    }
                    else
                    {
                        using var peer=ECDiffieHellman.Create();
                        peer.ImportSubjectPublicKeyInfo(part.Wrapped,out int count);
                        using var recipient=ECDiffieHellman.Create();recipient.ImportSubjectPublicKeyInfo(spki,out _);
                        if(count!=part.Wrapped.Length||Curve(peer)!=part.Method||Curve(recipient)!=part.Method)
                            throw new InvalidDataException("9D 密钥协商信息无效。");
                        verify();
                        shared=agree(part.Wrapped);
                        if(shared.Length!=recipient.KeySize/8)throw new CryptographicException("9D 密钥协商失败。");
                    }
                    keys.Add(Material(shared,header));
                    LibraryProtection.CheckSecret(header,keys.Count-1,keys[^1]);
                }
                finally
                {
                    if(raw!=null)CryptographicOperations.ZeroMemory(raw);
                    if(shared!=null)CryptographicOperations.ZeroMemory(shared);
                }
            }
            return new(header,keys.ToArray());
        }
        catch{foreach(var key in keys)CryptographicOperations.ZeroMemory(key);throw;}
    }
}
