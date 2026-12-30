using System.Buffers.Binary;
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
        using(var stop=new CancellationTokenSource())
        {
            bool aborted=false,called=false;
            try{db.SignDatabase(db.Load(),pub,hash=>{called=true;return Sign(hash);},stop.Token,_=>stop.Cancel());}
            catch(OperationCanceledException){aborted=true;}
            test(aborted&&!called&&original.SequenceEqual(Hash())&&!Directory.EnumerateFileSystemEntries(dir,".oc-sign-*").Any(),
                "cancel before copying never calls the signer or leaves a workspace");
        }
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
        string marker=Directory.GetFiles(dir,"*.oc-task-*").Single();
        var record=File.ReadAllBytes(marker);
        void WriteFixture(ReadOnlySpan<byte> bytes)
        {
            using var f=new FileStream(marker,FileMode.Open,FileAccess.Write,FileShare.None);
            f.SetLength(0);f.Write(bytes);f.Flush(true);
        }
        int frameLength=record.Length/2;
        WriteFixture(record.AsSpan(0,frameLength+3));
        test(db.LatestTarget(LibraryDatabase.Inspect(dir).Job!).Id==pending.Id&&signedDigest.SequenceEqual(Hash()),
            "a truncated task tail preserves authenticated resume and original signature");
        byte[] damaged=(byte[])record.Clone();
        damaged[30]^=1;WriteFixture(damaged);
        test(db.LatestTarget(LibraryDatabase.Inspect(dir).Job!).Id==pending.Id,
            "a damaged leading task record can be read from the intact trailing frame");
        bool denied=false;
        using(var wrong=LibraryProtection.Basic())
        {
            try{db.CancelChange(pending,wrong);}catch(UnauthorizedAccessException){denied=true;}
        }
        test(denied&&File.Exists(marker)&&signedDigest.SequenceEqual(Hash()),"resilient task metadata never replaces cancellation credentials");
        damaged[frameLength+30]^=1;WriteFixture(damaged);
        bool refused=false;
        try{LibraryDatabase.Inspect(dir);}catch(InvalidDataException){refused=true;}
        test(refused&&File.Exists(marker)&&signedDigest.SequenceEqual(Hash()),"inconsistent task records fail closed without changing the source");
        WriteFixture(record.AsSpan(0,frameLength));
        using(var reopened=Open())
        {
            var latest=reopened.LatestTarget(pending);
            using var proof=LibraryProtection.Unlock(latest,password);
            reopened.CancelChange(pending,proof);
        }
        test(LibraryDatabase.Inspect(dir).Job==null&&signedDigest.SequenceEqual(Hash())&&db.VerifySignature(db.Load()),
            "cancel after reopen preserves both original bytes and signature");
        var previous=db.Load();
        db.BeginChange(previous,access);
        WriteFixture(PreviousTask(db,previous.Revision,access.Header));
        using(var old=Open())
        {
            var legacy=LibraryDatabase.Inspect(dir).Job!;
            using var proof=LibraryProtection.Unlock(old.LatestTarget(legacy),password);
            old.CancelChange(legacy,proof);
        }
        test(!File.Exists(marker)&&signedDigest.SequenceEqual(Hash())&&db.VerifySignature(db.Load()),
            "an in-flight 3.1.2 task authenticates and rolls back on the current version");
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
    // Recreate the single-frame task left on disk by earlier releases.
    static byte[] PreviousTask(LibraryDatabase source,long revision,LockHeader target)
    {
        var encoded=target.Encode();
        var bytes=new byte[84+encoded.Length+16];
        "OC-STUDIO-01"u8.CopyTo(bytes);
        SHA256.HashData(source.Access.Header.Encode(),bytes.AsSpan(12,32));
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(44,8),revision);
        RandomNumberGenerator.Fill(bytes.AsSpan(52,32));
        encoded.CopyTo(bytes,84);
        using var cipher=source.Access.Cipher(bytes.AsSpan(52,32),true,source.Access.Segment);
        cipher.Encrypt(new byte[12],ReadOnlySpan<byte>.Empty,Span<byte>.Empty,bytes.AsSpan(bytes.Length-16),bytes.AsSpan(0,bytes.Length-16));
        return bytes;
    }
    static bool ContainsSequenceForSeal(this Span<byte> bytes,byte[] key)=>bytes.IndexOf(key)>=0;
}
