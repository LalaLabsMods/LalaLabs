namespace LalaLabs;

internal sealed partial class Playback
{
    private readonly AsyncLocal<Func<Task>?> playbackRefresh=new();
    private sealed class PlaybackRefreshScope:IDisposable
    {
        private readonly AsyncLocal<Func<Task>?> slot;private readonly Func<Task>? previous;
        internal PlaybackRefreshScope(AsyncLocal<Func<Task>?> slot,Func<Task> refresh){this.slot=slot;previous=slot.Value;slot.Value=refresh;}
        public void Dispose()=>slot.Value=previous;
    }
    private Task<T> PlaybackTick<T>(Func<T> action,TimeSpan delay=default,CancellationToken cancellationToken=default)
        =>PlaybackReadiness.Run(()=>framework.RunOnTick(action,delay:delay,cancellationToken:cancellationToken),
            ()=>Task.Delay(100,cancellationToken),cancellationToken,refresh:playbackRefresh.Value);
    private async Task PlaybackTick(Action action,TimeSpan delay=default,CancellationToken cancellationToken=default)
        =>_ = await PlaybackTick(()=>{action();return true;},delay,cancellationToken).ConfigureAwait(false);
}
