using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// Applies the picked carry-over to the cast a successful analysis just published. The write is
/// direct into the cast, exactly as a recovery restore writes assignments, so no cast round opens
/// and no planner runs. A manual choice names a person, so it survives every rule automatic
/// casting applies; an automatic choice was a plan for the old character list, so it must earn its
/// place again under the rules of the new cast. A voice a static role holds belongs to that role
/// and is never taken by a character. Only character roles are carried, so the source's narrator,
/// fallback, and unknown-speaker rows are never read.
/// </summary>
internal static class CarriedCast
{
    private const string ManualProvenance = "manual";

    private static readonly HashSet<string> StaticRoleKeys = new(StringComparer.Ordinal)
    {
        "narrator",
        "fallback-female",
        "fallback-male",
        "unknown-speaker",
    };

    /// <summary>
    /// Matches the analysis to the source, then writes each matched character's previous voice
    /// into <paramref name="assignments"/> unless the voice is dropped. The dictionary is the cast
    /// after the reset and the remembered static voices, and this method only adds character
    /// assignments to it; accents, notes, the round, static rows, and the catalog stay untouched.
    /// A dropped row keeps the voice it would have carried, so the screen can show what the book
    /// lost, while <see cref="CarriedCastRow.Assignment"/> stays null and no hint is published.
    /// </summary>
    internal static CarriedCastLayer Apply(
        AnalysisResult analysis,
        CarryOverSource source,
        IReadOnlyList<CastRole> roles,
        Dictionary<string, CastAssignment> assignments,
        TtsCatalogResult? catalog,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        TtsProviderRegistry providers)
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(analysis, source);
        var rows = new List<CarriedCastRow>(matches.Count);
        foreach (CarryOverMatch match in matches)
        {
            CastRole? role = roles.FirstOrDefault(candidate =>
                candidate.Kind == CastRoleKind.Character
                && string.Equals(candidate.CharacterId, match.CharacterId, StringComparison.Ordinal));
            if (role is null)
                continue;

            CarriedAssignment? previous = PreviousAssignment(source, match.Previous.CharacterId);
            if (previous is null)
            {
                rows.Add(Row(match, role, voice: null, provenance: null, dropReason: null));
                continue;
            }

            var voice = new VoiceReference(previous.Provider, previous.VoiceId);
            VoiceProvenance provenance = string.Equals(previous.Provenance, ManualProvenance, StringComparison.OrdinalIgnoreCase)
                ? VoiceProvenance.Manual
                : VoiceProvenance.Automatic;
            string? staticHolder = StaticHolderOf(roles, assignments, voice);
            if (staticHolder is not null)
            {
                rows.Add(Row(match, role, voice, provenance, $"Dropped: {staticHolder} already holds this voice."));
                continue;
            }

            if (provenance == VoiceProvenance.Manual)
            {
                assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
                rows.Add(Row(match, role, voice, provenance, dropReason: null));
                continue;
            }

            string? automaticDrop = AutomaticDropReason(role, voice, catalog, accents, banned, providers);
            if (automaticDrop is not null)
            {
                rows.Add(Row(match, role, voice, provenance, automaticDrop));
                continue;
            }

            assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Automatic);
            rows.Add(Row(match, role, voice, provenance, dropReason: null));
        }
        return new CarriedCastLayer(source.FileName, rows, rows.Count);
    }

    /// <summary>
    /// The source row that made a voice choice for the previous character: the assignment whose
    /// role is the previous character id, or failing that the assignment that names the id as its
    /// character. A static role's assignment never answers, because static roles are not carried.
    /// </summary>
    private static CarriedAssignment? PreviousAssignment(CarryOverSource source, string previousCharacterId)
    {
        CarriedAssignment? byCharacter = null;
        foreach (CarriedAssignment assignment in source.Assignments)
        {
            if (StaticRoleKeys.Contains(assignment.Role))
                continue;
            if (string.Equals(assignment.Role, previousCharacterId, StringComparison.Ordinal))
                return assignment;
            if (byCharacter is null
                && string.Equals(assignment.CharacterId, previousCharacterId, StringComparison.Ordinal))
            {
                byCharacter = assignment;
            }
        }
        return byCharacter;
    }

    /// <summary>
    /// The display name of the static role that already holds the voice, or null when no static
    /// role does. A static row is chosen by hand and its voice is reserved, so a carried row that
    /// wants the same voice loses it whether the row was manual or automatic.
    /// </summary>
    private static string? StaticHolderOf(
        IReadOnlyList<CastRole> roles,
        Dictionary<string, CastAssignment> assignments,
        VoiceReference voice)
    {
        foreach (CastRole role in roles)
        {
            if (role.Kind == CastRoleKind.Character)
                continue;
            if (assignments.TryGetValue(role.RoleKey, out CastAssignment? held) && held.Voice == voice)
                return role.DisplayName;
        }
        return null;
    }

    /// <summary>
    /// Why an automatic carried voice cannot join the new cast, in the order the rules are
    /// evaluated: its provider cannot run, the catalog does not list it, it is multilingual, it is
    /// banned, the current accent selection excludes it, or its gender disagrees with the role's
    /// casting preference. Null means the voice may join. The reason names the one rule that
    /// dropped the voice, so the screen can state it.
    /// </summary>
    private static string? AutomaticDropReason(
        CastRole role,
        VoiceReference voice,
        TtsCatalogResult? catalog,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        TtsProviderRegistry providers)
    {
        if (providers.Description(voice.Provider) is { Available: false } description)
            return description.AvailabilityReason ?? $"The {voice.Provider} provider cannot run.";

        VoiceCatalogRecord? record = catalog?.Records
            .FirstOrDefault(candidate => candidate.Reference == voice);
        if (record is null)
            return $"{voice.VoiceId} is not in the current voice catalog.";
        if (record.Multilingual)
            return $"{voice.VoiceId} is multilingual.";
        if (banned.Contains(voice))
            return $"{voice.VoiceId} is banned for this book.";
        if (!accents.Allows(record.Accent))
            return $"{voice.VoiceId} is outside the accent selection.";
        CastingPreference preference = role.Preference ?? CastingPreference.Unrestricted;
        if (!AutomaticCasting.GenderMatches(record.Gender, preference))
            return $"{voice.VoiceId} does not match the {preference} casting preference.";
        return null;
    }

    private static CarriedCastRow Row(
        CarryOverMatch match,
        CastRole role,
        VoiceReference? voice,
        VoiceProvenance? provenance,
        string? dropReason) =>
        new(
            role.RoleKey,
            role.CharacterId!,
            role.DisplayName,
            role.PassageCount,
            match.Previous.CharacterId,
            match.Previous.DisplayName,
            match.Previous.PassageCount,
            match.Band,
            match.Ambiguous,
            voice,
            provenance,
            dropReason);
}
