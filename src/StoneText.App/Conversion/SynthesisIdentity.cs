using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// One participating provider's frozen synthesis identity: the provider id, the chunk limit it
/// reported, the native format it writes, the device mode and the catalog package revision and
/// worker runtime revision the audio was made with, how many requests that provider runs at once,
/// and the dispatch group it belongs to. The device mode and the runtime revision together name
/// the provider's runtime variant, so a book whose sections were captured on different variants
/// never compares equal. A book may use several providers, so the identity holds one of these per
/// provider that will actually synthesize, never one book-wide profile. The usable concurrency
/// and the dispatch group are scheduling only, so they never take part in the audio identity
/// comparison. The pronunciation lexicon hash is empty when no lexicon is active, so a snapshot
/// written before the field existed compares equal to a run with no lexicon.
/// </summary>
internal sealed record SynthesisProviderIdentity(
    string ProviderId,
    int ChunkLimitCharacters,
    TtsAudioFormat NativeFormat,
    string? Device,
    string PackageRevision,
    string RuntimeRevision,
    int UsableConcurrency,
    SynthesisGroup Group);

/// <summary>
/// The synthesis identity frozen with the checkpoint: one section per participating provider. A
/// change to any participating section mid-conversion means the run would mix audio the checkpoint
/// does not describe, so the run stops with a mismatch instead of committing it. A provider that
/// synthesizes no chunk of this book has no section and so never decides anything about it.
/// </summary>
internal sealed record SynthesisIdentity(
    IReadOnlyList<SynthesisProviderIdentity> Providers,
    string PronunciationLexiconSha256 = "")
{
    public const string UnpublishedRevision = "unpublished";

    /// <summary>
    /// Captures the identity the run must hold for the given participating providers, in provider
    /// id order so the frozen snapshot is deterministic. The package revision of each section is
    /// that provider's own catalog revision, reading "unpublished" when the catalog holds none. The
    /// device mode and runtime revision of each section are the ones that provider reports, so they
    /// name its runtime variant, and an absent runtime contributes "unpublished" through the
    /// description rather than a guessed value. Each section keeps the width its own provider
    /// reports, so one provider's ceiling never narrows another provider's batch, and the group it
    /// dispatches in. A participating provider the registry does not hold stops the capture,
    /// because its section could only be invented.
    /// </summary>
    public static SynthesisIdentity Capture(
        IReadOnlyDictionary<string, string> providerRevisions,
        TtsProviderRegistry providers,
        IReadOnlyCollection<string> participatingProviderIds,
        string pronunciationLexiconSha256 = "")
    {
        var sections = new List<SynthesisProviderIdentity>(participatingProviderIds.Count);
        foreach (string providerId in participatingProviderIds.Order(StringComparer.Ordinal))
        {
            TtsProviderDescription description = providers.Description(providerId)
                ?? throw new ConversionFailedException(
                    ConversionStage.Synthesis,
                    $"No provider is wired for the voice provider '{providerId}', "
                    + "so its section of the synthesis identity cannot be captured.");
            sections.Add(new SynthesisProviderIdentity(
                description.ProviderId,
                description.ChunkLimitCharacters,
                description.NativeFormat,
                description.Device,
                RevisionOf(providerRevisions, providerId),
                description.RuntimeRevision,
                description.UsableConcurrency,
                SynthesisGroups.Of(description)));
        }
        return new SynthesisIdentity(sections, pronunciationLexiconSha256);
    }

    /// <summary>
    /// The largest request width among each group's participating providers, so a group with no
    /// provider reports zero and the total is the number of requests the run may have in flight.
    /// </summary>
    public SynthesisGroupWidths GroupWidths => new(
        WidthOf(SynthesisGroup.Online),
        WidthOf(SynthesisGroup.Cpu),
        WidthOf(SynthesisGroup.Gpu));

    private int WidthOf(SynthesisGroup group) =>
        Providers
            .Where(section => section.Group == group)
            .Select(section => Math.Max(1, section.UsableConcurrency))
            .DefaultIfEmpty(0)
            .Max();

    /// <summary>The participating providers' package revisions, distinct and in section order.</summary>
    public string PackageRevision => Join(Providers.Select(section => section.PackageRevision));

    /// <summary>The participating providers' runtime revisions, distinct and in section order.</summary>
    public string RuntimeRevision => Join(Providers.Select(section => section.RuntimeRevision));

    /// <summary>One participating provider's section, or null when that provider is outside this identity.</summary>
    public SynthesisProviderIdentity? TrySection(string providerId) =>
        Providers.FirstOrDefault(section => string.Equals(section.ProviderId, providerId, StringComparison.Ordinal));

    /// <summary>One participating provider's section; a provider outside this identity is a failure.</summary>
    public SynthesisProviderIdentity Section(string providerId) =>
        TrySection(providerId)
        ?? throw new ConversionFailedException(
            ConversionStage.Synthesis,
            $"The synthesis identity has no section for the provider '{providerId}', "
            + "so no chunk of that provider can be committed or reused.");

    /// <summary>
    /// The first audio-affecting field that differs, with both values, or null when every
    /// participating section matches. The receiver is the current identity and the argument is the
    /// frozen one, so the reported values read "was frozen, now current". Usable concurrency and
    /// the dispatch group are scheduling only, so a reopened conversion may change its request
    /// count, the width a provider allows, or the group it dispatches in, without changing the
    /// bytes it commits.
    /// </summary>
    public (string Field, string Expected, string Actual)? AudioDifference(SynthesisIdentity frozen)
    {
        string expectedProviders = Join(frozen.Providers.Select(section => section.ProviderId));
        string actualProviders = Join(Providers.Select(section => section.ProviderId));
        if (!string.Equals(expectedProviders, actualProviders, StringComparison.Ordinal))
            return ("provider_id", expectedProviders, actualProviders);

        string expectedLexicon = frozen.PronunciationLexiconSha256 ?? "";
        string actualLexicon = PronunciationLexiconSha256 ?? "";
        if (!string.Equals(actualLexicon, expectedLexicon, StringComparison.Ordinal))
            return ("pronunciation_lexicon_sha256", expectedLexicon, actualLexicon);

        foreach (SynthesisProviderIdentity expected in frozen.Providers)
        {
            SynthesisProviderIdentity actual = Section(expected.ProviderId);
            if (actual.ChunkLimitCharacters != expected.ChunkLimitCharacters)
            {
                return ("chunk_limit_characters",
                    Invariant(expected.ChunkLimitCharacters), Invariant(actual.ChunkLimitCharacters));
            }
            if (!string.Equals(
                    actual.NativeFormat.Profile, expected.NativeFormat.Profile, StringComparison.Ordinal))
            {
                return ("output_profile", expected.NativeFormat.Profile, actual.NativeFormat.Profile);
            }
            if (!string.Equals(actual.PackageRevision, expected.PackageRevision, StringComparison.Ordinal))
                return ("package_revision", expected.PackageRevision, actual.PackageRevision);
            if (!string.Equals(actual.Device, expected.Device, StringComparison.Ordinal))
                return ("device", expected.Device ?? "", actual.Device ?? "");
            if (!string.Equals(actual.RuntimeRevision, expected.RuntimeRevision, StringComparison.Ordinal))
                return ("runtime_revision", expected.RuntimeRevision, actual.RuntimeRevision);
        }
        return null;
    }

    private static string RevisionOf(IReadOnlyDictionary<string, string> providerRevisions, string providerId) =>
        providerRevisions.TryGetValue(providerId, out string? revision) && revision.Length > 0
            ? revision
            : UnpublishedRevision;

    private static string Join(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string joined = string.Join(
            "+", values.Where(value => value.Length > 0).Where(seen.Add));
        return joined.Length > 0 ? joined : UnpublishedRevision;
    }

    private static string Invariant(int value) =>
        value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
