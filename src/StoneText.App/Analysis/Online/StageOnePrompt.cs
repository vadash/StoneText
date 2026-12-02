namespace StoneText.App.Analysis.Online;

/// <summary>
/// Stage 1: reads one chapter block as keyed utterance lines plus bare narration, finds only the
/// characters who actually speak, think, or emit system text, and assigns each keyed utterance
/// line to a block-local speaker. Later stages consume the local speakers and assignments.
/// </summary>
public static class StageOnePrompt
{
    public const string Role = """
stage 1: find only the characters who actually **speak**, **think**, or emit **system text** in <lines>, then assign each keyed line to its local speaker.

method:
* read <lines> in order; a "[key]" line is a candidate: a character utterance ("S#" / "U") or narrator text ("N"); a bare line is narration context.
* a keyed line may mix narration with speech; assign it to the character who speaks, thinks, or emits the system text.
* use local ids "S1", "S2", ... in first-appearance order; "U" means an unidentifiable speaker whose text has no speech tag, name, or role; "N" means narrator-coded non-utterance text.
* "N" never appears in "speakers"; **scare quotes**, titles, signs, written text, author notes, and non-system brackets are "N" even when the line names a character or "I"; real speech, thought, or system text -> its speaker or "System", never "N".
* "System" is only a system, interface, quest, or status notice. Telepathy and ordinary thoughts belong to the thinker, never to "System".
* a mentioned-only name, a vocative, a possessive, or a name inside another speaker's quote is not a speaker and not an alias.
* merge obvious aliases of one speaker into one entry; keep "name" as the best proper name and omit it from "aliases"; never merge distinct speakers.
* mark "proper" true whenever "name" is a real personal proper name, even for the "I" viewpoint narrator; roles, descriptions, crowds, "Protagonist", and system labels are false.
""";

    public const string Rules = """
## What counts as a speaker
* a character who speaks, thinks, or emits system text in <lines> -> include as a local speaker.
* mentioned-only names -> skip; they are neither speakers nor aliases.
* vocatives inside a quote ("Ajax, hold the gate.") -> skip the addressed name.
* possessives ("Grant's sword") -> skip the owner name unless that character also speaks or thinks.
* names inside another speaker's quote -> skip; quoting a name does not make that name a speaker.
* an unnamed role, profession, kinship label, or crowd -> declare its own "S#" speaker with "proper" false (never send a named role to "U"): capitalize a **standalone** role label ("Manager", "Guard", "Paramedic", "Lawyer"), and keep natural lowercase on possessive or descriptive phrases ("Mara's father", "Mara's mother", "the tall guard").
* distinct speakers in a scene (including unnamed roles and kinship speakers like "Grandpa") -> keep each as its own "S#" speaker; never merge an unnamed role or addressee into the narrator or another speaker.
* "U" is only for an unidentifiable voice with no name, title, or role in the text (e.g., "someone barked" or untagged speech).
* system, interface, quest, or status notices -> include the emitting label as a speaker; that label is "System" only for such notices. Telepathy and ordinary thoughts belong to the thinker, never to "System".

## Local ids and assignments
* local ids -> "S1", "S2", ... in first-appearance order; "U" means an unidentifiable speaker whose text has no speech tag, name, or role; "N" means narrator text; neither "U" nor "N" appears in "speakers".
* **every** keyed line ("[key] text") -> exactly one assignment: "S#" for an identified speaker, "U" for unidentifiable speech or thought, "N" for narrator text; never omit a keyed line.
* real speech, thought, or system notice -> its speaker or "System"; never "N".
* **scare quote**, quoted term, title, sign, written text, author note, non-system bracket, or italicized narrative emphasis (even naming a character or "I", or using "thought/felt/knew/realized" indirectly) -> **"N"**.
* direct spoken dialogue or direct inner monologue (quoted or standalone italicized thought) -> its speaker; narration that only mentions a quote, name, title, sign, or written text -> **"N"**.
* unkeyed line and <prev> -> context only, outside assignments and speakers.
* speech tag or action beat beside a keyed line -> use it to identify that line's speaker.

## Cast hints
* known-cast, recent-cast, and scene-cast lines -> naming hints only; never assign narration or another named character to a cast name without evidence in <lines> or <prev>.
* first-person "I" -> when <lines>, <prev>, or the block's cast context identifies the narrator's personal name, emit that full personal name for the "I" speaker; emit "Protagonist" only when the narrator stays unnamed.

## Speaker fields
* "name": the speaker's **primary personal name** as most often used in speech tags and narration (e.g., keep "Mara" when narration calls her Mara even if a full surname appears once; keep "Guar Shum" when the heading introduces the speaker that way), keeping exact source script and spelling; strip rank or honorific prefixes ("Princess", "Senior Brother", "Captain") into "aliases".
* "aliases": other personal names, rarer surnames, or titled forms for the same speaker, excluding "name".
* "gender": strictly "male", "female", or "unknown".
* "viewpoint": true only for the first-person "I" narrator of the block, otherwise false.
* "proper": true for a personal proper name or established kinship name used as that character's name (Keith, Grant, Grandpa), even for the "I" viewpoint narrator; false only for an unnamed role, profession, bare rank or title (Manager, Senior, Guard, Onlookers), "Protagonist", and system labels.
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
[v9] "On it, Majesty!" someone near the hatch barked.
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
[k2] I wasn’t a “hero,” just someone who kept moving.
[k3] I wiped *my* hands on the rag and left.
[k4] Grant realized *nobody* was coming back.
[k5] “Wait,” Lana said.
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
    "k4": "N",
    "k5": "S1"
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
