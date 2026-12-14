using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class SupportDiagnostics
{
    internal static SupportFailure[] PreparationBatch(ModEntry mod, Review review)
    {
        var frozen = ExpressStore.Copy(review);
        return frozen.Rows.Where(row => IsPreparationUnavailable(row.Option, row.Animation))
            .Select(row => new SupportFailure { Mod = mod, Review = frozen, Option = row.Option.Id,
                Animation = row.Animation.Id, Character = PreparationEvidence(row.Animation) }).ToArray();
    }

    internal string SavePreparationBatch(IEnumerable<JsonObject> reports, string modDirectory, CancellationToken token,
        bool anonymise, IEnumerable<string> optionNames)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Reports);
        var path = Path.Combine(Reports, $"LalaLabs-diagnostic-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
        var temporary = path + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                var summary = new StringBuilder("LalaLabs blocked-animation batch diagnostic\n\n");
                var count = 0;
                using (var stream = archive.CreateEntry("report.json", CompressionLevel.Fastest).Open())
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject(); writer.WriteNumber("SchemaVersion", 1);
                    writer.WriteString("EvidenceKind", "PreparationFailureBatch");
                    writer.WriteBoolean("PlaybackTestStarted", false);
                    writer.WriteStartArray("Reports");
                    foreach (var original in reports)
                    {
                        token.ThrowIfCancellationRequested();
                        var report = anonymise ? AnonymiseNames(original, optionNames) : original;
                        // Same path redaction and per-animation name anonymisation
                        // as single exports, including nested character/settings data.
                        var redacted = Redact(report.ToJsonString(JsonData.Options), modDirectory);
                        using var document = JsonDocument.Parse(redacted);
                        document.RootElement.WriteTo(writer);
                        summary.AppendLine($"--- Animation {++count} ---").AppendLine(Redact(Summarize(report), modDirectory));
                        writer.Flush();
                    }
                    if (count == 0) throw new UserNoticeException("This mod has no blocked animations to export.");
                    writer.WriteEndArray(); writer.WriteNumber("AnimationCount", count);
                    writer.WriteBoolean("ModAndOptionNamesRedacted", anonymise); writer.WriteEndObject();
                }
                token.ThrowIfCancellationRequested();
                using var text = new StreamWriter(archive.CreateEntry("summary.txt", CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
                text.Write(summary.ToString());
            }
            token.ThrowIfCancellationRequested(); File.Move(temporary, path); return path;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
