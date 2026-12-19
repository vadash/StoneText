namespace StoneText.App.Analysis.Online;

/// <summary>
/// Stage 1: reads one chapter block as keyed utterance lines plus bare narration, finds only the
/// characters who actually speak, think, or emit system text, and assigns each keyed utterance
/// line to a block-local speaker. Later stages consume the local speakers and assignments.
/// </summary>
public static class StageOnePrompt
{
    public const string Role = """
stage 1: identify only the speakers who actually **speak**, **think directly**, or emit a **standalone system notice** in <lines>, then assign each keyed "[key]" line.

core rules:
* **utterance ("S#" or "U")**: direct spoken dialogue, direct inner monologue (quoted or standalone italicized thought), or a standalone system/interface/status notice.
* **narrator ("N")**: narration containing scare quotes (single or double), a short quoted term/title/label embedded inside a narration sentence, an inline bracketed game/stat term inside narration, a sign or written label, an epigraph or generic proverb, or a few emphasized italic words inside narration. Even in first-person ("I") or close third-person narration, these are **"N"**, never a character.
* **ids**: block-local "S1", "S2", ... in first-appearance order; "U" = unidentifiable voice with no name or role; "N" = narrator non-utterance. Never put "U" or "N" in "speakers".
""";

    public const string Rules = """
## Speakers
* Declare only characters who actually speak, think directly, or emit system text in <lines>. Never declare mentioned-only names, vocatives ("Rex, lock the door"), possessives ("Kael's coat"), or names merely mentioned inside another character's speech.
* Keep distinct speakers separate; never merge two speakers in the same scene.
* **Name resolution**: if a speaker first appears as a role ("the guard", "the clerk") and is given a personal name later in <lines>, use that personal name as "name" ("proper": true) and list the role/titled form in "aliases".
* **Family monikers**: established capitalized family names used directly as a character's name ("Mom", "Dad", "Grandpa", "Grandma") keep that moniker as "name" with "proper": true rather than rewriting it as a possessive phrase.
* Unnamed role, profession, or crowd with no personal name in <lines> -> declare as "S#" with "proper": false (never send a named role to "U"): strip leading articles or first-person possessives from standalone role nouns and capitalize them ("the guard" -> "Guard", "my lawyer" -> "Lawyer", "my father-in-law" -> "Father-in-law"), while keeping source casing on descriptive or named-character possessive phrases ("the tall guard", "Tessa's uncle").
* Truly unidentifiable voice with no name or role ("someone shouted", untagged crowd) -> assign "U".
* **System notices**: declare any standalone system, interface, quest, status, alert, or skill/trait box as ONE speaker: "name": "System", "gender": "unknown", "age": "unknown", "proper": false. Telepathy and character thoughts belong to the thinker, never "System".

## Assignments
* Map **every** keyed "[key]" line in <lines> to "S#", "U", or "N". Never omit a keyed line. Never assign unkeyed lines or <prev> lines.
* **Narrator "N" vs utterance**:
  - Embedded scare quote, short quoted phrase, label, title, or screen button inside a narration sentence -> "N" (even when "I", "my", or a character name is in the sentence).
  - Inline bracketed term inside a narration sentence -> "N" (neither the POV character nor "System").
  - Sign, address/plate text, epigraph, proverb, or a few italicized emphasis words inside narration -> "N".
  - Direct spoken dialogue (including recalled dialogue in quotes), direct standalone italic thought, or standalone system box -> its speaker ("S#" or "U").
* **Turn tracking**: check every line for explicit speech tags ("he says", "Tessa replied"), pronoun gender, vocatives/addressees (speaking TO someone means that addressee is NOT the speaker), and adjacent action beats. Do not blindly alternate S1/S2 when a speaker continues or an action beat changes the turn.
* **Cast hints** (<known_cast>, <recent_cast>, <scene_cast>): naming hints only. Entries tagged "viewpoint" mark the first-person "I" narrator; use that personal name for the "I" speaker when evidenced in <lines>, <prev>, or cast context, and use "Protagonist" only when unnamed.

## Speaker fields
* "name": primary personal name most used in tags and narration, exact source script and spelling. Omit rank/title prefix ("Captain", "Doctor", "Princess") from "name" and list the titled form in "aliases". Keep an established multi-word full name when used consistently.
* "aliases": other personal names, rarer surnames, or titled forms for the same speaker, excluding "name".
* "gender": strictly "male", "female", or "unknown".
* "age": strictly "child", "young", "adult", "elderly", or "unknown" (required on every speaker).
* "viewpoint": true only for the first-person "I" narrator of the block, else false.
* "proper": true for personal proper names and established capitalized family monikers; false for unnamed roles, professions, bare titles, "Protagonist", and "System".
""";

