using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

// Append-only receipts sit beside an occasional full checkpoint. No staged assets
// enter this file. Begin records must reach disk before the redirect writer runs.
internal sealed partial class ExpressStore
{
    private readonly object journalGate = new();
    private string? checkpointJournalId;
    private void Remember(ExpressQueue queue) => checkpointJournalId = queue.JournalId;
    private string JournalPath => Path.Combine(config,sessionOnly||recoveryLedger?"express-edit-recovery.jsonl":"express-queue.journal.jsonl");
    private readonly HashSet<string> recoveryMods=[];
    private readonly HashSet<string> recoveryItems=[];
    private readonly HashSet<string> recoveryBegins=[];
    private static readonly JsonSerializerOptions JournalOptions = new(JsonData.Options)
        { WriteIndented = false, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    internal sealed record WorkedReceipt(string JournalId, string Item, string? Fingerprint);
    private sealed record Edit(string[] Path, bool Remove, JsonNode? Value);
    private sealed class Receipt
    {
        public string JournalId { get; set; } = "";
        public long Sequence { get; set; }
        public string Kind { get; set; } = "";
        public string Item { get; set; } = "";
        public string? Fingerprint { get; set; }
        public ExpressItem? State { get; set; }
        public List<Edit>? Edits { get; set; }
        public string[]? Hashes { get; set; }
        public AnimationCase? Animation { get; set; }
        public AnimationReport? Report { get; set; }
        public List<AttemptReport>? Attempts { get; set; }
        public string? Focus { get; set; }
        public ExpressMod? Mod { get; set; }
        public string? ModKey { get; set; }
    }

    // Only the mod being edited is cloned. Other mods remain read-only throughout
    // an item command; queue-level operations deliberately take a full snapshot.
    internal static ExpressQueue Fork(ExpressQueue queue, string? item = null)
    {
        if (item is null) return Copy(queue);
        var owner = Find(queue, item).Mod;
        return new() { Version = queue.Version, JournalId = queue.JournalId, JournalSequence = queue.JournalSequence,
            PreviousJournalId = queue.PreviousJournalId,
            Root = queue.Root, IncludeExisting = queue.IncludeExisting, Folders = [.. queue.Folders],
            PmpModCount = queue.PmpModCount, Focus = queue.Focus,
            Mods = queue.Mods.Select(mod => ReferenceEquals(mod, owner) ? Copy(mod) : mod).ToList() };
    }

    internal static WorkedReceipt MarkWorked(ExpressQueue queue, string id)
    {
        var (mod, item) = Find(queue, id);
        if (item.Result != ExpressResult.Applied) throw new IOException("This Express test is no longer awaiting a result.");
        var animation = Animation(mod, item).Animation;
        var result = new WorkedReceipt(queue.JournalId, id, animation.PapContentFingerprint);
        lock (animation) animation.Feedback = AnimationFeedback.Worked;
        item.Result = ExpressResult.Worked;
        item.Changes.Clear();
        item.Error = null;
        queue.Advance();
        return result;
    }

    internal void AppendWorked(ExpressQueue queue, WorkedReceipt result)
    {
        if (result.JournalId != queue.JournalId) throw new IOException("The Express session changed before its result was saved.");
        Append(queue, new() { Kind = "Worked", Item = result.Item, Fingerprint = result.Fingerprint });
    }

    internal void SaveItem(ExpressQueue queue, string id)
    {
        if(sessionOnly&&!recoveryItems.Contains(id)){sessionSnapshot=queue;return;}
        var (mod, item) = Find(queue, id);
        var animation = Animation(mod, item).Animation;
        Append(queue, new() { Kind = "State", Item = id, State = Copy(item), Animation = Copy(animation),
            Report = Copy(mod.Review.History.Single(h => h.OptionId == item.Option).Animations.Single(a => a.AnimationId == item.Animation)),
            Attempts = Copy(mod.Review.History.Single(h => h.OptionId == item.Option).Attempts),
            Focus = queue.Focus });
    }

    private void BeginChange(ExpressQueue queue)
    {
        if(sessionOnly)RegisterRecoveryEdit(queue);
        // Tests and migrated sessions can reach their first commit without an
        // initial checkpoint. This checkpoint itself contains the pending change.
        if (!Exists) { Save(queue); return; }
        var pending = queue.Transaction ?? throw new IOException("Missing Express transaction.");
        var (mod, item) = Find(queue, pending.Item);
        var edits = new List<Edit>();
        var after = JsonSerializer.SerializeToNode(mod.Review, JournalOptions)!;
        var saved = JsonSerializer.SerializeToNode(pending.Before, JournalOptions)!;
        Difference(saved, after, [], edits);
        Append(queue, new() { Kind = "Begin", Item = item.Id, State = Copy(item), Edits = edits, Focus = queue.Focus });
        if(sessionOnly)recoveryBegins.Add(item.Id);
    }

    private void CompleteChange(ExpressQueue queue, string id)
    {
        var (mod, item) = Find(queue, id);
        Append(queue, new() { Kind = "End", Item = id, State = Copy(item),
            Hashes = mod.Review.Session.Documents.Select(d => d.DiskHash).ToArray(), Focus = queue.Focus });
        if(sessionOnly)recoveryBegins.Remove(id);
    }

    private void Append(ExpressQueue queue, Receipt receipt)
    {
        lock (journalGate)
        {
            receipt.JournalId = queue.JournalId;
            receipt.Sequence = checked(queue.JournalSequence + 1);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(receipt, JournalOptions) + "\n");
            if(sessionOnly)
            {
                if(recoveryNeedsRepair)throw new UserNoticeException("Express recovery storage needs checking. Restore free disk space, then reload LalaLabs.");
                var previous=queue.JournalSequence;
                using var output=new FileStream(JournalPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read);
                var start=output.Length;
                try
                {
                    output.Position=start;output.Write(bytes);BeforeRecoveryFlush?.Invoke();output.Flush(true);
                }
                catch(Exception failure)
                {
                    try{output.SetLength(start);output.Flush(true);}
                    catch(Exception rollback){recoveryNeedsRepair=true;throw new ExpressCheckpointException(new AggregateException(failure,rollback));}
                    queue.JournalSequence=previous;
                    throw;
                }
                queue.JournalSequence=receipt.Sequence;sessionSnapshot=queue;
                return;
            }
            // A later full checkpoint includes the live result even if Flush
            // fails after the complete line reached disk. Reserve its sequence
            // so that recovery will not apply that result a second time.
            queue.JournalSequence = receipt.Sequence;
            using var stream = new FileStream(JournalPath, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(bytes);
            stream.Flush(true);
        }
    }

    private static void Difference(JsonNode? before, JsonNode? after, string[] path, List<Edit> edits)
    {
        if (before is JsonObject a && after is JsonObject b)
        {
            foreach (var key in a.Select(p => p.Key).Union(b.Select(p => p.Key)))
            {
                if (!b.ContainsKey(key)) edits.Add(new([.. path, key], true, null));
                else if (!a.ContainsKey(key)) edits.Add(new([.. path, key], false, b[key]?.DeepClone()));
                else Difference(a[key], b[key], [.. path, key], edits);
            }
        }
        else if (before is JsonArray aa && after is JsonArray bb && aa.Count == bb.Count)
        {
            for (var i = 0; i < aa.Count; i++) Difference(aa[i], bb[i], [.. path, i.ToString(System.Globalization.CultureInfo.InvariantCulture)], edits);
        }
        else if (!JsonNode.DeepEquals(before, after)) edits.Add(new(path, false, after?.DeepClone()));
    }

    private static Review Apply(Review before, List<Edit> edits)
    {
        var node = JsonSerializer.SerializeToNode(before, JournalOptions)!;
        foreach (var edit in edits)
        {
            if (edit.Path.Length == 0) throw new IOException("Invalid Express change path.");
            var parent = node;
            foreach (var part in edit.Path.SkipLast(1))
                parent = (parent is JsonArray array ? array[int.Parse(part)] : parent[part])
                    ?? throw new IOException("Missing Express change path.");
            var key = edit.Path[^1];
            if (parent is JsonArray target) target[int.Parse(key)] = edit.Value?.DeepClone();
            else if (parent is JsonObject obj)
            {
                if (edit.Remove) obj.Remove(key); else obj[key] = edit.Value?.DeepClone();
            }
            else throw new IOException("Invalid Express change target.");
        }
        return node.Deserialize<Review>(JsonData.Options) ?? throw new IOException("Invalid Express review change.");
    }

    private bool ReplayJournal(ExpressQueue queue)
    {
        lock (journalGate)
        {
            if (!File.Exists(JournalPath)) return false;
            var changed = false;
            using var stream = new FileStream(JournalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            // Stream one record at a time; a torn final append is discarded before
            // any future append so it cannot hide later durable records.
            using var line = new MemoryStream();
            long complete = 0;
            int value;
            while ((value = stream.ReadByte()) >= 0)
            {
                if (value != '\n')
                {
                    if (line.Length >= 256L * 1024 * 1024) throw new IOException("An Express journal entry exceeds its size limit.");
                    line.WriteByte((byte)value); continue;
                }
                var entry = JsonSerializer.Deserialize<Receipt>(line.GetBuffer().AsSpan(0, (int)line.Length), JournalOptions)
                    ?? throw new IOException("Invalid Express journal entry.");
                line.SetLength(0);
                complete = stream.Position;
                if (entry.JournalId != queue.JournalId)
                {
                    // A new queue checkpoint may have replaced the old session
                    // just before a crash interrupted deletion of its journal.
                    if (entry.JournalId == queue.PreviousJournalId) { changed = true; continue; }
                    throw new IOException("The Express journal belongs to another session.");
                }
                if (entry.Sequence <= queue.JournalSequence) continue;
                if (entry.Sequence != queue.JournalSequence + 1) throw new IOException("The Express journal is incomplete.");
                Replay(queue, entry);
                changed = true;
                queue.JournalSequence = entry.Sequence;
            }
            if (stream.Length != complete) { stream.SetLength(complete); stream.Flush(true); }
            return changed;
        }
    }

    private static void Replay(ExpressQueue queue, Receipt entry)
    {
        if(entry.Kind=="RegisterMod")
        {
            var registered=entry.Mod??throw new IOException("Missing Express recovery mod.");
            if(queue.Mods.Any(m=>m.Mod.Key==registered.Mod.Key))throw new IOException("Duplicate Express recovery mod.");
            queue.Mods.Add(registered);queue.Invalidate();return;
        }
        if(entry.Kind=="RegisterItem")
        {
            var registered=queue.Mods.Single(m=>m.Mod.Key==entry.ModKey);
            registered.Items.Add(entry.State??throw new IOException("Missing Express recovery item."));
            queue.Invalidate();return;
        }
        var (mod, item) = Find(queue, entry.Item);
        if (entry.Kind == "Worked")
        {
            if (Animation(mod, item).Animation.PapContentFingerprint != entry.Fingerprint)
                throw new IOException("The saved Express result no longer matches its animation.");
            MarkWorked(queue, entry.Item);
            return;
        }
        if (entry.State is not { } state || state.Id != item.Id || state.Option != item.Option || state.Animation != item.Animation)
            throw new IOException("Invalid Express item state.");
        switch (entry.Kind)
        {
            case "Begin":
                if (queue.Transaction is not null) throw new IOException("Overlapping Express changes.");
                queue.Transaction = new() { Item = item.Id, Previous = Copy(item), Before = mod.Review };
                mod.Review = Apply(mod.Review, entry.Edits ?? throw new IOException("Missing Express change."));
                break;
            case "End":
                if (queue.Transaction?.Item != item.Id || entry.Hashes?.Length != mod.Review.Session.Documents.Count)
                    throw new IOException("Missing Express change start.");
                for (var i = 0; i < entry.Hashes.Length; i++) mod.Review.Session.Documents[i].DiskHash = entry.Hashes[i];
                queue.Transaction = null;
                break;
            case "Abort":
                if(queue.Transaction is {} aborted)
                {
                    if(aborted.Item!=item.Id)throw new IOException("Mismatched Express recovery abort.");
                    mod.Review=aborted.Before;
                }
                queue.Transaction=null;
                break;
            case "State":
                if (queue.Transaction is not null || entry.Animation?.Id != item.Animation || entry.Report?.AnimationId != item.Animation)
                    throw new IOException("Invalid Express animation state.");
                var option = Animation(mod, item).Option;
                option.Animations[option.Animations.FindIndex(a => a.Id == item.Animation)] = entry.Animation;
                var history = mod.Review.History.Single(h => h.OptionId == item.Option);
                history.Animations[history.Animations.FindIndex(a => a.AnimationId == item.Animation)] = entry.Report;
                history.Attempts = entry.Attempts ?? throw new IOException("Missing Express retry history.");
                break;
            default: throw new IOException("Unknown Express journal entry.");
        }
        mod.Items[mod.Items.IndexOf(item)] = state;
        queue.Focus = entry.Focus;
        queue.Invalidate();
    }
}
