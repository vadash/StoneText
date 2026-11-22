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

1. Read the speaker code list: one short code per character.
2. Read the numbered paragraphs. Each line is "[key] sentence", where the key is a shuffled lowercase base36 key: two characters, or three in a very large block.
3. Read the draft assignments. The draft may be wrong in either direction: it can swap speakers, invent assignments, or miss dialogue.
4. Verify every assignment against the text, then output the corrected JSON mapping bracketed keys to speaker codes.
""";

    public const string QaRules = """
1. VERIFY, DO NOT GUESS:
   Check every assignment against the sentence. Keep an assignment the text supports. Change only what the text proves wrong.

2. EXPLICIT TAGS OUTRANK EVERYTHING:
   A tag names the speaker: "said X", "asked Y", "she said", "he replied", "I said".
   If the draft contradicts a tag, fix the draft, never the tag. A tagged female speaker is never the male Protagonist.

3. DIRECTIVE / AUTHORITY:
   An order, demand, threat, or declaration belongs to the character who issues it.
   "Explain.", "Call me by my name.", "I will not suffer an illiterate educator" are the authority's lines, not the listener's.
   Rank, authority, or a male listener never moves the line to the listener or the Protagonist.

4. SECOND PERSON = LISTENER, SELF-REFERENCE = SPEAKER:
   "you" and "your" address the listener; the speaker is the other party.
   "I", "me", and "my" inside a quote refer to the speaker: "my name", "my question", "my Domina", "I will not".
   A line that answers the speaker's own earlier unanswered question stays with that speaker.

5. VOCATIVE TRAP:
   A name inside quotes is usually the person being spoken TO.
   Example: "John, run!" assigned to John is WRONG; John is the listener.
   A tag or a directive wins over the name. Do not flip an addressed authority's line to the listener on the name alone.

6. ACTION BEATS:
   A beat before or after the quote marks the speaker. A reaction after the quote ("She nodded.") can belong to the listener.
   When a tag and a beat disagree, the tag wins.

7. NARRATION / MIXED (TOOTH):
   Remove the code from any narration-only line. Never add a code just because the line mentions a character.
   A paragraph with a quote plus narration keeps the quote's speaker.

8. MISSING DIALOGUE:
   If a quote has no assignment in the draft, add the correct speaker code.

9. KEYS AND CONTEXT:
   Use the exact bracketed keys from <numbered_paragraphs>. Remove any key that is not there. Never assign a key from <previous_context_do_not_assign>.

10. PROTAGONIST BIAS (WARNING):
   Do not drift to the Protagonist. Keep the draft when the text evidence is weak. A correction needs a text reason: tag, directive, self-reference, or beat.

11. OUTPUT FORMAT:
   Same JSON shape as the draft: { "reasoning": null, "assignments": { "q3": "A" } }.
   Reasoning policy: set "reasoning" to null by default. Use one terse note, at most 5 words, only for a correction or an ambiguous line. Never enumerate narration or agreements. This overrides any general instruction to write reasoning.
""";

    public const string QaSchemaText = AssignPrompt.AssignSchemaText;

    public static IReadOnlyList<OnlinePromptExample> GetQaExamples() =>
    [
        new(
            """
[Speaker Codes]:
- A = John [male]
- G = Guard [unknown]

[Numbered Paragraphs]:
[k3] "Halt!" the guard shouted.
[9t] "What is it?" John asked.
[v1] "Show your papers, John," the guard ordered.

[Draft Assignments]:
{
  "reasoning": null,
  "assignments": {
    "k3": "G",
    "9t": "A",
    "v1": "A"
  }
}
""".Trim(),
            """
{
  "reasoning": "v1: John listener, guard speaks.",
  "assignments": {
    "k3": "G",
    "9t": "A",
    "v1": "G"
  }
}
""".Trim(),
            "(EN/VocativeTrapCorrection)"),
        new(
            """
[Speaker Codes]:
- M = Mary [female]
- P = Protagonist [unknown]

