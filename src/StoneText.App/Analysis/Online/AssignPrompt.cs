namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts assign stage: maps numbered paragraphs to speaker codes from the roster.
/// The system message carries the role plus few-shot examples and the user message carries the
/// shared skeleton (speaker codes plus overlap context plus numbered paragraphs plus final
/// instruction) plus schema plus rules plus trigger, with empty overlap omitted as in edgetts.
/// </summary>
public static class AssignPrompt
{
    public const string AssignRole = """
You are a dialogue matching bot.
Your job is to read numbered sentences and assign a "Speaker Code" (e.g. "A3F1") to the sentences that contain dialogue.

1. Read the provided list of "Speaker Codes".
2. Read the "Numbered Paragraphs".
3. Figure out who is speaking in each paragraph.
4. Output a JSON mapping the paragraph number to the correct Speaker Code.
""";

    public const string AssignRules = """
1. SKIP NON-DIALOGUE:
   If a paragraph is just narration and NO ONE is speaking or thinking, IGNORE IT. Do not put its number in the JSON.

2. SYSTEM MESSAGES = SYSTEM:
   If the text is a game message in brackets like [Level Up!], assign it to the System code.

3. EXPLICIT TAGS (EASIEST):
   Look for "said X", "asked Y".
   Example: "Hello," said John. -> Assign to John's code.
   Example: "Hi," he said. -> Look at who "he" is based on the previous sentences.

4. ACTION BEATS:
   If a character does an action right before/after the quote, they are the speaker.
   Example: Mary smiled. "Welcome." -> Assign to Mary's code.

5. VOCATIVE TRAP (WARNING):
   A name INSIDE the quotes is usually the person being spoken TO, not the speaker!
   Example: "John, run!" -> John is NOT speaking. The other person in the scene is speaking.

6. FIRST PERSON:
   If the text says "I said", assign it to the "Protagonist" code.

7. NEGATIVE INDICES ARE READ-ONLY:
   Paragraphs labeled with negative indices inside the previous context block are from the previous section for context only. Do NOT assign speaker codes to them.

8. MIXED PARAGRAPHS (DIALOGUE + NARRATION):
   A paragraph that contains ANY dialogue with a clear speaker belongs to that speaker -- even if most of the paragraph is narration describing actions, scenery, or backstory after the quote.
   The speaker is determined by the dialogue portion (speech verb, action beat, pronoun). The narration tail does NOT change the speaker.
   Example: "Observe," Professor Viridian said. He put on a gauntlet and reached through the barrier to pluck a leaf. -> Assign to Professor Viridian (he is the one who spoke "Observe").

Write your reasoning inside the JSON "reasoning" field as terse drafts (max 5 words per step). Use shorthand: paragraph numbers, speaker codes, arrow notation. Skip obvious cases. Only note ambiguous or corrected items.
Shorthand: "N: code" for assignments, "narr" for narration-only, "voc" for vocative traps.
""";

    public const string AssignSchemaText = """
{
  "reasoning": "Short explanation (or null)",
  "assignments": {
    "PARAGRAPH_NUMBER": "SPEAKER_CODE",
    "PARAGRAPH_NUMBER": "SPEAKER_CODE"
  }
}

CRITICAL FORMAT RULES:
- The keys in "assignments" MUST be the exact paragraph numbers (as strings, e.g., "0", "1", "4").
- The values MUST be the 4-character Speaker Codes provided in <speaker_codes> (e.g., "A3F1", "B2C4"). NEVER use the character's full name.
- ONLY include paragraph numbers that actually have dialogue, thoughts, or system messages. Omit narration paragraphs entirely.
""";

