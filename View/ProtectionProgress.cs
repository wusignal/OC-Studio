namespace OCStudio;

sealed partial class StudioWindow
{
    sealed class TransferState:IDisposable
    {
        public readonly CancellationTokenSource Stop=new();
        public readonly ManualResetEventSlim Run=new(true);
        public bool Leave,Committing;
        public LibraryProtection? Cancelled;
        public void Dispose(){Stop.Dispose();Run.Dispose();Cancelled?.Dispose();}
    }
    TransferState? activeTransfer;
    void SuspendTransfer()
    {
        if(dialogOpen||activeTransfer is not { } state||state.Committing)return;
        state.Leave=true;state.Stop.Cancel();state.Run.Set();
    }

    async Task RunChange(LockHeader initial,LibraryProtection target,bool resuming)
    {
        if(storage==null||activeTransfer!=null){target.Dispose();return;}
        var source=storage;
        using var state=new TransferState();activeTransfer=state;
        bool switching=target.Protected;
        var heading=Txt(switching?"正在加密资料库":"正在移除保护",25,Text,true);
        var detail=Txt(resuming?"正在恢复上次进度…":"正在准备原件…",14,Sub);
        var percent=Txt("",15,Text,true);
        var bar=new ProgressBar{Minimum=0,Maximum=1,IsIndeterminate=true};
        var top=Columns(-1,0);Put(top,detail);Put(top,percent,1);
        var pause=new Button{Content="暂停",MinWidth=95};
        var cancel=new Button{Content="取消任务",MinWidth=95};
        var buttons=Row(10,pause,cancel);buttons.HorizontalAlignment=H.Right;
        var group=Stack(18,heading,top,bar,buttons);
        group.Width=Math.Min(root.ActualWidth-100,464);
        var queue=DispatcherQueue;
        var token=state.Stop.Token;
        string last=detail.Text;
        bool finished=false,paused=false;
        void Hold(bool on)
        {
            paused=on;
            if(on)state.Run.Reset();else state.Run.Set();
            pause.Content=on?"继续":"暂停";
            heading.Text=on?"任务已暂停":switching?"正在加密资料库":"正在移除保护";
            detail.Text=on?"保留已完成的进度":last;
            bar.ShowPaused=on;
            Appear(heading,0,4,165);
#if STUDIO_PROBE
            if(on)_=CheckLayout("paused",340);
#endif
        }
        pause.Click+=(_,_)=>{if(!finished&&!state.Committing&&activeTransfer==state)Hold(!paused);};
        cancel.Click+=async (_,_)=>{
            if(dialogOpen||finished||state.Committing||activeTransfer!=state)return;
            bool wasPaused=paused;
            Hold(true);cancel.IsEnabled=pause.IsEnabled=false;
            try
            {
                var required=switching?initial:source.Access.Header;
                var proof=await Credential(required.Mode,"验证后取消任务","验证并取消",header:required);
                if(proof==null)return;
                if(finished||state!=activeTransfer){proof.Access.Dispose();return;}
                state.Cancelled=proof.Access;
                detail.Text="正在撤回本次操作…";
                state.Stop.Cancel();state.Run.Set();
            }
            catch(Exception ex){detail.Text=SafeMessage(ex);}
            finally
            {
                if(state==activeTransfer&&!finished&&state.Cancelled==null)
                {
                    pause.IsEnabled=cancel.IsEnabled=true;Hold(wasPaused);
                }
            }
        };
        void WaitForResume()
        {
            state.Run.Wait(token);
            token.ThrowIfCancellationRequested();
        }
        void Update(ProtectionStep step)
        {
            token.ThrowIfCancellationRequested();
            if(step.Finalizing)
            {
                // Serialize the commit decision with Pause and Cancel on the UI thread.
                // There is no window in which a cancellation prompt can outlive a commit.
                while(true)
                {
                    WaitForResume();
                    var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    if(!queue.TryEnqueue(()=>{
                        if(closed||token.IsCancellationRequested||activeTransfer!=state){ready.TrySetCanceled();return;}
                        if(paused||dialogOpen){ready.TrySetResult(false);return;}
                        state.Committing=true;
                        pause.IsEnabled=cancel.IsEnabled=false;
                        detail.Text=step.Text;
                        ready.TrySetResult(true);
                    }))throw new OperationCanceledException();
                    if(ready.Task.WaitAsync(token).GetAwaiter().GetResult())return;
                }
            }
            queue.TryEnqueue(()=>{
                if(closed||finished||activeTransfer!=state)return;
                last=step.Text;
                if(!paused)detail.Text=last;
                bar.IsIndeterminate=false;bar.Maximum=Math.Max(1,step.Total);
                bar.Value=step.Done;
                percent.Text=step.Total==0?"":$"{step.Done} / {step.Total}";
            });
            WaitForResume();
        }
        LockScreen(group);
#if STUDIO_PROBE
        _=CheckLayout("working",530);
#endif
        bool complete=false;
        try
        {
            // Let the progress pane finish its first layout before heavy I/O begins.
            await Task.Yield();
            await Task.Run(()=>source.ProcessChange(initial,target,Update,token,WaitForResume));
            complete=true;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception ex)
        {
            finished=true;activeTransfer=null;
            target.Dispose();ForgetSession();LockedPage(SafeMessage(ex),initial);
            return;
        }
        finished=true;activeTransfer=null;
        if(closed){target.Dispose();return;}
        try
        {
            if(complete)
            {
                source.Dispose();storage=null;recovered=switching&&resuming&&recovered;
                if(!target.CanReadAll)
                {
                    target.Dispose();ForgetSession();
                    LockedPage();return;
                }
                storage=TakeSession(target);
                await DisplayLibrary(false);
                Notice(switching?"资料库已加密":"已移除保护");
                return;
            }
            target.Dispose();
            if(state.Cancelled!=null)
            {
                await Task.Run(()=>source.CancelChange(initial,state.Cancelled));
                await DisplayLibrary(false);Notice("任务已取消，原资料库未改动。");
                return;
            }
            if(state.Leave){Close();return;}
            ForgetSession();LockedPage();
        }
        catch(Exception ex){ForgetSession();LockedPage(SafeMessage(ex),complete?null:initial);}
    }
}