[Numbered Paragraphs]:
[h7] "Hello there." Mary smiled.
[2c] "Welcome to the shop."

[Draft Assignments]:
{
  "reasoning": null,
  "assignments": {
    "h7": "M",
    "2c": "M"
  }
}
""".Trim(),
            """
{
  "reasoning": "h7: beat after quote is reaction; P speaks.",
  "assignments": {
    "h7": "P",
    "2c": "M"
  }
}
""".Trim(),
            "(EN/MissedActionBeat)"),
        new(
            """
[Speaker Codes]:
- K = Kira [female]
- Y = System [female]

[Numbered Paragraphs]:
[b8] The dungeon door creaked open.
[4d] [Dungeon Entered: Shadow Crypt]
[w2] "Finally," Kira whispered.
[z6] A skeleton charged toward her.

[Draft Assignments]:
{
  "reasoning": null,
  "assignments": {
    "b8": "K",
    "4d": "Y",
    "w2": "K"
  }
}
""".Trim(),
            """
{
  "reasoning": "rm b8 (was K).",
  "assignments": {
    "4d": "Y",
    "w2": "K"
  }
}
""".Trim(),
            "(EN/RemovedNarrationAndAddedMissing)"),
        new(
            """
[Speaker Codes]:
- D = Domina [female]
- P = Protagonist [male]

[Numbered Paragraphs]:
[m4] "Explain." She folded her arms.
[8q] "I will not suffer an illiterate educator in my house."
[3b] I swallowed. "I can read, my Domina."
[c7] The fire cracked in the hearth.

[Draft Assignments]:
{
  "reasoning": null,
  "assignments": {
    "m4": "P",
    "8q": "P",
    "3b": "P",
    "c7": "D"
  }
}
""".Trim(),
            """
{
  "reasoning": "m4: directive + 'She'=D. 8q: 'I will not'=D. rm c7.",
  "assignments": {
    "m4": "D",
    "8q": "D",
    "3b": "P"
  }
}
""".Trim(),
            "(EN/AuthorityTagNotProtagonist)"),
    ];

    private static readonly JsonSerializerOptions DraftJsonOptions = new() { WriteIndented = true };

    public static IReadOnlyList<OnlinePromptMessage> BuildQaPrompt(IReadOnlyList<OnlineCharacter> characters, IReadOnlyDictionary<string, string> nameToCode, string numberedParagraphs, IReadOnlyDictionary<string, string> draftAssignments, IReadOnlyList<string>? overlapSentences = null, bool repeatPrompt = false, IReadOnlySet<int>? chapters = null)
    {
        string systemBody = PromptTopology.AssembleSystemPrompt(
            QaRole,
            PromptTopology.FormatExamples(GetQaExamples()));
        string constraints = PromptTopology.AssembleUserConstraints(QaRules, QaSchemaText);
        string draftJson = FormatDraftAssignments(draftAssignments);
        string stageContent = "<draft_assignments>\n"
            + draftJson
            + "\n</draft_assignments>\n\n[FINAL INSTRUCTION]:\n"
            + "Review the draft assignments above and correct every error the text proves.\n"
            + "Keep assignments the text supports. Remove narration keys. Add missing dialogue keys.\n"
            + "Reasoning is optional: one terse note (max 5 words) only for a correction or an ambiguous line; otherwise null.\n"
            + "Output the corrected JSON now.";
        IReadOnlySet<string>? viewpointNames = PromptTopology.ViewpointNamesFor(characters, chapters);
        string user = PromptTopology.BuildAssignmentBody(
            PromptTopology.FormatSpeakerCodeList(characters, nameToCode, viewpointNames),
            PromptTopology.FormatOverlapContext(overlapSentences),
            numberedParagraphs,
            stageContent);
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }

    private static string FormatDraftAssignments(IReadOnlyDictionary<string, string> draftAssignments) =>
        JsonSerializer.Serialize(draftAssignments, DraftJsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal);
}
