using System.Security.Cryptography;

namespace OCStudio.Core;

// Each record (and each new catalog revision) has its own set of keys.
// Chunk sequence numbers are unique within that record.
internal sealed class RecordCipher:IDisposable
{
    readonly AesGcm inner;
    public int Overhead=>16;
    public RecordCipher(LibraryProtection access,ReadOnlySpan<byte> salt,bool catalog,int segment)
    {
        if(segment!=-1)throw new InvalidDataException("不支持此存档格式。");
        inner=access.Cipher(salt,catalog);
    }
    public void Encode(ReadOnlySpan<byte> iv,ReadOnlySpan<byte> plain,Span<byte> packed,ReadOnlySpan<byte> context)
    {
        int n=plain.Length;
        inner.Encrypt(iv,plain,packed[..n],packed.Slice(n,16),context);
    }
    public void Decode(ReadOnlySpan<byte> iv,Span<byte> packed,Span<byte> plain,ReadOnlySpan<byte> context)
    {
        int n=plain.Length;
        inner.Decrypt(iv,packed[..n],packed.Slice(n,16),plain,context);
    }
    public void Dispose(){inner.Dispose();}
}
