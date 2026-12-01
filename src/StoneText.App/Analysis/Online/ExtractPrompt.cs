namespace StoneText.App.Analysis.Online;

/// <summary>
/// The extract stage: finds every character who speaks, thinks, or sends a system
/// message in a text block. Goal first, method second; constraints and schema sit at the end.
/// </summary>
public static class ExtractPrompt
{
    public const string ExtractRole = """
goal: find every character who **speaks**, **thinks**, or emits a **system message** in the story text, then format them into a strict JSON "characters" array.

method:
* scan the input for spoken dialogue, internal thoughts, telepathy, and system alerts.
* identify the **active speaker** or **thinker** for each utterance, including secondary or minor speakers.
* merge **obvious aliases** of one speaker into a single entry.
""";

    public const string ExtractRules = """
## Speech detection
when scanning for utterances, include these markers:
* quotes ("Hello", 'Hi', <<Привет>>, „Hallo")
* game system brackets ([Level Up!], [Quest])
* telepathy angle brackets (<Can you hear me?>)
* internal thoughts in asterisks (*I must run*)

## Speaker resolution
* when speech verbs sit near quotes (said, asked, replied), assign the **named actor** ("Hi," John said assigns John).
* when action beats sit beside quotes, assign the **acting character** (Sarah nodded. "Yes." assigns Sarah).
* when first-person narration speaks ("I said", "I asked"), assign **Protagonist**.
* when a game bracket message appears ([Level Up!]), assign **System**.
* when a character thinks (*I must run*), extract that **character** because thoughts share the spoken voice.
* when a group speaks in unison ("Kill the monster!" the crowd chanted), extract one **group entity** ("The Crowd", gender: "unknown").
* when secondary actors speak (shopkeepers, mentors, guards), extract every **named speaker**.

## Exclusions and substitutions
* mentioned-only names -> skip, extract **active speakers** only.
* extracting a vocative-only name inside quotes ("John, come here!" said Mary) -> extract **Mary** and skip John.
* environmental sound effects ([Bang!], *Crash*) -> skip.
* communicative vocalizations (grunts, screams, sighs, "hmm" used as a reply) -> extract the **speaker**.

## Fields and formatting
* **canonicalName**: most complete proper name ("Queen Elizabeth", "John Smith", "System", "Protagonist").
* **variations**: array of all proper names and titles for this person, always including canonicalName.
* bare pronouns, standalone honorifics, or generics in variations -> omit.
* when two labels clearly name one speaker ("The Dark Lord" and "Azaroth"), combine them into one entry's variations.
* **gender**: translating gender -> keep strictly "male", "female", or "unknown".
* **gender cues**: assign "male" for he him his, "female" for she her hers or "System", and "unknown" when unclear.
* **viewpoint**: when one character narrates as "I" in this block, set **viewpoint** to true for that entry only.
* **viewpoint fallback**: uncertain or third-person narration -> set **viewpoint** to false for all entries.

**reasoning**: when a speaker is ambiguous or corrected, write one terse note (max 5 words), otherwise set null.
""";

    public const string ExtractSchemaText = """
{
  "reasoning": null,
  "characters": [
    {
      "canonicalName": "Best Name",
      "variations": ["Best Name", "Other Name", "Title"],
      "gender": "male",
      "viewpoint": false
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
  "reasoning": null,
  "characters": [
    {
      "canonicalName": "John",
      "variations": ["John"],
      "gender": "male",
      "viewpoint": false
    },
    {
      "canonicalName": "Mary",
      "variations": ["Mary"],
      "gender": "female",
      "viewpoint": false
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
  "reasoning": null,
  "characters": [
    {
      "canonicalName": "Guard",
      "variations": ["Guard", "the guard"],
      "gender": "unknown",
      "viewpoint": false
    },
    {
      "canonicalName": "Protagonist",
      "variations": ["Protagonist"],
      "gender": "unknown",
      "viewpoint": true
    },
    {
      "canonicalName": "System",
      "variations": ["System"],
      "gender": "female",
      "viewpoint": false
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
  "reasoning": "Marcus voc-only, skip.",
  "characters": [
    {
      "canonicalName": "Mary",
      "variations": ["Mary"],
      "gender": "female",
      "viewpoint": false
    },
    {
      "canonicalName": "John",
      "variations": ["John"],
      "gender": "male",
      "viewpoint": false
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
  "reasoning": "He is wizard, not voc.",
  "characters": [
    {
      "canonicalName": "Wizard",
      "variations": ["Wizard", "the wizard", "the old wizard"],
      "gender": "male",
      "viewpoint": false
    },
    {
      "canonicalName": "Galdor",
      "variations": ["Galdor"],
      "gender": "unknown",
      "viewpoint": false
    },
    {
      "canonicalName": "System",
      "variations": ["System"],
      "gender": "female",
      "viewpoint": false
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
            "<text>\n"
            + textBlock
            + "\n</text>\n\n"
            + "goal: extract every **active speaker** from <text>.\n"
            + "* include only characters who actually **speak**, **think**, or emit a **system message**.\n"
            + "* characters merely addressed or mentioned -> skip.\n"
            + "* **gender**: strictly \"male\", \"female\", or \"unknown\".\n"
            + "* **viewpoint**: true only for the first-person \"I\" narrator in <text>, otherwise false.";
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }
}
