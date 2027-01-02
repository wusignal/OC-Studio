namespace OCStudio;

sealed partial class StudioWindow
{
    // Session-only, bounded by the current library. There is no hidden index on the card or PC.
    readonly record struct PictureVersion(string File,long Size,long Time,string? Digest)
    {
        public PictureVersion(Media m):this(m.FilePath,m.Size,m.WriteTime,m.Digest){}
    }
    Dictionary<PictureVersion,PicturePrint> printCache=[];
    SimilarPictures? similarities;
    CancellationTokenSource? matching;
    readonly SemaphoreSlim scanSlot=new(1);
    int scanned,scanTotal;
    Action? updateReview;

    Person? scanPerson;
    static bool Comparable(Media file)=>file.IsImage&&file.Area==Area.Art;
    bool IsMarked(Media file)=>person!=null&&file.Owner==person&&similarities?.Marked.Contains(file)==true;
    void ResetMatches(bool forget)
    {
        var last=matching;matching=null;last?.Cancel();
        similarities=null;scanPerson=null;
        if(forget)printCache=[];
    }

    async Task<SimilarPictures> ReadPrints(Core.Archive index,Media[] items,Dictionary<PictureVersion,PicturePrint> previous,
        Action<int> progress,CancellationToken token)
    {
        await scanSlot.WaitAsync(token);
        try
        {
            index.Volume.Check(index.Root);
            var result=new SimilarPictures();
            long next=0;
            foreach(var m in items)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(!previous.TryGetValue(new(m),out var print))
                        print=new PicturePrint(await Decode(m,192,token));
                    result.Prints.Add(m,print);
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    index.Volume.Check(index.Root);
                    Program.Trace("skipped image "+m.NameOnDisk+": "+ex.Message);
                    result.Skipped.Add(m);
                }
                long now=Environment.TickCount64;
                if(now>=next){progress(result.Prints.Count+result.Skipped.Count);next=now+150;}
            }
            token.ThrowIfCancellationRequested();
            progress(items.Length);
            result.Match(token);
            await result.ConfirmCopies(token);
            await FindFineDetails(index,result,token);
            index.Volume.Check(index.Root);
            return result;
        }
        finally{scanSlot.Release();}
    }

    static async Task FindFineDetails(Core.Archive index,SimilarPictures result,CancellationToken token)
    {
        // This small cache lives only during the second pass. Never retain full images.
        var cache=new List<(Media File,Pixels Preview)>();
        async Task<Pixels> Get(Media file)
        {
            int hit=cache.FindIndex(item=>item.File==file);
            if(hit>=0)
            {
                var cached=cache[hit];cache.RemoveAt(hit);cache.Add(cached);
                return cached.Preview;
            }
            var pixels=await Decode(file,768,token);
            if(cache.Count>=6)cache.RemoveAt(0);
            cache.Add((file,pixels));return pixels;
        }
        foreach(var pair in result.Pairs)
        {
            token.ThrowIfCancellationRequested();
            if(pair.SameContent||pair.DifferentMatte||pair.HasLocations||pair.ToneDirection!=0)continue;
            var a=result.Prints[pair.First];var b=result.Prints[pair.Second];
            if(a.Width!=b.Width||a.Height!=b.Height)continue;
            try
            {
                var left=await Get(pair.First);var right=await Get(pair.Second);
                (pair.ToneDirection,pair.Regions)=PicturePrint.FaintShift(left,right,token);
                if(pair.ToneDirection==0)pair.Detail=FineDetail.Find(left,right,token);
            }
            catch(Exception ex) when(ex is not OperationCanceledException and not OutOfMemoryException)
            {
                index.Volume.Check(index.Root);
                Program.Trace("detail preview unavailable "+ex.Message);
            }
        }
    }

    async Task ScanPictures(bool fresh=false)
    {
        if(library==null||closed||matching!=null||person==null)return;
        var owner=scanPerson=person;
        var index=library;
        using var source=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        matching=source;
        var prior=fresh?[]:printCache;
        var queue=DispatcherQueue;
        void Progress(int done)=>queue.TryEnqueue(()=>{
            if(closed||matching!=source)return;
            scanned=done;updateReview?.Invoke();DrawScanStatus();
        });
        try
        {
            var items=owner.Files.Where(Comparable).ToArray();
            scanned=0;scanTotal=items.Length;
            updateReview?.Invoke();DrawScanStatus();
            var result=await Task.Run(()=>ReadPrints(index,items,prior,Progress,source.Token),source.Token);
            if(closed||person!=owner||index!=library||matching!=source||source.IsCancellationRequested)return;
            printCache=result.Prints.ToDictionary(k=>new PictureVersion(k.Key),k=>k.Value);
            var old=similarities;
            similarities=result;
            if(body.Children.FirstOrDefault() is ListViewBase view)
                foreach(var slot in view.Items.OfType<FrameworkElement>())
                    if(cardActions.TryGetValue(slot,out var item)&&item.File is { } file&&
                        ((old?.Marked.Contains(file)==true)!=IsMarked(file)||(old?.Copies.Contains(file)==true)!=result.Copies.Contains(file)))item.Redraw?.Invoke();
            if(viewer!=null&&photoOptions!=null&&slide<previewFiles.Count)
            {
                photoOptions.Flyout=FileMenu(previewFiles[slide],true);
                updatePreviewCaption?.Invoke();
            }
            Program.Trace($"similar read={result.Prints.Count} skipped={result.Skipped.Count} marked={result.Marked.Count} pairs={result.Pairs.Count}");
        }
        catch(OperationCanceledException) when(source.IsCancellationRequested){}
        catch(Exception ex)
        {
            if(!closed&&matching==source)
            {
                if(!Connected()){offline=true;Notice("资料库已断开或更换。请检查位置，按 F5 刷新。",true);}
                else Fail(ex);
            }
        }
        finally
        {
            if(matching==source)
            {
                matching=null;
                if(!closed){DrawScanStatus();updateReview?.Invoke();}
            }
        }
    }
}
