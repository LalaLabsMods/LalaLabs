namespace LalaLabs;

// Core-library strings survive plugin load-context replacement without retaining
// an old plugin assembly. Deferred cleanup must not publish an older session.
internal sealed class PluginOwnership(string directory)
{
    private readonly string key="LalaLabs.Instance:"+Path.GetFullPath(directory).ToLowerInvariant();
    private readonly string owner=Guid.NewGuid().ToString("N");
    internal void Claim()=>AppDomain.CurrentDomain.SetData(key,owner);
    internal bool IsCurrent=>Equals(AppDomain.CurrentDomain.GetData(key),owner);
}
