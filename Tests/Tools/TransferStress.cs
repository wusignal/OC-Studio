using System.Diagnostics;
using System.Security.Cryptography;
using OCStudio.Core;

// Optional, isolated throughput and pause check. Takes no paths, hardware
// credentials, or external media. Only the temporary test library is touched.
internal static class TransferStress
{
    public static void Run(Action<bool,string> check)
    {
        var root=Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        SafeIO.CheckAncestors(root);
        if(new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace<3L*1024*1024*1024)
            throw new IOException("The synthetic transfer check needs 3 GiB of temporary space.");
        string name="OCStudio-tests-"+Guid.NewGuid().ToString("N");
        string folder=Path.Join(root,name);
        if(Path.Exists(folder))throw new IOException("A new folder is required.");
        Directory.CreateDirectory(folder);
        Location current=Location.Read(folder);
        try
        {
            var file=LibraryDatabase.PathAt(folder);
            LibraryDatabase.CreateIfMissing(folder);
            LibraryDatabase Open(string pw="")=>new(file,LibraryProtection.Unlock(LibraryDatabase.Inspect(folder).Header,pw));
            using var original=Open();
            var snapshot=original.Load();
            const int unit=1024*1024;
            long total=0;
            Dictionary<string,string> checksums=[];
            snapshot.Write(w=>{
                var data=new byte[50*unit+256];
                var rng=new Random(4701);
                for(int i=0;i<192;i++)
                {
                    int length=(i<168?unit/2:i<184?18*unit:50*unit)+i;
                    rng.NextBytes(data.AsSpan(0,length));
                    string key=Rules.Rights+"/样本/"+i+".bin";
                    checksums.Add(key,Convert.ToHexString(SHA256.HashData(data.AsSpan(0,length))));
                    using var input=new MemoryStream(data,0,length,false);
                    w.Add(key,input);
                    total+=length;
                }
                CryptographicOperations.ZeroMemory(data);
            });
            Console.WriteLine($"Synthetic originals: {checksums.Count} / {total} bytes");
            void CheckData(LibraryDatabase store,string operation)
            {
                store.Verify();
                var saved=store.Load();
                check(saved.Index.Files.Count==checksums.Count&&saved.Index.Files.All(pair=>checksums[pair.Key]==pair.Value.Sha256),
                    operation+" all original sizes and digests verified");
                check(Directory.EnumerateFileSystemEntries(folder).Count()==1&&File.Exists(file),
                    operation+" left only the final database");
            }
            using var kit=new RecoveryKit();
            string password=Guid.NewGuid().ToString("N");
            using var target=LibraryProtection.Create(LockMode.Password,password,kit.Envelope);
            using var pauseReached=new ManualResetEventSlim(false);
            using var resume=new ManualResetEventSlim(false);
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            original.BeginChange(snapshot,target);
            int polls=0;
            TimeSpan paused=TimeSpan.Zero;
            var timer=Stopwatch.StartNew();
            var task=Task.Run(()=>original.ProcessChange(target.Header,target,_=>{},deadline.Token,()=>{
                if(++polls!=380)return;
                var watch=Stopwatch.StartNew();
                pauseReached.Set();
                resume.Wait(deadline.Token);
                paused=watch.Elapsed;
            }));
            try
            {
                int completed=WaitHandle.WaitAny([pauseReached.WaitHandle,((IAsyncResult)task).AsyncWaitHandle],TimeSpan.FromSeconds(90));
                check(completed==0,"transfer reached a cooperative pause during a large asset");
                var part=Directory.EnumerateFiles(folder,"*.part",SearchOption.AllDirectories).Single();
                var attrs=FileAttributes.Hidden|FileAttributes.System;
                check((File.GetAttributes(part)&attrs)==attrs&&(File.GetAttributes(Path.GetDirectoryName(part)!)&attrs)==attrs,
                    "temporary database and transfer directory have hidden and system attributes");
                static (long,DateTime) State(string p)=>(new FileInfo(p).Length,File.GetLastWriteTimeUtc(p));
                var state=State(part);
                bool stable=true;
                for(int sample=0;sample<6;sample++){Thread.Sleep(100);stable&=State(part)==state;}
                check(stable&&!task.IsCompleted&&original.Load(true).Index.Files.Count==checksums.Count,
                    "six pause samples retain the work position and readable original");
            }
            finally{resume.Set();task.GetAwaiter().GetResult();}
            double seconds=(timer.Elapsed-paused).TotalSeconds;
            Console.WriteLine($"Protect and verify {seconds:F2}s ({total/unit/seconds:F1} MiB/s), paused {paused.TotalSeconds:F2}s");
            using var protectedStore=Open(password);
            CheckData(protectedStore,"protection");
            using var plain=LibraryProtection.Basic();
            protectedStore.BeginChange(protectedStore.Load(),plain);
            timer.Restart();
            protectedStore.ProcessChange(plain.Header,plain,_=>{},deadline.Token);
            seconds=timer.Elapsed.TotalSeconds;
            Console.WriteLine($"Remove and verify {seconds:F2}s ({total/unit/seconds:F1} MiB/s)");
            using var restored=Open();
            CheckData(restored,"removal");
            check(!restored.Access.Protected&&LibraryDatabase.Inspect(folder).Job==null,
                "final library reopens with no pending task");
        }
        finally
        {
            current.Check(folder);
            if(Path.GetDirectoryName(Path.GetFullPath(folder))==root&&Path.GetFileName(folder)==name)
                Directory.Delete(folder,true);
        }
        check(!Path.Exists(folder),"temporary load fixture cleaned up");
    }
}
