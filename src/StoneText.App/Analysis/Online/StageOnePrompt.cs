namespace StoneText.App.Analysis.Online;

/// <summary>
/// Stage 1: reads one chapter block as keyed utterance lines plus bare narration, finds only the
/// characters who actually speak, think, or emit system text, and assigns each keyed utterance
/// line to a block-local speaker. Later stages consume the local speakers and assignments.
/// </summary>
public static class StageOnePrompt
{
    public const string Role = """
stage 1: find only the characters who actually **speak**, **think**, or emit **system text** in <lines>, then assign each keyed utterance line to its local speaker.

method:
* read <lines> in order; a line that starts with "[key]" is an assignable utterance, and a bare line is narration context.
* a keyed line may mix narration with speech; assign it to the character who speaks, thinks, or emits the system text.
* use local ids "S1", "S2", ... in first-appearance order; "U" means an unknown or unnamed speaker, and "N" means narrator-coded non-utterance text.
* "N" never appears in "speakers". A keyed line with any real speech, thought, or system text always goes to that speaker or to the System label, never to "N"; use "N" only for a marker that is not an utterance: scare quotes, titles, signs, written text, author notes, or non-system brackets. A pair of quote marks around a single word or short term inside an otherwise unquoted sentence is a scare quote; that line is "N" unless the same line also contains real dialogue in quotation marks. A keyed sentence that only mentions a quoted name, term, title, sign, or written text inside ordinary narration is "N", even when the sentence names or concerns the viewpoint character, and even in first-person narration. Scare quotes inside first-person "I" narration are "N", not a speaker id.
* a keyed line whose only quoted material is a scare quote has no utterance; assign it to "N", not to "U". "U" is only for real speech, thought, or system text whose speaker cannot be identified.
* "System" is only a system, interface, quest, or status notice. Telepathy and ordinary thoughts belong to the thinker, never to "System".
* a mentioned-only name, a vocative, a possessive, or a name inside another speaker's quote is not a speaker and not an alias.
* merge obvious aliases of one speaker into one entry; keep "name" as the best proper name and omit it from "aliases".
* mark "proper" true whenever "name" is a real personal proper name, even for the "I" viewpoint narrator; roles, descriptions, crowds, "Protagonist", and system labels are false.
""";

    public const string Rules = """
## What counts as a speaker
* a character who speaks, thinks, or emits system text in <lines> -> include as a local speaker.
* mentioned-only names -> skip; they are neither speakers nor aliases.
* vocatives inside a quote ("Ajax, hold the gate.") -> skip the addressed name.
* possessives ("Grant's sword") -> skip the owner name unless that character also speaks or thinks.
* names inside another speaker's quote -> skip; quoting a name does not make that name a speaker.
* an unnamed role, profession, description, or crowd that speaks -> include it, but its "proper" is false.
* system, interface, quest, or status notices -> include the emitting label as a speaker; that label is "System" only for such notices. Telepathy and ordinary thoughts belong to the thinker, never to "System".

## Local ids and assignments
* local speaker ids -> "S1", "S2", ... in first-appearance order; "U" is reserved for an unknown or unnamed speaker and never appears in "speakers"; "N" is reserved for narrator-coded non-utterance text and never appears in "speakers".
* keyed line ("[key] text") -> assign its key to the local speaker id, to "U" when a speaker speaks but cannot be identified, or to "N" when the line carries no utterance at all.
* precedence: a keyed line with any real speech, thought, or system text always goes to that speaker or the System label, never to "N"; "N" is only for a marker that is not an utterance: scare quotes, titles, signs, written text, author notes, or non-system brackets.
* a keyed sentence that only mentions a quoted name, term, title, sign, or written text inside ordinary narration is "N", even when the sentence names or concerns the viewpoint character, and even in first-person narration. A keyed sentence with real speech, thought, or system text still goes to that speaker or to "System".
* a pair of quote marks around a single word or short term inside an otherwise unquoted sentence is a scare quote; that line is "N" unless the same line also contains real dialogue in quotation marks. Real speech, thought, or system text still wins.
* a keyed line whose only quoted material is a scare quote has no utterance -> assign it to "N", not to "U"; "U" is only for real speech, thought, or system text whose speaker cannot be identified.
* scare quotes inside first-person "I" narration go to "N", not to a speaker id and not to "U".
* line without a key -> context only; never an assignment target and never a source of a speaker.
* narrative sentence with a scare quote, quoted term, title, sign, written text, or italicized narrative emphasis (even naming a character or "I", or using "thought/felt/knew/realized" indirectly) -> **"N"**.
* direct spoken dialogue, direct inner monologue (quoted or standalone italicized thought), or system notice -> assign to the speaking, thinking, or system character.
* a keyed line with no identifiable speaker -> assign its key to "U"; never omit a keyed line from "assignments".
* narration may identify a speaker through a speech tag or action beat; use it to assign the adjacent keyed line.

## Cast hints
* known-cast, recent-cast, and scene-cast lines list nearby speaker names and genders -> naming hints only, never force-fits; use a listed name only when <lines> or <prev> confirms it. A narration line is never assigned to a cast name just because the cast lists it.
* first-person "I" -> when <lines>, <prev>, or cast hints confirm the narrator's personal name, emit that core name (and merge "I" into that speaker); emit "Protagonist" only when the narrator stays unnamed.

## Speaker fields
* "name": core personal name in the exact source script and spelling; honorific or rank prefixes ("Dr.", "Princess", "Senior Brother") -> titled form in "aliases"; full given+surname shown in the heading or <lines> ("Guar Shum") -> full name in "name".
* "aliases": other personal names or titled forms for the same speaker, excluding "name".
* "gender": strictly "male", "female", or "unknown".
* "viewpoint": true only for the first-person "I" narrator of the block, otherwise false.
* "proper": true for a personal proper name or established kinship name used as that character's name (Keith, Grant, Grandpa), even for the "I" viewpoint narrator; false only for an unnamed role, profession, bare rank or title (Manager, Senior, the guard, Onlookers), "Protagonist", and system labels.
""";

