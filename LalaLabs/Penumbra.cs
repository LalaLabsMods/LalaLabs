using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Penumbra(IDalamudPluginInterface plugin, BackgroundWork backgroundWork)
{
    private const int TestKey = 0x4C414C41;
    private const int TestPriority = int.MaxValue;
    private const string PreviewSource = "LalaLabs preview";
    private const string FilePreviewTag = "LalaLabs selected animation preview";
    private readonly PreviewLeaseStore previewLeases = new(plugin.GetPluginConfigDirectory());
    private readonly SemaphoreSlim previewSetupGate = new(1, 1);
    private readonly PlaybackFilePreview filePreview = new(
        (collection, paths) => plugin.GetIpcSubscriber<string, Guid, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryMod.V5")
            .InvokeFunc(FilePreviewTag, collection, paths, "", PlaybackFilePreview.FilePriority),
        collection => plugin.GetIpcSubscriber<string, Guid, int, int>("Penumbra.RemoveTemporaryMod.V5")
            .InvokeFunc(FilePreviewTag, collection, PlaybackFilePreview.FilePriority));
    private sealed record Preview(Guid Collection, string Mod, nint Actor, CancellationToken Token, PreviewLeaseStore.Lease Lease)
    {
        public volatile bool CleanupRequested;
    }
    private volatile Preview? temporary;
    private Action? detachRedraw;
    public bool HasTemporaryTest => temporary is not null;
    public bool IsPreview(CancellationToken token) => temporary is { } active && active.Token == token;
    public nint PreviewActor => temporary?.Actor ?? 0;

    public bool PreviewNeedsCleanup(Func<nint, bool> isPreviewActor) => temporary is { } active
        && (active.CleanupRequested || active.Token.IsCancellationRequested || !isPreviewActor(active.Actor));

    public void RequestCleanup(CancellationToken token)
    {
        if (temporary is { } active && active.Token == token) active.CleanupRequested = true;
    }

    public bool IsCurrent(int playerIndex) => temporary is { } active && CollectionFor(playerIndex) == active.Collection;

    public string Directory() => Path.TrimEndingDirectorySeparator(Path.GetFullPath(
        plugin.GetIpcSubscriber<string>("Penumbra.GetModDirectory").InvokeFunc()));
    internal bool HasDirectoryApi => plugin.GetIpcSubscriber<string>("Penumbra.GetModDirectory").HasFunction;

    public Version? InstalledVersion() => plugin.InstalledPlugins.FirstOrDefault(entry =>
        entry.IsLoaded && entry.InternalName.Equals("Penumbra", StringComparison.OrdinalIgnoreCase))?.Version;

    public bool CheckApi()
    {
        var (breaking, _) = plugin.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5").InvokeFunc();
        return breaking == 5
            && plugin.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList").HasFunction
            && plugin.GetIpcSubscriber<string, string, int>("Penumbra.ReloadMod.V5").HasFunction
            && plugin.GetIpcSubscriber<int, int, object>("Penumbra.RedrawObject.V5").HasAction
            && plugin.GetIpcSubscriber<string, int, string>("Penumbra.ResolveGameObjectPath").HasFunction
            && plugin.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5").HasFunction
            && plugin.GetIpcSubscriber<string, string, IReadOnlyDictionary<string, (string[], int)>?>("Penumbra.GetAvailableModSettings.V5").HasFunction
            && plugin.GetIpcSubscriber<Guid, string, string, bool, bool, int,
                (int, (bool, int, Dictionary<string, List<string>>, bool, bool)?)>("Penumbra.GetCurrentModSettingsWithTemp").HasFunction
            && plugin.GetIpcSubscriber<Guid, string, string,
                (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>), string, int, int>("Penumbra.SetTemporaryModSettings.V5").HasFunction
            && plugin.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.RemoveTemporaryModSettings.V5").HasFunction
            && plugin.GetIpcSubscriber<string, Guid, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryMod.V5").HasFunction
            && plugin.GetIpcSubscriber<string, Guid, int, int>("Penumbra.RemoveTemporaryMod.V5").HasFunction
            && Mods() is not null;
    }

    private Dictionary<string,string> InstalledMods()=>plugin.GetIpcSubscriber<Dictionary<string,string>>("Penumbra.GetModList").InvokeFunc();
    public Dictionary<string, string> Mods()=>InstalledMods().Where(p=>!ExpressionPreviewMod.IsKey(p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
    public string SortingPath(string key)
    {
        var query = plugin.GetIpcSubscriber<string, string, (int, string, bool, bool)>("Penumbra.GetModPath.V5");
        if (!query.HasFunction) throw new UserNoticeException("This Penumbra version cannot provide its sorting folders.");
        var result = query.InvokeFunc(key, "");
        Check(result.Item1, "read mod folders");
        // Penumbra uses '/' for folder boundaries and '\\' inside node names.
        // Normalising this as a disk path turns parts of mod names into fake folders.
        return result.Item2;
    }

    public void OpenMod(ModEntry mod)
    {
        // OpenMainWindow.V5 uses tab 1 (Mods) and the folder key, not a display-name search.
        var open = plugin.GetIpcSubscriber<int, string, string, int>("Penumbra.OpenMainWindow.V5");
        if (!open.HasFunction) throw new UserNoticeException("This Penumbra version cannot open a mod from LalaLabs.");
        Check(open.InvokeFunc(1, mod.Key, ""), "open this mod");
    }

    public void Reload(ModEntry mod) => Check(plugin.GetIpcSubscriber<string, string, int>("Penumbra.ReloadMod.V5")
        .InvokeFunc(mod.Key, ""), "reload the mod");

    internal void CheckModCreationApi()
    {
        if(!plugin.GetIpcSubscriber<string,int>("Penumbra.AddMod.V5").HasFunction)
            throw new UserNoticeException("Update Penumbra to create a new mod from LalaLabs.");
    }
    internal void AddCreatedMod(ModEntry mod)
    {
        CheckModCreationApi();
        if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(mod.Directory)),Directory(),StringComparison.OrdinalIgnoreCase)
            ||!mod.Key.StartsWith("LalaLabs-Created-",StringComparison.Ordinal))
            throw new IOException("The new mod is not in the current Penumbra mods folder.");
        Check(plugin.GetIpcSubscriber<string,int>("Penumbra.AddMod.V5").InvokeFunc(mod.Key),"add the new mod");
    }

    public void Redraw(int index) => plugin.GetIpcSubscriber<int, int, object>("Penumbra.RedrawObject.V5").InvokeAction(index, 0);

    public Task BeginRedraw(nint address, int index)
    {
        StopRedrawWait();
        var redraw = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = plugin.GetIpcSubscriber<nint, int, object>("Penumbra.GameObjectRedrawn");
        void OnRedrawn(nint actor, int slot)
        {
            if (actor == address && slot == index) redraw.TrySetResult();
        }
        events.Subscribe(OnRedrawn);
        detachRedraw = () =>
        {
            try { events.Unsubscribe(OnRedrawn); }
            finally { redraw.TrySetCanceled(); }
        };
        try
        {
            Redraw(index);
            return redraw.Task;
        }
        catch
        {
            StopRedrawWait();
            throw;
        }
    }

    public void StopRedrawWait()
    {
        var detach = detachRedraw;
        detachRedraw = null;
        detach?.Invoke();
    }

    public string Resolve(string gamePath, int playerIndex) => plugin.GetIpcSubscriber<string, int, string>("Penumbra.ResolveGameObjectPath")
        .InvokeFunc(gamePath, playerIndex);

    internal System.Text.Json.Nodes.JsonObject DiagnosticSettings(ModEntry mod, int playerIndex)
    {
        var (code, settings) = plugin.GetIpcSubscriber<Guid, string, string, bool, bool, int,
            (int, (bool, int, Dictionary<string, List<string>>, bool, bool)?)>("Penumbra.GetCurrentModSettingsWithTemp")
            .InvokeFunc(CollectionFor(playerIndex), mod.Key, "", false, false, 0);
        Check(code, "inspect the effective mod settings");
        if (settings is not { } value) return new() { ["Status"] = "No effective settings returned" };
        return new()
        {
            ["Enabled"] = value.Item1, ["Priority"] = value.Item2,
            ["Options"] = System.Text.Json.JsonSerializer.SerializeToNode(value.Item3),
            ["Inherited"] = value.Item4, ["Temporary"] = value.Item5,
        };
    }

    internal Guid EditingCollection=>CollectionFor(0);
    internal (Dictionary<string, IReadOnlyList<string>> Settings, IReadOnlyDictionary<string, (string[] Options, int Kind)> Available,
        Dictionary<string, IReadOnlyList<string>> Effective) ReadTestSettings(ModEntry mod)
    {
        var collection = CollectionFor(0);
        var (code, current) = plugin.GetIpcSubscriber<Guid, string, string, bool, bool, int,
            (int, (bool, int, Dictionary<string, List<string>>, bool, bool)?)>("Penumbra.GetCurrentModSettingsWithTemp")
            .InvokeFunc(collection, mod.Key, "", false, true, TestKey);
        Check(code, "read the mod settings");
        var available = plugin.GetIpcSubscriber<string, string, IReadOnlyDictionary<string, (string[], int)>?>("Penumbra.GetAvailableModSettings.V5")
            .InvokeFunc(mod.Key, "") ?? throw new UserNoticeException("Penumbra's mod settings are unavailable.");
        var original = current?.Item3.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value) ?? new();
        var effective = new Dictionary<string, IReadOnlyList<string>>(original);
        if (temporary is { } active && active.Mod == mod.Key && active.Collection == collection)
        {
            var (effectiveCode, activeSettings) = plugin.GetIpcSubscriber<Guid, string, string, bool, bool, int,
                (int, (bool, int, Dictionary<string, List<string>>, bool, bool)?)>("Penumbra.GetCurrentModSettingsWithTemp")
                .InvokeFunc(active.Collection, mod.Key, "", false, false, TestKey);
            Check(effectiveCode, "read the active test settings");
            if (activeSettings is { } value) effective = value.Item3.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value);
        }
        return (original, available, effective);
    }
    private Guid CollectionFor(int playerIndex)
    {
        var (ok, _, collection) = plugin.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5")
            .InvokeFunc(playerIndex);
        if (!ok || collection.Item1 == Guid.Empty) throw new UserNoticeException("Penumbra could not find your character's collection.");
        return collection.Item1;
    }

    public void PrepareTest(ModEntry mod, ModOptionConditions conditions, TestOption option, nint actor, int playerIndex,
        CancellationToken token, IEnumerable<string> targetPaths, IReadOnlyDictionary<string, string>? exactFiles = null,
        TestOption? connectedOption = null, IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>>? testSettings = null,
        PreviewLeaseStore.Lease? lease = null)
    {
        var previewPaths = exactFiles is null ? null : PlaybackFilePreview.Paths(mod.Directory, exactFiles);
        var collection = CollectionFor(playerIndex);
        if (lease is null || lease.Collection != collection || lease.Mod != mod.Key)
            throw new UserNoticeException("Your preview collection changed before testing. Try again.");
        var (result, current) = plugin.GetIpcSubscriber<Guid, string, string, bool, bool, int,
            (int, (bool, int, Dictionary<string, List<string>>, bool, bool)?)>("Penumbra.GetCurrentModSettingsWithTemp")
            .InvokeFunc(collection, mod.Key, "", false, false, TestKey);
        Check(result, "read the collection's mod settings");
        if (current?.Item5 == true)
            throw new UserNoticeException("This mod already has temporary settings. Clear them in Penumbra or test manually.");
        var settings = current?.Item3.ToDictionary(k => k.Key, v => (IReadOnlyList<string>)v.Value)
            ?? new Dictionary<string, IReadOnlyList<string>>();
        var options = plugin.GetIpcSubscriber<string, string, IReadOnlyDictionary<string, (string[], int)>?>("Penumbra.GetAvailableModSettings.V5")
            .InvokeFunc(mod.Key, "");
        if (options is null) throw new UserNoticeException("Penumbra could not select this option. Test it manually.");
        conditions.ApplyPreview(connectedOption is null || connectedOption.Id == option.Id ? [option] : [connectedOption, option],
            settings, options, targetPaths);
        if (testSettings is not null) conditions.ApplyTestSettings(settings, options, testSettings);
        token.ThrowIfCancellationRequested();
        temporary = new Preview(collection, mod.Key, actor, token, lease);
        if (previewPaths is not null) filePreview.Apply(collection, previewPaths);
        var change = plugin.GetIpcSubscriber<Guid, string, string,
            (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>), string, int, int>("Penumbra.SetTemporaryModSettings.V5")
            .InvokeFunc(collection, mod.Key, "", (false, true, previewPaths is null ? TestPriority : PlaybackFilePreview.SettingsPriority, settings), PreviewSource, TestKey);
        Check(change, "enable the test option");
    }

    public void ClearTest()
    {
        // Attempt both removals even if one IPC fails. Retain the owner on
        // failure so the existing cleanup tick can retry the outstanding work.
        Exception? failure = null;
        try { filePreview.Clear(); } catch (Exception ex) { failure = ex; }
        if (temporary is { } active)
        {
            try
            {
                if(active.Lease.InstalledExpression)DisableExpressionPreview(active.Lease);
                else
                {
                    var status = plugin.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.RemoveTemporaryModSettings.V5")
                        .InvokeFunc(active.Collection, active.Mod, "", TestKey);
                    if (status is not (2 or 3)) Check(status, "clear the temporary test option");
                }
            }
            catch (Exception ex) { failure ??= ex; }
        }
        if (failure is not null) throw failure;
        if (temporary is { } completed) backgroundWork.Start(() => previewLeases.CompleteAsync(completed.Lease));
        temporary = null;
    }

    internal void PrepareExpressionStudio(nint actor,int index,CancellationToken token,PreviewLeaseStore.Lease lease)
    {
        var collection=CollectionFor(index);
        if(collection!=lease.Collection||!lease.InstalledExpression||!ExpressionPreviewMod.IsKey(lease.Mod))
            throw new UserNoticeException("Your preview collection changed. Try again.");
        token.ThrowIfCancellationRequested();
        temporary=new Preview(collection,lease.Mod,actor,token,lease);
        var installed=InstalledMods().ContainsKey(lease.Mod);
        if(installed)Check(plugin.GetIpcSubscriber<string,string,int>("Penumbra.ReloadMod.V5").InvokeFunc(lease.Mod,""),"reload the expression preview mod");
        else
        {
            var add=plugin.GetIpcSubscriber<string,int>("Penumbra.AddMod.V5");
            if(!add.HasFunction)throw new UserNoticeException("Update Penumbra to install an Expression Studio preview mod.");
            Check(add.InvokeFunc(lease.Mod),"add the expression preview mod");
        }
        if(!InstalledMods().ContainsKey(lease.Mod))throw new UserNoticeException("Penumbra could not load the expression preview mod. Try previewing again.");
        Check(plugin.GetIpcSubscriber<Guid,string,string,int,int>("Penumbra.TrySetModPriority.V5")
            .InvokeFunc(collection,lease.Mod,"",TestPriority),"set the expression preview priority");
        Check(plugin.GetIpcSubscriber<Guid,string,string,bool,int>("Penumbra.TrySetMod.V5")
            .InvokeFunc(collection,lease.Mod,"",true),"enable the expression preview mod");
    }

    internal void CheckExpressionStudioApi()
    {
        if(!plugin.GetIpcSubscriber<string,int>("Penumbra.AddMod.V5").HasFunction
            ||!plugin.GetIpcSubscriber<Guid,string,string,int,int>("Penumbra.TrySetModPriority.V5").HasFunction
            ||!plugin.GetIpcSubscriber<Guid,string,string,bool,int>("Penumbra.TrySetMod.V5").HasFunction)
            throw new UserNoticeException("Update Penumbra to use an installed Expression Studio preview mod.");
    }

    private void DisableExpressionPreview(PreviewLeaseStore.Lease lease)
    {
        if(!lease.InstalledExpression||!ExpressionPreviewMod.IsKey(lease.Mod))throw new IOException("Invalid expression preview ownership.");
        var disable=plugin.GetIpcSubscriber<Guid,string,string,bool,int>("Penumbra.TrySetMod.V5");
        if(!disable.HasFunction)throw new UserNoticeException("Penumbra is unavailable to disable the expression preview mod.");
        var code=disable.InvokeFunc(lease.Collection,lease.Mod,"",false);
        if(code is not (2 or 3))Check(code,"disable the expression preview mod");
    }

    public async Task<T> WithPreviewLease<T>(IFramework framework, Func<int> playerIndex, string mod,
        Func<PreviewLeaseStore.Lease, T> apply, CancellationToken token,bool installedExpression=false,Func<Task>? prepare=null)
    {
        await previewSetupGate.WaitAsync(token).ConfigureAwait(false);
        PreviewLeaseStore.Lease? lease = null;
        var succeeded = false;
        try
        {
            await framework.RunOnTick(ClearTest, cancellationToken: token).ConfigureAwait(false);
            await RecoverPreviewLeases(framework, token).ConfigureAwait(false);
            var collection = await framework.RunOnTick(() => CollectionFor(playerIndex()), cancellationToken: token).ConfigureAwait(false);
            lease = await previewLeases.BeginAsync(collection, mod, token,installedExpression).ConfigureAwait(false);
            if(prepare is not null)await prepare().ConfigureAwait(false);
            var result = await framework.RunOnTick(() => { token.ThrowIfCancellationRequested(); return apply(lease); }, cancellationToken: token).ConfigureAwait(false);
            succeeded = true;
            return result;
        }
        finally
        {
            try
            {
                // If IPC installation started, the existing preview cleanup tick
                // owns removal and keeps the durable record until it succeeds.
                if (!succeeded && lease is not null && temporary?.Lease != lease)
                    await previewLeases.CompleteAsync(lease).ConfigureAwait(false);
            }
            finally { previewSetupGate.Release(); }
        }
    }

    public async Task RecoverPersistedPreviewsAsync(IFramework framework, CancellationToken token)
    {
        await previewSetupGate.WaitAsync(token).ConfigureAwait(false);
        try { await RecoverPreviewLeases(framework, token).ConfigureAwait(false); }
        finally { previewSetupGate.Release(); }
    }

    private async Task RecoverPreviewLeases(IFramework framework, CancellationToken token)
    {
        await previewLeases.RecoverAsync(lease => framework.RunOnTick(() =>
            {
                if (temporary is not null) return false;
                if(lease.InstalledExpression){DisableExpressionPreview(lease);return true;}
                Exception? failure = null;
                try
                {
                    var code = plugin.GetIpcSubscriber<string, Guid, int, int>("Penumbra.RemoveTemporaryMod.V5")
                        .InvokeFunc(FilePreviewTag, lease.Collection, PlaybackFilePreview.FilePriority);
                    if (code != 2) Check(code, "recover the animation preview");
                }
                catch (Exception ex) { failure = ex; }
                try
                {
                    var code = plugin.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.RemoveTemporaryModSettings.V5")
                        .InvokeFunc(lease.Collection, lease.Mod, "", TestKey);
                    if (code is not (2 or 3)) Check(code, "recover the temporary test settings");
                }
                catch (Exception ex) { failure ??= ex; }
                if (failure is not null) throw failure;
                return true;
            }, cancellationToken: token)).ConfigureAwait(false);
    }

    private static void Check(int status, string operation)
    {
        if (status is not (0 or 1)) throw new UserNoticeException($"Penumbra could not {operation} (code {status}).");
    }
}
