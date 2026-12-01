namespace StoneText.App.Analysis.Online;

/// <summary>
/// The merge stage: groups numbered character entries that name the same person.
/// Goal first, method second; constraints and schema sit at the end.
/// </summary>
public static class MergePrompt
{
    public const string MergeRole = """
goal: deduplicate the numbered character list by grouping IDs that belong to the **exact same person** into a JSON "merges" array.

method:
* compare canonicalName, variations, and gender across all entries.
* group verified duplicates together, placing the best **proper name** ID first.
* when uncertain, keep entries separate.
""";

    public const string MergeRules = """
## Merge triggers
* when two entries share a **variation** and their canonical names match or overlap, merge them (0: ["Marcus", "Marc"] and 1: ["Marcus Stone", "Marcus"] become [1, 0]).
* when context proves two aliases denote one entity in the same scene ("The Purple Man" and "The Registrar"), merge them.
* when one entry is "Protagonist" and another matches the main character's gender and role, merge them.
* when entries represent game interface labels ("System", "Interface", "Blue Box", "Notification", "Quest"), merge them under **System**.

## Separation guards
* mismatched genders ("male" vs "female") -> keep separate.
* distinct social or royal roles ("The King" vs "The Prince") -> keep separate.
* family relations ("John" vs "John's Father") -> keep separate.
* any uncertainty -> keep separate.

## Group ordering
* require at least **2 IDs** per inner list.
* place the entry with the **proper name** first ("Irogh" beats "The Most Handsome Man" in [0, 1]).
* when no proper name exists, place the most descriptive title first.

**reasoning**: set "reasoning" to null by default; when a merge is ambiguous or corrected, write one terse note (max 5 words).
""";

    public const string MergeSchemaText = """
{
  "reasoning": null,
  "merges": [
    [1, 0],
    [4, 2, 3]
  ]
}

* **merges**: list of integer ID lists with at least 2 IDs per group, placing the kept ID first and absorbed IDs after (singletons -> omit).
* **no duplicates**: return "merges": [].
* **ID source**: invented IDs -> use only exact index numbers from <roster>.
""";

    public static IReadOnlyList<OnlinePromptExample> GetMergeExamples() =>
    [
        new(
            """
0. canonicalName: "System", variations: ["System"], gender: "female"
1. canonicalName: "Interface", variations: ["Interface"], gender: "female"
2. canonicalName: "Alex", variations: ["Alex"], gender: "male"
3. canonicalName: "Alexander Gray", variations: ["Alexander Gray", "Alex"], gender: "male"
4. canonicalName: "Elena", variations: ["Elena"], gender: "female"
""".Trim(),
            """
{
  "reasoning": null,
  "merges": [
    [0, 1],
    [3, 2]
  ]
}
""".Trim(),
            "(EN/SharedVariation)"),
        new(
            """
0. canonicalName: "Blue Box", variations: ["Blue Box"], gender: "female"
1. canonicalName: "Notification", variations: ["Notification"], gender: "female"
2. canonicalName: "Kira", variations: ["Kira"], gender: "female"
3. canonicalName: "System", variations: ["System"], gender: "female"
4. canonicalName: "Quest", variations: ["Quest"], gender: "female"
""".Trim(),
            """
{
  "reasoning": null,
  "merges": [
    [3, 0, 1, 4]
  ]
}
""".Trim(),
            "(EN/SystemLinking)"),
        new(
            """
0. canonicalName: "The Guard", variations: ["The Guard"], gender: "unknown"
1. canonicalName: "Mary", variations: ["Mary"], gender: "female"
2. canonicalName: "John", variations: ["John"], gender: "male"
""".Trim(),
            """
{
  "reasoning": null,
  "merges": []
}
""".Trim(),
            "(EN/NoMerges)"),
        new(
            """
0. canonicalName: "Protagonist", variations: ["Protagonist"], gender: "male"
1. canonicalName: "Marcus Chen", variations: ["Marcus Chen", "Marcus", "Marc"], gender: "male"
2. canonicalName: "Lyra", variations: ["Lyra"], gender: "female"
3. canonicalName: "Elena", variations: ["Elena", "Len"], gender: "female"
""".Trim(),
            """
{
  "reasoning": "0 and 1: both Marcus.",
  "merges": [
    [1, 0]
  ]
}
""".Trim(),
            "(EN/ProtagonistOrdering)")
    ];

    public static IReadOnlyList<OnlinePromptMessage> BuildMergePrompt(IReadOnlyList<OnlineCharacter> characters, bool repeatPrompt = false)
    {
        string systemBody = PromptTopology.AssembleSystemPrompt(
            MergeRole,
            PromptTopology.FormatExamples(GetMergeExamples()));
        string constraints = PromptTopology.AssembleUserConstraints(MergeRules, MergeSchemaText);
        string characterList = string.Join("\n", characters.Select((character, index) => index + ". canonicalName: \"" + character.CanonicalName + "\", variations: " + FormatVariations(character.Variations) + ", gender: " + character.Gender));
        string user =
            "<roster>\n"
            + characterList
            + "\n</roster>\n\n"
            + "goal: find duplicate character IDs in <roster>.\n"
            + "* group entries sharing a **variation** or representing the **same entity**.\n"
            + "* place the best **proper name** ID first in each group.\n"
            + "* when no merges apply, output \"merges\": [].";
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }

    private static string FormatVariations(IReadOnlyList<string> variations) =>
        variations.Count == 0
            ? "[]"
            : "[\"" + string.Join("\", \"", variations.Select(EscapeVariation)) + "\"]";

    private static string EscapeVariation(string variation) =>
        variation.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