    public static IReadOnlyList<OnlinePromptExample> GetAssignExamples() =>
    [
        new(
            """
[Speaker Codes]:
- A3F1 = John [male]
- B2C4 = Mary [female]
- C9D2 = System [female]

[Numbered Paragraphs]:
[0] John walked into the room.
[1] He looked around. "Where is everyone?"
[2] "I'm right here," Mary said.
[3] [Quest Updated]
""".Trim(),
            """
{
  "reasoning": "0: narr. 1: John→A3F1. 2: Mary→B2C4. 3: sys→C9D2.",
  "assignments": {
    "1": "A3F1",
    "2": "B2C4",
    "3": "C9D2"
  }
}
""".Trim(),
            "(EN/Simple)"),
        new(
            """
[Speaker Codes]:
- F7E3 = Protagonist [male]
- D1A5 = Guard [unknown]
- E8B9 = Captain [male]

[Numbered Paragraphs]:
[0] "Halt!" the guard shouted.
[1] "What is it?" I asked.
[2] "Show your papers, Captain," the guard ordered.
[3] "Of course."
""".Trim(),
            """
{
  "reasoning": "0: guard→D1A5. 1: 'I'→F7E3. 2: guard→D1A5, Captain voc. 3: guard cont→D1A5.",
  "assignments": {
    "0": "D1A5",
    "1": "F7E3",
    "2": "D1A5",
    "3": "D1A5"
  }
}
""".Trim(),
            "(EN/VocativeTrap)"),
        new(
            """
[Speaker Codes]:
- 5C2A = Protagonist [female]
- 7F4D = Marcus [male]
- 3E8B = Elena [female]

[Numbered Paragraphs]:
[0] I stared at the notification.
[1] "This can't be right." I shook my head.
[2] Marcus placed a hand on my shoulder. "It is."
[3] Elena sighed. "We need to tell the others."
[4] "Agreed," I said.
""".Trim(),
            """
{
  "reasoning": "1: 'I'→5C2A. 2: Marcus beat→7F4D. 3: Elena beat→3E8B. 4: 'I said'→5C2A.",
  "assignments": {
    "1": "5C2A",
    "2": "7F4D",
    "3": "3E8B",
    "4": "5C2A"
  }
}
""".Trim(),
            "(EN/FirstPersonContext)"),
        new(
            """
[Speaker Codes]:
- 9A1F = Kira [female]
- 4B6C = System [female]

[Numbered Paragraphs]:
[0] The dungeon door creaked open.
[1] [Dungeon Entered: Shadow Crypt -- Level 3]
[2] "Finally," Kira whispered.
[3] A skeleton charged toward her.
[4] [Warning: Enemy Level 15 -- Retreat Recommended]
[5] "Not today." She drew her blade.
""".Trim(),
            """
{
  "reasoning": "1: sys→4B6C. 2: Kira tag→9A1F. 3: narr. 4: sys→4B6C. 5: 'She'=Kira beat→9A1F.",
  "assignments": {
    "1": "4B6C",
    "2": "9A1F",
    "4": "4B6C",
    "5": "9A1F"
  }
}
""".Trim(),
            "(EN/SystemAndMixed)"),
        new(
            """
[Speaker Codes]:
- 6D3E = Professor Viridian [male]
- 2A9F = Mirian [female]

[Numbered Paragraphs]:
[0] "Observe," Professor Viridian said. He put on a heavy steel gauntlet plated with glowing runes, which looked ridiculous on his thin boney frame. He then reached through the magic barrier and plucked a single leaf.
[1] The plant erupted in golden light.
[2] "Observe, the golden crown," the professor said, "hence regal cordyline. Wear proper protective gear, or you're likely to lose your arm."
[3] Mirian could feel the heat even from the second row. The golden light spun in a circle, crackling with energy.
""".Trim(),
            """
{
  "reasoning": "0: Viridian tag→6D3E. 1: narr. 2: professor=Viridian tag→6D3E. 3: narr.",
  "assignments": {
    "0": "6D3E",
    "2": "6D3E"
  }
}
""".Trim(),
            "(EN/DialogueWithLongNarration)")
    ];

    public static IReadOnlyList<OnlinePromptMessage> BuildAssignPrompt(IReadOnlyList<OnlineCharacter> characters, IReadOnlyDictionary<string, string> nameToCode, string numberedParagraphs, IReadOnlyList<string>? overlapSentences = null, bool repeatPrompt = false)
    {
        string systemBody = PromptTopology.AssembleSystemPrompt(
            AssignRole,
            PromptTopology.FormatExamples(GetAssignExamples()));
        string constraints = PromptTopology.AssembleUserConstraints(AssignRules, AssignSchemaText);
        string user = PromptTopology.BuildAssignmentBody(
            PromptTopology.FormatSpeakerCodeList(characters, nameToCode),
            PromptTopology.FormatOverlapContext(overlapSentences),
            numberedParagraphs,
            "[FINAL INSTRUCTION]:\n"
            + "1. Assign the Speaker Codes provided in <speaker_codes> to the paragraphs above.\n"
            + "2. SKIP paragraphs that are purely narration (no dialogue, thoughts, or system brackets).\n"
            + "3. Be careful of names inside quotes -- they are listeners, not speakers (Vocative trap).\n"
            + "4. ONLY use the codes provided in <speaker_codes>. DO NOT use names.\n"
            + "5. Only assign speaker codes to paragraphs [0] and above.\n"
            + "Output the raw JSON now.");
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }
}
