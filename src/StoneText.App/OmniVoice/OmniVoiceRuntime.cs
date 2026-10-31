using System.Text;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Persistence;

namespace StoneText.App.OmniVoice;

/// <summary>
/// The staged OmniVoice runtime facts the worker manifest carries: the revision of the
/// provider's own manifest section and the model snapshot the worker loads. This is the only
/// code that reads that section, so a section a build stages differently cannot be interpreted
/// two ways. A missing file or section reports "unpublished" and no model revision, and
/// availability then names the absent runtime instead of guessing one.
/// </summary>
internal sealed record OmniVoiceRuntime(string RuntimeRevision, string? ModelRevision)
{
    public const string UnpublishedRevision = "unpublished";

    public static OmniVoiceRuntime Read(string appDirectory)
    {
        ArgumentNullException.ThrowIfNull(appDirectory);
        string manifest = Path.Combine(appDirectory, WorkerAssets.ManifestFileName);
        if (!File.Exists(manifest))
            return Unpublished;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            if (!document.RootElement.TryGetProperty("omnivoice", out JsonElement section)
                || section.ValueKind != JsonValueKind.Object)
            {
                return Unpublished;
            }
            // The section's own bytes name the runtime, so a changed staging changes the revision
            // a conversion freezes even when the model revision happens to stay the same.
            string revision = "sha256:" + AtomicFile.Sha256Hex(Encoding.UTF8.GetBytes(section.GetRawText()));
            string? modelRevision = section.TryGetProperty("modelRevision", out JsonElement model)
                && model.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(model.GetString())
                    ? model.GetString()
                    : null;
            return new OmniVoiceRuntime(revision, modelRevision);
        }
        catch (JsonException)
        {
            // A manifest no parser can read stages no runtime this provider may claim; the
            // unavailable reason then names the unpublished model revision.
            return Unpublished;
        }
    }

    public static OmniVoiceRuntime Unpublished { get; } = new(UnpublishedRevision, null);
}
