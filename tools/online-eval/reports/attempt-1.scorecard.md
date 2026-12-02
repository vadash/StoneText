## Attribution score

| Run | Fixed | Regressed | Baseline errors | Fixed / 100 | Regressed / 100 | Passes cap |
| --- | ---: | ---: | ---: | ---: | ---: | :---: |
| sky-pride-14 | 0 | 0 | 1 | 0 | 0 | yes |
| metaworld-1 | 1 | 0 | 2 | 50 | 0 | yes |
| villain-12 | 0 | 0 | 0 | 0 | 0 | yes |
| princess-void-4-26 | 0 | 0 | 0 | 0 | 0 | yes |
| princess-void-4-37 | 0 | 0 | 0 | 0 | 0 | yes |
| sky-pride-22-23 | 0 | 0 | 0 | 0 | 0 | yes |
| hundred-reigns-252 | 0 | 1 | 0 | 0 | 0 | no |
| wave-1-12 | 0 | 0 | 1 | 0 | 0 | yes |
| **Overall** | 1 | 1 | 4 | 25 | 25 | no |

## Candidate run stats

All candidate runs, including runs without truth markers.

| Run | Characters | Unknown spans | Failed blocks | Keyed | N |
| --- | ---: | ---: | ---: | ---: | ---: |
| gate-traveler-14 | 3 | 0 | 0 | 35 | 0 |
| gate-traveler-interlude-1 | 2 | 1 | 0 | 17 | 0 |
| hundred-reigns-252 | 5 | 7 | 0 | 108 | 0 |
| metaworld-1 | 4 | 0 | 0 | 80 | 2 |
| metaworld-17-19 | 9 | 6 | 0 | 169 | 14 |
| princess-void-4-26 | 6 | 4 | 0 | 132 | 0 |
| princess-void-4-37 | 3 | 1 | 0 | 99 | 0 |
| sky-pride-14 | 2 | 0 | 0 | 20 | 0 |
| sky-pride-22-23 | 3 | 0 | 0 | 67 | 7 |
| villain-12 | 3 | 0 | 0 | 28 | 0 |
| wave-1-12 | 12 | 5 | 0 | 147 | 1 |

## Markers

