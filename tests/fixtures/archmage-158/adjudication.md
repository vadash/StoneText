# Archmage 158 — hand adjudication

Chapter 158 ("Foresight") of *New Life As A Max Level Archmage*, single chapter:
14,250 characters, 99 paragraphs, 83 dialogue quotes. The committed
fixture `arch158.epub` holds exactly those paragraphs in order; the importer
text must equal the paragraph concatenation or the quote indices below drift.

Speaker key: V = Vivi (Vivisari), C = Cinereus (the Dragon King).

## Ground truth (quote index → speaker)

| Quote | Speaker | Evidence |
|---|---|---|
| 0 | C | tag precedes: `He gestured to the spot next to him.` |
| 1 | V | no tag; concern for his exhaustion, so Vivi |
| 2 | C | `he said` follows [2] |
| 3 | C | continuation of the same tagged turn |
| 4 | V | her question about his people; the only other voice in the scene |
| 5 | C | his measured answer; no tag |
| 6 | C | his manner of speech described after; same turn |
| 7 | C | continuation of the same turn (same paragraph) |
| 8 | V | her reply to `cannot last long`; no tag |
| 9 | V | continuation of her turn |
| 10 | V | continuation, closing on `Those flames.` |
| 11 | C | names the treasure; answers her question |
| 12 | V | her question back, echoing `borrowed` |
| 13 | C | single-word correction; his shame noted after |
| 14 | C | continuation of the same speech |
| 15 | V | her follow-up question; no tag |
| 16 | C | refusal that addresses her as `Sorceress` |
| 17 | V | her curiosity about studying it; no tag |
| 18 | C | tag precedes: `turned a serious, slightly incredulous gaze on her` |
| 19 | V | startled denial (`W-well`) |
| 20 | V | continuation, split by `She cleared her throat.` |
| 21 | V | continuation of her self-justification |
| 22 | C | his reassurance about the bond, answering her unspoken doubt; her hunting thought follows after |
| 23 | V | her question; no tag |
| 24 | C | his joking answer |
| 25 | V | tag precedes: `She refocused with,` |
| 26 | C | he opens with `Yes.`; his news |
| 27 | V | her blunt reply; no tag |
| 28 | C | tag precedes: `He thankfully wasn't bothered by her bluntness.` |
| 29 | V | her rebuttal; his informants noted after |
| 30 | C | continuation of his explanation |
| 31 | C | tag precedes: `He glanced at her out of the corner of his eye.` |
| 32 | V | two-word agreement to his `dismissive` line |
| 33 | C | direct question addressing `Vivisari` |
| 34 | V | tag follows: `she tried lightly` |
| 35 | C | tag precedes: `He inclined his head and didn't press.` |
| 36 | V | her warning about Meridian; no tag |
| 37 | C | his question; her outrage noted after, not a tag for her |
| 38 | V | tag between quotes: `she said as neutrally as she could` |
| 39 | V | continuation of the same answer |
| 40 | C | long answer; `my council` and `my daughter`; no tag |
| 41 | V | tag follows: `She wasn't happy about the answer` |
| 42 | V | tag follows: `Vivi finally decided to say` |
| 43 | C | tag precedes: `A smile.` |
| 44 | V | tag follows: `she asked carefully` |
| 45 | C | tag precedes: `A sigh.` |
| 46 | C | his argument about law and dragon pride; no tag |
| 47 | C | continuation; `His tone turned disapproving.` |
| 48 | C | tag follows: `He leveled a serious, implication-laden look at her.` |
| 49 | V | tag follows: `she blurted` |
| 50 | V | tag follows: `she repeated firmly`; same words as [49] |
| 51 | C | his reply; no tag |
| 52 | V | her deflection; no tag |
| 53 | C | his observation; no tag |
| 54 | V | tag precedes: `She deliberately changed the topic.` |
| 55 | C | `My daughter mentioned him`; his own kin |
| 56 | C | tag follows: `he said` |
| 57 | C | continuation of the same turn |
| 58 | V | one-word question from her |
| 59 | C | his answer; no tag |
| 60 | V | tag precedes: `She digested that, and her brow furrowed.` |
| 61 | C | one-word answer; no tag |
| 62 | V | her comparison question |
| 63 | C | tag precedes: `Cinereus shook his head in disapproval.` |
| 64 | V | her question about the Fell Apostate; tag precedes (`he wanted to remind me`) |
| 65 | C | his reply; no tag |
| 66 | V | her objection; no tag |
| 67 | C | clipped answer |
| 68 | V | her objection; tag precedes: `She also grimaced at the implication.` |
| 69 | C | his counter that addresses `Vivisari` |
| 70 | C | tag follows: `he said` |
| 71 | C | continuation of the same turn |
| 72 | V | her offer; no tag |
| 73 | C | tag precedes: `he moved on.` |
| 74 | V | one-word surprise; tag precedes |
| 75 | C | his invitation; no tag |
| 76 | C | continuation; `Then his tone turned dry again.` |
| 77 | V | her acceptance opening |
| 78 | V | continuation; `Though caught off guard` |
| 79 | C | instructions for the spatial anchor |
| 80 | V | tag follows: `she said ambiguously` |
| 81 | C | tag precedes: `had the monarch sighing` |
| 82 | V | tag precedes: `She nodded, stood, and placed an anchor.` |

Totals: V = 39, C = 44 across 83 quotes.

## Hard cases

- [1]–[3]: no tag; the potion exchange alternates by content alone — her
  suggestion, his refusal to spend strength.
- [13]–[14]: single word `Stole.` corrects her `borrowed`, then continues;
  the narration confirms his shame, so Cinereus.
- [19]–[21]: three quotes in one paragraph, all Vivi, split by
  `She cleared her throat.`
- [22]: answers her unspoken doubt that he suspects her; her thought
  about peeling the power from him comes after, so the line is his.
- [32]: two-word `Well… yes.` agreeing with his `dismissive` line, so Vivi.
- [37]: his question, but reported through her reaction (`she felt a shred of
  outrage`); the outrage is hers, the line is his.
- [49]–[50]: identical words `I’m no leader,` twice; identity comes from
  narration (`she blurted` vs `she repeated firmly`), so the quote keys use
  those narration fragments instead of the duplicated line.
- [58]: one-word `There is?`; her clarification of his `common goal`.
- [74]: single word `Really?`; her surprise at the invitation.
- [80]: `…noted,` opens cut off, deliberately ambiguous; tag
  `she said ambiguously`.
- Paragraph 93: `‘Mind chatting with the Dragon King for me?’` is imagined
  speech in single quotes, not dialogue spoken aloud, so it is not counted.
- Italic thought text (paragraphs 2–3, 27–28, 92, and inside 15, 16, 18,
  43, 50, 79) carries no double quotes and is narration, not quotes.
