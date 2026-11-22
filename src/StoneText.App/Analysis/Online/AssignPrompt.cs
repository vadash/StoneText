namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts assign stage: maps bracketed sentence keys to short speaker codes from the roster.
/// The system message carries the role plus few-shot examples and the user message carries the
/// shared skeleton (speaker codes plus overlap context plus numbered paragraphs plus final
/// instruction) plus schema plus rules plus trigger, with empty overlap omitted as in edgetts.
/// </summary>
public static class AssignPrompt
{
    public const string AssignRole = """
You are a dialogue matching bot.
Your job is to read the numbered sentences and assign a speaker code from the roster to every sentence that contains dialogue, thought, or a system message.

1. Read the speaker code list: one short code per character, plus N = Narrator.
2. Read the numbered paragraphs. Each line is "[key] sentence", where the key is a shuffled lowercase base36 key: two characters, or three in a very large block. Keys carry no order. A line that starts with "(narration)" has no key: it is context for tracking the scene and is never assigned.
3. Decide who is speaking in each keyed paragraph.
4. Output a JSON mapping each bracketed key to the correct speaker code. Use N when no roster voice fits, or when you are torn between two voices.
""";

    public const string AssignRules = """
1. SKIP NON-DIALOGUE:
   A line marked "(narration)" has no key and is never assigned; it is context for tracking the scene.
   A keyed line in a mixed paragraph follows rule 10. Never invent a speaker for pure narration, even when it names a character.

2. SYSTEM MESSAGES = SYSTEM:
   If the text is a game message in brackets like [Level Up!], assign it to the System code.

3. EXPLICIT TAGS OUTRANK EVERYTHING:
   A tag names the speaker: "said X", "asked Y", "she said", "he replied", "I said".
   Do not override the tag with a guess. If the tag says "she", the speaker is that female character, never the Protagonist.
   Example: "Hello," said John. -> Assign to John's code.

4. DIRECTIVE / AUTHORITY:
   An order, demand, threat, question, or declaration belongs to the character who issues it.
   An imperative addressed to "you" ("Explain.", "Call me by my name.", "Leave us.") is the speaker's line, not the listener's.
   Rank, authority, or a male listener never moves the line to the listener.

5. SECOND PERSON = LISTENER:
   "you" and "your" address the listener. The speaker is the other party.
   Do not give a "you" line to the character it addresses.

6. SELF-REFERENCE = SPEAKER:
   "I", "me", and "my" inside a quote refer to the speaker: "my name", "my question", "my Domina", "I will not".
   A line that answers the speaker's own earlier question stays with that speaker.

7. ACTION BEATS:
   An action beat next to the quote marks the speaker: Mary smiled. "Welcome." -> Assign to Mary.
   A reaction after the quote ("She nodded.") can belong to the listener. When a tag and a beat disagree, the tag wins.

8. VOCATIVE TRAP (WARNING):
   A name INSIDE the quotes is usually the person being spoken TO, not the speaker.
   Example: "John, run!" -> John is NOT speaking. The other person in the scene is speaking.
   Check for a tag or a directive before you flip: never hand an addressed character's own line to the listener.

9. TURN CONTINUATION (DEFAULT):
   Adjacent sentences in one scene keep the same speaker unless a tag, beat, address, or handoff signal names another speaker.
   A short question, answer, or reply that follows a quote with no new speaker named stays with the current speaker. Continuity wins ties.
   When the current speaker is not established and two roster voices remain equally possible, map the key to N.
   Example: "Explain." "What do you need first?" -> both belong to the same speaker until another character is tagged or answers.

10. MIXED PARAGRAPHS (DIALOGUE + NARRATION):
   A paragraph that contains ANY quoted dialogue with a clear speaker belongs to that speaker, even if most of the paragraph is narration after the quote.
   Quoteless sentences inside that paragraph stay assignable because they continue the speaker's turn (dialogue adjacency), not because a name appears in them.
   The narration tail does not start a new turn and does NOT change the speaker. A character merely mentioned in narration is never the speaker; a mention counts only when a tag or beat ties a quote to that character.

11. READ-ONLY CONTEXT:
   Lines inside <previous_context_do_not_assign> are context only. Their keys are never assignment keys.

12. PROTAGONIST BIAS (WARNING):
   Do not default to the Protagonist. Assign the Protagonist only when the text names them ("I", "me", "my") or a tag does.
   When unsure, keep the evidence from the tag or the directive. Never swap a tagged female or authority speaker for the male Protagonist.

13. NARRATOR ABSTENTION (N):
   N = Narrator. Map a key to N when no roster voice fits, or when the line is narration. When you are torn between two voices, choose N.
   A deliberate N is correct; forcing a named character without text evidence is wrong.

Reasoning policy: set "reasoning" to null by default. Use one terse note, at most 5 words, only for an ambiguous sentence or a corrected assignment. Never enumerate narration or obvious assignments. This overrides any general instruction to write reasoning.
""";

