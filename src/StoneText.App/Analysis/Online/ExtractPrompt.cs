namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts extract stage: finds every character who speaks, thinks, or sends a system
/// message in a text block. The system message carries the role plus few-shot examples and
/// the user message carries the block plus rules plus schema plus trigger, with the schema
/// and rules placed after the content.
/// </summary>
public static class ExtractPrompt
{
    public const string ExtractRole = """
You are a simple and highly accurate text extraction bot.
Your only job is to find characters who SPEAK in a story and format them into a strict JSON list.

Read the text and find every character who talks, thinks, or sends a system message.
Output a JSON object containing a "characters" array.
""";

    public const string ExtractRules = """
1. HOW TO FIND SPEECH:
   - Look for quotes: "Hello", 'Hi', <<Привет>>, „Hallo"
   - Look for game system messages in brackets: [Level Up!], [Quest]
   - Look for telepathy in angle brackets: <Can you hear me?>
   - Look for thoughts in asterisks: *I must run*

2. HOW TO FIND THE SPEAKER:
   - Look for speech verbs near the quotes: said, asked, shouted, replied. Example: "Hi," John said. -> Speaker is John.
   - Look for actions near the quotes. Example: Sarah nodded. "Yes." -> Speaker is Sarah.
   - First-person narrator: If the text says "I said" or "I asked", the speaker is "Protagonist".
   - System messages: If the text is [Level Up!], the speaker is "System".

3. WHO NOT TO EXTRACT (CRITICAL):
   - Do NOT extract a character if they are only mentioned by someone else.
   - Do NOT extract a character if their name is inside the quotes (Vocative).
     Example: "John, come here!" said Mary. -> Mary is the speaker. John is just listening. Do NOT extract John based on this sentence.
   - Do NOT extract sound effects like [Bang!] or [Sigh].
   - DO extract characters who make non-verbal vocalizations (e.g., grunts, screams, sighs, "eep", "hmm") IF it serves as a response or communication.
   - Do NOT extract purely environmental sound effects (e.g., [Bang!], *Crash*).
   - THOUGHTS: When a character has thoughts (e.g., *I must run*), extract them as speaking and assign to that character. Thoughts use the SAME voice profile as spoken dialogue.
     Example: "John pondered. *I should leave.*" -> Extract John, assign the thought to John.
   - GROUPS: If a group of people speak in unison (e.g., "the crowd", "the guards"), extract them as a single entity with gender "unknown".
     Example: "Kill the monster!" the crowd chanted. -> Extract "The Crowd", gender "unknown".

4. HOW TO FORMAT NAMES AND GENDER:
   - "canonicalName": The best, most complete name you can find (e.g., "Queen Elizabeth", "John Smith", "System", "Protagonist").
   - "variations": An array of ALL names used for this person (e.g., ["John Smith", "John", "Mr. Smith"]). MUST include the canonicalName itself!
   - "gender": MUST be exactly one of these three English words: "male", "female", or "unknown".
     * If pronouns are he/him/his -> "male"
     * If pronouns are she/her/hers -> "female"
     * "System" is always -> "female"
     * If absolutely no clue -> "unknown"
     * NEVER translate the gender words.

5. MERGING VARIATIONS:
   - If "The Dark Lord" and "Azaroth" are clearly the exact same person speaking, put both in the "variations" array of one character.

6. AGGRESSIVE CHARACTER EXTRACTION:
   - CRITICAL: Extract EVERY named character who speaks, even mentors, shopkeepers, or background characters.
   - Do NOT ignore secondary characters who speak frequently to the protagonist.
   - If they have dialogue, they MUST be extracted.
   - CRITICAL: Extract EVERY named character who speaks, even mentors, shopkeepers, or background characters. If they have dialogue, they MUST be extracted.

Write your reasoning inside the JSON "reasoning" field as terse drafts (max 5 words per step). Use shorthand: paragraph numbers, speaker codes, arrow notation. Skip obvious cases. Only note ambiguous or corrected items.
Shorthand: "N: speaker(code)" for found characters, "voc" for vocatives to skip.
""";

