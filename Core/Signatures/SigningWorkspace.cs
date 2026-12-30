using System.Security.Cryptography;
using System.Text;

namespace OCStudio.Core;

internal sealed partial class LibraryDatabase
{
    // A killed process can leave a complete temporary copy. Authenticate the
    // workspace with the active library, bind it to the two directory identities
    // and never clean an unknown path just because its name starts with .oc-sign.
    internal sealed record SigningWorkspace(string Path,Location Identity);
    const string Receipt="owner.bin";
    byte[] SigningContext(SigningWorkspace folder)=>Encoding.ASCII.GetBytes(FormattableString.Invariant(
        $"OC Studio signing workspace v1/{Access.Header.Id:N}/{Volume.Volume:X8}/{Volume.Hi:X8}{Volume.Lo:X8}/{folder.Identity.Volume:X8}/{folder.Identity.Hi:X8}{folder.Identity.Lo:X8}/{Path.GetFileName(folder.Path)}"));

    internal void MarkSigningWorkspace(SigningWorkspace folder)
    {
        folder.Identity.Check(folder.Path);
        byte[] receipt=new byte[48];RandomNumberGenerator.Fill(receipt.AsSpan(0,32));
        using var cipher=Access.Cipher(receipt.AsSpan(0,32),true,Access.Segment);
        cipher.Encrypt(new byte[12],ReadOnlySpan<byte>.Empty,Span<byte>.Empty,receipt.AsSpan(32),SigningContext(folder));
        using var file=new FileStream(Path.Join(folder.Path,Receipt),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        file.Write(receipt);file.Flush(true);
    }

    bool IsSigningWorkspace(SigningWorkspace folder)
    {
        Volume.Check(Root);
        if(!string.Equals(Path.GetDirectoryName(folder.Path),Root,StringComparison.OrdinalIgnoreCase))return false;
        string name=Path.GetFileName(folder.Path);
        if(!name.StartsWith(".oc-sign-",StringComparison.Ordinal)||!Guid.TryParseExact(name[9..],"N",out _))return false;
        folder.Identity.Check(folder.Path);
        var dir=new DirectoryInfo(folder.Path);
        if((dir.Attributes&PrivateFile)!=PrivateFile)return false;
        foreach(var entry in dir.EnumerateFileSystemInfos())
            if((entry.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||
                entry.Name is not(Receipt or "signing.tmp" or "signing.tmp-journal"))return false;
        using var stream=SafeIO.Read(Path.Join(folder.Path,Receipt));
        if(stream.Length!=48)return false;
        Span<byte> bytes=stackalloc byte[48];stream.ReadExactly(bytes);
        using var cipher=Access.Cipher(bytes[..32],true,Access.Segment);
        cipher.Decrypt(new byte[12],ReadOnlySpan<byte>.Empty,bytes[32..],Span<byte>.Empty,SigningContext(folder));
        return true;
    }

    public SigningWorkspace[] InterruptedSignatures()
    {
        using var hold=new LibraryLock(Volume);
        Volume.Check(Root);
        List<SigningWorkspace> found=[];
        foreach(var path in Directory.EnumerateDirectories(Root,".oc-sign-*",SearchOption.TopDirectoryOnly))
        {
            try
            {
                var item=new SigningWorkspace(path,Location.Read(path));
                if(IsSigningWorkspace(item))found.Add(item);
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or CryptographicException){}
        }
        return found.ToArray();
    }
    public void CleanInterruptedSignatures(SigningWorkspace[] folders)
    {
        using var hold=new LibraryLock(Volume);
        foreach(var item in folders)
        {
            if(!IsSigningWorkspace(item))throw new IOException("签名临时目录已改变，未执行清理。");
            foreach(var name in new[]{"signing.tmp-journal","signing.tmp",Receipt})
            {
                Volume.Check(Root);item.Identity.Check(item.Path);
                var file=Path.Join(item.Path,name);
                if(File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)==0)File.Delete(file);
            }
            item.Identity.Check(item.Path);
            Directory.Delete(item.Path,false);
        }
    }
}