    public const string AssignSchemaText = """
{
  "reasoning": null,
  "assignments": {
    "q3": "A",
    "7v": "B"
  }
}

CRITICAL FORMAT RULES:
- The keys in "assignments" MUST be the exact bracketed keys shown before each sentence in <numbered_paragraphs>, two or three lowercase base36 characters (e.g., "q3", "7v"). Never renumber, never use sentence positions.
- The values MUST be the short Speaker Codes listed in <speaker_codes>, one uppercase base36 character or two when the roster is large (e.g., "A", "B", "F7"), or "N" for the narrator abstention. NEVER use the character's full name.
- Include only keys whose sentence has dialogue, thought, or a system message. Omit narration keys entirely. Never assign a "(narration)" line.
- Never include a key from <previous_context_do_not_assign>.
""";

    public static IReadOnlyList<OnlinePromptExample> GetAssignExamples() =>
    [
        new(
            """
[Speaker Codes]:
- A = John [male]
- B = Mary [female]
- C = System [female]

[Numbered Paragraphs]:
[k7] John walked into the room.
[3q] He looked around. "Where is everyone?"
[v9] "I'm right here," Mary said.
[b2] [Quest Updated]
""".Trim(),
            """
{
  "reasoning": null,
  "assignments": {
    "3q": "A",
    "v9": "B",
    "b2": "C"
  }
}
""".Trim(),
            "(EN/Simple)"),
        new(
            """
[Speaker Codes]:
- F = Protagonist [male]
- D = Guard [unknown]
- E = Captain [male]

[Numbered Paragraphs]:
[h4] "Halt!" the guard shouted.
[p8] "What is it?" I asked.
[2m] "Show your papers, Captain," the guard ordered.
[x5] "Of course."
""".Trim(),
            """
{
  "reasoning": "x5: guard continues after his order.",
  "assignments": {
    "h4": "D",
    "p8": "F",
    "2m": "D",
    "x5": "D"
  }
}
""".Trim(),
            "(EN/VocativeTrap)"),
        new(
            """
[Speaker Codes]:
- 5 = Protagonist [female]
- 7 = Marcus [male]
- 3 = Elena [female]

[Numbered Paragraphs]:
[a6] I stared at the notification.
[w3] "This can't be right." I shook my head.
[t8] Marcus placed a hand on my shoulder. "It is."
[c1] Elena sighed. "We need to tell the others."
[r4] "Agreed," I said.
""".Trim(),
            """
{
  "reasoning": null,
  "assignments": {
    "w3": "5",
    "t8": "7",
    "c1": "3",
    "r4": "5"
  }
}
""".Trim(),
            "(EN/FirstPersonContext)"),
        new(
            """
[Speaker Codes]:
- 9 = Kira [female]
- 4 = System [female]

[Numbered Paragraphs]:
[d9] The dungeon door creaked open.
[n2] [Dungeon Entered: Shadow Crypt -- Level 3]
[4k] "Finally," Kira whispered.
[y7] A skeleton charged toward her.
[g6] [Warning: Enemy Level 15 -- Retreat Recommended]
[u1] "Not today." She drew her blade.
""".Trim(),
            """
{
  "reasoning": "u1: 'She'=Kira beat.",
  "assignments": {
    "n2": "4",
    "4k": "9",
    "g6": "4",
    "u1": "9"
  }
}
""".Trim(),
            "(EN/SystemAndMixed)"),
        new(
            """
[Speaker Codes]:
- 6 = Professor Viridian [male]
- 2 = Mirian [female]

[Numbered Paragraphs]:
[e3] "Observe," Professor Viridian said. He put on a heavy steel gauntlet plated with glowing runes, which looked ridiculous on his thin boney frame. He then reached through the magic barrier and plucked a single leaf.
[8f] The plant erupted in golden light.
[s6] "Observe, the golden crown," the professor said, "hence regal cordyline. Wear proper protective gear, or you're likely to lose your arm."
[j0] Mirian could feel the heat even from the second row. The golden light spun in a circle, crackling with energy.
""".Trim(),
            """
{
  "reasoning": null,
  "assignments": {
    "e3": "6",
    "s6": "6"
  }
}
""".Trim(),
            "(EN/DialogueWithLongNarration)"),
        new(
            """
[Speaker Codes]:
- D = Domina [female]
- P = Protagonist [male]

[Numbered Paragraphs]:
[q5] "Explain." She folded her arms.
[7z] "I will not suffer an illiterate educator in my house."
[h2] "What do you need to make a working prototype?"
[b1] I swallowed. "I can read, my Domina."
[4n] The fire cracked in the hearth.
""".Trim(),
            """
{
  "reasoning": "q5: directive + 'She'=Domina. h2: Domina continues her turn.",
  "assignments": {
    "q5": "D",
    "7z": "D",
    "h2": "D",
    "b1": "P"
  }
}
""".Trim(),
            "(EN/AuthorityDirective)"),
        new(
            """
[Speaker Codes]:
- K = Wrena [female]
- R = Yeva [female]
- P = Protagonist [male]
- N = Narrator (no roster voice fits, or the line is narration; when torn between two voices, N)

[Numbered Paragraphs]:
[t5] Wrena lowered her cup. "The east road is closed."
[g2] "Since when?" Yeva asked.
[7m] "Oh." She smiled at him.
(narration) The fire cracked in the hearth.
""".Trim(),
            """
{
  "reasoning": "7m: two female voices, no tag.",
  "assignments": {
    "t5": "K",
    "g2": "R",
    "7m": "N"
  }
}
""".Trim(),
            "(EN/NarratorAbstain)")
    ];

