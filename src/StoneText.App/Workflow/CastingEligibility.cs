using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The choices one automatic casting pass or one picker offer reads: the accent selection, the
/// banned voices, the excluded providers, the cast round, the carried hints, and the reserved
/// voices in force. Catalog, analysis, assignments, and providers stay per-call facts, because
/// they are what the pass reads, not what the user chose. The round and the carried hints matter
/// only to a plan's ranking; the pools depend on the other four inputs alone. The reserved set is
/// the caller's answer to "reserved for what": a plan reserves every static-role voice, while the
/// picker reserves only the fallback rows' voices so a narrator-held voice stays
/// hand-assignable.
/// </summary>
internal sealed record CastingPass(
    AccentSelection Accents,
    IReadOnlySet<VoiceReference> Banned,
    IReadOnlySet<string>? ExcludedProviders,
    int Round,
    IReadOnlyDictionary<string, VoiceReference> CarriedHints,
    IReadOnlySet<VoiceReference> Reserved);

/// <summary>
/// The one place that answers which voices automatic casting may choose: the eligible-voice pool
/// under the accent selection, the casting preference, the multilingual mark, the banned voices,
/// the reserved voices, and the excluded providers in force. Manual assignment is never
/// eligibility: provider availability and another role's current holder never narrow a pool, and
/// a banned, multilingual, or excluded-provider voice stays hand-assignable. Exclusion is
/// volatile because it lives only in the pass input, so a picker that wants those voices listed
/// builds its pass without exclusions, while a plan that excludes a provider never sees its
/// voices. Pools depend on the stream of records the catalog carries, never on how it was read.
/// </summary>
internal static class CastingEligibility
{
    /// <summary>
    /// The eligible pools for the preferences asked about, one pool per preference. A null
    /// catalog answers no pools, because there are no voices to judge. Each preference scans the
    /// catalog once; every caller that asks for the same preference in the same pass shares that
    /// list, and nothing here mutates it.
    /// </summary>
    internal static IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> Pools(
        TtsCatalogResult? catalog,
        IReadOnlyCollection<CastingPreference> preferences,
        CastingPass pass)
    {
        if (catalog is null)
            return new Dictionary<CastingPreference, IReadOnlyList<VoiceReference>>();
        HashSet<string> excludedProviders = ExcludedProviderSet(pass.ExcludedProviders);
        var pools = new Dictionary<CastingPreference, IReadOnlyList<VoiceReference>>();
        foreach (CastingPreference preference in preferences.Distinct())
        {
            pools[preference] = EligibleVoices(
                catalog, preference, pass.Accents, pass.Banned, pass.Reserved, excludedProviders);
        }
        return pools;
    }

    /// <summary>
    /// Whether a catalog voice serves the casting preference. A metadata-unknown gender serves
    /// only an unrestricted role; the module owns this rule so the plan pool and the carry-over
    /// drop reason never restate it.
    /// </summary>
    internal static bool GenderMatches(VoiceGender gender, CastingPreference preference) => preference switch
    {
        CastingPreference.Male => gender == VoiceGender.Male,
        CastingPreference.Female => gender == VoiceGender.Female,
        _ => true,
    };

    /// <summary>
    /// The provider ids automatic casting skips, matched without regard to case because screen
    /// labels and provider ids do not share casing. Null or empty means no provider is skipped,
    /// which is the plan the picker reads.
    /// </summary>
    private static HashSet<string> ExcludedProviderSet(IReadOnlySet<string>? excludedProviders) =>
        excludedProviders is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(excludedProviders, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// One shared eligible pool: the accent selection narrowed by the casting preference, minus
    /// the multilingual, banned, reserved, and excluded-provider voices. A voice a character holds
    /// stays eligible, because a character may repeat an already-used voice once the unused ones
    /// are exhausted.
    /// </summary>
    private static List<VoiceReference> EligibleVoices(
        TtsCatalogResult catalog,
        CastingPreference preference,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        IReadOnlySet<VoiceReference> reserved,
        HashSet<string> excludedProviders)
    {
        return catalog.Records
            .Where(record => accents.Allows(record.Accent))
            .Where(record => GenderMatches(record.Gender, preference))
            .Where(record => !record.Multilingual)
            .Where(record => !banned.Contains(record.Reference))
            .Where(record => !reserved.Contains(record.Reference))
            .Where(record => !excludedProviders.Contains(record.Reference.Provider))
            .Select(record => record.Reference)
            .Distinct()
            .ToList();
    }
}
