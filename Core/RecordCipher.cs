using System.Security.Cryptography;

namespace OCStudio.Core;

// Each record (and each new catalog revision) has its own set of keys.
// Chunk sequence numbers are unique within that record.
internal sealed class RecordCipher:IDisposable
{
    readonly AesGcm inner;
    readonly AesGcm? outer;
    public int Overhead=>outer==null?16:32;
    public RecordCipher(LibraryProtection access,ReadOnlySpan<byte> salt,bool catalog,int segment)
    {
        if(access.Protected!=(segment>=0))throw new InvalidDataException("原件保护状态异常。");
        inner=access.Cipher(salt,catalog);
        try{if(segment>=0)outer=access.Cipher(salt,catalog,segment);}
        catch{inner.Dispose();throw;}
    }
    public void Encode(ReadOnlySpan<byte> iv,ReadOnlySpan<byte> plain,Span<byte> packed,ReadOnlySpan<byte> context)
    {
        int n=plain.Length;
        inner.Encrypt(iv,plain,packed[..n],packed.Slice(n,16),context);
        if(outer!=null)outer.Encrypt(iv,packed[..(n+16)],packed[..(n+16)],packed.Slice(n+16,16),context);
    }
    public void Decode(ReadOnlySpan<byte> iv,Span<byte> packed,Span<byte> plain,ReadOnlySpan<byte> context)
    {
        int n=plain.Length;
        if(outer!=null)outer.Decrypt(iv,packed[..(n+16)],packed.Slice(n+16,16),packed[..(n+16)],context);
        inner.Decrypt(iv,packed[..n],packed.Slice(n,16),plain,context);
    }
    public void Dispose(){inner.Dispose();outer?.Dispose();}
}