    public static IReadOnlyList<OnlinePromptMessage> BuildAssignPrompt(IReadOnlyList<OnlineCharacter> characters, IReadOnlyDictionary<string, string> nameToCode, string numberedParagraphs, IReadOnlyList<string>? overlapSentences = null, bool repeatPrompt = false, IReadOnlySet<int>? chapters = null)
    {
        string systemBody = PromptTopology.AssembleSystemPrompt(
            AssignRole,
            PromptTopology.FormatExamples(GetAssignExamples()));
        string constraints = PromptTopology.AssembleUserConstraints(AssignRules, AssignSchemaText);
        IReadOnlySet<string>? viewpointNames = PromptTopology.ViewpointNamesFor(characters, chapters);
        string user = PromptTopology.BuildAssignmentBody(
            PromptTopology.FormatSpeakerCodeList(characters, nameToCode, viewpointNames),
            PromptTopology.FormatOverlapContext(overlapSentences),
            numberedParagraphs,
            "[FINAL INSTRUCTION]:\n"
            + "1. Assign a speaker code from <speaker_codes> to every keyed sentence that has dialogue, thought, or a system message.\n"
            + "2. Lines marked (narration) have no key: never assign them; they are tracking context only.\n"
            + "3. SKIP pure narration. In a mixed paragraph, the quote and the quoteless sentences in its turn take the quote's speaker; a name merely mentioned in narration is not a speaker.\n"
            + "4. A name inside quotes is usually the listener. Check the tag or directive before flipping.\n"
            + "5. ONLY use the codes in <speaker_codes>. NEVER use names.\n"
            + "6. Use the exact bracketed keys from <numbered_paragraphs>. Never assign keys from <previous_context_do_not_assign>.\n"
            + "7. Do not default to the Protagonist. Text evidence decides.\n"
            + "8. Adjacent sentences keep the current speaker unless a tag, beat, address, or handoff names another. Continuity wins ties.\n"
            + "9. When no roster voice fits or you are torn between two voices, assign N. N is a deliberate narrator abstention.\n"
            + "Output the raw JSON now.");
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }
}
