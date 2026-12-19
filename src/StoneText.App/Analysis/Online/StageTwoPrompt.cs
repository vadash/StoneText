using System.Globalization;
using System.Text.Json;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// Stage 2: receives deterministic candidate pairs and decides, one pair at a time, whether both
/// sides are the same person. The model may accept only a match it is confident about; a name that
/// only resembles another, a possessive, a title, a shared block, or a gender clash is not enough.
/// </summary>
public static class StageTwoPrompt
{
    public const string Role = """
stage 2: decide whether the two speaker clusters in each <pairs> entry are the **same person**.

method:
* read each pair as left and right; every side lists the elected name, gender, age, viewpoint, passage count, chapters, aliases, and samples.
* a shared name or alias is evidence, not proof; use samples to confirm voice, address, and context.
* answer every pair id in <pairs>; the rules below define "match" and "no_match".
""";

    public const string Rules = """
decisions:
* decisive name, alias, viewpoint, or sample match -> decision "match" with confidence **"high"**
* different people, **same block**, **male vs female** clash, or any doubt -> decision "no_match" with confidence "low" or "medium"
* shared title or rank alone ("Princess", "Sergeant", "Majordomo") -> decision "no_match"
* possessive ("Grant's wife") -> relation, not an alias; omit it as identity evidence
* distant exact name -> decision "match" only when samples and aliases confirm, else "no_match"
* "Protagonist" with a named viewpoint speaker -> decision "match" only when samples confirm the same first-person narrator
* confidence "low" or "medium" -> decision "no_match"; only "match" with "high" merges
* every pair_id in <pairs> -> one result entry; evidence: one short sentence naming the decisive detail
""";

    public const string SchemaText = """
{
  "results": [
    {
      "pair_id": "P1",
      "decision": "match",
      "confidence": "high",
      "evidence": "Kora is Sykora's short name speaking to Grant"
    }
  ]
}

* **results**: one entry per pair id in <pairs>; omission is treated as no_match.
* **pair_id**: the exact id from <pairs>, "P1", "P2", ...
* **decision**: strictly "match" or "no_match".
* **confidence**: strictly "high", "medium", or "low"; only "match" with "high" merges.
* **evidence**: one short sentence; never repeat the schema or add prose outside the JSON object.
""";

    public static IReadOnlyList<OnlinePromptExample> GetExamples() =>
    [
        new(
            """
{"pairs":[{"pair_id":"P1","trigger":"alias","left":{"name":"Kora","gender":"female","age":"young","viewpoint":false,"passages":42,"chapters":"12-13, 45","aliases":[],"samples":["\"Watch your step, Grant,\" Kora said."]},"right":{"name":"Sykora","gender":"female","age":"young","viewpoint":false,"passages":4120,"chapters":"1-2, 12-13, 190","aliases":["Princess Sykora","Kora"],"samples":["\"Stay behind me,\" Sykora ordered."]}}]}
""".Trim(),
            """
{"results":[{"pair_id":"P1","decision":"match","confidence":"high","evidence":"Kora is Sykora's short name speaking to Grant"}]}
""".Trim(),
            "(EN/StageTwo)"),
    ];

    /// <summary>
    /// Renders the batch as one request JSON object inside &lt;pairs&gt;, followed by the shared
    /// rules and schema. Pair ids restart at P1 for each batch.
    /// </summary>
    internal static IReadOnlyList<OnlinePromptMessage> BuildMessages(
        IReadOnlyList<GroundedCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        string systemBody = PromptTopology.AssembleSystemPrompt(
            Role,
            PromptTopology.FormatExamples(GetExamples()));
        string user = "<pairs>\n"
            + BuildPairsJson(candidates)
            + "\n</pairs>\n\n"
            + PromptTopology.AssembleUserConstraints(
                Rules,
                SchemaText,
                PromptTopology.EnglishEnumLanguageRules,
                PromptTopology.ExecutionTriggerNoReasoning);
        return PromptTopology.BuildMessages(systemBody, user);
    }

    internal static string BuildPairsJson(IReadOnlyList<GroundedCandidate> candidates) =>
        JsonSerializer.Serialize(new
        {
            pairs = candidates.Select((candidate, index) => new
            {
                pair_id = "P" + (index + 1).ToString(CultureInfo.InvariantCulture),
                trigger = TriggerText(candidate.Trigger),
                left = SideJson(candidate.Left),
                right = SideJson(candidate.Right),
            }),
        });

    private static object SideJson(SpeakerCluster cluster)
    {
        string name = SpeakerClusters.ElectName(cluster);
        return new
        {
            name,
            gender = cluster.ConsensusGender,
            age = cluster.ConsensusAge,
            viewpoint = cluster.Occurrences.Any(occurrence => occurrence.Viewpoint),
            passages = cluster.Occurrences.Sum(occurrence => occurrence.SentenceIndices.Count),
            chapters = ChapterRanges(cluster),
            aliases = DistinctAliases(cluster, name, 12),
            samples = Samples(cluster, 2, 200),
        };
    }

    private static string TriggerText(GroundedTrigger trigger) => trigger switch
    {
        GroundedTrigger.Exact => "exact",
        GroundedTrigger.Alias => "alias",
        GroundedTrigger.Protagonist => "protagonist",
        GroundedTrigger.Token => "token",
        GroundedTrigger.ShortToken => "token",
        GroundedTrigger.Substring => "substring",
        GroundedTrigger.RoleProximity => "role_proximity",
        _ => "exact",
    };

    private static string ChapterRanges(SpeakerCluster cluster)
    {
        List<int> chapters = [.. cluster.Occurrences
            .Select(occurrence => occurrence.SpineIndex)
            .Distinct()
            .OrderBy(spine => spine)];
        List<string> ranges = [];
        int index = 0;
        while (index < chapters.Count)
        {
            int first = chapters[index];
            int last = first;
            while (index + 1 < chapters.Count && chapters[index + 1] == last + 1)
            {
                index++;
                last = chapters[index];
            }

            int firstDisplay = first + 1;
            int lastDisplay = last + 1;
            ranges.Add(firstDisplay == lastDisplay
                ? firstDisplay.ToString(CultureInfo.InvariantCulture)
                : firstDisplay.ToString(CultureInfo.InvariantCulture)
                    + "-"
                    + lastDisplay.ToString(CultureInfo.InvariantCulture));
            index++;
        }

        return string.Join(", ", ranges);
    }

    private static string[] DistinctAliases(SpeakerCluster cluster, string electedName, int cap)
    {
        List<string> aliases = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (StageOneOccurrence occurrence in cluster.Occurrences)
        {
            foreach (string rawAlias in occurrence.CleanedAliases)
            {
                string alias = rawAlias.Trim();
                if (alias.Length > 0
                    && !string.Equals(alias, electedName, StringComparison.OrdinalIgnoreCase)
                    && seen.Add(alias))
                {
                    aliases.Add(alias);
                    if (aliases.Count == cap)
                    {
                        return [.. aliases];
                    }
                }
            }
        }

        return [.. aliases];
    }

    private static string[] Samples(SpeakerCluster cluster, int cap, int maxLength)
    {
        List<string> samples = [];
        foreach (StageOneOccurrence occurrence in cluster.Occurrences)
        {
            foreach (string text in occurrence.Texts)
            {
                samples.Add(text.Length <= maxLength ? text : text[..maxLength]);
                if (samples.Count == cap)
                {
                    return [.. samples];
                }
            }
        }

        return [.. samples];
    }
}
