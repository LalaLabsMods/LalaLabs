using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public sealed class Storage
{
    public string DirectoryPath { get; }
    public string ReportPath => Path.Combine(DirectoryPath, "training-report.json");
    public string MismatchReportPath => Path.Combine(DirectoryPath, "mismatch-report.json");
    public string YasReportPath => Path.Combine(DirectoryPath, "yas-report.json");
    public string RigRepairReportPath => Path.Combine(DirectoryPath, "rig-repair-report.json");
    private string StatePath => Path.Combine(DirectoryPath, "trainer-state.json");
    public Storage(string path)
    {
        DirectoryPath = path;
        Directory.CreateDirectory(path);
        Directory.CreateDirectory(Path.Combine(path, "Working"));
        Directory.CreateDirectory(Path.Combine(path, "Broken"));
    }
    public TrainerState Load()
    {
        if (!File.Exists(StatePath)) return new();
        // Never silently discard a corrupt journal and reuse identifying numbers.
        return JsonSerializer.Deserialize<TrainerState>(File.ReadAllText(StatePath), JsonData.Options)
               ?? throw new InvalidDataException("The trainer state could not be read.");
    }
    public void Save(TrainerState state)
    {
        AtomicText(StatePath, JsonSerializer.Serialize(state, JsonData.Options));
        AtomicText(ReportPath, JsonSerializer.Serialize(new
        {
            SchemaVersion = 7,
            Priority = ModScanner.Priority,
            AutomaticConversionPolicy = "C0101 first, then C0801 and C0301. Prefer clean C0301 over recognised C0801 YAS. Remaining approved sources follow their existing order.",
            GeneratedUtc = DateTimeOffset.UtcNow,
            Mods = state.Reports.Where(r => !state.Excluded.Contains(r.ModId)),
        }, JsonData.Options));
        WriteExperimentReport(state, MismatchReportPath, "HeaderMismatch");
        WriteExperimentReport(state, YasReportPath, "YasUnbind");
        WriteExperimentReport(state, RigRepairReportPath, "RigRepair");
    }
    private static void WriteExperimentReport(TrainerState state, string path, string mode)
    {
        AtomicText(path, JsonSerializer.Serialize(new
        {
            SchemaVersion = 2, Mode = mode, DetectorVersion = mode switch { "YasUnbind" => "YasSignature-v1", "RigRepair" => "ConsistentRig-v1", _ => "BodyProfiles-v1" }, GeneratedUtc = DateTimeOffset.UtcNow,
            Mods = state.MismatchStudies.Where(s => s.Mode == mode && !state.Excluded.Contains(s.ModId)).Select(s => new
            {
                s.ModId, s.RetestOfModId, s.Completion, s.Notes, s.ScannedUtc,
                Tests = s.Tests.Select(t => new
                {
                    t.Id, t.OptionId, t.AnimationId, t.SourceRaces,
                    Finding = new
                    {
                        t.Finding.OriginalHash, t.Finding.DeclaredModel, t.Finding.BindingName, t.Finding.Codec,
                        t.Finding.SuggestedModel, t.Finding.ProfileReference, t.Finding.ComparedTracks, t.Finding.MatchedTracks,
                        t.Finding.YasCandidate, t.Finding.YasSourceProfile, t.Finding.YasMatchedTranslations, t.Finding.UnboundBones,
                        t.Finding.RigRepairCandidate, t.Finding.RepairModel, t.Finding.RepairBinding, t.Finding.RemovedBones,
                        t.Finding.OriginalTrackCount, t.Finding.RepairedTrackCount, t.Finding.RepairMethod,
                    },
                    t.PatchedHash, t.PreparedUtc, t.ReportedUtc, t.Result, t.Notes, t.SharedFileTestIds,
                }),
            }),
        }, JsonData.Options));
    }
    public static void AtomicBytes(string path, byte[] bytes, string? originalHash = null)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            if (originalHash is not null)
            {
                using var original = File.OpenRead(path);
                EnsureModHash(path, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)), originalHash);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static void AtomicText(string path, string text)
    {
        AtomicBytes(path, new UTF8Encoding(false).GetBytes(text));
    }

    public static bool WriteMod(ModSession session)
    {
        var writes = new List<(ModDocument Document, byte[] Original, byte[] Updated, string Hash)>();
        foreach (var doc in session.Documents)
        {
            var original = ModScanner.ReadDocument(doc.Path);
            EnsureModHash(doc.Path, original, doc.DiskHash);
            using var reader = new StreamReader(new MemoryStream(original));
            if (JsonNode.DeepEquals(JsonData.Parse(reader.ReadToEnd()), doc.Root)) continue;
            var updated = Encoding.UTF8.GetBytes(doc.Root.ToJsonString(JsonData.Options));
            if (updated.Length > ModScanner.MaxDocumentBytes)
                throw new IOException($"{Path.GetFileName(doc.Path)} exceeds the mod JSON size limit after conversion.");
            writes.Add((doc, original, updated, ModScanner.Hash(updated)));
        }
        var completed = 0;
        try
        {
            foreach (var write in writes)
            {
                AtomicBytes(write.Document.Path, write.Updated, write.Document.DiskHash);
                completed++;
            }
        }
        catch (Exception failure)
        {
            var errors = new List<Exception>();
            for (var i = completed - 1; i >= 0; i--)
            {
                var write = writes[i];
                try
                {
                    AtomicBytes(write.Document.Path, write.Original, write.Hash);
                }
                catch (Exception rollback) { errors.Add(rollback); }
            }
            if (errors.Count > 0)
                throw new IOException("Some mod changes could not be rolled back. Keep the generated PAPs and use the backup to recover.",
                    new AggregateException(new[] { failure }.Concat(errors)));
            throw;
        }
        foreach (var write in writes) write.Document.DiskHash = write.Hash;
        return writes.Count > 0;
    }

    internal static void EnsureModHash(string path, byte[] bytes, string expected) =>
        EnsureModHash(path, ModScanner.Hash(bytes), expected);

    private static void EnsureModHash(string path, string actual, string expected)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || actual != expected)
            throw new IOException($"{Path.GetFileName(path)} changed outside this conversion. Your edits were left in place.");
    }
}
