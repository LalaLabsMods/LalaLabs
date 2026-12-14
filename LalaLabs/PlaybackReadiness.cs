using System.Diagnostics;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class ModelLoadingException() : UserNoticeException("Your character's model is temporarily loading.");
internal sealed class PlaybackResourcesChangedException : Exception;

internal static class PlaybackReadiness
{
    internal const string TimeoutNotice="Your character's model did not settle in time to start the test. Try again once any appearance changes have finished.";
    internal static bool Transient(Exception ex)=>ex is ModelLoadingException
        || ex is AnimationSafetyException {Code:"SkeletonNotReady"};

    // Retry only before an action commits. Cancellation, wrong characters,
    // unsupported models and animation validation failures never become retries.
    internal static async Task<T> Run<T>(Func<Task<T>> attempt,Func<Task> next,CancellationToken token,
        int maximumProbes=100,Func<bool>? expired=null,Func<Task>? refresh=null)
    {
        var began=Stopwatch.GetTimestamp();expired??=()=>Stopwatch.GetElapsedTime(began).TotalSeconds>=10;
        for(var i=0;i<maximumProbes;i++)
        {
            token.ThrowIfCancellationRequested();
            try{return await attempt().ConfigureAwait(false);}
            catch(Exception ex)when(Transient(ex)||ex is PlaybackResourcesChangedException&&refresh is not null)
            {
                if(i+1==maximumProbes||expired())break;
                if(ex is PlaybackResourcesChangedException)await refresh!().ConfigureAwait(false);
                await next().ConfigureAwait(false);
            }
        }
        throw new UserNoticeException(TimeoutNotice);
    }
}

internal static class PlaybackSkeletonCompatibility
{
    internal static bool Compatible(string[] originalNames,int[] originalParents,string[] currentNames,int[] currentParents)
    {
        if(originalNames.Length==0||currentNames.Length==0||originalNames.Length!=originalParents.Length||currentNames.Length!=currentParents.Length)return false;
        var common=Math.Min(originalNames.Length,currentNames.Length);
        return Enumerable.Range(0,common).All(i=>originalNames[i]==currentNames[i]&&originalParents[i]==currentParents[i]);
    }
}
