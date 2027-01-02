namespace OCStudio;

sealed partial class StudioWindow
{
    readonly Dictionary<Media,(int Edge,Task<WriteableBitmap> Work)> firstRow=[];

    // Start the first visible row while the UI thread builds the gallery.
    // The actual cards await these very same tasks when they are realized.
    void PrimeArtwork(IReadOnlyList<Media> files,bool rows)
    {
        if(files.Count==0||viewer!=null)return;
        int count=rows?5:Math.Clamp(AdaptiveLayout.Grid(Inner,AdaptiveLayout.Kind.Artwork,
            root.XamlRoot?.RasterizationScale??1,TextScale).Columns*2,2,10);
        int edge=rows?160:448;
        var token=previewToken.Token;
        async Task Observe(Media file,Task<WriteableBitmap> task)
        {
            try{await task;}
            catch(OperationCanceledException){}
            catch(Exception e){Program.Trace("Initial preview "+e.Message);}
            finally{if(firstRow.TryGetValue(file,out var pending)&&pending.Work==task)firstRow.Remove(file);}
        }
        foreach(var file in files.Take(count))
        {
            if(file.IsVideo||file.Ext==".gif"||thumbs.TryGet(file,edge,out _))continue;
            var task=Thumb(file,edge,token);
            firstRow[file]=(edge,task);
            _=Observe(file,task);
        }
    }

    // Wait until scrolling settles. Decode one nearby preview at a time,
    // never queue a whole album ahead of visible cards.
    void WarmRows(ListViewBase view,ScrollViewer scroll,bool rows)
    {
        var token=previewToken.Token;
        bool forward=true;
        double offset=scroll.VerticalOffset;
        CancellationTokenSource? pending=null;
        async Task Schedule()
        {
            pending?.Cancel();
            if(token.IsCancellationRequested||closed||viewer!=null)return;
            using var request=CancellationTokenSource.CreateLinkedTokenSource(token,imageSession.Token);
            pending=request;
            try
            {
                await Task.Delay(165,request.Token);
                var (first,last)=view.ItemsPanelRoot switch{
                    ItemsWrapGrid grid=>(grid.FirstVisibleIndex,grid.LastVisibleIndex),
                    ItemsStackPanel list=>(list.FirstVisibleIndex,list.LastVisibleIndex),
                    _=>(-1,-1)
                };
                if(first<0||last<first)return;
                int count=Math.Clamp((last-first+2)/2,2,6);
                for(int step=1;step<=count;step++)
                {
                    if(closed||busy||viewer!=null||request.IsCancellationRequested||
                        body.Children.FirstOrDefault()!=view||photoSlots.CurrentCount==0)return;
                    int i=forward?last+step:first-step;
                    if(i<0||i>=view.Items.Count)break;
                    if(view.Items[i] is not FrameworkElement card||!cardActions.TryGetValue(card,out var action)||
                        action.File is not {Area:Area.Art} m||m.IsVideo||m.Ext==".gif")continue;
                    int edge=rows?160:448;
                    if(!thumbs.TryGet(m,edge,out _))await Thumb(m,edge,request.Token);
                }
            }
            catch(OperationCanceledException){}
            catch(Exception ex){Program.Trace("Prefetch "+ex.Message);}
            finally{if(pending==request)pending=null;}
        }
        void Changed(object? sender,ScrollViewerViewChangedEventArgs args)
        {
            if(scroll.VerticalOffset!=offset)forward=scroll.VerticalOffset>offset;
            offset=scroll.VerticalOffset;
            if(args.IsIntermediate)pending?.Cancel();else _=Schedule();
        }
        scroll.ViewChanged+=Changed;
        void Unload(object sender,RoutedEventArgs args)
        {
            view.Unloaded-=Unload;scroll.ViewChanged-=Changed;pending?.Cancel();
        }
        view.Unloaded+=Unload;
        _=Schedule();
    }
}
