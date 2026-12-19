namespace StoneText.App.Analysis.Online;

/// <summary>
/// Stage 1: reads one chapter block as keyed utterance lines plus bare narration, finds only the
/// characters who actually speak, think, or emit system text, and assigns each keyed utterance
/// line to a block-local speaker. Later stages consume the local speakers and assignments.
/// </summary>
public static class StageOnePrompt
{
    public const string Role = """
stage 1: find only the characters who actually **speak**, **think**, or emit **system text** in <lines>, then assign each keyed line.

method:
* read <lines> in order; a "[key]" line is a candidate (a character utterance "S#"/"U", or narrator text "N"); unkeyed lines and <prev> are context only.
* use local ids "S1", "S2", ... in first-appearance order; "U" is an unidentifiable voice with no name or role; "N" is narrator-coded non-utterance text; neither "U" nor "N" appears in "speakers".
* **scare quotes** (single or double, e.g. "‘home’"), quoted fragments **embedded** in a narration sentence, titles, signs, labels, screen or search text, written text, epigraphs and remembered sayings, author notes, non-system brackets, bracketed terms inside narration (stat or skill names like "[Stamina]"), and narrative emphasis -> **"N"**, even when the line names a character or "I"; a standalone bracketed system notice, real speech, or direct inner thought -> their speaker or "System".
* exclude mentioned-only names, vocatives, possessives, and names quoted inside another's speech; never merge distinct scene speakers.
* mark "proper" true for personal proper names (even for the "I" narrator); roles, bare ranks or titles, descriptions, crowds, "Protagonist", and system labels are false.
""";

    public const string Rules = """
## What counts as a speaker
* character who speaks, thinks, or emits system text in <lines> -> declare as a local speaker "S#".
* mentioned-only name, vocative ("Ajax, hold the gate."), possessive ("Grant's sword"), or name inside another speaker's quote -> context only, outside speakers and aliases.
* distinct speakers in a scene -> keep each as its own "S#" entry; never merge an addressee or role into the narrator or another speaker.
* unnamed role, profession, or crowd -> declare its own "S#" speaker with "proper" false (never send a named role to "U"): capitalize a **standalone** role noun ("Manager", "Guard", "Captain"), and keep source casing on descriptive or possessive phrases ("the tall guard", "Grant's father").
* unidentifiable voice with no name or role in the text (e.g., "someone barked" or untagged speech) -> assign **"U"**.
* system, interface, quest, status, or alert notice -> declare its emitting label (or "System"); telepathy and ordinary inner thoughts -> thinker speaker, never "System".

## Local ids and assignments
* **every** keyed line ("[key] text") -> map to one code ("S#", "U", or "N"); never omit a keyed line.
* unkeyed lines and <prev> -> context only, outside assignments and speakers.
* **scare quote**, quoted term, title, sign, written text, author note, non-system bracket, or italicized narrative emphasis (even naming a character or "I", or using indirect verbs like "thought/felt/knew/realized") -> **"N"**.
* a quoted fragment **embedded** in a narration sentence (the sentence runs on outside the marks, the quote is its object, name, label, or search term, or the quote is one word or a short phrase rather than a full utterance) -> **"N"**, even when the same sentence carries "I", "my", or a character name; single quotes scare the same way ("‘home’").
* a bracketed term inside narration ("her [Stamina]", "his [System]") -> **"N"**; a bracketed notice standing alone as its own line ("[Alert: ...]") -> the system speaker.
* a whole-line quote with no scene addressee, speech tag, or answering line in the block (epigraph, proverb, remembered generic saying, or words someone merely seemed to say) -> **"N"**; real dialogue is addressed to someone in the scene or tagged in the block.
* **direct spoken dialogue**, **direct inner monologue** (quoted or standalone italicized thought), or **system notice** -> assign to the speaking, thinking, or system speaker (or "U" if unidentifiable).
* a standalone italicized full sentence or paragraph -> its thinker; a few emphasized words inside a narration sentence -> **"N"**.
* adjacent speech tag or action beat -> use it to identify the keyed line's speaker.

## Cast hints
* <known_cast>, <recent_cast>, and <scene_cast> -> naming hints only; never assign narration or another named speaker to a cast name without evidence in <lines> or <prev>.
* first-person "I" -> when <lines>, <prev>, or the block's cast context identifies the narrator's personal name, use that name for the "I" speaker; emit "Protagonist" only when the narrator stays unnamed.

## Speaker fields
* "name": the speaker's **primary personal name** most used in speech tags and narration, keeping exact source script and spelling (preserve an established multi-word full name rather than dropping its first or last part; leave a rare one-off surname in "aliases").
* rank, honorific, or title prefix (e.g., "Captain", "Princess") -> omit prefix from "name" and list the titled form in "aliases".
* "aliases": other personal names, rarer surnames, or titled forms for the same speaker, excluding "name".
* "gender": strictly "male", "female", or "unknown".
* "age": strictly "child", "young", "adult", "elderly", or "unknown" (the apparent age bucket the text evidences; "unknown" when it evidences none).
* "viewpoint": true only for the first-person "I" narrator of the block, otherwise false.
* "proper": true for a personal proper name or an established capitalized family moniker used as a character's name (e.g., "Keith", "Grant", "Mom"), even for the "I" narrator; false for an unnamed role, profession, bare rank or title ("Manager", "Captain", "Guard", "Onlookers"), "Protagonist", and system labels.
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
      "age": "adult",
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

* ids "S1", "S2", ... are block-local; "U" and "N" never appear in "speakers".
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
      "age": "adult",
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
        new(
            """
Mara set her shoulder to the gate.
[k1] He still thought of the junkyard as ‘home’, though the word rang false.
[k2] Her [Stamina] was still high, so she reached for the latch.
[k3] *Not past this gate. Not tonight.*
[k4] “Hold the gate,” Mara said.
[k5] The tag under the latch read “151 West 101.”
""".Trim(),
            """
{
  "reasoning": null,
  "speakers": [
    {
      "id": "S1",
      "name": "Mara",
      "aliases": [],
      "gender": "female",
      "viewpoint": false,
      "proper": true
    }
  ],
  "assignments": {
    "k1": "N",
    "k2": "N",
    "k3": "S1",
    "k4": "S1",
    "k5": "N"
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