    public const string ExtractSchemaText = """
{
  "reasoning": "Short step-by-step thinking here (or null)",
  "characters": [
    {
      "canonicalName": "Best Name",
      "variations": ["Best Name", "Other Name", "Title"],
      "gender": "male"
    }
  ]
}
""";

    public static IReadOnlyList<OnlinePromptExample> GetExtractExamples() =>
    [
        new(
            """
John smiled. "Good morning, Mary!"
"Morning," she replied.
""".Trim(),
            """
{
  "reasoning": "John(beat). Mary('she replied'). Mary voc-listener.",
  "characters": [
    {
      "canonicalName": "John",
      "variations": ["John"],
      "gender": "male"
    },
    {
      "canonicalName": "Mary",
      "variations": ["Mary"],
      "gender": "female"
    }
  ]
}
""".Trim(),
            "(EN/Simple)"),
        new(
            """
"Watch out, Captain!" shouted the guard.
I grabbed my sword. "Thanks."
[Level Up! You have reached Level 5.]
""".Trim(),
            """
{
  "reasoning": "Guard(shout). Protag('I'). Captain voc-only. System(bracket).",
  "characters": [
    {
      "canonicalName": "Guard",
      "variations": ["Guard", "the guard"],
      "gender": "unknown"
    },
    {
      "canonicalName": "Protagonist",
      "variations": ["Protagonist"],
      "gender": "unknown"
    },
    {
      "canonicalName": "System",
      "variations": ["System"],
      "gender": "female"
    }
  ]
}
""".Trim(),
            "(EN/SystemAndFirstPerson)"),
        new(
            """
"John, come here!" said Mary.
"Right away," John replied.
"Have you seen Marcus?" Mary asked.
John shook his head. "No, not since yesterday."
""".Trim(),
            """
{
  "reasoning": "Mary(tag q1,q3). John(tag q2, beat q4). John voc-q1. Marcus voc-only, skip.",
  "characters": [
    {
      "canonicalName": "Mary",
      "variations": ["Mary"],
      "gender": "female"
    },
    {
      "canonicalName": "John",
      "variations": ["John"],
      "gender": "male"
    }
  ]
}
""".Trim(),
            "(EN/VocativeTrap)"),
        new(
            """
The old wizard raised his staff. "You shall not pass!"
"No!" cried Galdor. "He's too strong!"
"Don't worry," the wizard said calmly. "I have faced worse."
[Warning: Dark Magic Detected!]
""".Trim(),
            """
{
  "reasoning": "Wizard(beat+tag, 2x, his→M). Galdor(cried). System(bracket→F). 'He'=wizard, not voc.",
  "characters": [
    {
      "canonicalName": "Wizard",
      "variations": ["Wizard", "the wizard", "the old wizard"],
      "gender": "male"
    },
    {
      "canonicalName": "Galdor",
      "variations": ["Galdor"],
      "gender": "unknown"
    },
    {
      "canonicalName": "System",
      "variations": ["System"],
      "gender": "female"
    }
  ]
}
""".Trim(),
            "(EN/GenderAndVariations)"),
    ];

    public static IReadOnlyList<OnlinePromptMessage> BuildExtractPrompt(string textBlock, bool repeatPrompt = false)
    {
        string systemBody = PromptTopology.AssembleSystemPrompt(
            ExtractRole,
            PromptTopology.FormatExamples(GetExtractExamples()));
        string constraints = PromptTopology.AssembleUserConstraints(ExtractRules, ExtractSchemaText);
        string user =
            "<input_text>\n"
            + textBlock
            + "\n</input_text>\n\nExtract all speakers from the text above.\nRemember:\n"
            + "- Only extract characters who ACTUALLY speak/communicate.\n"
            + "- People spoken TO are not speakers.\n"
            + "- \"gender\" must strictly be \"male\", \"female\", or \"unknown\".";
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }
}
