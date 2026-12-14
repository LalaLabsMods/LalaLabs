namespace LalaLabs;

public sealed partial class Plugin
{
    private int quickModRevision;
    private int quickCachedModRevision=-1;
    private Dictionary<string,string>? quickInstalledMods;
    private void InvalidateQuickMods()=>Interlocked.Increment(ref quickModRevision);
    private void QuickModRemoved(string key)=>InvalidateQuickMods();
    private void QuickModMoved(string oldKey,string newKey)=>InvalidateQuickMods();
    private IReadOnlyDictionary<string,string> QuickInstalledMods(string key)
    {
        var revision=Volatile.Read(ref quickModRevision);
        if(quickInstalledMods is null||quickCachedModRevision!=revision||!quickInstalledMods.ContainsKey(key))
        {quickInstalledMods=penumbra.Mods();quickCachedModRevision=revision;}
        return quickInstalledMods;
    }
}
