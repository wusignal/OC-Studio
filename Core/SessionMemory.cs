using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OCStudio.Core;

// DPAPI process-scoped memory protection for keys while idle. This is separate
// from the portable database format. No Windows credential is needed on another PC.
internal static class SessionMemory
{
    [DllImport("crypt32.dll",SetLastError=true)]
    static extern bool CryptProtectMemory(ref byte data,uint size,uint flags);
    [DllImport("crypt32.dll",SetLastError=true)]
    static extern bool CryptUnprotectMemory(ref byte data,uint size,uint flags);
    public static void Protect(Span<byte> value)
    {
        if(value.IsEmpty)return;
        if(value.Length%16!=0||!CryptProtectMemory(ref MemoryMarshal.GetReference(value),(uint)value.Length,0))
            throw new CryptographicException("无法保护本次会话的密钥。");
    }
    public static void Read(ReadOnlySpan<byte> source,Span<byte> target)
    {
        if(source.IsEmpty||source.Length!=target.Length||source.Length%16!=0)
            throw new CryptographicException("会话密钥长度异常。");
        source.CopyTo(target);
        if(!CryptUnprotectMemory(ref MemoryMarshal.GetReference(target),(uint)target.Length,0))
        {
            CryptographicOperations.ZeroMemory(target);
            throw new CryptographicException("无法读取本次会话的密钥。");
        }
    }
}
