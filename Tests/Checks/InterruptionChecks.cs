using System.Diagnostics;
using System.Security.Cryptography;
using OCStudio.Core;

// Each child creates a synthetic library in a fresh subdirectory of this
// run's temp folder, then exits without unwinding a live transaction.
internal static class InterruptionChecks
{
    const int Stopped=73;
    const string FolderPrefix="OCStudio-tests-";
    const string Entry=Rules.Rights+"/样本/原件.bin";
    static byte[] Pattern()
    {
        byte[] bytes=new byte[6*1024*1024+13];
        new Random(742).NextBytes(bytes);
        return bytes;
    }
    static LibraryDatabase Open(string folder,string password="")=>new(LibraryDatabase.PathAt(folder),
        LibraryProtection.Unlock(LibraryDatabase.Inspect(folder).Header,password));

    internal static void Child(string run,string activity)
    {
        if(!Guid.TryParseExact(run,"N",out var id)||activity is not("transfer" or "sign" or "write"))
            throw new ArgumentException("Unknown test.");
        string root=Path.Join(Path.GetTempPath(),FolderPrefix+id.ToString("N"));
        SafeIO.CheckAncestors(root);
        string folder=Path.Join(root,"process-"+activity);
        if(!Directory.Exists(root)||Path.Exists(folder))throw new IOException("Expected a new test directory.");
        Directory.CreateDirectory(folder);
        using var lease=new WindowLease(Location.Read(folder));
        using var exclusive=lease.ReserveChange();
        LibraryDatabase.CreateIfMissing(folder);
        using var db=Open(folder);
        var snapshot=db.Load();
        snapshot.Write(w=>w.Add(Entry,new MemoryStream([7,9,11])));
        if(activity=="write")
        {
            snapshot.Write(w=>{
                w.Add(Entry+".incomplete",new MemoryStream(Pattern()));
                Environment.Exit(Stopped);
            });
        }
        snapshot.Write(w=>w.Add(Entry+".second",new MemoryStream(Pattern())));
        using var signer=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        db.SignDatabase(snapshot,signer.ExportSubjectPublicKeyInfo(),digest=>{
            if(activity=="sign")Environment.Exit(Stopped);
            return signer.SignHash(digest,DSASignatureFormat.Rfc3279DerSequence);
        });
        using var kit=new RecoveryKit();
        using var access=LibraryProtection.Create(LockMode.Password,"fixture-"+run,kit.Envelope);
        db.BeginChange(db.Load(),access);
        bool second=false;
        int calls=0;
        db.ProcessChange(access.Header,access,p=>second=p.Done==1&&p.Total==2,default,()=>{
            if(second&&++calls==3)Environment.Exit(Stopped);
        });
        throw new InvalidOperationException("Failed to reach the requested interruption point.");
    }

    public static void Run(string root,Action<bool,string> check)
    {
        string run=Path.GetFileName(root)[FolderPrefix.Length..];
        foreach(string activity in new[]{"write","sign","transfer"})
        {
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
            if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(InterruptionChecks).Assembly.Location);
            start.ArgumentList.Add("--interrupt-fixture");
            start.ArgumentList.Add(run);
            start.ArgumentList.Add(activity);
            using var child=Process.Start(start)??throw new IOException("Cannot run test worker.");
            if(!child.WaitForExit(60000))
            {
                child.Kill();child.WaitForExit();
                throw new TimeoutException("Test worker did not exit.");
            }
            check(child.ExitCode==Stopped,$"test worker stopped mid-{activity} without disposing its handles");
            string folder=Path.Join(root,"process-"+activity);
            using var lease=new WindowLease(Location.Read(folder));
            using var alone=lease.ReserveChange();
            using var db=Open(folder);
            db.Verify(allowJob:true);
            var snapshot=db.Load(allowJob:true);
            if(activity=="write")
            {
                check(snapshot.Index.Files.Count==1&&snapshot.Index.Files[Entry].Length==3,
                    "reopening after a dropped write rolls back the incomplete BLOB");
            }
            else if(activity=="sign")
            {
                var scratch=db.InterruptedSignatures();
                check(scratch.Length==1&&snapshot.Index.SigningPublicKey==null&&snapshot.Index.Files.Count==2,
                    "interruption during signing leaves the original unsigned and recognizes only its own work");
                db.CleanInterruptedSignatures(scratch);
            }
            else
            {
                var pending=LibraryDatabase.Inspect(folder).Job!;
                string pw="fixture-"+run;
                using var target=LibraryProtection.Unlock(db.LatestTarget(pending),pw);
                bool? checkpoint=null;
                db.ProcessChange(pending,target,p=>checkpoint??=p.Done==1&&p.Total==2,default);
                using var reopened=Open(folder,pw);
                reopened.Verify();
                var saved=reopened.Load();
                check(checkpoint==true&&LibraryDatabase.Inspect(folder).Job==null&&saved.Index.Files.Count==2&&
                    saved.Index.Files[Entry+".second"].Sha256==Convert.ToHexString(SHA256.HashData(Pattern())),
                    "a signed library resumes committed work and restores the interrupted original exactly");
                check(saved.Index.SigningPublicKey!=null&&!reopened.VerifySignature(saved),
                    "the signature is retained as invalid across a process restart and protection change");
            }
            check(Directory.GetFileSystemEntries(folder).Length==1&&File.Exists(LibraryDatabase.PathAt(folder)),
                $"after recovery from {activity} only OC Studio.db remains");
        }
    }
}
