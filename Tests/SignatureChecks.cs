using System.Security.Cryptography;
using OCStudio.Core;

internal static class SignatureChecks
{
    public static void Run(string root,Action<bool,string> test)
    {
        var dir=SafeIO.Child(root,"signature-fixture",true);
        var unrelated=Path.Join(dir,"Other.db");
        File.WriteAllText(unrelated,"not the active catalog");
        var folder=SafeIO.Child(dir,Rules.Characters,true);
        Directory.CreateDirectory(Path.Join(folder,"legacy-data"));
        LibraryDatabase.CreateIfMissing(dir);
        var file=LibraryDatabase.PathAt(dir);
        LibraryDatabase Open(string pw="")=>new(file,LibraryProtection.Unlock(LibraryDatabase.Inspect(dir).Header,pw));
        using var db=Open();
        test(!db.Load().Index.People.Any()&&File.ReadAllText(unrelated)=="not the active catalog",
            "first start creates exactly OC Studio.db and ignores folders and other db names");
        new Archive(dir,db).CreatePerson(new("春天"));
        byte[] Hash()=>SHA256.HashData(File.ReadAllBytes(file));
        var original=Hash();
        var scratch=Directory.CreateDirectory(Path.Join(dir,".oc-sign-"+Guid.NewGuid().ToString("N")));
        scratch.Attributes|=FileAttributes.Hidden|FileAttributes.System;
        var claimed=new LibraryDatabase.SigningWorkspace(scratch.FullName,Location.Read(scratch.FullName));
        File.Copy(file,Path.Join(scratch.FullName,"signing.tmp"));
        test(db.InterruptedSignatures().Length==0,"never clean an unrecognized signature folder");
        db.MarkSigningWorkspace(claimed);
        test(db.InterruptedSignatures().Single()==claimed,"recognize an interrupted signature for the same source");
        File.WriteAllText(Path.Join(scratch.FullName,"foreign.txt"),"leave this alone");
        test(db.InterruptedSignatures().Length==0,"unknown files disqualify an interrupted workspace");
        File.Delete(Path.Join(scratch.FullName,"foreign.txt"));
        db.CleanInterruptedSignatures([claimed]);
        test(!Directory.Exists(scratch.FullName)&&original.SequenceEqual(Hash()),"confirmed workspace cleanup leaves the original alone");
        LibraryDatabase.CreateIfMissing(dir);
        test(original.SequenceEqual(Hash()),"second launch never overwrites the existing database");
        using var rsa=RSA.Create(2048);
        var pub=rsa.ExportSubjectPublicKeyInfo();
        byte[] Sign(byte[] hash)=>rsa.SignHash(hash,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        bool rejected=false;
        try{db.SignDatabase(db.Load(),pub,_=>new byte[256]);}
        catch(CryptographicException){rejected=true;}
        test(rejected&&original.SequenceEqual(Hash()),"failed signature leaves the source byte-identical");
        bool exclusive=false;
        db.SignDatabase(db.Load(),pub,hash=>{
            try{using var other=File.OpenRead(file);}
            catch(IOException){exclusive=true;}
            return Sign(hash);
        });
        test(exclusive,"original database is exclusively held during signing");
        test(db.VerifySignature(db.Load())&&!File.ReadAllBytes(file).AsSpan().ContainsSequenceForSeal(pub),
            "RSA signature verifies and public key has no plaintext copy");
        var digest=Hash();
        using(var reopened=Open())test(reopened.VerifySignature(reopened.Load())&&digest.SequenceEqual(Hash()),"reopening and checking are byte-preserving");
        var role=new Archive(dir,db).People.Single();
        role.Save(role.Profile with{Alias="春"});
        test(!db.VerifySignature(db.Load()),"ordinary edit retains an invalidated signature");
        using var ec=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        db.SignDatabase(db.Load(),ec.ExportSubjectPublicKeyInfo(),hash=>ec.SignHash(hash,DSASignatureFormat.Rfc3279DerSequence));
        test(db.VerifySignature(db.Load()),"fresh P-256 signer replaces the old signature");
        using var kit=new RecoveryKit();
        var password=Guid.NewGuid().ToString("N");
        using var access=LibraryProtection.Create(LockMode.Password,password,kit.Envelope);
        var signedDigest=Hash();
        db.BeginChange(db.Load(),access);
        var pending=LibraryDatabase.Inspect(dir).Job!;
        test(pending.Id==access.Header.Id&&signedDigest.SequenceEqual(Hash()),"pending protection does not touch a signed source");
        using(var reopened=Open())
        {
            var latest=reopened.LatestTarget(pending);
            using var proof=LibraryProtection.Unlock(latest,password);
            reopened.CancelChange(pending,proof);
        }
        test(LibraryDatabase.Inspect(dir).Job==null&&signedDigest.SequenceEqual(Hash())&&db.VerifySignature(db.Load()),
            "cancel after reopen preserves both original bytes and signature");
        db.BeginChange(db.Load(),access);
        db.ProcessChange(access.Header,access,_=>{},default);
        using var protectedDb=Open(password);
        test(protectedDb.Load().Index.SigningPublicKey!=null&&!protectedDb.VerifySignature(protectedDb.Load()),
            "protection changes preserve the now-mismatching seal");
        using var otherKey=ECDsa.Create(ECCurve.NamedCurves.nistP384);
        protectedDb.SignDatabase(protectedDb.Load(),otherKey.ExportSubjectPublicKeyInfo(),
            hash=>otherKey.SignHash(hash,DSASignatureFormat.Rfc3279DerSequence));
        test(protectedDb.VerifySignature(protectedDb.Load()),"P-384 signature on a protected database");
        byte[] protectedHash=Hash();
        using(var plain=LibraryProtection.Basic())
        {
            protectedDb.BeginChange(protectedDb.Load(),plain);
            using var stop=new CancellationTokenSource();
            try{protectedDb.ProcessChange(plain.Header,plain,p=>stop.Cancel(),stop.Token);}
            catch(OperationCanceledException){}
            using var proof=LibraryProtection.Unlock(LibraryDatabase.Inspect(dir).Header,password);
            protectedDb.CancelChange(plain.Header,proof);
        }
        test(protectedHash.SequenceEqual(Hash())&&protectedDb.VerifySignature(protectedDb.Load())&&
            !Directory.GetFiles(dir,"*.oc-task-*").Any(),"cancelled removal preserves signed protected source with no leftover state");
        using(var channel=File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            // SQLite header user_version must remain readable. Application-reserved
            // unused header bytes participate in the digest too.
            channel.Position=75;
            int before=channel.ReadByte();
            channel.Position=75;channel.WriteByte((byte)(before^1));
        }
        test(!protectedDb.VerifySignature(protectedDb.Load()),"a one-byte change outside the catalog is detected");
        protectedDb.RemoveSignature(protectedDb.Load());
        test(protectedDb.Load().Index.SigningPublicKey==null&&new Archive(dir,protectedDb).People.Single().Profile.Alias=="春",
            "confirmed removal preserves profile data without the old key");
        protectedDb.Verify();
        test(!Directory.EnumerateFileSystemEntries(dir,".oc-sign-*").Any(),"no retained sign staging directory");
    }
    static bool ContainsSequenceForSeal(this Span<byte> bytes,byte[] key)=>bytes.IndexOf(key)>=0;
}
