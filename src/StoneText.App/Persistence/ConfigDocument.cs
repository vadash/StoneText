using System.Text.Json;
using Serilog;
using StoneText.App.Bootstrap;
using StoneText.App.Speech;

namespace StoneText.App.Persistence;

/// <summary>
/// The live, validated configuration record shared by the screens: the value the running app was
/// started with, plus every preference the user changes while it runs. Each mutation builds the
/// next record, writes it through <see cref="ConfigStore.Save"/>, and only then replaces
/// <see cref="Current"/> and raises <see cref="Changed"/>, so a refused write leaves the document
/// and the file exactly as they were. A voice preference is one record per provider and voice id;
/// a record with neither a ban nor a note is removed, because it says nothing. A remembered voice
/// is one record per static role; a new assignment replaces it, and there is no removal action.
/// </summary>
internal sealed class ConfigDocument
{
    private static readonly ILogger Log = Serilog.Log.ForContext<ConfigDocument>();

    public ConfigDocument(AppConfig config, string appDirectory)
    {
        Current = config;
        AppDirectory = appDirectory;
    }

    public AppConfig Current { get; private set; }

    public string AppDirectory { get; }

    public IReadOnlyList<VoicePreference> Voices => Current.Voices;

    public IReadOnlyList<RememberedVoice> RememberedVoices => Current.RememberedVoices;

    /// <summary>The remembered voice for one static role, or null when that role has none.</summary>
    public RememberedVoice? RememberedVoiceFor(string roleKey) =>
        Current.RememberedVoices.FirstOrDefault(candidate =>
            string.Equals(candidate.RoleKey, roleKey, StringComparison.Ordinal));

    public IReadOnlyList<VoicePreference> BannedVoices =>
        Current.Voices.Where(voice => voice.Banned).ToArray();

    /// <summary>The banned catalog voices, identified by provider and voice id, so automatic
    /// casting can exclude them without reading a display name.</summary>
    public IReadOnlySet<VoiceReference> BannedReferences => Current.Voices
        .Where(voice => voice.Banned)
        .Select(voice => new VoiceReference(voice.Provider, voice.VoiceId))
        .ToHashSet();

    /// <summary>Raised after a successful save has updated <see cref="Current"/>.</summary>
    public event Action? Changed;

    public bool IsBanned(VoiceReference voice) => Preference(voice)?.Banned ?? false;

    public string? NoteFor(VoiceReference voice) => Preference(voice)?.Note;

    public void Save(AppConfig config)
    {
        string path = ConfigStore.PathFor(AppDirectory);
        try
        {
            ConfigStore.Save(config, AppDirectory);
        }
        catch (BootstrapFailedException failure)
        {
            Log.Error(failure, "Configuration write failed for {Path}: {Message}", path, failure.Message);
            throw;
        }

        string[] changedFields = ChangedFields(Current, config);
        if (changedFields.Length == 0)
            Log.Debug("Configuration unchanged at {Path}.", path);
        else
            Log.Information("Configuration written to {Path}; changed {Fields}.", path, string.Join(", ", changedFields));

        bool changed = Current != config;
        Current = config;
        if (changed)
            Changed?.Invoke();
    }

    /// <summary>
    /// The top-level JSON property names whose serialized value differs between the two records.
    /// The written document is the source of truth, so a list rebuilt with the same entries is
    /// not reported as a change.
    /// </summary>
    private static string[] ChangedFields(AppConfig before, AppConfig after)
    {
        using JsonDocument previous = JsonDocument.Parse(ConfigStore.Serialize(before));
        using JsonDocument next = JsonDocument.Parse(ConfigStore.Serialize(after));
        var changed = new List<string>();
        foreach (JsonProperty property in next.RootElement.EnumerateObject())
        {
            if (!previous.RootElement.TryGetProperty(property.Name, out JsonElement value)
                || !JsonElement.DeepEquals(value, property.Value))
            {
                changed.Add(property.Name);
            }
        }
        foreach (JsonProperty property in previous.RootElement.EnumerateObject())
        {
            if (!next.RootElement.TryGetProperty(property.Name, out _))
                changed.Add(property.Name);
        }
        return [.. changed];
    }

    public void SetBanned(VoiceReference voice, bool banned) =>
        Upsert(voice, banned, NoteFor(voice));

    public void SetNote(VoiceReference voice, string? note) =>
        Upsert(voice, IsBanned(voice), string.IsNullOrWhiteSpace(note) ? null : note);

    /// <summary>Replaces one static role's remembered voice and writes the configuration.</summary>
    public void SetRememberedVoice(string roleKey, VoiceReference voice)
    {
        var voices = new List<RememberedVoice>(Current.RememberedVoices);
        int index = voices.FindIndex(candidate =>
            string.Equals(candidate.RoleKey, roleKey, StringComparison.Ordinal));
        var remembered = new RememberedVoice(roleKey, voice.Provider, voice.VoiceId);
        if (index >= 0)
            voices[index] = remembered;
        else
            voices.Add(remembered);
        Save(Current with { RememberedVoices = voices });
    }

    private VoicePreference? Preference(VoiceReference voice) =>
        Current.Voices.FirstOrDefault(candidate =>
            string.Equals(candidate.Provider, voice.Provider, StringComparison.Ordinal)
            && string.Equals(candidate.VoiceId, voice.VoiceId, StringComparison.Ordinal));

    private void Upsert(VoiceReference voice, bool banned, string? note)
    {
        var voices = new List<VoicePreference>(Current.Voices);
        int index = voices.FindIndex(candidate =>
            string.Equals(candidate.Provider, voice.Provider, StringComparison.Ordinal)
            && string.Equals(candidate.VoiceId, voice.VoiceId, StringComparison.Ordinal));
        if (index >= 0)
        {
            if (banned || note is not null)
                voices[index] = new VoicePreference(voice.Provider, voice.VoiceId, banned, note);
            else
                voices.RemoveAt(index);
        }
        else if (banned || note is not null)
        {
            voices.Add(new VoicePreference(voice.Provider, voice.VoiceId, banned, note));
        }

        Save(Current with { Voices = voices });
    }
}