    public const string SchemaText = """
{
  "reasoning": null,
  "speakers": [
    {
      "id": "S1",
      "name": "Best Name",
      "aliases": ["Other Name", "Titled Name"],
      "gender": "male",
      "viewpoint": false,
      "proper": true
    }
  ],
  "assignments": {
    "k7": "S1",
    "v9": "U",
    "p2": "N"
  }
}

* **speakers**: only characters who actually speak, think, or emit system text in <lines>; "U" and "N" are never declared here.
* **assignments**: every keyed line maps to a local speaker id, "U", or "N"; never omit a keyed line. A line with real speech, thought, or system text never maps to "N".
* **ids**: "S1", "S2", ... are block-local; never reuse a roster id or invent a name.
""";

    public static IReadOnlyList<OnlinePromptExample> GetExamples() =>
    [
        new(
            """
[k7] "Almost," Grant replied, checking the green indicator.
Grant folded his hands in his lap.
[3q] "Tell Ajax to hold the outer gate."
[v9] "On it, Majesty!" a guard near the hatch barked.
[m2] [Alert: Docking Bay 4 Pressurized]
[p2] The sign above the hatch read “CLOSED.”
""".Trim(),
            """
{
  "reasoning": null,
  "speakers": [
    {
      "id": "S1",
      "name": "Grant",
      "aliases": [],
      "gender": "male",
      "viewpoint": false,
      "proper": true
    },
    {
      "id": "S2",
      "name": "Alert",
      "aliases": [],
      "gender": "female",
      "viewpoint": false,
      "proper": false
    }
  ],
  "assignments": {
    "k7": "S1",
    "3q": "S1",
    "v9": "U",
    "m2": "S2",
    "p2": "N"
  }
}
""".Trim(),
            "(EN/StageOne)"),
        new(
            """
[k1] Mara stared at the “manuals” on the desk.
[k2] I walked past the “Closed” sign.
[k3] Grant realized *nobody* was coming back.
[k4] “Wait,” Lana said.
""".Trim(),
            """
{
  "reasoning": null,
  "speakers": [
    {
      "id": "S1",
      "name": "Lana",
      "aliases": [],
      "gender": "female",
      "viewpoint": false,
      "proper": true
    }
  ],
  "assignments": {
    "k1": "N",
    "k2": "N",
    "k3": "N",
    "k4": "S1"
  }
}
""".Trim(),
            "(EN/StageOne)"),
    ];

    /// <summary>
    /// Renders one keyed line as "[key] text" and one narration line as its bare text. A block
    /// with no keyed lines renders as all bare narration, because the runner decides what to send.
    /// </summary>
    public static string FormatLines(IReadOnlyList<KeyedSentence> sentences) =>
        string.Join(
            "\n",
            sentences.Select(sentence => sentence.Key is null
                ? sentence.Text
                : "[" + sentence.Key + "] " + sentence.Text));

    public static IReadOnlyList<OnlinePromptMessage> BuildMessages(
        ChapterBlock block,
        StageOneCastContext? castContext = null,
        bool repeatPrompt = false)
    {
        ArgumentNullException.ThrowIfNull(block);
        string systemBody = PromptTopology.AssembleSystemPrompt(
            Role,
            PromptTopology.FormatExamples(GetExamples()));
        List<string> sections = [];
        string knownCast = FormatCast("known_cast", castContext?.KnownCast);
        if (knownCast.Length > 0)
        {
            sections.Add(knownCast);
        }

        string recentCast = FormatCast("recent_cast", castContext?.RecentCast);
        if (recentCast.Length > 0)
        {
            sections.Add(recentCast);
        }

        string sceneCast = FormatCast("scene_cast", castContext?.SceneCast);
        if (sceneCast.Length > 0)
        {
            sections.Add(sceneCast);
        }

        string previousContext = PromptTopology.FormatOverlapContext(block.OverlapSentences);
        if (previousContext.Length > 0)
        {
            sections.Add(previousContext);
        }

        sections.Add("<lines>\n" + FormatLines(block.Sentences) + "\n</lines>");
        string user = string.Join("\n\n", sections)
            + "\n\n"
            + PromptTopology.AssembleUserConstraints(
                Rules,
                SchemaText,
                executionTrigger: PromptTopology.ExecutionTriggerNoReasoning);
        return PromptTopology.BuildMessages(systemBody, user, repeatPrompt);
    }

    private static string FormatCast(string tag, IReadOnlyList<StageOneCastSpeaker>? speakers)
    {
        if (speakers is null || speakers.Count == 0)
        {
            return string.Empty;
        }

        return "<" + tag + ">\n"
            + string.Join(
                "\n",
                speakers.Select(speaker =>
                {
                    string line = "* " + speaker.Name + ", " + speaker.Gender;
                    return speaker.Aliases.Count > 0
                        ? line + " (aliases: " + string.Join(", ", speaker.Aliases) + ")"
                        : line;
                }))
            + "\n</" + tag + ">";
    }
}
