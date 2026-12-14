namespace LalaLabs;

internal static class BackupOperation
{
    // Disk failures are observed separately by the caller. Only successful
    // file restores require a reload; reconnection uses a negative result.
    internal static async Task<bool> Complete(Task<int> disk,Func<Task> reload)
    {
        int count;
        try{count=await disk.ConfigureAwait(false);}
        catch{return false;}
        if(count<0)return false;
        await reload().ConfigureAwait(false);
        return true;
    }
}
