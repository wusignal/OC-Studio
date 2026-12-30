namespace OCStudio;

sealed partial class StudioWindow
{
    sealed class TransferState:IDisposable
    {
        public readonly CancellationTokenSource Stop=new();
        // The UI requests a stop. Only the single SQLite writer can confirm
        // that it finished its current block and has stopped touching the file.
        sealed class Pause
        {
            public readonly TaskCompletionSource<bool> Reached=new(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource Resume=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Pause? requested;
        public bool PauseRequested=>Volatile.Read(ref requested)!=null;
        public Task<bool> PauseAsync()
        {
            var next=new Pause();
            return (Interlocked.CompareExchange(ref requested,next,null)??next).Reached.Task;
        }
        public void Continue()
        {
            var prior=Interlocked.Exchange(ref requested,null);
            prior?.Reached.TrySetResult(false);
            prior?.Resume.TrySetResult();
        }
        public void WaitForResume()
        {
            var token=Stop.Token;
            token.ThrowIfCancellationRequested();
            while(Volatile.Read(ref requested) is {} gate)
            {
                gate.Reached.TrySetResult(true);
                gate.Resume.Task.Wait(token);
                token.ThrowIfCancellationRequested();
            }
        }
        public bool Leave,Committing;
        public LibraryProtection? Cancelled;
        public void Dispose(){Continue();Stop.Dispose();Cancelled?.Dispose();}
    }
    TransferState? activeTransfer;
    void SuspendTransfer()
    {
        if(dialogOpen||activeTransfer is not { } state||state.Committing)return;
        state.Leave=true;state.Stop.Cancel();state.Continue();
    }

    async Task RunChange(LockHeader initial,LibraryProtection target,bool resuming)
    {
        if(storage==null||activeTransfer!=null){target.Dispose();return;}
        var source=storage;
        using var state=new TransferState();activeTransfer=state;
        bool switching=target.Protected;
        string taskTitle=switching?"正在加密资料库":"正在移除保护";
        var heading=Txt(taskTitle,25,Text,true);
        var detail=Txt(resuming?"正在恢复进度…":"",14,Sub);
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
        async Task<bool> Hold()
        {
            pause.IsEnabled=cancel.IsEnabled=false;
            var reached=state.PauseAsync();
            if(!reached.IsCompleted&&await Task.WhenAny(reached,Task.Delay(150))!=reached&&
                !finished&&!closed&&activeTransfer==state)heading.Text="正在暂停…";
            if(!await reached||finished||closed||activeTransfer!=state||token.IsCancellationRequested)return false;
            paused=true;
            pause.Content="继续";heading.Text="任务已暂停";detail.Text="";
            bar.ShowPaused=true;Appear(heading,0,4,165);
#if STUDIO_PROBE
            _=CheckLayout("paused",340);
#endif
            return true;
        }
        void Resume()
        {
            paused=false;
            state.Continue();
            pause.Content="暂停";heading.Text=taskTitle;detail.Text=last;
            bar.ShowPaused=false;Appear(heading,0,4,165);
        }
        pause.Click+=async (_,_)=>{
            if(finished||state.Committing||activeTransfer!=state||!pause.IsEnabled)return;
            if(paused)Resume();
            else if(await Hold())pause.IsEnabled=cancel.IsEnabled=true;
        };
        cancel.Click+=async (_,_)=>{
            if(dialogOpen||finished||state.Committing||activeTransfer!=state||!cancel.IsEnabled)return;
            bool wasPaused=paused;
            if(!wasPaused&&!await Hold())return;
            cancel.IsEnabled=pause.IsEnabled=false;
            try
            {
                var required=switching?initial:source.Access.Header;
                var proof=await Credential(required.Mode,"验证后取消任务","验证并取消",header:required);
                if(proof==null)return;
                if(finished||state!=activeTransfer){proof.Access.Dispose();return;}
                state.Cancelled=proof.Access;
                detail.Text="正在撤回本次操作…";
                state.Stop.Cancel();state.Continue();
            }
            catch(Exception ex){detail.Text=SafeMessage(ex);}
            finally
            {
                if(state==activeTransfer&&!finished&&state.Cancelled==null)
                {
                    if(!wasPaused)Resume();
                    pause.IsEnabled=cancel.IsEnabled=true;
                }
            }
        };
        void Update(ProtectionStep step)
        {
            token.ThrowIfCancellationRequested();
            if(step.Finalizing)
            {
                // Serialize the commit decision with Pause and Cancel on the UI thread.
                // There is no window in which a cancellation prompt can outlive a commit.
                while(true)
                {
                    state.WaitForResume();
                    var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    if(!queue.TryEnqueue(()=>{
                        if(closed||token.IsCancellationRequested||activeTransfer!=state){ready.TrySetCanceled();return;}
                        if(state.PauseRequested||dialogOpen){ready.TrySetResult(false);return;}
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
                last=step.Text.StartsWith("正在核对已完成")?"正在核对进度…":
                    step.Text.StartsWith("正在校验")||step.Text.Contains("索引")?"正在校验…":"";
                if(!paused)detail.Text=last;
                bar.IsIndeterminate=false;bar.Maximum=Math.Max(1,step.Total);
                bar.Value=step.Done;
                percent.Text=step.Total==0?"":$"{step.Done} / {step.Total}";
            });
            state.WaitForResume();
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
            await Task.Run(()=>source.ProcessChange(initial,target,Update,token,state.WaitForResume));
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
