namespace StoneText.App.Analysis.Online;

/// <summary>
/// The assign stage: maps bracketed sentence keys to short speaker codes from the roster.
/// Goal first, method second; constraints and schema sit at the end.
/// </summary>
public static class AssignPrompt
{
    public const string AssignRole = """
goal: map every keyed line in <lines> that contains **dialogue**, **thought**, or a **system message** to its **speaker code** from <roster>.

method:
* read <roster> for speaker codes, gender tags, aliases, and viewpoint notes.
* read <prev> as read-only scene context, then track turns through <lines>.
* each keyed line starts with "[key]" (2 or 3 shuffled lowercase base36 chars carrying no order).
* unkeyed "(narration)" lines provide tracking context only.
* output a JSON object mapping each dialogue, thought, or system key to its uppercase **speaker code**.
""";

    public const string AssignRules = """
## Context and exclusions
* lines marked "(narration)" in <lines> -> omit, tracking context only.
* lines inside <prev> -> read-only context, omit their keys from output.
* pure narration naming a character -> omit, assign speech, thought, or system text only.
* game messages in brackets ([Level Up!]) -> assign the **System** code.

## Explicit evidence priority
* **tags outrank guesses**: when a speech tag names a speaker ("said X", "she said", "I said"), assign that **tagged speaker**.
* **pronoun tags**: swapping a third-person "she said" tag to Protagonist -> keep the **tagged female speaker**.
* **directives belong to issuer**: attributing orders, demands, threats, or questions ("Explain.", "Leave us.") to the listener -> assign the **issuer**.
* **second person**: attributing "you" or "your" to the addressed listener -> assign the **other party** who is speaking.
* **first person**: when "I", "me", or "my" appears inside quotes, assign the **quote's speaker** (self-answers keep that speaker).
* **action beats**: when an action beat sits beside a quote (Mary smiled. "Welcome."), assign the **acting character**.
* **tag vs beat**: when a speech tag conflicts with an action beat, the **speech tag** wins.
* **vocative trap**: assigning a vocative name inside quotes ("John, run!") as speaker -> verify the **tag** or **directive** and assign the issuer.
* **protagonist restraint**: defaulting to Protagonist without "I", "me", "my", or a tag -> assign via **tag** or **directive** evidence instead.

## Turn flow and mixed paragraphs
* **turn continuation**: when no tag, beat, address, or handoff shifts the turn, keep the **current speaker** across adjacent spoken or thought lines (continuity wins ties).
* **paragraph unity**: one speech tag governs all quotes in its paragraph, so an inner pronoun ("I", "my") yields to that tag.
* **tag update**: when a second speech tag appears in the same paragraph, update the turn from that point.
* **mixed paragraphs**: when a paragraph holds quoted dialogue with a clear speaker, quoteless continuation lines in that turn take the **quote's speaker**.
* **narration names**: mentioned-only names in narration -> keep the **quote's speaker** instead of stealing the turn.

**reasoning**: when a line is ambiguous or corrected, write one terse note (max 5 words), otherwise set null.
""";

    public const string AssignSchemaText = """
{
  "reasoning": null,
  "assignments": {
    "q3": "A",
    "7v": "B"
  }
}

* **keys**: renumbering or line positions -> exact lowercase base36 bracketed keys from <lines>.
* **values**: full character names -> exact uppercase speaker codes from <roster>.
* **scope**: pure narration and "(narration)" lines -> omit, include only dialogue, thought, or system keys.
* **context boundary**: keys inside <prev> -> omit.
""";

    public static IReadOnlyList<OnlinePromptExample> GetAssignExamples() =>
    [
        new(
            """
<roster>
* A: John, male
* B: Mary, female
* C: System, female
</roster>

<lines>
[k7] John walked into the room.
[3q] He looked around. "Where is everyone?"
[v9] "I'm right here," Mary said.
[b2] [Quest Updated]
</lines>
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
<roster>
* F: Protagonist, male
* D: Guard
* E: Captain, male
</roster>

<lines>
[h4] "Halt!" the guard shouted.
[p8] "What is it?" I asked.
[2m] "Show your papers, Captain," the guard ordered.
[x5] "Of course."
</lines>
""".Trim(),
            """
{
  "reasoning": "x5: guard continues after order.",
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
<roster>
* 5: Protagonist, female (point of view: speaks as "I")
* 7: Marcus, male
* 3: Elena, female
</roster>

<lines>
[a6] I stared at the notification.
[w3] "This can't be right." I shook my head.
[t8] Marcus placed a hand on my shoulder. "It is."
[c1] Elena sighed. "We need to tell the others."
[r4] "Agreed," I said.
</lines>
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
<roster>
* 9: Kira, female
* 4: System, female
</roster>

<lines>
[d9] The dungeon door creaked open.
[n2] [Dungeon Entered: Shadow Crypt -- Level 3]
[4k] "Finally," Kira whispered.
[y7] A skeleton charged toward her.
[g6] [Warning: Enemy Level 15 -- Retreat Recommended]
[u1] "Not today." She drew her blade.
</lines>
""".Trim(),
            """
{
  "reasoning": "u1: She is Kira beat.",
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
<roster>
* 6: Professor Viridian, male (aliases: the professor)
* 2: Mirian, female
</roster>

<lines>
[e3] "Observe," Professor Viridian said. He put on a heavy steel gauntlet plated with glowing runes, which looked ridiculous on his thin boney frame. He then reached through the magic barrier and plucked a single leaf.
(narration) The plant erupted in golden light.
[s6] "Observe, the golden crown," the professor said, "hence regal cordyline. Wear proper protective gear, or you're likely to lose your arm."
[j0] Mirian could feel the heat even from the second row. The golden light spun in a circle, crackling with energy.
</lines>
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
<roster>
* D: Domina, female
* P: Protagonist, male
</roster>

<lines>
[q5] "Explain." She folded her arms.
[7z] "I will not suffer an illiterate educator in my house."
[h2] "What do you need to make a working prototype?"
[p7] "A simple spell," she said around the grape in her mouth. "My question?"
[b1] I swallowed. "I can read, my Domina."
[4n] The fire cracked in the hearth.
</lines>
""".Trim(),
            """
{
  "reasoning": "q5: directive and She, Domina. p7: tag owns.",
  "assignments": {
    "q5": "D",
    "7z": "D",
    "h2": "D",
    "p7": "D",
    "b1": "P"
  }
}
""".Trim(),
            "(EN/AuthorityDirective)")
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
            "goal: assign the **speaker code** from <roster> to every dialogue, thought, or system key in <lines>.\n"
            + "* use exact bracketed keys from <lines> and exact codes from <roster>.\n"
            + "* pure narration, \"(narration)\" lines, and <prev> keys -> omit.\n"
            + "* when evidence conflicts, **tags** and **directives** outrank vocatives and Protagonist defaults.\n"
            + "* when no new speaker is signaled, keep **turn continuity** across adjacent spoken lines.");
        return PromptTopology.BuildMessages(systemBody, user + "\n\n" + constraints, repeatPrompt);
    }
}
