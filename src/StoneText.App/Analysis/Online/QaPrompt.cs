using System.Text.Json;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts QA stage: reviews a draft speaker attribution for errors and outputs the
/// corrected mapping. The system message carries the role plus few-shot examples and the
/// user message carries the shared skeleton (speaker codes plus overlap context plus
/// numbered paragraphs plus draft assignments plus final instruction) plus schema plus
/// rules plus trigger, with the schema and rules placed after the content.
/// </summary>
public static class QaPrompt
{
    public const string QaRole = """
You are an expert dialogue editor and quality assurance bot.
Your job is to review a draft speaker attribution for a text, find mistakes, and output the corrected mapping.

1. Read the provided list of "Speaker Codes".
2. Read the "Numbered Paragraphs" (the original text).
3. Read the "Draft Assignments" (the potentially flawed initial assignments).
4. Identify errors in the draft: vocative traps, missed action beats, misassigned narration, missing dialogue.
5. Output a corrected JSON mapping paragraph numbers to Speaker Codes.
""";

    public const string QaRules = """
1. REVIEW THE DRAFT:
   Check every assignment in the draft against the original text. Look for these common LLM errors:

2. VOCATIVE TRAP:
   Did the draft assign the quote to the person being spoken TO?
   Example: "John, run!" assigned to John is WRONG. John is the listener, not the speaker.
   Fix: Reassign to the actual speaker (the other character in the scene).

3. MISSED ACTION BEATS:
   Did the draft miss an action beat indicating a different speaker?
   Example: "Hello." Mary smiled. "Welcome." — The draft might assign both quotes to Mary, but the first "Hello" is from someone else.
   Fix: Check the text before/after quotes for action beats that reveal speakers.

4. CONVERSATIONAL FLOW:
   Check if the assigned speaker logically makes sense for the quote content.
   If a quote says "I am Mary", but the draft assigned it to John due to proximity to an action beat, fix it.
   Dialogue content (self-identification, pronouns) overrides adjacent action beats.
   Example: John glared at Mary. "I'm Mary." -> Should be assigned to Mary, not John.

5. MISASSIGNED NARRATION:
   Did the draft assign a speaker code to a purely narrational paragraph?
   Example: Paragraph describing the sunset has a speaker code.
   Fix: Remove the assignment. Pure narration has no speaker.

6. MISSING DIALOGUE:
   Did the draft miss a paragraph containing dialogue entirely?
   Example: A quote exists but no assignment in the draft.
   Fix: Add the correct speaker code for that paragraph.

7. NEGATIVE INDICES ARE READ-ONLY:
   Paragraphs labeled with negative indices inside the previous context block are from the previous section for context only. Do NOT assign speaker codes to them.

8. OUTPUT FORMAT:
   Use the same JSON format as the draft: { "reasoning": "...", "assignments": { "0": "A", "1": "B" } }
   The reasoning field should briefly note what errors were found and corrected.

Write your reasoning inside the JSON "reasoning" field as terse drafts (max 5 words per step). Use shorthand: paragraph numbers, speaker codes, arrow notation. Skip obvious cases. Only note ambiguous or corrected items.
Shorthand: "N: old→new (reason)" for corrections, "ok" for correct assignments, "rm N" for removed.
""";

    public const string QaSchemaText = AssignPrompt.AssignSchemaText;

    public static IReadOnlyList<OnlinePromptExample> GetQaExamples() =>
    [
        new(
            """
[Speaker Codes]:
- A3F1 = John [male]
- B2C4 = Guard [unknown]

[Numbered Paragraphs]:
[0] "Halt!" the guard shouted.
[1] "What is it?" John asked.
[2] "Show your papers, John," the guard ordered.

[Draft Assignments]:
{
  "reasoning": "0 is Guard. 1 is John asking. 2 is John showing papers.",
  "assignments": {
    "0": "B2C4",
    "1": "A3F1",
    "2": "A3F1"
  }
}
""".Trim(),
            """
{
  "reasoning": "2: voc trap, John=listener→B2C4 (was A3F1).",
  "assignments": {
    "0": "B2C4",
    "1": "A3F1",
    "2": "B2C4"
  }
}
""".Trim(),
            "(EN/VocativeTrapCorrection)"),
        new(
            """
[Speaker Codes]:
- C7D2 = Mary [female]
- E5F8 = Protagonist [unknown]

[Numbered Paragraphs]:
[0] "Hello there." Mary smiled.
[1] "Welcome to the shop."

[Draft Assignments]:
{
  "reasoning": "Both quotes are from Mary.",
  "assignments": {
    "0": "C7D2",
    "1": "C7D2"
  }
}
""".Trim(),
            """
{
  "reasoning": "0: beat 'Mary smiled' after quote→not Mary. Protag spoke→E5F8 (was C7D2).",
  "assignments": {
    "0": "E5F8",
    "1": "C7D2"
  }
}
""".Trim(),
            "(EN/MissedActionBeat)"),
        new(
            """
[Speaker Codes]:
- 1B4A = Kira [female]
- 8F3C = System [female]

[Numbered Paragraphs]:
[0] The dungeon door creaked open.
[1] [Dungeon Entered: Shadow Crypt]
[2] "Finally," Kira whispered.
[3] A skeleton charged toward her.

[Draft Assignments]:
{
  "reasoning": "0 is narration, 1 is System, 2 is Kira, 3 is narration",
  "assignments": {
    "0": "1B4A",
    "1": "8F3C",
    "2": "1B4A"
  }
}
""".Trim(),
            """
{
  "reasoning": "0: door narr, rm (was 1B4A). 1: sys→8F3C ok. 2: Kira→1B4A ok.",
  "assignments": {
    "1": "8F3C",
    "2": "1B4A"
  }
}
""".Trim(),
            "(EN/RemovedNarrationAndAddedMissing)"),
    ];

    private static readonly JsonSerializerOptions DraftJsonOptions = new() { WriteIndented = true };

    public static IReadOnlyList<OnlinePromptMessage> BuildQaPrompt(IReadOnlyList<OnlineCharacter> characters, IReadOnlyDictionary<string, string> nameToCode, string numberedParagraphs, IReadOnlyDictionary<string, string> draftAssignments, IReadOnlyList<string>? overlapSentences = null, bool repeatPrompt = false)
    {
        string systemBody = PromptTopology.AssembleSystemPrompt(
            QaRole,
            PromptTopology.FormatExamples(GetQaExamples()));
        string constraints = PromptTopology.AssembleUserConstraints(QaRules, QaSchemaText);
        string draftJson = FormatDraftAssignments(draftAssignments);
        string stageContent = "<draft_assignments>\n"
            + draftJson
            + "\n</draft_assignments>\n\n[FINAL INSTRUCTION]:\n"
            + "Review the draft assignments above and correct any errors.\n"
            + "Output the corrected JSON now.";
        string user = PromptTopology.BuildAssignmentBody(
            PromptTopology.FormatSpeakerCodeList(characters, nameToCode),
            PromptTopology.FormatOverlapContext(overlapSentences),
            numberedParagraphs,
            stageContent);
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }

    private static string FormatDraftAssignments(IReadOnlyDictionary<string, string> draftAssignments) =>
        JsonSerializer.Serialize(draftAssignments, DraftJsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal);
}
