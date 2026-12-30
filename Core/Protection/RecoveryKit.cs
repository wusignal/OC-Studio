using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Globalization;

namespace OCStudio.Core;

// A one-time display. No recovery code, log of it, or plaintext recovery key
// is persisted. A protected P-256 recovery recipient lets a resumed YubiKey job
// add a new segment using only public material, without knowing the code.
internal sealed class RecoveryKit:IDisposable
{
    const int PublicLength=91,Iterations=1500000;
    internal const int Groups=8,FormattedLength=55;
    readonly char[] code=GC.AllocateArray<char>(56,pinned:true); // padded to a DPAPI block
    public byte[] Envelope {get;}
    bool erased;
    public RecoveryKit()
    {
        for(int i=0;i<Groups;i++)
        {
            if(i>0)code[i*7-1]='-';
            int value=RandomNumberGenerator.GetInt32(65536)*11;
            if(!value.TryFormat(code.AsSpan(i*7,6),out _,"D6",CultureInfo.InvariantCulture))
                throw new InvalidOperationException("无法生成恢复密钥。");
        }
        using var pair=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var pub=pair.ExportSubjectPublicKeyInfo();
        if(pub.Length!=PublicLength)throw new CryptographicException("恢复公钥格式不受支持。");
        var privateBytes=pair.ExportPkcs8PrivateKey();
        Envelope=new byte[PublicLength+60+privateBytes.Length];pub.CopyTo(Envelope,0);
        var span=Envelope.AsSpan(PublicLength);
        RandomNumberGenerator.Fill(span[..44]);
        Span<byte> key=stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(code.AsSpan(0,FormattedLength),span[..32],key,Iterations,HashAlgorithmName.SHA256);
            using var aes=new AesGcm(key,16);
            aes.Encrypt(span.Slice(32,12),privateBytes,span[60..],span.Slice(44,16),pub);
            SessionMemory.Protect(MemoryMarshal.AsBytes(code.AsSpan()));
        }
        catch{Dispose();throw;}
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(privateBytes);}
    }

    // Only the setup dialog owns this buffer. Revisiting its warning page does
    // not issue a different recipient or a different code.
    public string Reveal()
    {
        if(erased)throw new InvalidOperationException("恢复密钥已清除。");
        Span<char> clear=stackalloc char[56];
        try
        {
            SessionMemory.Read(MemoryMarshal.AsBytes(code.AsSpan()),MemoryMarshal.AsBytes(clear));
            return new string(clear[..FormattedLength]);
        }
        finally{CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(clear));}
    }
    public string TakeOnce()
    {
        var value=Reveal();
        Dispose();return value;
    }
    internal static string Normalize(string input)
    {
        input=input.Trim();
        // Read v3.0 recovery envelopes without changing or migrating their keys.
        if(input.Length==11&&input.All(char.IsAsciiDigit))return input;
        if(input.Length is not (48 or FormattedLength))throw new ArgumentException("请输入 8 组 6 位数字恢复密钥。");
        Span<char> formatted=stackalloc char[FormattedLength];
        try
        {
            for(int i=0;i<Groups;i++)
            {
                int at=i*(input.Length==48?6:7);
                if(i>0&&input.Length!=48&&input[at-1] is not ('-' or ' '))
                    throw new ArgumentException("每组数字之间请使用连字符或空格。");
                var digits=input.AsSpan(at,6);
                if(!int.TryParse(digits,NumberStyles.None,CultureInfo.InvariantCulture,out int group)||
                    group>720885||group%11!=0||digits.ContainsAnyExceptInRange('0','9'))
                    throw new ArgumentException($"第 {i+1} 组数字有误，请核对。");
                if(i>0)formatted[7*i-1]='-';
                digits.CopyTo(formatted[(7*i)..]);
            }
            return new string(formatted);
        }
        finally{CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(formatted));}
    }
    public void Dispose()
    {
        erased=true;
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(code.AsSpan()));
    }
    static ECDiffieHellman ReadPublic(ReadOnlySpan<byte> spki)
    {
        var result=ECDiffieHellman.Create();
        try
        {
            result.ImportSubjectPublicKeyInfo(spki,out int used);
            if(used!=PublicLength||result.ExportParameters(false).Curve.Oid.Value!="1.2.840.10045.3.1.7")
                throw new CryptographicException("恢复公钥无效。");
            return result;
        }
        catch{result.Dispose();throw;}
    }
    static byte[] Agree(ECDiffieHellman sender,ECDiffieHellman recipient,LockHeader header)
    {
        var raw=sender.DeriveRawSecretAgreement(recipient.PublicKey);
        try{return HKDF.DeriveKey(HashAlgorithmName.SHA256,raw,32,header.Salt,"OCStudio 3 recovery"u8.ToArray());}
        finally{CryptographicOperations.ZeroMemory(raw);}
    }
    internal static byte[] Seal(LockHeader h,byte[] segment)
    {
        using var receiver=ReadPublic(h.RecoveryPublic);
        using var sender=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var packed=new byte[PublicLength+60];
        sender.ExportSubjectPublicKeyInfo().CopyTo(packed,0);
        var data=packed.AsSpan(PublicLength);RandomNumberGenerator.Fill(data[..12]);
        var key=Agree(sender,receiver,h);
        try
        {
            using var aes=new AesGcm(key,16);
            aes.Encrypt(data[..12],segment,data[28..],data.Slice(12,16),h.Id.ToByteArray());
            return packed;
        }
        finally{CryptographicOperations.ZeroMemory(key);}
    }
    public static LibraryProtection Open(LockHeader h,string digits)
    {
        h.Validate();
        digits=Normalize(digits);
        if(h.RecoveryPublic.Length<=PublicLength+60)throw new InvalidDataException("找不到可用的恢复信息。");
        var encrypted=h.RecoveryPublic.AsSpan(PublicLength);
        Span<byte> key=stackalloc byte[32];
        var secret=new byte[encrypted.Length-60];
        var segments=new List<byte[]>();
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(digits.AsSpan(),encrypted[..32],key,Iterations,HashAlgorithmName.SHA256);
            using var aes=new AesGcm(key,16);
            aes.Decrypt(encrypted.Slice(32,12),encrypted[60..],encrypted.Slice(44,16),secret,h.RecoveryPublic.AsSpan(0,PublicLength));
            using var recovery=ECDiffieHellman.Create();
            recovery.ImportPkcs8PrivateKey(secret,out int used);
            if(used!=secret.Length||!recovery.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(h.RecoveryPublic.AsSpan(0,PublicLength)))
                throw new CryptographicException("恢复信息无效。");
            foreach(var piece in h.Segments)
            {
                if(piece.Rescue.Length!=PublicLength+60)throw new CryptographicException("恢复数据损坏。");
                using var peer=ReadPublic(piece.Rescue);
                byte[] partKey=Agree(recovery,peer,h);
                try
                {
                    using var unwrap=new AesGcm(partKey,16);
                    var info=piece.Rescue.AsSpan(PublicLength);
                    var part=new byte[32];segments.Add(part);
                    unwrap.Decrypt(info[..12],info[28..],info.Slice(12,16),part,h.Id.ToByteArray());
                }
                finally{CryptographicOperations.ZeroMemory(partKey);}
            }
            return new(h,segments.ToArray());
        }
        catch
        {
            foreach(var bytes in segments)CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(secret);}
    }
}