| Run | # | Expected | Baseline | Candidate | Outcome | Substring | Why |
| --- | ---: | --- | --- | --- | --- | --- | --- |
| sky-pride-14 | 0 | N | Tian | Tian | still-wrong | Some were small, just a little bigger than him, while others were what Tian thought of as “full sized.” | Pure narration; baseline wrongly attributes this keyed paragraph sentence to Tian. |
| sky-pride-14 | 1 | Tian | Tian | Tian | ok | “Really, Grandpa. Why do we keep getting attacked? Even the rabbits attacked us.” | Tian asks Grandpa. |
| sky-pride-14 | 2 | Tian | Tian | Tian | ok | “I don’t understand any of this,” Tian muttered. | Tagged as Tian. |
| sky-pride-14 | 3 | Grandpa | Grandpa | Grandpa | ok | New rule- the correct answer to any and every question is ‘it’s complicated.’ Let's get into it. | Grandpa’s unquoted telepathic explanation. |
| metaworld-1 | 0 | N | Lana Zacanissian | N | fixed | From the name tag, she was apparently in a place called “St Marten’s Children’s Hospital”. | Narration about the room; baseline wrongly attributes it to Lana. |
| metaworld-1 | 1 | Lana Zacanissian | Lana Zacanissian | Lana Zacanissian | ok | “What does that mean?” a voice that could only be hers spoke to the curtain. | Lana speaking to the System curtain. |
| metaworld-1 | 2 | Doctor Mills | Doctor Mills | Doctor Mills | ok | “Ah, our little bird is awake. I have good news, and bad news,” the weedy voice of her guilty-looking physician spoke through his spectacles. | Tagged as her physician, Doctor Mills. |
| metaworld-1 | 3 | Doctor Mills | Nurse Bessey | Nurse Bessey | still-wrong | “Are you in pain, Miss?” | The young doctor (Mills) asks after Nurse Bessey tells him to let Lana rest; baseline wrongly assigns it to Nurse Bessey. |
| villain-12 | 0 | UNKEYED | UNKEYED | UNKEYED | ok | With a height of 5'2", she was an entire foot shorter than him, and so she had to raise her head to look at him from up close. | Pure narration outside every keyed span. |
| villain-12 | 1 | Caesar | Caesar | Caesar | ok | "I have contacted Damien Angelini and informed him about Kiara and what you plan to do. He is rushing over from Orchid City with his wife and son, and will arrive at Sameran International Airport at 10 am." | Caesar reports to Keith. |
| princess-void-4-26 | 0 | Sykora | Sykora | Sykora | ok | “Correct,” Sykora says. | Tagged as Sykora. |
| princess-void-4-26 | 1 | Narika | Narika | Narika | ok | “I understand that Void Princess Kanori is no more,” Narika says. | Tagged as Narika. |
| princess-void-4-26 | 2 | Grant | Grant | Grant | ok | “It’s not because we don’t trust you,” Grant says. | Tagged as Grant. |
| princess-void-4-37 | 0 | UNKEYED | UNKEYED | UNKEYED | ok | Grant’s wife leaps into his arms. | Pure narration: “Grant’s wife” is a possessive description of Sykora, and the sentence is outside every keyed span. |
| princess-void-4-37 | 1 | Sykora | Sykora | Sykora | ok | “I do,” Sykora sobs. | Tagged as Sykora at the altar. |
| princess-void-4-37 | 2 | Grant Hyde | Grant Hyde | Grant Hyde | ok | “I’m ready,” he says. | Grant Hyde answers Sykora immediately before their vows. |
| princess-void-4-37 | 3 | Brother Tymar of Indrik | Brother Tymar of Indrik | Brother Tymar of Indrik | ok | “Kiss him, sister.” | Tymar, officiating, addresses Sykora. |
| sky-pride-22-23 | 0 | Fan | Fan | Fan | ok | “Introductions first. You are Junior Brother Tian. We are your senior brothers Fan, Tang and Su.” | Fan introduces the senior brothers. |
| sky-pride-22-23 | 1 | Tian | Tian | Tian | ok | “Nice to meet you, Senior Brothers. This is my first mission, so please look out for me.” | Tian greets the senior brothers. |
| sky-pride-22-23 | 2 | Su | Su | Su | ok | “Specially prepared hats. Don’t ask me how they do it because I don’t know. The robes, however, are heavy cotton and if you don’t hate it already, you soon will. Here, I’ll help you tie up your sleeves. Just wear it over your normal uniform.” | Brother Su explains the disguises. |
| hundred-reigns-252 | 0 | Magda | Magda | Magda | ok | “The faith goes to the original manuscript,” Magda answered. | Tagged as Magda. |
| hundred-reigns-252 | 1 | Simon | Simon | Simon | ok | “What makes you think so?” Simon asked. | Tagged as Simon. |
| hundred-reigns-252 | 2 | Jym | Jym | Coil | regressed | “On time,” Jym said the moment Simon showed up. | Tagged as Jym. |
| wave-1-12 | 0 | UNKEYED | UNKEYED | UNKEYED | ok | Still, The Traveler’s Gate Trilogy. Not exactly the earth-shattering revelation I was hoping for. | gate-traveler chapter 02 narration inside the 99-sentence runway, outside every keyed span. |
| wave-1-12 | 1 | UNKEYED | UNKEYED | UNKEYED | ok | The screen stared back blankly, full of the same useless pages of noise and nonsense when I needed actual answers. | gate-traveler chapter 02 narration inside the 99-sentence runway, outside every keyed span. |
| wave-1-12 | 2 | N | John Rue | John Rue | still-wrong | The “manuals” left out vital information! | gate-traveler chapter 09 narration/exclamation; baseline attributes it to John Rue. |

## Rating

Acceptance gate: **FAIL** (`fixed` 1, `regressed` 1, rule `3 * regressed <= fixed`).

| Component | Points | Max | Detail |
| --- | ---: | ---: | --- |
| marker accuracy | 33.85 | 40 | 22/26 exact |
| gate | 0 | 20 | fail |
| speaker safety | 15 | 15 | 0 expected speakers became N, U, or UNKEYED |
| regression control | 0 | 15 | 1 regressed |
| failed blocks | 10 | 10 | 0 failed blocks |
| **Ranking score** | **58.85** | **100** | not an acceptance result |

The ranking score orders attempts. It does not replace `PassesCap`: a failed gate is not shippable.