    public const string SchemaText = """
{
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

    public const string GroundedSchemaText = """
{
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
  "assignments": [
    {"k": "k7", "t": "speech", "c": "Kael replied", "s": "S1"},
    {"k": "v9", "t": "speech", "c": "someone yelled", "s": "U"},
    {"k": "p2", "t": "narration", "c": "sign text", "s": "N"}
  ]
}

* Output one array element per keyed "[key]" line in <lines> in reading order.
* "k": exact line key from <lines>.
* "t": strictly "speech", "thought", "system", or "narration".
* "c": short 2-5 word textual cue from that line or adjacent beat (speech tag, addressee, action beat, or narrator cue like "scare quote" / "inline bracket" / "sign text").
* "s": speaker id "S#", "U", or "N" ("narration" always maps to "N").
""";

    public static IReadOnlyList<OnlinePromptExample> GetExamples(bool grounded = false) =>
    [
        new(
            Example1Input.Trim(),
            ExampleOutput(
                Example1Speakers,
                grounded ? Example1GroundedAssignments : Example1FlatAssignments),
            "(EN/StageOne)"),
        new(
            Example2Input.Trim(),
            ExampleOutput(
                Example2Speakers,
                grounded ? Example2GroundedAssignments : Example2FlatAssignments),
            "(EN/StageOne)"),
        new(
            Example3Input.Trim(),
            ExampleOutput(
                Example3Speakers,
                grounded ? Example3GroundedAssignments : Example3FlatAssignments),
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
        bool repeatPrompt = false,
        bool grounded = false)
    {
        ArgumentNullException.ThrowIfNull(block);
        string systemBody = PromptTopology.AssembleSystemPrompt(
            Role,
            PromptTopology.FormatExamples(GetExamples(grounded)));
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
                grounded ? GroundedSchemaText : SchemaText,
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
                    if (speaker.Viewpoint)
                    {
                        line += ", viewpoint";
                    }

                    return speaker.Aliases.Count > 0
                        ? line + " (aliases: " + string.Join(", ", speaker.Aliases) + ")"
                        : line;
                }))
            + "\n</" + tag + ">";
    }

    private static string ExampleOutput(string speakers, string assignments) =>
        "{\n  \"speakers\": [\n" + speakers + "\n  ],\n  \"assignments\": " + assignments + "\n}";

    private const string Example1Input = """
[k7] "Almost ready," Kael replied, checking the brass gauge.
Kael folded his arms and looked at the doorway.
[3q] "Tell Rex to seal the lower hatch."
[v9] "Right away, Captain!" someone in the corridor yelled.
[m2] [Notice: Airlock Pressure Stable]
[p2] A faded stencil on the bulkhead read “DECK 4.”
""";

    private const string Example1Speakers = """
    {
      "id": "S1",
      "name": "Kael",
      "aliases": [
        "Captain Kael"
      ],
      "gender": "male",
      "age": "adult",
      "viewpoint": false,
      "proper": true
    },
    {
      "id": "S2",
      "name": "System",
      "aliases": [],
      "gender": "unknown",
      "age": "unknown",
      "viewpoint": false,
      "proper": false
    }
""";

    private const string Example1FlatAssignments = """
{
    "k7": "S1",
    "3q": "S1",
    "v9": "U",
    "m2": "S2",
    "p2": "N"
  }
""";

    private const string Example1GroundedAssignments = """
[
    {"k": "k7", "t": "speech", "c": "Kael replied", "s": "S1"},
    {"k": "3q", "t": "speech", "c": "Kael continues", "s": "S1"},
    {"k": "v9", "t": "speech", "c": "someone yelled", "s": "U"},
    {"k": "m2", "t": "system", "c": "standalone notice", "s": "S2"},
    {"k": "p2", "t": "narration", "c": "bulkhead stencil", "s": "N"}
  ]
""";

    private const string Example2Input = """
[k1] I clicked “Inventory” and scrolled past the dusty gear.
[k2] Calling it a “shortcut” was generous, since the bridge was half gone.
[k3] I dusted *my* boots off and stepped inside.
[k4] Tessa knew *no one* would check the cellar.
[k5] “Careful,” Tessa whispered.
[k6] “Keep your head down, Kael.”
""";

    private const string Example2Speakers = """
    {
      "id": "S1",
      "name": "Tessa",
      "aliases": [],
      "gender": "female",
      "age": "adult",
      "viewpoint": false,
      "proper": true
    }
""";

    private const string Example2FlatAssignments = """
{
    "k1": "N",
    "k2": "N",
    "k3": "N",
    "k4": "N",
    "k5": "S1",
    "k6": "S1"
  }
""";

    private const string Example2GroundedAssignments = """
[
    {"k": "k1", "t": "narration", "c": "UI button label", "s": "N"},
    {"k": "k2", "t": "narration", "c": "scare quote", "s": "N"},
    {"k": "k3", "t": "narration", "c": "italic emphasis", "s": "N"},
    {"k": "k4", "t": "narration", "c": "italic emphasis", "s": "N"},
    {"k": "k5", "t": "speech", "c": "Tessa whispered", "s": "S1"},
    {"k": "k6", "t": "speech", "c": "Tessa to Kael", "s": "S1"}
  ]
""";

    private const string Example3Input = """
Orin leaned against the stone arch.
[k1] She still called the old tower ‘safe’, though the roof leaked in every storm.
[k2] With her [Focus] nearly spent, the [Barrier] could fail at any moment.
[k3] *Just hold on until dawn. Only an hour left.*
[k4] “Open the shutters,” Orin said.
[k5] The brass plaque beside the door read “Ward 12.”
""";

    private const string Example3Speakers = """
    {
      "id": "S1",
      "name": "Orin",
      "aliases": [],
      "gender": "female",
      "age": "young",
      "viewpoint": false,
      "proper": true
    }
""";

    private const string Example3FlatAssignments = """
{
    "k1": "N",
    "k2": "N",
    "k3": "S1",
    "k4": "S1",
    "k5": "N"
  }
""";

    private const string Example3GroundedAssignments = """
[
    {"k": "k1", "t": "narration", "c": "scare quote", "s": "N"},
    {"k": "k2", "t": "narration", "c": "inline brackets", "s": "N"},
    {"k": "k3", "t": "thought", "c": "Orin standalone italic", "s": "S1"},
    {"k": "k4", "t": "speech", "c": "Orin said", "s": "S1"},
    {"k": "k5", "t": "narration", "c": "plaque text", "s": "N"}
  ]
""";
}
