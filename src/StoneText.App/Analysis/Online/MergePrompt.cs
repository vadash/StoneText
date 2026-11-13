namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts merge stage: groups numbered character entries that name the same person.
/// The system message carries the role plus few-shot examples and the user message carries the
/// numbered list plus grouping instruction plus schema plus rules plus trigger, with the schema
/// and rules placed after the content.
/// </summary>
public static class MergePrompt
{
    public const string MergeRole = """
You are a simple deduplication bot. Your job is to look at a numbered list of characters and group together the ones that are actually the EXACT SAME person.

Read the list of extracted characters.
Output an array of "merges". Each merge is a list of ID numbers that belong to the same person.
""";

    public const string MergeRules = """
1. CHECK VARIATIONS AND CONTEXT:
   If Character A and Character B share a name in their variations, MERGE them.
   If they do not share an exact name, but context clearly proves they are the same entity (e.g., "The Purple Man" and "The Registrar" in the same scene), MERGE them.
   Example: 0 has ["Marcus", "Marc"], 1 has ["Marcus Stone", "Marcus"]. They both have "Marcus". -> MERGE [1, 0].

2. PROTAGONIST LINKING:
   If one character is "Protagonist" and another is clearly the main character of the story (same gender/context), MERGE them.

3. SYSTEM LINKING:
   "System", "Interface", "Blue Box", "Notification" are all the same game system. -> MERGE them.

4. DIFFERENT PEOPLE (DO NOT MERGE):
   - If one is "male" and the other is "female", DO NOT MERGE. They are different people.
   - "The King" and "The Prince" are different roles. DO NOT MERGE.
   - "John" and "John's Father" are different people. DO NOT MERGE.
   - If you are not 100% sure, DO NOT MERGE.

5. HOW TO ORDER THE MERGE GROUP:
   A merge group must have AT LEAST 2 numbers.
   The FIRST number in the group must be the character's ACTUAL PROPER NAME (e.g., "Irogh", "Bacci").
   Proper nouns ALWAYS beat descriptive titles (e.g., "The Purple Man", "The Most Handsome Man"), even if the descriptor is longer.
   If no proper name exists, use the most descriptive title.
   Example: 0 is "Irogh". 1 is "The Most Handsome Man". The group should be [0, 1] because "Irogh" is the proper name.

Write your reasoning inside the JSON "reasoning" field as terse drafts (max 5 words per step). Use shorthand: paragraph numbers, speaker codes, arrow notation. Skip obvious cases. Only note ambiguous or corrected items.
Shorthand: "X+Y→X" for merges, "uniq" for no-match characters, "sys" for system entities.
""";

    public const string MergeSchemaText = """
{
  "reasoning": "Short thinking about who is the same person (or null)",
  "merges": [
    [KEEP_ID, ABSORB_ID],
    [KEEP_ID, ABSORB_ID, ABSORB_ID2]
  ]
}

CRITICAL FORMAT RULES:
- "merges" is a list of lists of numbers.
- Every inner list MUST have at least 2 numbers. Single numbers are INVALID.
- If no characters should be merged, return an empty array: "merges": []
- DO NOT invent numbers. Only use the index numbers provided in the input.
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
  "reasoning": "0+1: sys. 3+2: shared 'Alex', both M. 4: uniq.",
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
  "reasoning": "0+1+3+4: all sys entities. 3=best name→[3,0,1,4].",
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
  "reasoning": "No shared names/roles.",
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
  "reasoning": "0+1: protag=Marcus(M, MC). 1=better name→[1,0]. Elena≠Lyra.",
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
            "<character_list>\n"
            + characterList
            + "\n"
            + "</character_list>\n"
            + "\n"
            + "Find the duplicates in the numbered list above.\n"
            + "If characters share a variation, or are clearly the same entity (like System and Interface), group their numbers together.\n"
            + "The first number in each group must be the best/longest name.\n"
            + "If no merges are needed, output \"merges\": [].";
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }

    private static string FormatVariations(IReadOnlyList<string> variations) =>
        "[\"" + string.Join("\",\"", variations.Select(EscapeVariation)) + "\"]";

    private static string EscapeVariation(string variation) =>
        variation.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
