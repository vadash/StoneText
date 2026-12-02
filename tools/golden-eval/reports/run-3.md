# Golden keyed-line score

- Capture: `C:\projects\_hobby\StoneText\tools\golden-eval\captures\run-3`
- Golden: `C:\projects\_hobby\StoneText\tools\golden-eval\golden`
- Coverage gate: **PASS** (minimum 50% per run)

## Overall

| Metric | Correct | Total | Score |
| --- | ---: | ---: | ---: |
| exact keyed line | 694 | 902 | 76.94% |
| speaker | 677 | 786 | 86.13% |
| N | 17 | 115 | 14.78% |
| U | 0 | 1 | 0.00% |
| coverage | 902 | 902 | 100.00% |

## Per run

| Run | Keyed | Labels | Coverage | Correct | Accuracy | Speaker | N | U | Failed blocks |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| gate-traveler-14 | 35 | 35 | 100.00% | 8 | 22.86% | 8/31 | 0/4 | 0/0 | 0 |
| gate-traveler-interlude-1 | 17 | 17 | 100.00% | 15 | 88.24% | 15/17 | 0/0 | 0/0 | 0 |
| hundred-reigns-252 | 108 | 108 | 100.00% | 95 | 87.96% | 95/107 | 0/1 | 0/0 | 0 |
| metaworld-1 | 80 | 80 | 100.00% | 71 | 88.75% | 69/74 | 2/6 | 0/0 | 0 |
| metaworld-17-19 | 169 | 169 | 100.00% | 112 | 66.27% | 101/120 | 11/49 | 0/0 | 0 |
| princess-void-4-26 | 132 | 132 | 100.00% | 117 | 88.64% | 117/132 | 0/0 | 0/0 | 0 |
| princess-void-4-37 | 99 | 99 | 100.00% | 87 | 87.88% | 87/99 | 0/0 | 0/0 | 0 |
| sky-pride-14 | 20 | 20 | 100.00% | 18 | 90.00% | 15/17 | 3/3 | 0/0 | 0 |
| sky-pride-22-23 | 67 | 67 | 100.00% | 59 | 88.06% | 58/59 | 1/8 | 0/0 | 0 |
| villain-12 | 28 | 28 | 100.00% | 28 | 100.00% | 28/28 | 0/0 | 0/0 | 0 |
| wave-1-12 | 147 | 147 | 100.00% | 84 | 57.14% | 84/102 | 0/44 | 0/1 | 0 |

## Confusion (expected -> candidate)

| Expected | Candidate | Count |
| --- | --- | ---: |
| N | John Rue | 41 |
| N | Eppie | 25 |
| Dr. John Rue | Protagonist (ch. 1) | 20 |
| N | U | 14 |
| Simone Goode | U | 5 |
| Grant Hyde | Sykora | 5 |
| Sykora | Grant Hyde | 5 |
| Sophie | John Rue | 5 |
| N | Protagonist (ch. 1) | 4 |
| Peter Wonder | N | 4 |
| N | System | 4 |
| Dr Kirby | N | 4 |
| Narika | Sykora | 4 |
| Ajax | Sykora | 4 |
| N | Tian | 4 |
| Paramedic (ch. 7) | U | 4 |
| Pawnshop Owner (ch. 14) | Pawnshop Owner (ch. 1) | 3 |
| System | Lana Zacanissian | 3 |
| N | Lana Zacanissian | 3 |
| Eppie | Mama Josefina | 3 |
| Sykora | Niminoa | 3 |
| N | Su | 3 |
| System | John Rue | 3 |
| Eole | N | 2 |
| Ava's father (ch. 2) | U | 2 |
| Sykora | Narika | 2 |
| Grandpa | Grandpa (ch. 1) | 2 |
| Mom | U | 1 |
| Dad (ch. 1) | System | 1 |
| Magda | Simon | 1 |
| Simon | Magda | 1 |
| Simon | U | 1 |
| Velvet | Simon | 1 |
| Agrat | Simon | 1 |
| Simon | Velvet | 1 |
| Doctor Mills | Nurse Bessey | 1 |
| Lana Zacanissian | System | 1 |
| System | N | 1 |
| Mama Josefina | Eppie | 1 |
| Simone Goode | Eppie | 1 |
| Eppie | Ava | 1 |
| Eppie | Halle | 1 |
| Grant | Sykora | 1 |
| Niminoa | Sykora | 1 |
| Brother Tymar of Indrik | Vora | 1 |
| Sykora | U | 1 |
| Grandpa Jun | N | 1 |
| Sophie | N | 1 |
| U | John Rue | 1 |
| John Rue | U | 1 |
| John Rue | Salesperson (ch. 10) | 1 |
| Gaming Store Clerk (ch. 11) | U | 1 |
| Flea Market Vendor (ch. 11) | U | 1 |
| Judge (ch. 12) | U | 1 |

## All labels

| Run | # | Expected | Candidate | Outcome | Text |
| --- | ---: | --- | --- | --- | --- |
| gate-traveler-14 | 0 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Hello?” |
| gate-traveler-14 | 1 | Detective Marcus Hanigen | Detective Marcus Hanigen | correct | “Is this Dr. John Rue?” |
| gate-traveler-14 | 2 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Yes, this is Dr. Rue. Who’s calling?” |
| gate-traveler-14 | 3 | Detective Marcus Hanigen | Detective Marcus Hanigen | correct | “Good morning. This is Detective Marcus Hanigen with the Chicago PD. Is now a good time to talk? I have a few questions regarding last night.” |
| gate-traveler-14 | 4 | Dr. John Rue | Protagonist (ch. 1) | wrong | “How do I know you’re really a police officer?” |
| gate-traveler-14 | 5 | Detective Marcus Hanigen | Detective Marcus Hanigen | correct | “My badge number is 3489217. You can call the station to verify. I’ll call you back once you’ve confirmed.” |
| gate-traveler-14 | 6 | Dr. John Rue | Protagonist (ch. 1) | wrong | “No, it’s okay,” I said finally. |
| gate-traveler-14 | 7 | Dr. John Rue | Protagonist (ch. 1) | wrong | “What did you need to know?” |
| gate-traveler-14 | 8 | Detective Marcus Hanigen | Detective Marcus Hanigen | correct | “Where were you last night?” |
| gate-traveler-14 | 9 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Last night?” |
| gate-traveler-14 | 10 | Dr. John Rue | Protagonist (ch. 1) | wrong | “I was here in New York. What’s this about?” |
| gate-traveler-14 | 11 | Detective Marcus Hanigen | Detective Marcus Hanigen | correct | “I’m afraid I can’t disclose that right now. Can you give me more details about your whereabouts?” |
| gate-traveler-14 | 12 | Dr. John Rue | Protagonist (ch. 1) | wrong | “I’ve been in New York for the past three days,” I said, rubbing a hand over my face. |
| gate-traveler-14 | 13 | Dr. John Rue | Protagonist (ch. 1) | wrong | “I flew in on Monday. If you need proof, I have my plane ticket and hotel registration.” |
| gate-traveler-14 | 14 | Detective Marcus Hanigen | Detective Marcus Hanigen | correct | “Yes, please. Can you share that information with me?” |
| gate-traveler-14 | 15 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Sure,” I said, already pulling up my email. |
| gate-traveler-14 | 16 | Dr. John Rue | Protagonist (ch. 1) | wrong | “I flew in on American Airlines, flight AA123, and I’ve been staying at the Midtown Hotel. I checked in right after I landed. Do you need anything else?” |
| gate-traveler-14 | 17 | Detective Marcus Hanigen | Detective Marcus Hanigen | correct | “That should be enough for now. Thank you, Dr. Rue.” |
| gate-traveler-14 | 18 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Okay, but can you at least tell me why you’re asking?” |
| gate-traveler-14 | 19 | Detective Marcus Hanigen | Detective Marcus Hanigen | correct | “I’m afraid I can’t discuss it at this time. We’ll be in touch if we need more information. Have a good day.” |
| gate-traveler-14 | 20 | N | Protagonist (ch. 1) | wrong | While spells involved “flexing” my mana to cast them, skills didn’t, even though they used mana too, just a lot less. |
| gate-traveler-14 | 21 | N | Protagonist (ch. 1) | wrong | The more accurate way to describe skills would be that I had to “flex” my intention. |
| gate-traveler-14 | 22 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Mind pulling that one out?” |
| gate-traveler-14 | 23 | Dr. John Rue | Protagonist (ch. 1) | wrong | “How much?” |
| gate-traveler-14 | 24 | Pawnshop Owner (ch. 14) | Pawnshop Owner (ch. 1) | wrong | “Ninety-five.” |
| gate-traveler-14 | 25 | Pawnshop Owner (ch. 14) | Pawnshop Owner (ch. 1) | wrong | “I can offer you a good deal on the diamonds.” |
| gate-traveler-14 | 26 | Dr. John Rue | Protagonist (ch. 1) | wrong | “No thanks.” |
| gate-traveler-14 | 27 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Keep the five.” |
| gate-traveler-14 | 28 | Pawnshop Owner (ch. 14) | Pawnshop Owner (ch. 1) | wrong | “You a reseller?” |
| gate-traveler-14 | 29 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Something like that.” |
| gate-traveler-14 | 30 | N | Protagonist (ch. 1) | wrong | Thinking back, between the life insurance, trust fund, house sale, my savings, the cars, and my in-laws’ “gift,” I had spent over a million dollars in the past year. |
| gate-traveler-14 | 31 | N | Protagonist (ch. 1) | wrong | Her smile, how she used to punch my arm and call me “champ,” her expression when I came back with dirty or torn clothes, and the negotiations we used to have about dessert. |
| gate-traveler-14 | 32 | Dr. John Rue | Protagonist (ch. 1) | wrong | “I hope you’re not pissed over what I did to your parents,” I said. |
| gate-traveler-14 | 33 | Dr. John Rue | Protagonist (ch. 1) | wrong | “In my defense, they deserved it and much more.” |
| gate-traveler-14 | 34 | Dr. John Rue | Protagonist (ch. 1) | wrong | “Yeah, I love you too, baby, and still miss you every day.” |
| gate-traveler-interlude-1 | 0 | Guar Shum | Guar Shum | correct | “Dad, I can’t run anymore!” |
| gate-traveler-interlude-1 | 1 | Dad (ch. 1) | Dad (ch. 1) | correct | “Yes, you can. When I was traveling the demon realm Jehenam, I had to run for …” |
| gate-traveler-interlude-1 | 2 | Dad (ch. 1) | Dad (ch. 1) | correct | “… and I entered the cave, and there were those giant lizards with horns …” |
| gate-traveler-interlude-1 | 3 | Guar Shum | Guar Shum | correct | “Ouch, Dad, you almost broke my arm!” |
| gate-traveler-interlude-1 | 4 | Dad (ch. 1) | Dad (ch. 1) | correct | “You have to learn to block.” |
| gate-traveler-interlude-1 | 5 | Guar Shum | Guar Shum | correct | “I did block, but you hit me too hard. I don’t have the Trait numbers like you!” |
| gate-traveler-interlude-1 | 6 | Dad (ch. 1) | Dad (ch. 1) | correct | “Those are just excuses; Trait numbers are not everything. When I traveled the demon realm Jehenam, I had to fight …” |
| gate-traveler-interlude-1 | 7 | Guar Shum | Guar Shum | correct | “Mom, I can’t eat that! It’s raw!” |
| gate-traveler-interlude-1 | 8 | Mom | U | wrong | “Yes, you can. You have to learn to adapt. When your father was traveling the demon realm of Jehenam, he had to survive on raw …” |
| gate-traveler-interlude-1 | 9 | Dad (ch. 1) | Dad (ch. 1) | correct | “Swear to me!” |
| gate-traveler-interlude-1 | 10 | Guar Shum | Guar Shum | correct | “But it’s not fair!” I shouted back. |
| gate-traveler-interlude-1 | 11 | Guar Shum | Guar Shum | correct | “You left our world with 50 gold Grandad gave you. Why can’t I leave until I earn five gold on my own? You’re setting me up to fail!” |
| gate-traveler-interlude-1 | 12 | Dad (ch. 1) | Dad (ch. 1) | correct | “NO!” he shouted. |
| gate-traveler-interlude-1 | 13 | Dad (ch. 1) | Dad (ch. 1) | correct | “I’m preparing you for every eventuality. When I was traveling the demon realm of Jehenam, I had to …” |
| gate-traveler-interlude-1 | 14 | Guar Shum | Guar Shum | correct | “Seriously? You want me to leave with one week’s worth of food rations and two weeks’ worth of water? You left home with all of Grandad’s traveling equipment, food and water for months, and 50 gold. How is that fair?” |
| gate-traveler-interlude-1 | 15 | Dad (ch. 1) | Dad (ch. 1) | correct | “You need to make your own fortune in the universe. When I was traveling the demon realm of Jehenam …” |
| gate-traveler-interlude-1 | 16 | Dad (ch. 1) | System | wrong | “ … I climbed the cliff …” |
| hundred-reigns-252 | 0 | Magda | Magda | correct | “The faith goes to the original manuscript,” Magda answered. |
| hundred-reigns-252 | 1 | Simon | Simon | correct | “What makes you think so?” Simon asked. |
| hundred-reigns-252 | 2 | Simon | Simon | correct | “Is there a precedent?” |
| hundred-reigns-252 | 3 | Magda | Magda | correct | “There is. Are you familiar with those stories about legendary weapons? Swords in the stone only a true king may wield, that sort of thing?” |
| hundred-reigns-252 | 4 | Simon | Simon | correct | “Is it the people’s belief that gives them power?” |
| hundred-reigns-252 | 5 | Magda | Magda | correct | “Partly. Sometimes there is no original artifact and you get strange item-shaped eidolons embodying the legends, but otherwise the believers’ mana mostly flows into the object in question. I’ve heard they can even self-repair over time.” |
| hundred-reigns-252 | 6 | Magda | Magda | correct | “Your idea about miasmic Libromancy would also fit this pattern. A lot of weapons or objects associated with terrible tragedies catch spontaneous curses.” |
| hundred-reigns-252 | 7 | Simon | Simon | correct | “No wonder why Libromancy has been lost. Not only do you need the right Class to use the spells, but also a famous manuscript that gets the Worldsoul’s attention.” |
| hundred-reigns-252 | 8 | Magda | Magda | correct | “I’m sure the long-lost Librarian Class has Perks that helped it work around those limitations,” Magda theorized. |
| hundred-reigns-252 | 9 | Simon | Simon | correct | “I wouldn’t be surprised if they could use reprints as a substitute for the original manuscripts.” |
| hundred-reigns-252 | 10 | Simon | Simon | correct | “Do you know any potential Libromancy manuscripts?” Simon asked. |
| hundred-reigns-252 | 11 | Magda | Magda | correct | “I would assume foundational religious texts like the Church of the Light’s Scriptures of Pharis would count.” |
| hundred-reigns-252 | 12 | Magda | Magda | correct | “It depends on the threshold required to turn a book into a magical item blessed by the Worldsoul,” Magda replied. |
| hundred-reigns-252 | 13 | Magda | Magda | correct | “Highly influential scientific texts like The Chaotic Manifesto, The Origin of Life, and The World Before the End are famous, but haven’t sold much. By contrast |
| hundred-reigns-252 | 14 | Magda | Magda | correct | novels like Commerce Emperor and The Clockstopper have been reprinted hundreds of thousands of times. Some first editions are held in our capital’s national library.” |
| hundred-reigns-252 | 15 | Simon | Simon | correct | “Or in Endymion’s Lighthouse and Cocagne’s own archives.” |
| hundred-reigns-252 | 16 | Magda | Magda | correct | “We could visit Gulliver after the Planetary Exposition,” Magda suggested. |
| hundred-reigns-252 | 17 | Magda | Magda | correct | “We’ll have a lot more free time afterwards.” |
| hundred-reigns-252 | 18 | Simon | Simon | correct | “I look forward to it.” |
| hundred-reigns-252 | 19 | Magda | Simon | wrong | “What are your plans for today?” |
| hundred-reigns-252 | 20 | Simon | Magda | wrong | “I was actually going to suggest we go to the Blackmill together. The Circus of the Moon is performing there.” |
| hundred-reigns-252 | 21 | Magda | Magda | correct | “I would feel more comfortable if I had someone come with me.” |
| hundred-reigns-252 | 22 | Simon | Simon | correct | “Have you talked to Jym about it?” Simon asked. |
| hundred-reigns-252 | 23 | Magda | Magda | correct | “Why bother?” she asked with a sigh. |
| hundred-reigns-252 | 24 | Magda | Magda | correct | “I already know he’ll say no.” |
| hundred-reigns-252 | 25 | Simon | Simon | correct | “I’ll talk to him. He’ll come.” |
| hundred-reigns-252 | 26 | Magda | Magda | correct | “You think so?” |
| hundred-reigns-252 | 27 | Magda | Magda | correct | “Will you come with us if you convince him by some miracle?” |
| hundred-reigns-252 | 28 | Simon | Simon | correct | “Yes, I’ll bring a date.” |
| hundred-reigns-252 | 29 | Magda | Magda | correct | “A date?” |
| hundred-reigns-252 | 30 | Magda | Magda | correct | “You’ve finally found someone?” |
| hundred-reigns-252 | 31 | Simon | Simon | correct | “You’ll find out in time,” Simon teased her as he climbed down the stairs to the laboratory below. |
| hundred-reigns-252 | 32 | Jym | Jym | correct | “On time,” Jym said the moment Simon showed up. |
| hundred-reigns-252 | 33 | Jym | Jym | correct | “The voltage is almost right.” |
| hundred-reigns-252 | 34 | Simon | Simon | correct | “Take the day off and go to the circus with your wife.” |
| hundred-reigns-252 | 35 | Jym | Jym | correct | “I cannot,” Jym replied without looking up from his metal device. |
| hundred-reigns-252 | 36 | Jym | Jym | correct | “That would delay my work—” |
| hundred-reigns-252 | 37 | Simon | Simon | correct | “Do it, or I’ll confiscate your tools.” |
| hundred-reigns-252 | 38 | Jym | Jym | correct | “Explain.” |
| hundred-reigns-252 | 39 | Simon | Simon | correct | “Don’t force me to confiscate your tools, Jym.” |
| hundred-reigns-252 | 40 | Simon | Simon | correct | “I can store any object in an extradimensional space that even your unparalleled genius cannot access.” |
| hundred-reigns-252 | 41 | Jym | Jym | correct | “This will put us back months,” Coil complained, his voice brimming with distress. |
| hundred-reigns-252 | 42 | Simon | Simon | correct | “Hence your choice. Either you factor one day off each week for Magda’s sake and work it into your schedule, or you’ll stop working altogether.” |
| hundred-reigns-252 | 43 | Simon | Simon | correct | “Magda is going through a lot with everything, and she needs her husband by her side to feel supported. Your marriage is heading to a breaking point soon if you don’t do anything.” |
| hundred-reigns-252 | 44 | Jym | Jym | correct | “I… I do not understand what I have to do.” |
| hundred-reigns-252 | 45 | Simon | Simon | correct | “Think of it like maintenance.” |
| hundred-reigns-252 | 46 | Simon | Simon | correct | “Relationships are no different than bridges. You need to take care of them from time to time with affection, or they collapse under their own weight.” |
| hundred-reigns-252 | 47 | Jym | Jym | correct | “But I do not enjoy social activities.” |
| hundred-reigns-252 | 48 | Simon | Simon | correct | “Doesn’t matter, so long as she enjoys them. Magda works herself to the bone so you can focus on your work, and all she wants in return is proof that you’ll be here for her when she needs it.” |
| hundred-reigns-252 | 49 | Simon | U | wrong | “Expanding your horizons might give you more ideas and insight. I didn’t even know I was interested in operas or tinkering until I actually tried it. Besides, you said you wanted Magda to be happy.” |
| hundred-reigns-252 | 50 | Jym | Jym | correct | “I do.” |
| hundred-reigns-252 | 51 | Jym | Jym | correct | “One day a week for couple maintenance.” |
| hundred-reigns-252 | 52 | Simon | Simon | correct | “That will be a start.” |
| hundred-reigns-252 | 53 | Simon | Simon | correct | “Velvet,” Simon contacted his minion through telepathy. |
| hundred-reigns-252 | 54 | Simon | Simon | correct | “I need you.” |
| hundred-reigns-252 | 55 | Magda | Magda | correct | “I didn’t know you were seeing each other,” Magda whispered to Velvet as they watched the spectacle from VIP stands—or in Jym Coil’s case, suffered through it in silence. |
| hundred-reigns-252 | 56 | Magda | Magda | correct | “How long has this been going on?” |
| hundred-reigns-252 | 57 | Velvet | Velvet | correct | “A few weeks,” Velvet lied. |
| hundred-reigns-252 | 58 | Velvet | Velvet | correct | “Obviously we couldn’t show up in public until our respective companies buried the hatchet. Imagine the scandal.” |
| hundred-reigns-252 | 59 | Magda | Magda | correct | “I can’t believe you didn’t say a word, Simon,” Magda chastised him. |
| hundred-reigns-252 | 60 | Magda | Magda | correct | “You love your secrets, don’t you?” |
| hundred-reigns-252 | 61 | Simon | Simon | correct | “I like to keep a private life,” Simon replied, his hands clapping once the manticore leaped through three fire rings at once. |
| hundred-reigns-252 | 62 | Simon | Simon | correct | “We’re taking things slow for now.” |
| hundred-reigns-252 | 63 | N | U | wrong | Simon would rather have brought Shabram and Aegio to the spectacle—he was sure his half-brother would have enjoyed a circus—but his spymistress had duties back home and appearing with ‘Elsa Nightingale‘ wouldn’t raise any suspicions. |
| hundred-reigns-252 | 64 | Velvet | Velvet | correct | “I like the show,” Velvet whispered in his ear before adding through telepathy, “but you’re dead wrong if you think this will ease me on the slavery bit.” |
| hundred-reigns-252 | 65 | Simon | Simon | correct | “Glad to hear that,” Simon replied out loud before playing her game. |
| hundred-reigns-252 | 66 | Simon | Simon | correct | “Would you rather be wasting time torturing innocent people in your larder?” |
| hundred-reigns-252 | 67 | Velvet | Velvet | correct | “There are no innocents in that place.” |
| hundred-reigns-252 | 68 | Simon | Simon | correct | “How are things going on with Valravn and Louis?” |
| hundred-reigns-252 | 69 | Velvet | Velvet | correct | “The prince has agreed to cooperate with our organization in order to recover the Lion, though he voices his disinterest in merging with it,” Velvet replied, a thin smile on her lips. |
| hundred-reigns-252 | 70 | Velvet | Velvet | correct | “He and Vouivre get along splendidly.” |
| hundred-reigns-252 | 71 | Simon | Simon | correct | “Charming.” |
| hundred-reigns-252 | 72 | Simon | Simon | correct | “What’s their plan?” |
| hundred-reigns-252 | 73 | Velvet | Velvet | correct | “We managed to set up a secret Attic door in the royal castle after replacing a doorknob during routine maintenance,” Velvet replied. |
| hundred-reigns-252 | 74 | Velvet | Velvet | correct | “We intend to steal the crystal while Queen Remedia is occupied as a signatory to the Illusea-Endymion peace treaty.” |
| hundred-reigns-252 | 75 | Simon | Simon | correct | “Won’t King Filip be staying home to defend the castle?” |
| hundred-reigns-252 | 76 | Velvet | Velvet | correct | “How long do you think the Ranger will last against our Warrior?” |
| hundred-reigns-252 | 77 | Simon | Simon | correct | “A minute, at best,” Simon conceded. |
| hundred-reigns-252 | 78 | Simon | Simon | correct | “Proceed as ordered.” |
| hundred-reigns-252 | 79 | Velvet | Velvet | correct | “Is it wise to let Valravn and his allies gather so much power?” |
| hundred-reigns-252 | 80 | Simon | Simon | correct | “I don’t want them to interfere with my own operation here.” |
| hundred-reigns-252 | 81 | Simon | Simon | correct | “No amount of demonic power will save them when I am ready to move. Do you have anything else to report?” |
| hundred-reigns-252 | 82 | Velvet | Velvet | correct | “Yes, my sister has also been tasked with stealing books on the lost kish civilization in the royal library.” |
| hundred-reigns-252 | 83 | Velvet | Simon | wrong | “I’ll have a list of other manuscripts for her to borrow…” |
| hundred-reigns-252 | 84 | Peter Wonder | N | wrong | “My friends, a round of applause for the biggest surprise of the night! A most wonderful guest, introduced to me by a dear friend from Lore!” |
| hundred-reigns-252 | 85 | Peter Wonder | N | wrong | “The last of the kish singers!” |
| hundred-reigns-252 | 86 | Velvet | Velvet | correct | “Now, this is a surprise,” Velvet mused. |
| hundred-reigns-252 | 87 | Velvet | Velvet | correct | “A kish… I know a few people who will be happy to hear of this.” |
| hundred-reigns-252 | 88 | Eole | N | wrong | “Thank you, everyone,” Eole addressed the crowd in perfect Musan. |
| hundred-reigns-252 | 89 | Eole | N | wrong | “This song is dedicated to my shifter brothers and sisters, who still suffer in bondage in Telluria. If it touches your heart, please petition your government to sanction Endymion’s slavery practices.” |
| hundred-reigns-252 | 90 | Peter Wonder | N | wrong | “Lady Eole will be performing at the Planetary Exposition, but you will have the privilege of witnessing her exclusive premiere!” |
| hundred-reigns-252 | 91 | Peter Wonder | N | wrong | “Half the profits will be dedicated to abolitionist organizations across our fair country! Fight for freedom with your wallet, only at the Circus of the Moon!” |
| hundred-reigns-252 | 92 | Agrat | Agrat | correct | “Is Your Majesty ready to proceed with the test?” |
| hundred-reigns-252 | 93 | Agrat | Agrat | correct | “You seem… distracted.” |
| hundred-reigns-252 | 94 | Simon | Simon | correct | “There’s nothing better than work to focus on,” Simon replied. |
| hundred-reigns-252 | 95 | Agrat | Agrat | correct | “Are the bindings secure?” |
| hundred-reigns-252 | 96 | Simon | Simon | correct | “I transferred the book’s spells and reinforced them with a rune script of my own devising. However, I cannot say what effect it will have, or what impact the Isolator’s essence will have on the final result.” |
| hundred-reigns-252 | 97 | Agrat | Simon | wrong | “True, the effect might change depending on the crystal we use…” |
| hundred-reigns-252 | 98 | Simon | Simon | correct | “We will begin with inanimate subjects, and then move on to living ones.” |
| hundred-reigns-252 | 99 | Simon | Simon | correct | “One, two…” |
| hundred-reigns-252 | 100 | Simon | Simon | correct | “Three.” |
| hundred-reigns-252 | 101 | Simon | Simon | correct | “Well…” Simon muttered as he waited for the pictobox to finish developing its picture. |
| hundred-reigns-252 | 102 | Simon | Velvet | wrong | “Somehow, I’m not surprised.” |
| hundred-reigns-252 | 103 | Agrat | Agrat | correct | “The miasmic radiation expelled from this pictobox is truly intense,” Agrat informed him. |
| hundred-reigns-252 | 104 | Agrat | Agrat | correct | “This would almost certainly harm any non-demonic living subject.” |
| hundred-reigns-252 | 105 | Simon | Simon | correct | “Then we’ll run the next test on an…” |
| hundred-reigns-252 | 106 | Simon | Simon | correct | “Imp…” |
| hundred-reigns-252 | 107 | Agrat | Agrat | correct | “Your Majesty,” Agrat said behind him, sounding astonished, “your thumb.” |
| metaworld-1 | 0 | N | N | correct | “Judging whether life is or is not worth living, that is the fundamental question of philosophy.” |
| metaworld-1 | 1 | Nurse Bessey | Nurse Bessey | correct | “Oh my, you’re awake.” |
| metaworld-1 | 2 | Nurse Bessey | Nurse Bessey | correct | “I’ll inform the doctor right away.” |
| metaworld-1 | 3 | N | N | correct | From the name tag, she was apparently in a place called “St Marten’s Children’s Hospital”. |
| metaworld-1 | 4 | Doctor Mills | Doctor Mills | correct | “Ah, our little bird is awake. I have good news, and bad news,” the weedy voice of her guilty-looking physician spoke through his spectacles. |
| metaworld-1 | 5 | Doctor Mills | Doctor Mills | correct | “We’ve treated your injuries as required by the Emergency Medical Treatment and Active Labour Act, then we found out that you have no insurance… Fortunately, someone offered to pay your operating expense, but the aftercare is still outstanding… As you are a ward of the state…” |
| metaworld-1 | 6 | Doctor Mills | Doctor Mills | correct | “... But don’t worry about all that. For now, all of us here at St Marten’s will fight to make you whole again. Of course, there are some caveats. You may be asked to sign something once you recover. That is, unless your caseworker...” |
| metaworld-1 | 7 | Nurse Bessey | Nurse Bessey | correct | “Alright, Doctor Mills, that’s enough. Nwam needs rest, can’t you see that? I think her ibuprofen is wearing off…” The nurse said. |
| metaworld-1 | 8 | Doctor Mills | Nurse Bessey | wrong | “Are you in pain, Miss?” |
| metaworld-1 | 9 | Doctor Mills | Doctor Mills | correct | “So er… that’s the good news,” her physician said happily. |
| metaworld-1 | 10 | Doctor Mills | Doctor Mills | correct | “Now that we don’t have to worry about your insurance, you’ll get more than just Tylenol.” |
| metaworld-1 | 11 | Doctor Mills | Doctor Mills | correct | “Ha… that was a joke. Let’s do a head-to-toe, and I’ll see if we can ease your, ah… discomfort.” |
| metaworld-1 | 12 | Doctor Mills | Doctor Mills | correct | “Nurse Bessey, privacy curtain, please. Now… look at my finger. Try to follow it… good… now…” |
| metaworld-1 | 13 | Doctor Mills | Doctor Mills | correct | “Is this your name?” |
| metaworld-1 | 14 | Doctor Mills | Doctor Mills | correct | “Oh…” |
| metaworld-1 | 15 | Doctor Mills | Doctor Mills | correct | “Is this NOT your name? Little lady?” |
| metaworld-1 | 16 | Doctor Mills | Doctor Mills | correct | “Er… Bessey?” |
| metaworld-1 | 17 | Doctor Mills | Doctor Mills | correct | “I’ll speak to Doctor Harper about what medications he may recommend. We’ll need a CT Scan. Can you…” |
| metaworld-1 | 18 | Nurse Bessey | Nurse Bessey | correct | “I can.” |
| metaworld-1 | 19 | Nurse Bessey | Nurse Bessey | correct | “Now, now, Eppie. I know it's scary. When the ambulance brought you in, we were almost ready to give you up, but Doctor Harper insisted that we could give you a future, and here we are. A great many people have, despite everything |
| metaworld-1 | 20 | Nurse Bessey | Nurse Bessey | correct | done more than what was necessary to keep you in this world. Insurance or no, we’ll take care of you, at least until you can take care of yourself. Do you understand?” |
| metaworld-1 | 21 | Nurse Bessey | Nurse Bessey | correct | “Good girl. You survive now. Don’t think about anything else. Only the living can worry about what comes next.” |
| metaworld-1 | 22 | Nurse Bessey | Nurse Bessey | correct | “Rest. I’ll bring Dr Mills around after breakfast, after you’ve had ten hours of sleep and a meal. Don’t be too harsh on him. He’s a shịshị pincher |
| metaworld-1 | 23 | Nurse Bessey | Nurse Bessey | correct | but his heart’s in the right place. Now rest. Nothing will make us happier than to see you walk out of here on your own two feet. Blink if we’re on the same page.” |
| metaworld-1 | 24 | Nurse Bessey | Nurse Bessey | correct | “Oh, bless you, sweetheart.” |
| metaworld-1 | 25 | Nurse Bessey | Nurse Bessey | correct | “Thank you, Eppie. It means a lot to us.” |
| metaworld-1 | 26 | System | System | correct | [SYSTEM MESSAGE] |
| metaworld-1 | 27 | System | System | correct | “Do You Believe in Karma?” |
| metaworld-1 | 28 | System | System | correct | [YES] / Spend Causality to obtain Potential. |
| metaworld-1 | 29 | System | System | correct | [No] / Oblivion awaits |
| metaworld-1 | 30 | System | System | correct | [No] Selected / Oblivion awaits in 3… 2… |
| metaworld-1 | 31 | System | System | correct | [YES] Selected. |
| metaworld-1 | 32 | System | System | correct | Exchange complete. [Vitality +2] |
| metaworld-1 | 33 | System | System | correct | Euphemia Fontaine [Lana Zacanissian] |
| metaworld-1 | 34 | System | System | correct | TRAITS :: [Prophet of Profits] [Crippled] [Silenced] |
| metaworld-1 | 35 | System | System | correct | Inactive :: [Weak Willed] [Demure] [Fearful] |
| metaworld-1 | 36 | System | System | correct | [YES] / To expend Karmic Causality on Roulette |
| metaworld-1 | 37 | Lana Zacanissian | Lana Zacanissian | correct | “YES!” |
| metaworld-1 | 38 | System | System | correct | [YES] Selected. |
| metaworld-1 | 39 | N | System | wrong | "There are darknesses in life, and there are lights, and you are one of the lights, the light of all lights." |
| metaworld-1 | 40 | System | Lana Zacanissian | wrong | [Songstress] |
| metaworld-1 | 41 | N | Lana Zacanissian | wrong | What she did not know, nor cared for, was that the song’s iconic title was an English corruption of "qué será, será", first used by the Church of St Nicolas as a motto. |
| metaworld-1 | 42 | N | Lana Zacanissian | wrong | Livingston had deliberately taken the original inscription in Italian and then added a Spanish flair because, apparently, there were “many Spanish-speaking people in the world". |
| metaworld-1 | 43 | Lana Zacanissian | System | wrong | [Songstress]? |
| metaworld-1 | 44 | Lana Zacanissian | Lana Zacanissian | correct | At any rate, [Songstress]? |
| metaworld-1 | 45 | System | System | correct | [Songstress] |
| metaworld-1 | 46 | N | Lana Zacanissian | wrong | Lana rubbed her eyes, but the “screen” did not wobble. |
| metaworld-1 | 47 | System | System | correct | [SYSTEM MESSAGE] |
| metaworld-1 | 48 | System | System | correct | “Do You Believe in Karma?” |
| metaworld-1 | 49 | Lana Zacanissian | Lana Zacanissian | correct | “What does that mean?” a voice that could only be hers spoke to the curtain. |
| metaworld-1 | 50 | Lana Zacanissian | Lana Zacanissian | correct | “What the hell is even Karma?” |
| metaworld-1 | 51 | System | System | correct | [SYSTEM MESSAGE] |
| metaworld-1 | 52 | Lana Zacanissian | Lana Zacanissian | correct | “Me? I am just a face for the Entertainment Fundies. Everything I enabled were beautiful compromise… It’s not like I killed anyone. Is this because we sold the IP to the tech bros? Everyone was pardoned |
| metaworld-1 | 53 | Lana Zacanissian | Lana Zacanissian | correct | if you must know. The President didn’t even use an autopen. If this is why I am here instead of in an actual hospital, I object.” |
| metaworld-1 | 54 | System | System | correct | [SYSTEM MESSAGE] |
| metaworld-1 | 55 | Lana Zacanissian | Lana Zacanissian | correct | “Hold up,” Lana’s throat grew suddenly dry once more. |
| metaworld-1 | 56 | Lana Zacanissian | Lana Zacanissian | correct | “Is this divine judgement? If so… what denomination are you? I went to Church a dozen times, if you must know. I donated millions to the Church-led PACs. I’ll convert, right now, if needed.” |
| metaworld-1 | 57 | Lana Zacanissian | Lana Zacanissian | correct | “What happens when… I am out of [Dasein]?” |
| metaworld-1 | 58 | System | System | correct | [SYSTEM MESSAGE] |
| metaworld-1 | 59 | Lana Zacanissian | Lana Zacanissian | correct | “Ah, that’s not so bad. At least it's not hell… So I guess the powers that be ain’t our brand of Christianity…” |
| metaworld-1 | 60 | System | System | correct | [SYSTEM MESSAGE] |
| metaworld-1 | 61 | Lana Zacanissian | Lana Zacanissian | correct | “What the fu—” Lana’s eyes darted from screen to room, to the dark silhouette of her body covered by the white, perforated sheet, then back to the “screen”. |
| metaworld-1 | 62 | Lana Zacanissian | Lana Zacanissian | correct | “I see.” |
| metaworld-1 | 63 | Lana Zacanissian | Lana Zacanissian | correct | “So, is this like Groundhog Day? I know it isn’t a do-over. Are we even on Earth?” |
| metaworld-1 | 64 | Lana Zacanissian | Lana Zacanissian | correct | “Hello? System Sir? Ma’am? Sir, They? Oh my—” |
| metaworld-1 | 65 | Lana Zacanissian | Lana Zacanissian | correct | “[Health]?” |
| metaworld-1 | 66 | System | System | correct | [Health]12 / 25 |
| metaworld-1 | 67 | System | Lana Zacanissian | wrong | This quantification is affected by [Vitality] |
| metaworld-1 | 68 | Lana Zacanissian | Lana Zacanissian | correct | “[Vitality]?” |
| metaworld-1 | 69 | System | System | correct | [Vitality] 15 - 4 (injury) = 11 |
| metaworld-1 | 70 | System | Lana Zacanissian | wrong | The Usurper is presently afflicted by [Crippled] and [Silenced]. |
| metaworld-1 | 71 | Lana Zacanissian | Lana Zacanissian | correct | “Hmm… [Intelligence]?" |
| metaworld-1 | 72 | System | System | correct | [Intelligence] 35 |
| metaworld-1 | 73 | Lana Zacanissian | Lana Zacanissian | correct | “[Comeliness]?” |
| metaworld-1 | 74 | System | System | correct | [Comeliness] 22 - 4 (injury) = 18 |
| metaworld-1 | 75 | Lana Zacanissian | Lana Zacanissian | correct | “Alright…” |
| metaworld-1 | 76 | Lana Zacanissian | Lana Zacanissian | correct | “What the hell is the [The Prophet of Profits]?” |
| metaworld-1 | 77 | System | System | correct | [The Prophet of Profits] |
| metaworld-1 | 78 | Lana Zacanissian | Lana Zacanissian | correct | “I am here because I created too much value for my shareholders?” |
| metaworld-1 | 79 | Lana Zacanissian | Lana Zacanissian | correct | “That doesn’t seem fair.” |
| metaworld-17-19 | 0 | N | U | wrong | "There is nothing on earth intended for innocent people so horrible as a school.” |
| metaworld-17-19 | 1 | N | N | correct | Her “dorm” was Stratford-upon-Avon as homage to the Bard. |
| metaworld-17-19 | 2 | N | Eppie | wrong | Was there an avenging [Usurper] whose [System] power was political policy? |
| metaworld-17-19 | 3 | N | Eppie | wrong | She had barely enough Karma for [Roulette], much less improving the trajectory of the world. |
| metaworld-17-19 | 4 | N | N | correct | True to Sony’s expectation, the interest around “Whatever Will Be” was dying down, and the video of her impromptu performance had completely fallen out of public interest. |
| metaworld-17-19 | 5 | N | Eppie | wrong | Her [Stamina] was still high, so she opted for a meal of cell-crushing McNuggets, fries, and a Fanta to wash it all down. |
| metaworld-17-19 | 6 | N | Eppie | wrong | As someone in possession of a body built through causality, she wanted to run a few tests, such as the impact of saturated fats, salt, and sugar, and if these could be offset by her supernatural [System]. |
| metaworld-17-19 | 7 | Eppie | Eppie | correct | “Hey!” Eppie shouted across the quad. |
| metaworld-17-19 | 8 | Eppie | Eppie | correct | “How’s it going?” |
| metaworld-17-19 | 9 | Eppie | Eppie | correct | “Well, well, well,” Eppie watched the courtyard staring back at her before losing interest. |
| metaworld-17-19 | 10 | Eppie | Eppie | correct | “It’s a good start.” |
| metaworld-17-19 | 11 | N | N | correct | She replenished her [Dasein] to 32, a sweetspot that entailed a minimal cost to maintain her spare [Causality] between 900 and 1000. |
| metaworld-17-19 | 12 | N | N | correct | With her [Strength], [Vitality] and [Dexterity] on 20, she ran like her body possessed no weight. |
| metaworld-17-19 | 13 | N | N | correct | Meanwhile, the academic powerhouses in LAPA were the Chairs of each “art” House, much like in Hogwarts. |
| metaworld-17-19 | 14 | N | Eppie | wrong | Her body was in possession of [Athletics] [Acrobatics] and [Physicality], all in the C-range, which could be improved. [Script Analysis] and [Memorisation] were already being exercised through her daily reading, though there were no discernible improvements. |
| metaworld-17-19 | 15 | N | Eppie | wrong | She had experienced [The Sublime] several times already while listening to new music, and she clearly had no opportunity to witness skills such as [Persuasion] and [Seduction] in practice. |
| metaworld-17-19 | 16 | Eppie | Eppie | correct | If she could indeed replenish stamina with minute amounts of [Causality]... |
| metaworld-17-19 | 17 | N | Eppie | wrong | When it fell below half, and she was drenched from head to toe in perspiration, she paid the pound of flesh in [Causality]. |
| metaworld-17-19 | 18 | N | N | correct | By curfew, when she returned to her dorm, she had managed to achieve a 6:30-minute mile via [Causality]. |
| metaworld-17-19 | 19 | System | System | correct | [Pain Suppression] Rank B to B+ |
| metaworld-17-19 | 20 | System | N | wrong | This trait can be improved through training, endurance, and higher [Wisdom] |
| metaworld-17-19 | 21 | Eppie | Eppie | correct | “Huh. I guess that works.” |
| metaworld-17-19 | 22 | N | Eppie | wrong | She hoped to grow taller, but that would probably involve a whole other kind of [Causality]. |
| metaworld-17-19 | 23 | N | N | correct | She restored all but the last five points of her [Stamina], leaving the rest for sleep. |
| metaworld-17-19 | 24 | Mama Josefina | Mama Josefina | correct | “Hola!” |
| metaworld-17-19 | 25 | Mama Josefina | Mama Josefina | correct | “We haven’t met, but I am Señora Josefina Noceda, your Dorm Mother for Building C. You must be Eppie Fontaine, our little pajarita. Bienvenidos!” |
| metaworld-17-19 | 26 | Mama Josefina | Eppie | wrong | “Aeee—” her Dorm Mother was pleased. |
| metaworld-17-19 | 27 | Mama Josefina | Mama Josefina | correct | “¡Qué cosa más linda, mi amor!” |
| metaworld-17-19 | 28 | Mama Josefina | Mama Josefina | correct | “Eppie, here is Holly HillCORKA, you two be friends now. Okay?” |
| metaworld-17-19 | 29 | Mama Josefina | Mama Josefina | correct | “Okay, okay, my door is always open if you need a consejo or just a little cafecito, but don't think that means you can skip your chores. Josefina does chores for now, but you will too, soon. I’ll bring the last girl on Friday. Nada de dramas. In MY HOUSE |
| metaworld-17-19 | 30 | Mama Josefina | Mama Josefina | correct | we treat each other with respeto and love. If I see any hair-pulling, you’ll be helping me clean all weekend. Si?” |
| metaworld-17-19 | 31 | Eppie | Eppie | correct | “So er… I am Eppie Fontaine. Nice to meet you, Holly.” |
| metaworld-17-19 | 32 | Halle | Halle | correct | “... Umm…” the girl was on the verge of tears. |
| metaworld-17-19 | 33 | Halle | Halle | correct | “My name is Halle Hillock…” |
| metaworld-17-19 | 34 | Eppie | Eppie | correct | Eppie had to bite her lip until it hurt to halt her natural desire to assert dominance by saying, “No, you HILLCORKA now.” |
| metaworld-17-19 | 35 | Eppie | Eppie | correct | What if she could farm… [Causality] from her roommate? |
| metaworld-17-19 | 36 | N | Eppie | wrong | No wonder her [Wisdom] was an astounding [27]. |
| metaworld-17-19 | 37 | Eppie | Eppie | correct | “Do you need help unpacking?” |
| metaworld-17-19 | 38 | Eppie | Eppie | correct | “Are you hungry, Halle? There’s a baller salad bar at the cafeteria.” |
| metaworld-17-19 | 39 | Halle | Halle | correct | “We’re just simple folk,” she explained on repeat. |
| metaworld-17-19 | 40 | Halle | Halle | correct | “My family runs a few small restaurants…” |
| metaworld-17-19 | 41 | N | Eppie | wrong | How much could a [Strength] of 20 bench press? |
| metaworld-17-19 | 42 | N | Eppie | wrong | The answer was “at least her own bodyweight,” which was about 120 pounds, give or take a few massive meals. |
| metaworld-17-19 | 43 | N | Eppie | wrong | With a [System] like hers, her body was currency. |
| metaworld-17-19 | 44 | N | Eppie | wrong | [Athleticism] was key to basic survival, like fighting off potential assailants or fleeing from danger. [Comeliness] and [Charisma] were key to her social capital, used to disarm foes, entice allies, and feign innocence. |
| metaworld-17-19 | 45 | Eppie | Eppie | correct | “HELLO!” |
| metaworld-17-19 | 46 | Eppie | Eppie | correct | “Sorry…” |
| metaworld-17-19 | 47 | Eppie | Eppie | correct | “So er… Surprised to see me?” |
| metaworld-17-19 | 48 | Eppie | Eppie | correct | “Don’t be so dramatic.” |
| metaworld-17-19 | 49 | Eppie | Eppie | correct | “Is it so impossible that I should return?” |
| metaworld-17-19 | 50 | Simone Goode | U | wrong | “You… you fell,” Simone mumbled, then covered her mouth. |
| metaworld-17-19 | 51 | Eppie | Eppie | correct | “Well, they stitched me back together with glue, unlike Humpty Dumpty.” |
| metaworld-17-19 | 52 | Eppie | Eppie | correct | “See? No scars either. I guess it wasn’t that bad.” |
| metaworld-17-19 | 53 | Simone Goode | U | wrong | “It was four storeys…” |
| metaworld-17-19 | 54 | Eppie | Eppie | correct | “Five, actually, now that I am here. Look, you can see the mezzo from here, it’s a two-storey ceiling.” |
| metaworld-17-19 | 55 | Eppie | Eppie | correct | “But I am here now, so it doesn’t matter. Did anyone get into trouble? I almost died, you know.” |
| metaworld-17-19 | 56 | Simone Goode | U | wrong | “T-trouble?” |
| metaworld-17-19 | 57 | Simone Goode | U | wrong | “I… I need to go.” |
| metaworld-17-19 | 58 | Eppie | Eppie | correct | “Simone.” |
| metaworld-17-19 | 59 | Eppie | Eppie | correct | “We’re friends, right?” |
| metaworld-17-19 | 60 | Simone Goode | U | wrong | “Yes? Yes!” |
| metaworld-17-19 | 61 | Simone Goode | Eppie | wrong | “Eppie, can you let go of my bag?” |
| metaworld-17-19 | 62 | Eppie | Eppie | correct | “Of course, in a minute.” |
| metaworld-17-19 | 63 | Eppie | Eppie | correct | “My memory’s super fuzzy at the moment, Simone. I need a friend to rekindle some of it, lest I remember the wrong thing and end up speaking to the wrong people. Could you give me an account? Of what happened that night when I… lost my footing?” |
| metaworld-17-19 | 64 | N | U | wrong | Like fleeing an unwrapped leper, her “friend” tripped over herself to get away from the passively smiling Eppie, hobbling across the concrete. |
| metaworld-17-19 | 65 | N | U | wrong | The girl’s tag, her [Memorisation] recalled, read 151 West 101, Broadway, Manchester, a whole damned hour and a half away by public transit. |
| metaworld-17-19 | 66 | N | U | wrong | Broadway Manchester had a reputation, the type that Fox and Friends would remark to its rural viewers as having “deep poverty” and “not for beginners,” as a result of “community roots.” |
| metaworld-17-19 | 67 | N | U | wrong | But maybe… just maybe, there was [Causality] to be tapped. |
| metaworld-17-19 | 68 | N | U | wrong | Perhaps, through the easing of life’s more predictable miseries, she could glean the truth from her former “friend”. |
| metaworld-17-19 | 69 | Mama Josefina | Mama Josefina | correct | “Hola! Eppie, Hilly. Let’s welcome our final member! Miss Ava Bernstein! She is Jewish, okay? No loud music or movies—we are going to respect her Shabbat. At the cafeteria? No pepperoni, Si? Not even accidentally.” |
| metaworld-17-19 | 70 | Mama Josefina | Mama Josefina | correct | “Ava, mi amor, if you need anything—a regular candle, a special plate, or just a hug because you miss your mama’s cooking—you come to my room on level 1. Josefina will fix you a Kocher Taco.” |
| metaworld-17-19 | 71 | Ava's father (ch. 2) | Ava's father (ch. 2) | correct | “Er… actually, we’re not practising, we’re Hiloni," the father of Ava, a man in a woolen vest despite the August weather, humoured their dorm mother. |
| metaworld-17-19 | 72 | Ava's father (ch. 2) | Ava's father (ch. 2) | correct | “Thank you for the offer, though, it's very kind.” |
| metaworld-17-19 | 73 | Ava | Ava | correct | “Oh my God…” |
| metaworld-17-19 | 74 | Ava | Ava | correct | “Dad… I am a Junior. I’ve been out here since my Freshman year. It’s just a new house. I lived literally across the lawn, in that old building.” |
| metaworld-17-19 | 75 | Ava's father (ch. 2) | Ava's father (ch. 2) | correct | “I know, I know, bubeleh,” the father’s eyes swept over Hilly and herself, stopping when they landed on her. |
| metaworld-17-19 | 76 | Eppie | Eppie | correct | “Hi.” |
| metaworld-17-19 | 77 | Ava's father (ch. 2) | Ava's father (ch. 2) | correct | “What streams are you in?” |
| metaworld-17-19 | 78 | Halle | Halle | correct | “I am a Freshman, Mr Bernstein. So just the basics, I guess. I am here for Musical Theatre, but that won’t be until next year,” Halle replied. |
| metaworld-17-19 | 79 | Eppie | Eppie | correct | “I am not sure, actually,” Eppie laughed awkwardly. |
| metaworld-17-19 | 80 | Eppie | Eppie | correct | “Theatre, I think?” |
| metaworld-17-19 | 81 | N | System | wrong | That’s what the [System] seemed to infer at least. |
| metaworld-17-19 | 82 | Ava's mother (ch. 2) | Ava's mother (ch. 2) | correct | “Our Ava wants to be a dancer, a prima ballerina,” the girl’s mother, a larger-than-life housewife with all the trappings of privilege, held her daughter’s shoulders. |
| metaworld-17-19 | 83 | Ava's mother (ch. 2) | Ava's mother (ch. 2) | correct | “Please help her out if she needs it. We’ll be very grateful.” |
| metaworld-17-19 | 84 | Ava | Ava | correct | “Please just go now,” Ava tried and failed to push her mother’s hands away. |
| metaworld-17-19 | 85 | Ava's father (ch. 2) | U | wrong | “Don’t use the air-conditioning too much, you’ll get sick,” the Dad continued, blithe to his daughter’s desire to find a crack and meld into the floorboard. |
| metaworld-17-19 | 86 | Ava's father (ch. 2) | U | wrong | “Your coat will come later when it's colder. I got them all packed in the garage. I’ll bring them in the fall.” |
| metaworld-17-19 | 87 | N | Eppie | wrong | As her education was performed in the Conservatory Style, there were three sessions a day, labelled in her welcome pack as “The Blocks”. |
| metaworld-17-19 | 88 | N | Eppie | wrong | In the first Semester, a play would be selected for the Sophomore class by the Theatre Chair for “Classically Classic”, and auditions would take place. |
| metaworld-17-19 | 89 | N | Eppie | wrong | At the end of the academic year, the Seniors organised a Spring Gala, open to auditions from Sophomores onwards, though neither Classics nor Musicals measured up to the ultimate showcase that was “LAPA, now with money”. |
| metaworld-17-19 | 90 | N | Eppie | wrong | This was because, having forced the school to re-write its charter, the investors of LAPA needed to show the world that their investment, and indeed, their children, was “worth it”. |
| metaworld-17-19 | 91 | N | Eppie | wrong | These “Projects” were the source of the competitive air that made LAPA renowned across the West Coast; fifty roles were offered to four hundred-odd eligible students. |
| metaworld-17-19 | 92 | N | Eppie | wrong | The losers were banished to perform “dark magic” backstage, while the winners were given the spotlight. |
| metaworld-17-19 | 93 | N | System | wrong | This effectively freed up her mind for the more important aspects of the [System]. |
| metaworld-17-19 | 94 | N | U | wrong | Her [Dasein] was accumulatively expensive, even purchased in single daily units, and the goodwill from her songs wouldn’t last the year; she needed more insurance in the form of songs and accolades so that she could “do good”. |
| metaworld-17-19 | 95 | N | System | wrong | The [System] demanded redemption, but that was her redemption. |
| metaworld-17-19 | 96 | N | U | wrong | To redeem others and gain [Causality], she had to do it the old-fashioned way. |
| metaworld-17-19 | 97 | N | U | wrong | “Yesterday I was clever, so I wanted to change the world. Today I am wise, so I am changing myself." |
| metaworld-17-19 | 98 | Mama Josefina | Mama Josefina | correct | “Dios mío. Did you run to Appalachia? Your theatre teachers will think you’re a changeling! They’ll say, 'What happened to our tiny Sophomore?' and what will you say?” |
| metaworld-17-19 | 99 | Eppie | Eppie | correct | I would say that I had a quasi-divine [System] embedded in my body. |
| metaworld-17-19 | 100 | Ava | Ava | correct | “You know, Josefina’s right.” |
| metaworld-17-19 | 101 | Ava | Ava | correct | “Eppie, have you gotten taller? It’s not an illusion, is it? You feel taller.” |
| metaworld-17-19 | 102 | Eppie | Ava | wrong | “No?” |
| metaworld-17-19 | 103 | Halle | Halle | correct | “Which Gym are you with?” |
| metaworld-17-19 | 104 | Halle | Halle | correct | “Who is your PT? I want her. What’s your thinspo?” |
| metaworld-17-19 | 105 | Eppie | Eppie | correct | “What the hell is thinspo?” |
| metaworld-17-19 | 106 | Halle | Halle | correct | “I wish my thunder thighs were as toned as yours.” |
| metaworld-17-19 | 107 | Eppie | Eppie | correct | “Whoa there,” Eppie felt her face turn suddenly scarlet, firstly because her achievements were karmic, and secondly because she was about to gain some major negative karma. |
| metaworld-17-19 | 108 | Eppie | Eppie | correct | “Stop saying that. Don’t even think about it! The body is a temple, not a prison.” |
| metaworld-17-19 | 109 | Eppie | Mama Josefina | wrong | “You see this? Mama Noceda, now this is peak performance. So soft, so thicc, pure allure, my girl. Keep her away from the musical theatre department, Ava. The boys will lose their minds.” |
| metaworld-17-19 | 110 | Mama Josefina | Mama Josefina | correct | She made the sign of the cross, gave Eppie the stare, and muttered "Ay, Dios mío" under her breath. |
| metaworld-17-19 | 111 | Eppie | Eppie | correct | “You know, you need a lot of stamina in theatre,” she told the Freshman. |
| metaworld-17-19 | 112 | Eppie | Eppie | correct | “You want to come run with me? At 5 AM, we rise, eat a light breakfast, drink water, and do a circuit around the campus. Back by 6 AM, wash up, pack, eat again, start class.” |
| metaworld-17-19 | 113 | Halle | Halle | correct | “I don’t think I have the discipline,” Halle said. |
| metaworld-17-19 | 114 | Halle | Halle | correct | “I'd rather just skip breakfast.” |
| metaworld-17-19 | 115 | Eppie | Eppie | correct | “Nope, terrible idea,” she wagged a finger at her junior. |
| metaworld-17-19 | 116 | Eppie | Eppie | correct | “How about you, Ava?” |
| metaworld-17-19 | 117 | Ava | Ava | correct | “Er…” |
| metaworld-17-19 | 118 | Ava | Ava | correct | “I’ll pass. I don’t think my father likes me running in the dark.” |
| metaworld-17-19 | 119 | Halle | Halle | correct | “We’re running in the dark?” |
| metaworld-17-19 | 120 | Halle | Halle | correct | “Eppie! This is a college campus! There are other people about!” |
| metaworld-17-19 | 121 | Eppie | Eppie | correct | “Yeah, like, a dozen guys, a few professors, the security staff, a cleaner or two, tops,” she smiled back at them. |
| metaworld-17-19 | 122 | Eppie | Eppie | correct | “This isn’t Venice Beach.” |
| metaworld-17-19 | 123 | Halle | Halle | correct | “What if someone…” |
| metaworld-17-19 | 124 | Eppie | Eppie | correct | “You tell them you’re off to see grandmother,” Eppie replied without a beat. |
| metaworld-17-19 | 125 | Mama Josefina | Mama Josefina | correct | "Look at you girls, ¡qué bellas… so atrevidas! Mijas, listen to me: look out for each other and you'll be alright, okay? It's perfectly safe here if you stay near the college grounds. Don’t go past the station.” |
| metaworld-17-19 | 126 | Eppie | Mama Josefina | wrong | “How about this?” |
| metaworld-17-19 | 127 | Eppie | Mama Josefina | wrong | “When school starts, the three. 5:30 AM Yoga, thirty minutes. I’ll teach you.” |
| metaworld-17-19 | 128 | Halle | Halle | correct | “YOU KNOW YOGA?” |
| metaworld-17-19 | 129 | Eppie | Eppie | correct | “I know it very well.” |
| metaworld-17-19 | 130 | Eppie | Halle | wrong | “Where can we get mats? It’s summer, so we can do it in the courtyard of the building, near the back fence. Later, we’ll need to hire a place.” |
| metaworld-17-19 | 131 | Mama Josefina | Mama Josefina | correct | “Mama Josefina will find you something,” their dorm mother said, giving her an approving look. |
| metaworld-17-19 | 132 | Mama Josefina | Mama Josefina | correct | “You are a buena mujer, Eppie. You girls listen to Eppie. In this dorm, you are all sisters.” |
| metaworld-17-19 | 133 | Halle | Halle | correct | “I’ll get the mats.” |
| metaworld-17-19 | 134 | Eppie | Eppie | correct | “Ava?” |
| metaworld-17-19 | 135 | Ava | Ava | correct | “Alright?” |
| metaworld-17-19 | 136 | Ava | Ava | correct | “I guess?” |
| metaworld-17-19 | 137 | Eppie | Eppie | correct | “Give me ten minutes, and I’ll be out and ready to help set up dinner.” |
| metaworld-17-19 | 138 | N | U | wrong | In the privacy of her room, Eppie checked her stats, accounted for the minute increase in [Causality], and performed a head-to-toe in front of the full-length mirror, an essential feature for a performing arts student. |
| metaworld-17-19 | 139 | Eppie | Eppie | correct | Is Martial Arts a [Trait]? |
| metaworld-17-19 | 140 | N | Eppie | wrong | She imagined karate-kicking the person responsible for Eppie’s fall with these stainless-steel gams at [Strength] 30. |
| metaworld-17-19 | 141 | N | Eppie | wrong | She shuddered at the result of [Karmic Rebound]. |
| metaworld-17-19 | 142 | N | Eppie | wrong | Mama Josefina was an angel, and she deserved every possible good bit of [Karma] that she would now direct toward her and more. |
| metaworld-17-19 | 143 | N | Eppie | wrong | When it comes to flan, it really was, as the wise women say, “a moment on the lips, a lifetime on the hips.” |
| metaworld-17-19 | 144 | N | N | correct | Instead, the arriving students congregated at the “Quest Board,” an enormous analogue pin-and-paper corkboard outside the classrooms of the Gen-Ed classes. |
| metaworld-17-19 | 145 | N | N | correct | The semi-circle of people shuffling into and out of the board “walk” was no less than rope drop at California Disney, made worse by the fact that half the student body carried giant duffles, violin cases, trombone boxes, art portfolios and more. |
| metaworld-17-19 | 146 | Eppie | Eppie | correct | “Excuse me, sorry to bother you. Do you know who that is?” |
| metaworld-17-19 | 147 | Senior (ch. 3) | Senior (ch. 3) | correct | “You don’t know Valerie Sanders?” |
| metaworld-17-19 | 148 | Eppie | Eppie | correct | “... Does her family own KFC?” |
| metaworld-17-19 | 149 | Senior (ch. 3) | Senior (ch. 3) | correct | “No, of course not. That’s Valerie, Val for short. She’s the star of the Spring Musical last fall, and she played Katherina in the Production. She’s already starred in several TV commercials and er… her family is loaded? And connected?” |
| metaworld-17-19 | 150 | Eppie | Eppie | correct | “To… the Mafia?” |
| metaworld-17-19 | 151 | Senior (ch. 3) | Senior (ch. 3) | correct | “You’re a fun one. No. I still wouldn’t mess with her, though. I heard that last year, she had beef with some Freshmen, and that Freshmen—” |
| metaworld-17-19 | 152 | Senior (ch. 3) | Senior (ch. 3) | correct | “You don’t happen to be…” |
| metaworld-17-19 | 153 | Eppie | Eppie | correct | “Pufft. Do I look like I fell off a building?” |
| metaworld-17-19 | 154 | Senior (ch. 3) | Senior (ch. 3) | correct | “Oh, thank god,” the boy feigned the mopping of his brow. |
| metaworld-17-19 | 155 | Senior (ch. 3) | Senior (ch. 3) | correct | “That would be awkward, eh? Yeah, don’t mess with Val. Her boyfriend is William Chen.” |
| metaworld-17-19 | 156 | Eppie | Eppie | correct | “Son of Jacky Chan?” |
| metaworld-17-19 | 157 | Senior (ch. 3) | Senior (ch. 3) | correct | “No, you goose. William Chen! You know? Omnia Construction? His dad… er…” |
| metaworld-17-19 | 158 | Senior (ch. 3) | Senior (ch. 3) | correct | “Don’t screw with them, alright? It's a tight clique they got going. Even the teachers keep their distance. William’s got history, but he’s a nice enough, generous enough guy. Don’t tell anyone I told you this.” |
| metaworld-17-19 | 159 | Eppie | Eppie | correct | “Hey! What’s your name?” She called out after him. |
| metaworld-17-19 | 160 | Senior (ch. 3) | Senior (ch. 3) | correct | “Armand! Armand Amar! I am in Visual Arts!” the Senior waved back, then was gone. |
| metaworld-17-19 | 161 | N | N | correct | Their topic for the next six months was “Tragedy”, beginning with Aristotelian works, moving into Shakespeare, ending with the modern American Tragedy of the Commons. |
| metaworld-17-19 | 162 | Dr Kirby | N | wrong | “As some of you may have heard, Dr Cooper, our Theatre Chair, has decided to interrogate an exceedingly difficult Classic for the end-of-year Production. Sophomores |
| metaworld-17-19 | 163 | Dr Kirby | N | wrong | Juniors and Seniors will all take part in a ‘revisionary postmodern production’ of the most controversial Shakespeare play of all—Titus Andronicus. |
| metaworld-17-19 | 164 | Dr Kirby | N | wrong | To wit, we will be heavily focused on narrowing down the sequence of interest for those of you in theatre and technical production. |
| metaworld-17-19 | 165 | Dr Kirby | N | wrong | As for the rest of you, your Arts Chairs will have their own plans.” |
| metaworld-17-19 | 166 | N | Eppie | wrong | Usually, government schools stick to the big “safe” foursome: Romeo and Juliet, Macbeth, Hamlet, and Julius Caesar. |
| metaworld-17-19 | 167 | N | Eppie | wrong | Her [Script Analysis] kicked off. |
| metaworld-17-19 | 168 | N | N | correct | Unlike the old lockers used by the Gen-Ed students, the fee-paying students used new “donated” lockers with electronic pins at the far end of the two-hundred-meter-long corridor running below the old school building. |
| princess-void-4-26 | 0 | Narika | Narika | correct | “I understand that Void Princess Kanori is no more,” Narika says. |
| princess-void-4-26 | 1 | Sykora | Sykora | correct | “Correct,” Sykora says. |
| princess-void-4-26 | 2 | Sykora | Sykora | correct | “We’re investigating why.” |
| princess-void-4-26 | 3 | Narika | Narika | correct | “As am I.” |
| princess-void-4-26 | 4 | Sykora | Sykora | correct | “You needn’t waste your time, Narika. There is knowledge only I am privy to and there are avenues only I have available.” |
| princess-void-4-26 | 5 | Narika | Sykora | wrong | “Inadama told you to find a daemon,” she says. |
| princess-void-4-26 | 6 | Narika | Sykora | wrong | “Kanori had it in her sector and someone killed her over it. Now you want to know why.” |
| princess-void-4-26 | 7 | Sykora | Sykora | correct | “I really just hate you quite a lot,” Sykora says. |
| princess-void-4-26 | 8 | Narika | Narika | correct | “And I you,” Narika says. |
| princess-void-4-26 | 9 | Sykora | Sykora | correct | “How does everyone in the goddamn firmament know about this goddamn daemon?” |
| princess-void-4-26 | 10 | Narika | Narika | correct | “You beat her at a duel, she quite publicly demanded your condition, and then I hear you foiled an assassination attempt on Tamion. Which is where your daemon foundry is. It’s simple enough to put two-and-two together.” |
| princess-void-4-26 | 11 | Sykora | Sykora | correct | “Why are you so disastrously obsessed with me, Narika? Not enough going on in Glory Banner?” |
| princess-void-4-26 | 12 | Narika | Narika | correct | “Every Void Princess is watching you, Sykora. Not all of them as successful, or as closely, as I am. But you’re the first of us to break out of the position since the Malkest tragedy. And in recognition, not ignominy. Did you not imagine you’d be attracting attention? What kind of daemon is it?” |
| princess-void-4-26 | 13 | Sykora | Sykora | correct | “The fabricant manager told us it was a Gravitas player.” |
| princess-void-4-26 | 14 | Narika | Narika | correct | “Not likely.” |
| princess-void-4-26 | 15 | Sykora | Sykora | correct | “I know that, Narika. You don’t think I know that?” |
| princess-void-4-26 | 16 | Sykora | Sykora | correct | “Look. Stay out of this one, right? I have no reason to trust you with anything I’m doing. Not after last time. Not after you lied to my face and spilled my secrets.” |
| princess-void-4-26 | 17 | Narika | Narika | correct | “Grantyde told you, then.” |
| princess-void-4-26 | 18 | Sykora | Sykora | correct | “He did.” |
| princess-void-4-26 | 19 | Sykora | Sykora | correct | “He told me readily. Come on up, dove.” |
| princess-void-4-26 | 20 | Sykora | Sykora | correct | “So if you imagined you could drive any kind of wedge between us, you were sadly mistaken.” |
| princess-void-4-26 | 21 | Narika | Narika | correct | “I know.” |
| princess-void-4-26 | 22 | Narika | Narika | correct | “He told me he was going to tell you.” |
| princess-void-4-26 | 23 | Sykora | Sykora | correct | “You keep posing these damn quandaries to my man like he’s some kind of experiment. Just because you don’t have your own husband doesn’t give you the right to pester mine.” |
| princess-void-4-26 | 24 | Narika | Narika | correct | “And we arrive once again at the ha ha Narika’s single checkpoint you place into every conversation.” |
| princess-void-4-26 | 25 | Narika | Narika | correct | “I consider the husband-of-the-void law an abomination.” |
| princess-void-4-26 | 26 | Sykora | Sykora | correct | “Grant isn’t a husband-of-the-void.” |
| princess-void-4-26 | 27 | Narika | Narika | correct | “I know. Not all of us have your fortune, Sykora.” |
| princess-void-4-26 | 28 | Sykora | Sykora | correct | “You broke your oath to me,” Sykora says. |
| princess-void-4-26 | 29 | Sykora | Sykora | correct | “You swore on Kiar and you broke that oath. I take that as a—” |
| princess-void-4-26 | 30 | Narika | Narika | correct | “I’m sorry,” Narika says. |
| princess-void-4-26 | 31 | Narika | Narika | correct | “For what it’s worth,” Narika says. |
| princess-void-4-26 | 32 | Narika | Narika | correct | “I can’t regret telling Her High Majesty what she demanded of me. But yes. I swore an oath to you and broke it, and I am sorry, Sykora.” |
| princess-void-4-26 | 33 | Sykora | Sykora | correct | “You… uh.” |
| princess-void-4-26 | 34 | Sykora | Sykora | correct | “I suppose if the Empress commanded you it’s somewhat understandable. As long as you know how you erred.” |
| princess-void-4-26 | 35 | Narika | Narika | correct | “I do,” Narika says. |
| princess-void-4-26 | 36 | Sykora | Sykora | correct | “Right. Well.” |
| princess-void-4-26 | 37 | Sykora | Sykora | correct | “Apology accepted, I suppose.” |
| princess-void-4-26 | 38 | Sykora | Sykora | correct | “Provided you stay out of my business on this.” |
| princess-void-4-26 | 39 | Grant | Grant | correct | “It’s not because we don’t trust you,” Grant says. |
| princess-void-4-26 | 40 | Sykora | Sykora | correct | “Not entirely,” Sykora clarifies. |
| princess-void-4-26 | 41 | Sykora | Sykora | correct | “But whatever is happening here, Void Princesses are uniquely vulnerable to it. And as loathsome a bug as you are, I suppose I’ve already made a habit of saving your life. I might as well keep it going.” |
| princess-void-4-26 | 42 | Narika | Narika | correct | “If your request is I remain unattached to this situation, then I will. What I came here to discuss in the main isn’t Cloud Gate’s Princess, but its territory. Juice, Majesty?” |
| princess-void-4-26 | 43 | Grant | Grant | correct | “I’m all right,” Grant says. |
| princess-void-4-26 | 44 | Narika | Narika | correct | “Kanori was a middling Princess. Too focused on plucking her portions, unwilling to gamble on difficult acquisitions or annexations. She did all right, for being the neighbor of two Void Princesses as ambitious as we are. But her territory was no great goliath and her loss is no mighty tragedy.” |
| princess-void-4-26 | 45 | Sykora | Sykora | correct | “Callously stated,” Sykora says. |
| princess-void-4-26 | 46 | Narika | Narika | correct | “I’m only saying what we both know. I intend to suggest to the Palatines that there is no need to replace Kanori. That there are already more than enough Void Princesses, and that her ZKZ is better drawn back into the Palatine fold than left to idle on the frontier. They’ll salivate over that |
| princess-void-4-26 | 47 | Narika | Narika | correct | and if you and I make a show of cooperation, that’s rare enough I imagine we can convince the Empress. Her territory we can divide between you and me, and the Princess of the Bright Covenant.” |
| princess-void-4-26 | 48 | Sykora | Sykora | correct | “Bright Covenant, hmm?” |
| princess-void-4-26 | 49 | Sykora | Sykora | correct | “Princess Dantia?” |
| princess-void-4-26 | 50 | Narika | Narika | correct | “Already overextended, from what I hear. She’ll scoop a system or two, maybe put up a fight for the resource-rich ones close to her boundary. But she’ll present no real resistance, I should think. Too busy expanding her counterspin with that ungainly privateer corps of hers.” |
| princess-void-4-26 | 51 | Sykora | Sykora | correct | “What, you don’t think her system is sewwww innovative?” |
| princess-void-4-26 | 52 | Narika | Narika | correct | “Oh, it’s sewwww innovative.” |
| princess-void-4-26 | 53 | Narika | Narika | correct | “But while she’s busy innovating, we’ll get busy taking.” |
| princess-void-4-26 | 54 | Sykora | Sykora | correct | “So, what. You came here with the offer to split Cloud Gate between us?” |
| princess-void-4-26 | 55 | Narika | Narika | correct | “I came here to tell you I’m ripping Cloud Gate from you entirely, sister.” |
| princess-void-4-26 | 56 | Narika | Narika | correct | “And we’ll claw and spit like two rabid kindeks over every piece of it, just like always. But if you advocate with me, we’ll get the chance to see who earns it.” |
| princess-void-4-26 | 57 | Sykora | Sykora | correct | “All right. Fine.” |
| princess-void-4-26 | 58 | Sykora | Narika | wrong | “Off to cut one another’s throats, then.” |
| princess-void-4-26 | 59 | Narika | Narika | correct | “That’s our remit,” Narika says. |
| princess-void-4-26 | 60 | Sykora | Sykora | correct | “You’re going to be an aunt, you know.” |
| princess-void-4-26 | 61 | Narika | Narika | correct | “Am I?” |
| princess-void-4-26 | 62 | Narika | Sykora | wrong | “You told Inadama where she could stick it when it came to family.” |
| princess-void-4-26 | 63 | Sykora | Sykora | correct | “I would never be her daughter,” Sykora says. |
| princess-void-4-26 | 64 | Sykora | Sykora | correct | “But I’d be your sister, hateful as you are.” |
| princess-void-4-26 | 65 | Narika | Narika | correct | “An excellent pitch. I can see why the nobles are queueing for your time.” |
| princess-void-4-26 | 66 | Sykora | Sykora | correct | “Every family needs an evil aunt or two. I can point you out to my children and say that’s Auntie Narika. She’s what happens if you let your pride pickle too long.” |
| princess-void-4-26 | 67 | Narika | Sykora | wrong | “Get out of my face, Black Pike.” |
| princess-void-4-26 | 68 | Sykora | Narika | wrong | “You get out of my dome, Glory Banner.” |
| princess-void-4-26 | 69 | Sykora | Sykora | correct | “I have Cloud Gate’s survivors next. Off with you.” |
| princess-void-4-26 | 70 | Grant | Grant | correct | “Give me a second.” |
| princess-void-4-26 | 71 | Grant | Grant | correct | “I need a moment with Narika.” |
| princess-void-4-26 | 72 | Grant | Grant | correct | “Pardon me, gents,” Grant says. |
| princess-void-4-26 | 73 | Narika | Narika | correct | “Let him through, Sergeant.” Narika calls from behind the wall of HAKed men. |
| princess-void-4-26 | 74 | Grant | Grant | correct | “Can I ask you something?” Grant asks. |
| princess-void-4-26 | 75 | Narika | Narika | correct | “Give us some space, Tari.” |
| princess-void-4-26 | 76 | Grant | Grant | correct | “You said not all of us have your fortune,” he says. |
| princess-void-4-26 | 77 | Grant | Grant | correct | “When you were talking about a free husband.” |
| princess-void-4-26 | 78 | Narika | Narika | correct | “Hmm.” |
| princess-void-4-26 | 79 | Narika | Narika | correct | “Not my best riposte, but she wields you well.” |
| princess-void-4-26 | 80 | Grant | Grant | correct | “Was it just a riposte? If you were given the option of having a free husband, like Sykora does. Would you stop taking K-wort and get one, or would you stay on?” |
| princess-void-4-26 | 81 | Narika | Narika | correct | “Why are you asking me this?” |
| princess-void-4-26 | 82 | Grant | Grant | correct | “You’re my sister-in-law,” he says. |
| princess-void-4-26 | 83 | Grant | Grant | correct | “And I know nothing about you. And there’s a lot of new stuff happening with me and Sykora, and I think we might have the chance to reapproach how this thing is between us and you. And to be… I don’t know.” |
| princess-void-4-26 | 84 | Narika | Narika | correct | “A family,” Narika says. |
| princess-void-4-26 | 85 | Grant | Grant | correct | “Uh.” |
| princess-void-4-26 | 86 | Grant | Grant | correct | “Yeah. I guess so.” |
| princess-void-4-26 | 87 | Narika | Narika | correct | “I don’t know,” she says. |
| princess-void-4-26 | 88 | Narika | Narika | correct | “I appreciate how focused my solitude makes me. I already have so much to concern myself with. Being an aunt or a sister is already fondness and folly. Let alone a wife. Back before Sykora had a husband |
| princess-void-4-26 | 89 | Narika | Narika | correct | she was much more aggressive in going after my border systems. You have distracted and mellowed her. I’m more vicious than her, now. Not how it used to be.” |
| princess-void-4-26 | 90 | Grant | Grant | correct | “So no?” |
| princess-void-4-26 | 91 | Narika | Narika | correct | “So I don’t know.” |
| princess-void-4-26 | 92 | Narika | Narika | correct | “Kabira’s wort does an excellent job of managing libido. Of sharpening my mind. But—” |
| princess-void-4-26 | 93 | Narika | Narika | correct | “I never considered myself a lonely person. But the way Sykora looks at you. How does that feel, I wonder. To need someone that badly, to the point of dependency. Of weakness.” |
| princess-void-4-26 | 94 | Narika | Narika | correct | “It ought to repulse me.” |
| princess-void-4-26 | 95 | Grant | Grant | correct | “But it doesn’t?” |
| princess-void-4-26 | 96 | Narika | Narika | correct | “Goodbye, Prince.” |
| princess-void-4-26 | 97 | Narika | Narika | correct | “I trust you’ll prevent your feral wife from eating my nieces and nephews. Please share with her my congratulations on your upcoming children.” |
| princess-void-4-26 | 98 | Grant | Grant | correct | “I don’t know if she’d believe me.” |
| princess-void-4-26 | 99 | Narika | Narika | correct | “That’s why I’m sharing them.” |
| princess-void-4-26 | 100 | Sykora | Sykora | correct | “Let them in,” she says. |
| princess-void-4-26 | 101 | Sykora | Sykora | correct | “But I want one of us camouflaged in that treeline. Just in case.” |
| princess-void-4-26 | 102 | Ajax | Sykora | wrong | “Do it myself, Majesty.” |
| princess-void-4-26 | 103 | Ajax | Sykora | wrong | “Cloud Gate has arrived, Majesty. With more than the pre-agreed force. Full platoon.” |
| princess-void-4-26 | 104 | Sykora | Sykora | correct | “Trying to intimidate us, I imagine. I’d hoped we might play nice, but we’ll need to pull the Waian card before the day is over.” |
| princess-void-4-26 | 105 | Ajax | Sykora | wrong | “Get me a spear,” a sourceless voice calls. |
| princess-void-4-26 | 106 | Ajax | Sykora | wrong | “And stow my suit.” |
| princess-void-4-26 | 107 | Grant | Grant | correct | “Let me,” Grant says. |
| princess-void-4-26 | 108 | Grant | Sykora | wrong | “You should get ready.” |
| princess-void-4-26 | 109 | Grant | Grant | correct | “Narika says congratulations, by the way,” Grant whispers to Sykora, as their counterparts assemble. |
| princess-void-4-26 | 110 | Niminoa | Niminoa | correct | “The crew of the Cloud Gate greets the Princess of the Black Pike,” the freckled woman says. |
| princess-void-4-26 | 111 | Niminoa | Niminoa | correct | “I am Niminoa, Kanori’s majordomo.” |
| princess-void-4-26 | 112 | Sykora | Sykora | correct | “Greetings, majordomo.” |
| princess-void-4-26 | 113 | Sykora | Sykora | correct | “You have my condolences for the loss of Void Princess Kanori, and my promise that I will not rest until her death is solved.” |
| princess-void-4-26 | 114 | Niminoa | Niminoa | correct | “Appreciated, Majesty. But I am afraid that my comrades and I have not come on glad tidings or to bandy conversation.” |
| princess-void-4-26 | 115 | Sykora | Sykora | correct | “Neither have we,” Sykora says. |
| princess-void-4-26 | 116 | Sykora | Niminoa | wrong | “These next few days will be critical to the security of both our sectors. Of the entire Empire, even. The Black Pike has elected a policy of nondisclosure, and I strenuously suggest the Cloud Gate does the same. Were the true nature of Kanori’s death to be made public |
| princess-void-4-26 | 117 | Sykora | Niminoa | wrong | it would invite panic and speculation to a degree that would threaten your deceased Princess’s honor, to say nothing of its effects on the perception of Imperial security.” |
| princess-void-4-26 | 118 | Niminoa | Niminoa | correct | “On that score, at least, we agree,” Niminoa says. |
| princess-void-4-26 | 119 | Niminoa | Sykora | wrong | “Not, I think, on what happens next.” |
| princess-void-4-26 | 120 | Sykora | Niminoa | wrong | “And what would that be?” |
| princess-void-4-26 | 121 | Niminoa | Niminoa | correct | “This dome has been surrounded by Cloud Gate marines.” |
| princess-void-4-26 | 122 | Niminoa | Niminoa | correct | “You will not be returning to the Black Pike. You’ll be our guest aboard the Cloud Gate, while we ascertain your role in Kanori’s death.” |
| princess-void-4-26 | 123 | Sykora | Sykora | correct | “I think not. My chief engineer is aboard the Pike, with a recording of Kanori’s final call locked and ready to broadcast wide, at my signal or in my absence. I am sure the Imperial Core chancellors and your governesses will be intrigued by what, exactly—” Sykora crooks a finger. |
| princess-void-4-26 | 124 | Sykora | Sykora | correct | “—Kanori did to be the first Void Princess executed by kill phrase during the Zithran regime,” Sykora continues, as though no speartip, held by an invisible hand, now presses against Niminoa’s neck. |
| princess-void-4-26 | 125 | Sykora | Sykora | correct | “In fact, this little display has sapped my generosity.” |
| princess-void-4-26 | 126 | Sykora | Sykora | correct | “I do believe you will be our guest aboard the Pike, Majordomo Niminoa. You will accompany us to the Imperial Core, where we will investigate the office from which the kill phrase was issued. In this way you’ll be given the opportunity to clear your deceased Princess’s name |
| princess-void-4-26 | 127 | Sykora | Sykora | correct | a gift for which my only required recompense is your full cooperation.” |
| princess-void-4-26 | 128 | Niminoa | Niminoa | correct | “Perhaps,” Niminoa says, “we might start this conversation over.” |
| princess-void-4-26 | 129 | Sykora | Sykora | correct | “Aboard the Pike, perhaps,” Sykora prompts. |
| princess-void-4-26 | 130 | Niminoa | Niminoa | correct | “Perhaps.” |
| princess-void-4-26 | 131 | Sykora | Sykora | correct | “You know, Nim. I think we are going to make a wonderful team.” |
| princess-void-4-37 | 0 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “I’m not going to waste much more time repeating the things that others have already said, much better than I could have. There’s feasting and dancing to be done.” |
| princess-void-4-37 | 1 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “I have a pretty limited frame of reference for how these things are supposed to go,” Tymar says. |
| princess-void-4-37 | 2 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “Grantyde and Sykora sent me a few dozen film versions of these weddings to prepare me, and I’ve done my due diligence on those |
| princess-void-4-37 | 3 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | from which I gather that there are commonly massacres or loud objections at Maekyonite weddings. I’m going to have to ask everyone to wait until after the reception if they want to get any massacring in, because I’ve seen the cake and I can’t check out before I’ve had a piece.” |
| princess-void-4-37 | 4 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “I asked Grantyde if there were particular denomination’s traditions that I should use,” Tymar says. |
| princess-void-4-37 | 5 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “He and I agreed that tradition is fine, but we’re out beyond most of it at this point. As so many of you have noted in your speeches honoring this couple, nothing about the love we’re here to celebrate today is traditional. Not in how it began |
| princess-void-4-37 | 6 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | or how it is maintained. The Princess and Prince of the Black Pike have, at every step, refused to take the easy ways or the well-trod paths. They have changed for one another, and when they couldn’t |
| princess-void-4-37 | 7 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | they have insisted that their world change instead. And it’s a testament to the overwhelming strength of their love that it has.” |
| princess-void-4-37 | 8 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “But there are some experiences of such weight that language fails us.” |
| princess-void-4-37 | 9 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “And it’s at those moments that a little touch of tradition can help us. So. With that in mind.” |
| princess-void-4-37 | 10 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “Do you, Grant Hyde of Maekyon, take Sykora to be your lawfully wedded wife? Do you promise to love and cherish her, in good times and in bad, in sickness and in health, for richer for poorer, for better for worse, and forsaking all others, keep yourself only unto her |
| princess-void-4-37 | 11 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | for so long as you both shall live?” |
| princess-void-4-37 | 12 | Grant Hyde | Grant Hyde | correct | “I do.” |
| princess-void-4-37 | 13 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “And do you, Sykora of the Black Pike, take Grant to be your lawfully wedded husband? Do you promise to love and cherish him, in good times and in bad, in sickness and in health, for richer for poorer, for better for worse, and forsaking all others, keep yourself only unto him |
| princess-void-4-37 | 14 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | for so long as you both shall live?” |
| princess-void-4-37 | 15 | Sykora | Sykora | correct | “I do,” Sykora sobs. |
| princess-void-4-37 | 16 | Sykora | Sykora | correct | “I do, I do.” |
| princess-void-4-37 | 17 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “Then by the authority vested in me by Zithra XIX, Empress and High Majesty of the Taiikari Empire, I pronounce you man and wife, for the second and final time.” |
| princess-void-4-37 | 18 | Brother Tymar of Indrik | Vora | wrong | “Kiss him, sister.” |
| princess-void-4-37 | 19 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “Ladies, gentlemen, friends, family.” |
| princess-void-4-37 | 20 | Brother Tymar of Indrik | Brother Tymar of Indrik | correct | “The Prince and Princess of the Black Pike.” |
| princess-void-4-37 | 21 | Grant Hyde | Grant Hyde | correct | “Jeez. You were right about that stuff.” |
| princess-void-4-37 | 22 | Sykora | Sykora | correct | “The Breedmate’s boon?” Sykora calls over the hum of the hairdryer. |
| princess-void-4-37 | 23 | Grant Hyde | Grant Hyde | correct | “Yep. It was, uh… dramatic.” |
| princess-void-4-37 | 24 | Sykora | Sykora | correct | “Which part? The taste or the aftermath?” |
| princess-void-4-37 | 25 | Grant Hyde | Grant Hyde | correct | “Both.” |
| princess-void-4-37 | 26 | Sykora | Sykora | correct | “That’s why I only had one slice of cake.” |
| princess-void-4-37 | 27 | Sykora | Sykora | correct | “I understand that it’s not exactly mood-setting. But we’re both squeaky-clean now, and it’ll give us energy.” |
| princess-void-4-37 | 28 | Sykora | Sykora | correct | “And keep us both, uh—cleared out. There’ll be no getting up to use the bathroom or stopping for a breather. Give me your wrist, dove.” |
| princess-void-4-37 | 29 | Grant Hyde | Grant Hyde | correct | “We can’t take breaks?” |
| princess-void-4-37 | 30 | Sykora | Sykora | correct | “You’re not going to let me,” she says. |
| princess-void-4-37 | 31 | Grant Hyde | Sykora | wrong | “I promise I will. If you need them.” |
| princess-void-4-37 | 32 | Sykora | Sykora | correct | “You won’t, dove. Not if the nectar does what it’s supposed to.” |
| princess-void-4-37 | 33 | Sykora | Grant Hyde | wrong | “That’s okay. It’s right. There’s no stopping it when it starts. No going back. Now the other.” |
| princess-void-4-37 | 34 | Grant Hyde | Grant Hyde | correct | “What are these?” |
| princess-void-4-37 | 35 | Sykora | Sykora | correct | “These are lover’s shackles,” she says. |
| princess-void-4-37 | 36 | Sykora | Sykora | correct | “A holdover from the ceremonies of old, when the man had to be chained to the wall so his breedmate could escape if she wished. We’re using the collar, of course.” |
| princess-void-4-37 | 37 | Grant Hyde | Grant Hyde | correct | “Right.” |
| princess-void-4-37 | 38 | Grant Hyde | Grant Hyde | correct | “You wanna test it?” |
| princess-void-4-37 | 39 | Sykora | Sykora | correct | “I trust it,” she says. |
| princess-void-4-37 | 40 | Sykora | Sykora | correct | “But if you’d like to—” |
| princess-void-4-37 | 41 | Grant Hyde | Grant Hyde | correct | “Lonesome,” he says, and a tingling pulse radiates out of the collar. |
| princess-void-4-37 | 42 | Grant Hyde | Grant Hyde | correct | “Goddamn.” |
| princess-void-4-37 | 43 | Sykora | Sykora | correct | “No hesitation.” |
| princess-void-4-37 | 44 | Sykora | Sykora | correct | “That’s such a boy thing. I’m glad it’s true for Maekyonites, too.” |
| princess-void-4-37 | 45 | Grant Hyde | Grant Hyde | correct | “I was curious.” |
| princess-void-4-37 | 46 | Sykora | Sykora | correct | “If you’re—” She bites her lip. |
| princess-void-4-37 | 47 | Sykora | Sykora | correct | “I know you had that experience.” |
| princess-void-4-37 | 48 | Sykora | Sykora | correct | “Of losing control. And I can’t even begin to imagine. If you want to do this in some other way—there’s drugs that will let me ovulate and conceive without the bite. I just want to check. One last time.” |
| princess-void-4-37 | 49 | Grant Hyde | Grant Hyde | correct | “I can’t think of anything I want in the entire firmament more than this.” |
| princess-void-4-37 | 50 | Sykora | Sykora | correct | “I can’t, either.” |
| princess-void-4-37 | 51 | Grant Hyde | Grant Hyde | correct | “You’re shaking,” he murmurs. |
| princess-void-4-37 | 52 | Sykora | Sykora | correct | “I’m—” She swallows. |
| princess-void-4-37 | 53 | Sykora | Sykora | correct | “I’m just a little overwhelmed. That we’re finally here.” |
| princess-void-4-37 | 54 | Grant Hyde | Grant Hyde | correct | “Are you afraid?” |
| princess-void-4-37 | 55 | Grant Hyde | Grant Hyde | correct | “We can just do it normal tonight. Maybe the bite happens on the Pike, or we can use actual restraints. I don’t mind.” |
| princess-void-4-37 | 56 | Sykora | Sykora | correct | “No. I want it like this. I don’t want it sterile and safe.” |
| princess-void-4-37 | 57 | Sykora | Sykora | correct | “I want you to change me tonight,” she whispers. |
| princess-void-4-37 | 58 | Sykora | Sykora | correct | “I want to be bred.” |
| princess-void-4-37 | 59 | Sykora | Sykora | correct | “You are so big,” she says, as if she’s thinking the same thing he is. |
| princess-void-4-37 | 60 | Grant Hyde | Grant Hyde | correct | “I’m sorta overwhelmed too,” he says. |
| princess-void-4-37 | 61 | Grant Hyde | Grant Hyde | correct | “I, uh. I don’t want you to get hurt.” |
| princess-void-4-37 | 62 | Sykora | Sykora | correct | “I’m not afraid of some rough handling, silly Maekyonite. Taiikari girls are made for this.” |
| princess-void-4-37 | 63 | Sykora | Sykora | correct | “Why do you think the Gods of the Firmament saw fit to grace me with these hips?” |
| princess-void-4-37 | 64 | Sykora | Sykora | correct | “It’s just… this is it.” |
| princess-void-4-37 | 65 | Sykora | Sykora | correct | “There’s no going back. After tonight I belong to you.” |
| princess-void-4-37 | 66 | Grant Hyde | Grant Hyde | correct | “We belong to each other,” he says. |
| princess-void-4-37 | 67 | Sykora | Sykora | correct | “Of course,” she says. |
| princess-void-4-37 | 68 | Sykora | Sykora | correct | “And we did already, of course. But it’s about to be real. Biological.” |
| princess-void-4-37 | 69 | Sykora | Sykora | correct | “Permanent.” |
| princess-void-4-37 | 70 | Sykora | Sykora | correct | “I know it’s not how you see us, but…” |
| princess-void-4-37 | 71 | Sykora | Sykora | correct | “I guess it’s my Taiikari brain. Looking for something. To be claimed.” |
| princess-void-4-37 | 72 | Grant Hyde | Grant Hyde | correct | “Well, if my commanding officer insists.” |
| princess-void-4-37 | 73 | Sykora | Sykora | correct | “You can’t feel guilty about what you’re about to do to me. Okay? I’m aware of it. I accept it. I’m excited for it. This is everything to me, Grant.” |
| princess-void-4-37 | 74 | Sykora | Sykora | correct | “This is everything I thought I’d never have.” |
| princess-void-4-37 | 75 | Grant Hyde | Sykora | wrong | “Promise you’ll use the collar if you need it.” |
| princess-void-4-37 | 76 | Sykora | Grant Hyde | wrong | “I promise.” |
| princess-void-4-37 | 77 | Grant Hyde | Grant Hyde | correct | “Okay, then.” |
| princess-void-4-37 | 78 | Grant Hyde | Grant Hyde | correct | “What do I do?” |
| princess-void-4-37 | 79 | Sykora | Sykora | correct | “Just… be tender with me for a moment, Prince Grantyde,” she says. |
| princess-void-4-37 | 80 | Sykora | Sykora | correct | “Be tender now, because when we start, you won’t be.” |
| princess-void-4-37 | 81 | Grant Hyde | Sykora | wrong | “Do you want me to warm you up? Maybe give you one on your own first?” |
| princess-void-4-37 | 82 | Sykora | Grant Hyde | wrong | “I’m not worried about cumming, dove. God knows. I need to conserve every bit of energy.” |
| princess-void-4-37 | 83 | Sykora | Sykora | correct | “I’m hoping to stay awake the whole time, but if I don’t, you keep going, okay?” |
| princess-void-4-37 | 84 | Grant Hyde | Grant Hyde | correct | “Are you sure?” |
| princess-void-4-37 | 85 | Sykora | Sykora | correct | “I am. I mean, you’ll keep going, regardless.” |
| princess-void-4-37 | 86 | Sykora | Sykora | correct | “But this is my consent.” |
| princess-void-4-37 | 87 | Grant Hyde | Grant Hyde | correct | “Is that the nectar?” |
| princess-void-4-37 | 88 | Sykora | Sykora | correct | “My fangs are… pretty eager.” |
| princess-void-4-37 | 89 | Grant Hyde | Sykora | wrong | “I guess it’s time.” |
| princess-void-4-37 | 90 | Sykora | Grant Hyde | wrong | “I guess it is.” |
| princess-void-4-37 | 91 | Sykora | Sykora | correct | “Look out there.” |
| princess-void-4-37 | 92 | Sykora | Sykora | correct | “The world we won. The first great piece of our legacy. By the time its sun rises, we’ll have another.” |
| princess-void-4-37 | 93 | Sykora | U | wrong | She cups his ear, whispers into it: “You’re about to make a mother out of me.” |
| princess-void-4-37 | 94 | Sykora | Sykora | correct | “Are you ready?” |
| princess-void-4-37 | 95 | Grant Hyde | Grant Hyde | correct | “I’m ready,” he says. |
| princess-void-4-37 | 96 | Grant Hyde | Sykora | wrong | “I love you.” |
| princess-void-4-37 | 97 | Sykora | Grant Hyde | wrong | “I love you too.” |
| princess-void-4-37 | 98 | Sykora | Sykora | correct | “I love you so fucking much, Grant Hyde.” |
| sky-pride-14 | 0 | Tian | Tian | correct | “Really, Grandpa. Why do we keep getting attacked? Even the rabbits attacked us.” |
| sky-pride-14 | 1 | Tian | Tian | correct | “What was that you said?” |
| sky-pride-14 | 2 | Tian | Tian | correct | “You said something.” |
| sky-pride-14 | 3 | Tian | Tian | correct | “How long is this going to last for? I can’t go around getting attacked by animals all the time.” |
| sky-pride-14 | 4 | N | N | correct | He still had a vague sense of the junkyard being ‘home,’ but it was already a faint feeling and fading fast. After just two weeks, he was already convinced that the forests were better. He could use fires, since he didn’t have to hide from human eyes here. There was way more, and better |
| sky-pride-14 | 5 | Tian | Tian | correct | “Grandpa? Do we really need to go to the sect? My body is fixed now, right? So even if it’s a really bad cultivation method-” |
| sky-pride-14 | 6 | Tian | Tian | correct | “How do we get into the sect then? Without the humans killing us?” |
| sky-pride-14 | 7 | Tian | Tian | correct | “I feel like there was a lot going on in that answer, Grandpa.” |
| sky-pride-14 | 8 | Tian | Tian | correct | “What’s a criminal organization?” |
| sky-pride-14 | 9 | Tian | Tian | correct | “You said laws are a cultivation method, right?” |
| sky-pride-14 | 10 | Grandpa | Grandpa (ch. 1) | wrong | New rule- the correct answer to any and every question is ‘it’s complicated.’ Let's get into it. |
| sky-pride-14 | 11 | Tian | Tian | correct | “These are farmers?” |
| sky-pride-14 | 12 | Tian | Tian | correct | “What’s the difference?” |
| sky-pride-14 | 13 | Tian | Tian | correct | “Grandpa, I didn’t understand any of that.” |
| sky-pride-14 | 14 | N | N | correct | Some were small, just a little bigger than him, while others were what Tian thought of as “full sized.” |
| sky-pride-14 | 15 | Tian | Tian | correct | “I don’t understand any of this,” Tian muttered. |
| sky-pride-14 | 16 | N | N | correct | The way humans ‘worked’ with other species was to beat them into submission. |
| sky-pride-14 | 17 | Tian | Tian | correct | “Why’s that, Grandpa?” |
| sky-pride-14 | 18 | Tian | Tian | correct | “Why?” |
| sky-pride-14 | 19 | Grandpa | Grandpa (ch. 1) | wrong | Since there are ‘good’ orthodox cultivators here, then the bad ones must be around too. |
| sky-pride-22-23 | 0 | Fan | Fan | correct | “Introductions first. You are Junior Brother Tian. We are your senior brothers Fan, Tang and Su.” |
| sky-pride-22-23 | 1 | Tian | Tian | correct | “Nice to meet you, Senior Brothers. This is my first mission, so please look out for me.” |
| sky-pride-22-23 | 2 | Fan | Fan | correct | “Naturally, naturally. Now, did you go to the mission hall to get a copy of the mission?” |
| sky-pride-22-23 | 3 | Tian | Tian | correct | “Yes, Senior Brother Fan.” |
| sky-pride-22-23 | 4 | Fan | Fan | correct | “Go to Shallow River Village and slay the demon. Except it’s not a demon, just some overgrown animal. Maybe a demonized animal if a Heretic has been messing around near there, but there would be way more casualties if that was the case. Pay- three spirit stones |
| sky-pride-22-23 | 5 | Fan | Fan | correct | five merit points. Your seniors will be taking the spirit stones, but you can have all five merit points. Since you are just starting out, you need all the points you can get.” |
| sky-pride-22-23 | 6 | Tian | Tian | correct | “Yes, I still owe ten points for my rope dart.” |
| sky-pride-22-23 | 7 | Fan | Fan | correct | “God, remember those weapons we got starting out?” |
| sky-pride-22-23 | 8 | Su | Su | correct | “There is nothing left in the Outer Court that we can buy with merit points that we want, need, or are bored enough to be curious about. On the other hand, we can go to Mountain Gate City, and there are lots of good things there. But they all cost spirit stones. You see?” |
| sky-pride-22-23 | 9 | Fan | Fan | correct | “Good. This mission is just nice for your level. Let’s not waste the Mission Hall’s good intentions and go get this critter. Here, put this on. You will have to tie it up a bit, I’m afraid. Nothing even close to your size in the store room.” |
| sky-pride-22-23 | 10 | Su | Su | correct | “Specially prepared hats. Don’t ask me how they do it because I don’t know. The robes, however, are heavy cotton and if you don’t hate it already, you soon will. Here, I’ll help you tie up your sleeves. Just wear it over your normal uniform.” |
| sky-pride-22-23 | 11 | Su | Su | correct | “We are disguising ourselves as ascetic monks. There are thousands of these bastards running around, and a sizable fraction of them are Earthly tier cultivators in disguise. Stops the mortals from freaking out seeing immortals, or worse, forgetting their proper piety. It also keeps the monks safe |
| sky-pride-22-23 | 12 | Su | Su | correct | because every now and then some freak decides to kill a monk and just explodes for no reason.” |
| sky-pride-22-23 | 13 | N | Su | wrong | It was called “Strolling,” and it was sheer torture. |
| sky-pride-22-23 | 14 | N | Su | wrong | A “simple” art, one that a mortal could master. |
| sky-pride-22-23 | 15 | Su | Su | correct | “It’s too soon for you to manage that, of course, so you just focus on Brother Fan’s back. Match his speed. How easy is that?” |
| sky-pride-22-23 | 16 | N | Su | wrong | The village, the fields, and even the peasants, were all the ‘property’ of the estate. Strictly speaking, everything belonged to the Monastery. Even more strictly speaking, the Emperor is far away and high above, disinterested in the injustices suffered by ants. |
| sky-pride-22-23 | 17 | Fan | Fan | correct | “Alright, we are hunting a low grade river ‘demon.’ |
| sky-pride-22-23 | 18 | Fan | Fan | correct | It hides in shady parts of the river bank and hauls people into the water and drowns them. |
| sky-pride-22-23 | 19 | Fan | Fan | correct | Then eats them. |
| sky-pride-22-23 | 20 | Fan | Fan | correct | Pretty standard behavior for a few spirits, but given the lack of spirituality in the area and the fact it is targeting mortals, it is most likely a mutated frog or gecko or something.” Senior Brother Fan kept his voice down. The Mortals had petitioned for the Temple to resolve their problem |
| sky-pride-22-23 | 21 | Fan | Fan | correct | “Junior Brother, correct me if I’m wrong, but you haven’t learned any sensory arts, right?” |
| sky-pride-22-23 | 22 | Tian | Tian | correct | “Sensory arts? What are they, Senior Brother?” |
| sky-pride-22-23 | 23 | Fan | Fan | correct | “Seems I’m right. Go to the Technique Pavilion after the mission. You can't afford to borrow any right now, but you can at least see what they have. Basically, it’s arts that improve your awareness of the world around you, helping you find hidden threats and treasures. Very useful stuff |
| sky-pride-22-23 | 24 | Fan | Fan | correct | and if you practice diligently, it will lay a foundation for developing your divine sense at the Heavenly Person stage.” |
| sky-pride-22-23 | 25 | Tian | Tian | correct | “I’m going to be bait, aren’t I, Senior Brother Fan?” |
| sky-pride-22-23 | 26 | Fan | Fan | correct | “You are, Junior Brother. You are.” |
| sky-pride-22-23 | 27 | N | Tian | wrong | After all, it was only ‘improved’ to the level of an ordinary person. |
| sky-pride-22-23 | 28 | Tian | Tian | correct | “Ah. Maybe that’s why people coat it in poison.” |
| sky-pride-22-23 | 29 | N | Tian | wrong | Even after he rebuilt his body, he couldn’t escape the label of ‘weak.’ |
| sky-pride-22-23 | 30 | Tian | Tian | correct | “Just another hunt,” he thought, “Same as it ever was.” |
| sky-pride-22-23 | 31 | Tian | Tian | correct | “I could drop onto its back. I must not have been reaching anything vital when I used Thunderous Palm before. If I was on the beast’s back, I’d be sure to kill it.” |
| sky-pride-22-23 | 32 | Tian | Tian | correct | “So… this is a dumb idea. But maybe not that dumb.” |
| sky-pride-22-23 | 33 | Tian | Tian | correct | “It’s bigger than me and heavier, but maybe I can use that.” |
| sky-pride-22-23 | 34 | Tian | Tian | correct | “Senior Brothers, if there is a third demon, I must ask you to kill it. Sorry.” |
| sky-pride-22-23 | 35 | Fan | Fan | correct | “No no, you did quite well. There are only two demons here.” |
| sky-pride-22-23 | 36 | Tian | Tian | correct | “I seem to remember the mission order only saying one demon, Senior Brother.” |
| sky-pride-22-23 | 37 | Fan | Fan | correct | “The mortals reported one demon, so that’s what the Mission Hall posted. You will learn that this is the norm for missions. Just wait until you reach the true battlefield! Almost no mission is as tidy as the mission order makes them sound.” |
| sky-pride-22-23 | 38 | Fan | Fan | correct | “Brother Tang, if you would?” |
| sky-pride-22-23 | 39 | N | N | correct | The hip was more involved to reset, and the pain could be reasonably described as “agonizing.” |
| sky-pride-22-23 | 40 | Su | Su | correct | “He could reset the dislocated bones, but the broken rib is on you, I’m afraid. We will take it slowly on the way back. Incidentally, that healing art he used costs seventy merit points in the Scripture Pavilion.” |
| sky-pride-22-23 | 41 | Tian | Tian | correct | “Seven times what it costs for my rope dart and Snake Head Vine Body?” |
| sky-pride-22-23 | 42 | Tian | Tian | correct | Tian hastily tacked on “Senior Brother?” |
| sky-pride-22-23 | 43 | Fan | Fan | correct | “Brother Fu instructed us to keep on top of you about etiquette. Vitally important, as people will absolutely kill you for trivial offenses. I saw a life and death grudge form over a failure to offer a greeting |
| sky-pride-22-23 | 44 | Fan | Fan | correct | and a multigenerational clan vendetta broke out over a refusal to drink a toast. Etiquette matters.” |
| sky-pride-22-23 | 45 | Tian | Tian | correct | “It sounds like etiquette is less important than not being near the kicked-in-the-head, Senior Brother.” |
| sky-pride-22-23 | 46 | Su | Su | correct | “Tian, Junior Brother Tian, Little Tian- we are the crazy ones. When you have lost everything except obsession and pride, you don’t let a single goddamn thing slide. Forgiveness and tolerance are only for the weak or the transcendently strong. Understand?” |
| sky-pride-22-23 | 47 | Tian | Tian | correct | “No, Senior Brother. But I think I will learn.” |
| sky-pride-22-23 | 48 | Fan | Fan | correct | “You will learn. Let’s spend the night here, and head out in the morning.” |
| sky-pride-22-23 | 49 | Tian | Tian | correct | “Thank you for your consideration, Senior Brother. I could use the rest.” |
| sky-pride-22-23 | 50 | Su | Su | correct | “Would you like me to put your trophy in my storage ring?” |
| sky-pride-22-23 | 51 | Su | Su | correct | “I’m afraid both of the brains are pretty addled from your palm arts. The ring will preserve what’s left.” |
| sky-pride-22-23 | 52 | Tian | Tian | correct | “That is very kind of you, Brother Su, thank you!” |
| sky-pride-22-23 | 53 | Fan | Fan | correct | “Out of curiosity, why…?” |
| sky-pride-22-23 | 54 | Tian | Tian | correct | “Medicine.” |
| sky-pride-22-23 | 55 | Tian | Tian | correct | “My rib is broken, Grandpa. I nearly died.” |
| sky-pride-22-23 | 56 | Tian | Tian | correct | “Is that a good thing? Knowing I have backup is pretty comforting.” |
| sky-pride-22-23 | 57 | Tian | Tian | correct | “Why is that, Grandpa?” |
| sky-pride-22-23 | 58 | Tian | Tian | correct | “NO TIAN SOUP!” he had shouted at a perplexed Senior Brother. |
| sky-pride-22-23 | 59 | Tian | Tian | correct | “I knew that testing device was bad!” |
| sky-pride-22-23 | 60 | N | Tian | wrong | Tian decided to ignore the “Golden Finger” nonsense. |
| sky-pride-22-23 | 61 | Tian | Tian | correct | “Do I really want to be in that tier? It sounds like a lot of trouble.” |
| sky-pride-22-23 | 62 | N | Tian | wrong | “Serfs,” whatever they were. |
| sky-pride-22-23 | 63 | Tian | Tian | correct | “Can you be an immortal and a serf?” |
| sky-pride-22-23 | 64 | Grandpa Jun | N | wrong | The more missions you complete, the more ‘merit’ you acquire with the Monastery. You are earning, rather than costing, resources, you see? And the faster you grow, and the more powerful you are |
| sky-pride-22-23 | 65 | Tian | Tian | correct | “But the weaker talents cost more to improve and produce less. So people will invest less in them. They will get treated worse and worse until they get thrown into the dump.” |
| sky-pride-22-23 | 66 | Tian | Tian | correct | “I should go sign up for more missions.” |
| villain-12 | 0 | Keith | Keith | correct | "I have to plunder the fate from the Protagonists, but I must not rush into it. The storyline needs to be preserved as much as possible in order to keep things under my control." |
| villain-12 | 1 | Keith | Keith | correct | "Also, it would be more fun if I let those protagonists grow and then deprive them of everything that should have been theirs from right under their noses." |
| villain-12 | 2 | Yingying | Yingying | correct | "Young Master, Caesar is asking for permission to enter. He has some news for you." |
| villain-12 | 3 | Keith | Keith | correct | "Let him enter." |
| villain-12 | 4 | Caesar | Caesar | correct | "Young Master." |
| villain-12 | 5 | Caesar | Caesar | correct | "I have contacted Damien Angelini and informed him about Kiara and what you plan to do. He is rushing over from Orchid City with his wife and son, and will arrive at Sameran International Airport at 10 am." |
| villain-12 | 6 | Keith | Keith | correct | "That's good." |
| villain-12 | 7 | Caesar | Caesar | correct | "Your appointment with Chairman Angelini is set at 3 pm in the afternoon," Caesar informed him. |
| villain-12 | 8 | Caesar | Caesar | correct | "You are allowed to only bring two bodyguards with you." |
| villain-12 | 9 | Keith | Keith | correct | "Don't worry about it, Uncle Caesar. I will be fine." |
| villain-12 | 10 | Keith | Keith | correct | "I will take Victor and Yingying with me." |
| villain-12 | 11 | Caesar | Caesar | correct | "As you wish, Young Master. I will inform Victor." |
| villain-12 | 12 | Caesar | Caesar | correct | "Damien wants to meet you and Kiara before you head to the Angelini Estate." |
| villain-12 | 13 | Keith | Keith | correct | "Is that so?" |
| villain-12 | 14 | Keith | Keith | correct | "Tell him that I will meet him, but he will only get to meet Kiara after my meeting with his Grandfather." |
| villain-12 | 15 | Keith | Keith | correct | "I will be going to Bastille City on Thursday. Yingying and Victor will go with me. Make the arrangements for a four-day stay, and it should be somewhere in the Eastern District within a 15-minute drive from the Bell Harbor." |
| villain-12 | 16 | Caesar | Caesar | correct | "It will be arranged, Young Master." |
| villain-12 | 17 | Keith | Keith | correct | "Thank you, Uncle Caesar." |
| villain-12 | 18 | Caesar | Caesar | correct | "It's my duty, Young Master." |
| villain-12 | 19 | Keith | Keith | correct | "Come here, Yingying." |
| villain-12 | 20 | Yingying | Yingying | correct | "Yes, Master?" |
| villain-12 | 21 | Keith | Keith | correct | "Give me a massage, my shoulders are a little stiff." |
| villain-12 | 22 | Keith | Keith | correct | "Yingying." |
| villain-12 | 23 | Yingying | Yingying | correct | "Yes, Master?" |
| villain-12 | 24 | Keith | Keith | correct | "Are you in love with me?" |
| villain-12 | 25 | Yingying | Yingying | correct | "Yingying's duty is to protect her Master. She has no right to be in love with him." She answered in a  monotonous voice. |
| villain-12 | 26 | Keith | Keith | correct | "Is that so?" |
| villain-12 | 27 | Keith | Keith | correct | "You have my permission to be in love with me." |
| wave-1-12 | 0 | John Rue | John Rue | correct | “I miss you,” I whispered to the wind. |
| wave-1-12 | 1 | John Rue | John Rue | correct | “I was so lost before I met you, and now I’m lost again.” |
| wave-1-12 | 2 | N | John Rue | wrong | Money is something tangible, something you can point at and say, “What I do has value; here is the proof.” |
| wave-1-12 | 3 | John Rue | John Rue | correct | “What do you mean, no profession detected?” I shouted at the text box. |
| wave-1-12 | 4 | John Rue | John Rue | correct | “I’m a doctor, dammit! I heal people!” |
| wave-1-12 | 5 | N | John Rue | wrong | Just a quiet sense of “it’s here.” |
| wave-1-12 | 6 | N | John Rue | wrong | I closed my eyes again, repeated the same mental “click” as before, and focused on the exact spot where the dot had been. |
| wave-1-12 | 7 | John Rue | John Rue | correct | Determined, I mumbled, “Red dot,” then, a little louder, “Gate Traveler.” |
| wave-1-12 | 8 | N | John Rue | wrong | I typed ‘Gate Traveler’ into Google, fingers tapping impatiently as the results loaded. A list of links appeared to a story called The Traveler’s Gate Trilogy. I followed the link and read the blurb. It had nothing to do with my experience. I sifted through the first page, the second, the third |
| wave-1-12 | 9 | N | John Rue | wrong | I clicked, scrolled, and sighed as ‘Gate Traveler’ yielded nothing but dead ends. I clenched my teeth in frustration. |
| wave-1-12 | 10 | John Rue | John Rue | correct | “Come on,” I said, gripping the phone. |
| wave-1-12 | 11 | John Rue | John Rue | correct | “You’re Google. You’re supposed to know everything! I mean, you’re the almighty algorithm, right? Gate Traveler, other worlds… Come on, throw me a bone here.” |
| wave-1-12 | 12 | John Rue | John Rue | correct | “Useless algorithm,“ I informed it. |
| wave-1-12 | 13 | N | John Rue | wrong | I typed “Gate to Another World” into the search bar, hit enter, and watched as the results populated the screen. |
| wave-1-12 | 14 | N | John Rue | wrong | Back at the hotel, I pulled out my phone, typed ‘Class level one’ into the search bar, and hit Enter. The screen filled with numerous links to learning institutions, each listing the classes they offered, and, strangely enough, gaming forums. I hesitated |
| wave-1-12 | 15 | N | John Rue | wrong | ‘Tank,’ ‘DPS,’ ‘buffs,’ and ‘nerfs’ were stacked like code words in every other sentence with no explanation. |
| wave-1-12 | 16 | N | John Rue | wrong | There were lengthy discussions about ‘party builds’ and ‘wipe outs’, but none of them had any similarity to my experience. |
| wave-1-12 | 17 | N | John Rue | wrong | I typed a more general ‘Classes and levels’ into Google, and the screen filled with results, mostly forums and discussion groups. Skimming past the endless gaming threads, I focused on the book forums instead. Maybe they would be a little easier to follow? When I clicked into a discussion |
| wave-1-12 | 18 | N | John Rue | wrong | I was way too much of a “noob” for this. |
| wave-1-12 | 19 | N | John Rue | wrong | The next thing I discovered was the “Status Screen.” |
| wave-1-12 | 20 | John Rue | John Rue | correct | “Status Screen,” I said. |
| wave-1-12 | 21 | John Rue | John Rue | correct | “Status Screen.” |
| wave-1-12 | 22 | John Rue | John Rue | correct | “Come on, there has to be a way to access it. There was a mention of free points and traits, so it has to exist, right?” |
| wave-1-12 | 23 | John Rue | John Rue | correct | “Profile,” I tried, tapping my fingers impatiently. |
| wave-1-12 | 24 | John Rue | John Rue | correct | “Character Sheet.” |
| wave-1-12 | 25 | John Rue | John Rue | correct | “Alright, next up… ‘My Status.’” |
| wave-1-12 | 26 | John Rue | John Rue | correct | “My Stats?” I said, feeling ridiculous. |
| wave-1-12 | 27 | John Rue | John Rue | correct | “My Profile … My Character Sheet.” |
| wave-1-12 | 28 | N | John Rue | wrong | I even tried every option with “John’s…” at the start, becoming more irritated by the second. |
| wave-1-12 | 29 | John Rue | John Rue | correct | “How the hell am I supposed to figure out my personal information?” |
| wave-1-12 | 30 | N | John Rue | wrong | My name, my age, and the Class “Gate Traveler.” |
| wave-1-12 | 31 | N | John Rue | wrong | Abilities like “Conversion” and “Travelers’ Archive,” and these weird numbers next to “Mana” and “Strength.” |
| wave-1-12 | 32 | N | John Rue | wrong | A grown man staring at a screen with “Mana” spelled out as if it were the most ordinary thing in the world. |
| wave-1-12 | 33 | John Rue | John Rue | correct | So, how the hell did that translate to “Wisdom?” |
| wave-1-12 | 34 | N | John Rue | wrong | This “Gate Traveler” thing—if I ever decide to do something with it—sounded like exploring a different world, meeting people, and visiting new places, not slogging through dangerous battles with terrifying creatures. |
| wave-1-12 | 35 | N | John Rue | wrong | Or perhaps ‘possibility’ might be the better word. As if I could change it with a thought. Why would I want to change my name? It made little sense. |
| wave-1-12 | 36 | N | John Rue | wrong | The line about “Planets, Realms, and Parallel Universes” lit up my mind with images—things I saw on Star Trek, read about in the old legends when I searched for information a few days ago, and other things my mind made up. |
| wave-1-12 | 37 | Sophie | John Rue | wrong | I could almost smell the faintest trace of her favorite perfume—a soft, sweet scent she always wore—mixing with the brush of her hair as she leaned in close, her eyes wide, saying, “What do you think the worlds are like? Maybe there’s a world where the stars light up in different colors |
| wave-1-12 | 38 | Sophie | John Rue | wrong | or where trees can talk.” |
| wave-1-12 | 39 | N | U | wrong | Finally, I tapped “Class Abilities,” and text exploded across my vision, blocks of information stacking up faster than I could blink. |
| wave-1-12 | 40 | John Rue | John Rue | correct | “Five Trait Points for one Ability Point?” |
| wave-1-12 | 41 | John Rue | John Rue | correct | “Are those points that valuable?” |
| wave-1-12 | 42 | John Rue | John Rue | correct | “A cosmic travel blog?” I asked the screen. |
| wave-1-12 | 43 | N | John Rue | wrong | Leaning back, I smiled until I reread the line about “mental strain.” |
| wave-1-12 | 44 | John Rue | John Rue | correct | “Einstein, eat your heart out,” I joked to the empty room. |
| wave-1-12 | 45 | John Rue | John Rue | correct | “Where does it hurt? Are you allergic to anything?” |
| wave-1-12 | 46 | John Rue | John Rue | correct | “Guess I’ll have the perfect disguise next time I wander into a bar full of little gray men,” I joked, imagining the absurd scene. |
| wave-1-12 | 47 | N | John Rue | wrong | I sounded like one of those users on the book forums raving about “OP MC,” which I hadn’t even understood last week. |
| wave-1-12 | 48 | John Rue | John Rue | correct | I imagined myself in some over-the-top action pose, shooting lasers from my eyes or fighting like Bruce Lee while shouting, “Hi-ya!” |
| wave-1-12 | 49 | N | John Rue | wrong | As I scrolled, I spotted a small icon in the upper-left corner labeled “Tips & Tricks.” |
| wave-1-12 | 50 | N | John Rue | wrong | If I put in the effort to learn a skill the hard way, by actually learning, practicing, training, and building it up through real experience until I got it as a recognized skill in the “Guidance”, I could trade it in for an Ability Point. |
| wave-1-12 | 51 | N | John Rue | wrong | I could almost hear them saying, “You’re not alone. We’ve been here, too.” |
| wave-1-12 | 52 | N | John Rue | wrong | Coins worked too, though the advice was to rough them up a bit, make them look worn, so they’d pass as “foreign” rather than obviously mass-produced. |
| wave-1-12 | 53 | N | John Rue | wrong | To “farm” Ability Points, I looked into private courses and workshops that could teach me specific skills. |
| wave-1-12 | 54 | N | John Rue | wrong | Everyone appeared as “unintegrated male” or “unintegrated female.” |
| wave-1-12 | 55 | N | John Rue | wrong | Objects fared little better: “door,” “stairs,” “street sign.” |
| wave-1-12 | 56 | System | John Rue | wrong | “Mends broken bones, cuts, scrapes, and common ailments like colds.” |
| wave-1-12 | 57 | N | John Rue | wrong | I found an enormous store for “camping gear” and a lot of good equipment for traveling. |
| wave-1-12 | 58 | N | John Rue | wrong | A couple of sturdy and comfortable shoes for traveling, soft socks, an excellent hunting knife that will serve me for years, a clever gadget to hang a pot above a fire with a unique pot with a round bottom, a thick folded blanket with a device to close one side that’s called a “sleeping bag |
| wave-1-12 | 59 | N | John Rue | wrong | ” and some cups and plates. |
| wave-1-12 | 60 | Lawyer (ch. 6) | Lawyer (ch. 6) | correct | “Good afternoon,” he said in a businesslike tone. |
| wave-1-12 | 61 | Lawyer (ch. 6) | Lawyer (ch. 6) | correct | “I’m calling to let you know that Liberty Mutual has released the life insurance. They will transfer the funds to your account shortly.” |
| wave-1-12 | 62 | Lawyer (ch. 6) | Lawyer (ch. 6) | correct | “There is another matter,” he said, now sounding more subdued. |
| wave-1-12 | 63 | Lawyer (ch. 6) | Lawyer (ch. 6) | correct | “Your in-laws have filed a lawsuit. They’re attempting to gain control of your wife’s trust fund.” |
| wave-1-12 | 64 | John Rue | John Rue | correct | “Figured they might do something like this.” |
| wave-1-12 | 65 | Lawyer (ch. 6) | Lawyer (ch. 6) | correct | “We anticipated it, yes,” he said. |
| wave-1-12 | 66 | Lawyer (ch. 6) | Lawyer (ch. 6) | correct | “Your wife had the foresight to make her intentions clear. We’ve put measures in place, but I wanted to inform you immediately.” |
| wave-1-12 | 67 | John Rue | John Rue | correct | “Thanks. I’m ready for whatever they throw my way.” |
| wave-1-12 | 68 | Lawyer (ch. 6) | Lawyer (ch. 6) | correct | “Good,” he said, his tone firm. |
| wave-1-12 | 69 | Lawyer (ch. 6) | Lawyer (ch. 6) | correct | “We’re prepared.” |
| wave-1-12 | 70 | Sophie | N | wrong | She shook her head, looked up at me with stubborn eyes, and said, “They’re not getting anything.” |
| wave-1-12 | 71 | John Rue | John Rue | correct | “Well, that was genius, wasn’t it?” I asked myself, practically whimpering as I turned around. |
| wave-1-12 | 72 | System | John Rue | wrong | “Mends broken bones, cuts, scrapes, and common ailments like colds.” |
| wave-1-12 | 73 | John Rue | John Rue | correct | “The rips in the muscles from over-exercising are like cuts! So why isn’t the spell helping?” |
| wave-1-12 | 74 | N | John Rue | wrong | I tried to “look” at the tissue under my skin in the same way I looked at my mana. |
| wave-1-12 | 75 | N | John Rue | wrong | It was a bit like flexing a muscle, except it was about “flexing” the mana channels instead of physical effort. |
| wave-1-12 | 76 | N | John Rue | wrong | Krav Maga and Staff-Fighting reached level 10 sooner than expected, thanks to a fresh start as an “advanced student” to blend in. |
| wave-1-12 | 77 | N | John Rue | wrong | I frowned at the status screen, frustrated as Archery stayed fixed at a stubborn “7.” |
| wave-1-12 | 78 | John Rue | John Rue | correct | “Wow,” I muttered, rubbing my neck. |
| wave-1-12 | 79 | N | John Rue | wrong | Frankfurt was closer than “my” Gate in the Black Forest. |
| wave-1-12 | 80 | John Rue | John Rue | correct | “Come on,” I said, my voice cracking with frustration. |
| wave-1-12 | 81 | John Rue | John Rue | correct | “Come on, come on,” I said out loud, my tension rising by the second. |
| wave-1-12 | 82 | John Rue | John Rue | correct | “This is the caller from the motorcycle accident. I’m with the rider, down the slope off the road. I’m a doctor. He’s in critical condition but stable for now. Let the responders know where to find us.” |
| wave-1-12 | 83 | John Rue | John Rue | correct | “I’m sorry, I don’t speak German,” I said, shaking my head. |
| wave-1-12 | 84 | Paramedic (ch. 7) | U | wrong | “Sorry. Thank you for keeping him alive, doctor,” he said, eyes moving over the makeshift sling and the splint on the rider’s leg. |
| wave-1-12 | 85 | Paramedic (ch. 7) | U | wrong | “We take from here.” |
| wave-1-12 | 86 | John Rue | John Rue | correct | “Monitor for signs of internal bleeding. Fractures in the left leg and arm, potentially the ribs as well. Significant blood loss from an abdominal laceration.” |
| wave-1-12 | 87 | Paramedic (ch. 7) | U | wrong | “Yes, understood. We lift now,” he called to his partner. |
| wave-1-12 | 88 | Paramedic (ch. 7) | U | wrong | “Thank you, doctor. He is a bad injury, but with you help, he have chance.” |
| wave-1-12 | 89 | John Rue | John Rue | correct | “Okay, okay. Let’s see what you’re trying to tell me,” I said, dropping onto the bed and picking up the room service phone. |
| wave-1-12 | 90 | John Rue | John Rue | correct | Okay, let’s figure you out, I thought, scrolling through my stack of “manuals.” |
| wave-1-12 | 91 | N | John Rue | wrong | If none of these “manuals” had a straightforward answer, maybe the only way to understand them was to live with these changes. |
| wave-1-12 | 92 | N | John Rue | wrong | A tingling awareness prickled at the edges of my senses, but it didn’t “shout” at me like the last one. |
| wave-1-12 | 93 | N | John Rue | wrong | They assumed I was from the “unknown kingdoms over the sea” and kept pestering me with questions about how I crossed the sea. |
| wave-1-12 | 94 | N | John Rue | wrong | The “manuals” left out vital information! |
| wave-1-12 | 95 | U | John Rue | wrong | “Too young to be a doctor,” they’d say. |
| wave-1-12 | 96 | John Rue | U | wrong | I focused hard on my mana, mentally chanting, “Mana, go up.” |
| wave-1-12 | 97 | N | U | wrong | Next attempt: I tried “grabbing” at the energy, like I’d manipulated blood before, hoping the familiarity would help. |
| wave-1-12 | 98 | Lawyer (ch. 10) | Lawyer (ch. 10) | correct | “You’re a hard man to reach these days,” he said, a touch of impatience in his voice. |
| wave-1-12 | 99 | John Rue | John Rue | correct | “Yeah, sorry about that. It’s been… complicated.” |
| wave-1-12 | 100 | Lawyer (ch. 10) | Lawyer (ch. 10) | correct | “Complicated or not, there’s something you need to know.” |
| wave-1-12 | 101 | Lawyer (ch. 10) | Lawyer (ch. 10) | correct | “The court date’s been set. Two weeks from now. Your in-laws are pressing forward with the trust fund case.” |
| wave-1-12 | 102 | Lawyer (ch. 10) | Lawyer (ch. 10) | correct | “I sent you an email with all the information. Just wanted to make sure you saw it when I didn’t get a reply,” he added, his tone sharp. |
| wave-1-12 | 103 | N | U | wrong | Things like “Resource Gathering,” which was a sixth sense to find specific things, and “Inventory Expansion,” which expanded a Merchant’s skill, of all things. |
| wave-1-12 | 104 | John Rue | John Rue | correct | “Bad system or Guidance or whatever you’re called, you’re missing crucial components for successful adventuring,” I griped, letting the screen close as I slumped back. |
| wave-1-12 | 105 | System | John Rue | wrong | “Who builds a system without looting skills?” |
| wave-1-12 | 106 | John Rue | Salesperson (ch. 10) | wrong | “Excuse me, could you tell me about your jewelry and gems? Specifically, the prices?” |
| wave-1-12 | 107 | Salesperson (ch. 10) | Salesperson (ch. 10) | correct | “Ja, of course! These all very good price. Much cheaper than normal store.” |
| wave-1-12 | 108 | Salesperson (ch. 10) | Salesperson (ch. 10) | correct | “Ah, for that one, there is no flash. You see, ja?” |
| wave-1-12 | 109 | John Rue | John Rue | correct | “That’s fine. I doubt I’ll need one where I’m going,” I said. |
| wave-1-12 | 110 | Pawnshop Owner (ch. 11) | Pawnshop Owner (ch. 11) | correct | “Hello, treasure seeker. Are you here for something special?” |
| wave-1-12 | 111 | John Rue | John Rue | correct | “Gold jewelry.” |
| wave-1-12 | 112 | John Rue | John Rue | correct | “I’ll take the lot,” I said, gesturing to the tray. |
| wave-1-12 | 113 | Pawnshop Owner (ch. 11) | Pawnshop Owner (ch. 11) | correct | “That’s a lot of wedding rings.” |
| wave-1-12 | 114 | John Rue | John Rue | correct | “I melt them down,” I lied. |
| wave-1-12 | 115 | John Rue | John Rue | correct | “Excuse me,” I said. |
| wave-1-12 | 116 | John Rue | John Rue | correct | “Do you have copper coins in stock?” |
| wave-1-12 | 117 | Gaming Store Clerk (ch. 11) | U | wrong | “Why do you need copper coins?” |
| wave-1-12 | 118 | John Rue | John Rue | correct | “It’s a present for a kid who collects coins.” |
| wave-1-12 | 119 | John Rue | John Rue | correct | “These new?” I asked, lifting a folded sheet and rubbing the fabric between my fingers. |
| wave-1-12 | 120 | Flea Market Vendor (ch. 11) | U | wrong | “They are new, yes. Only the packaging is missing. Factory cannot sell them like this, so I buy the leftovers. Better here than in the trash, right?” |
| wave-1-12 | 121 | N | John Rue | wrong | Then I “pulled” one end while “pressing” on the top. |
| wave-1-12 | 122 | John Rue | John Rue | correct | “I don’t speak German,” I said. |
| wave-1-12 | 123 | John Rue | John Rue | correct | “I’m here for the workshop.” |
| wave-1-12 | 124 | Ansel | Ansel | correct | “Ah, ja, now ve talk about somesing fundamental: ze Law of Thirds,” he said, raising both hands and drawing an invisible rectangle in the air. |
| wave-1-12 | 125 | Ansel | Ansel | correct | “Never place ze subject in ze middle, nein! Too boring.” |
| wave-1-12 | 126 | Ansel | Ansel | correct | “Imagine a grid—dree parts vertically und horizontally.” |
| wave-1-12 | 127 | Ansel | Ansel | correct | “Your subject should fall along zese lines or intersections. See?” |
| wave-1-12 | 128 | Ansel | Ansel | correct | “If ze horizon is at ze top dird, it creates balance und draws ze eye to ze most important part.” |
| wave-1-12 | 129 | Ansel | Ansel | correct | “Each type of shot,” he said, “tell a different story, ja? You must choose vat fits ze mood und ze message you vant to convey.” |
| wave-1-12 | 130 | Ansel | Ansel | correct | “Zis table, you see? You vill photograph zis exactly as I haf explained. Follow ze rules, ja? Precision is everything!” |
| wave-1-12 | 131 | Hanna | Hanna | correct | “Are you sure you need all this? These chemicals won’t last forever,” she said. |
| wave-1-12 | 132 | John Rue | John Rue | correct | “I’m sure.” |
| wave-1-12 | 133 | Father-in-law (ch. 12) | Father-in-law (ch. 12) | correct | “You gold-digging bastard!” he spat, jabbing a finger at me. |
| wave-1-12 | 134 | Father-in-law (ch. 12) | Father-in-law (ch. 12) | correct | “You robbed us—stole what was rightfully ours. Sophie’s money. Our money!” |
| wave-1-12 | 135 | Father-in-law (ch. 12) | Father-in-law (ch. 12) | correct | “And look at you, all young.” |
| wave-1-12 | 136 | Father-in-law (ch. 12) | Father-in-law (ch. 12) | correct | “Did you use our money for plastic surgery? Answer me!” he shouted. |
| wave-1-12 | 137 | Father-in-law (ch. 12) | Father-in-law (ch. 12) | correct | “White trash,” he sneered, shaking his head. |
| wave-1-12 | 138 | Father-in-law (ch. 12) | Father-in-law (ch. 12) | correct | “An orphan nobody wanted then, and nobody wants now.” |
| wave-1-12 | 139 | John Rue | John Rue | correct | “Can I see it, please?” I said, my voice tight. |
| wave-1-12 | 140 | Sophie | John Rue | wrong | My achievements were seen as proof of their superiority—“Of course she excels; that’s due to my genes and effort,” or “She draws well because of my talent, though she’ll never match me.” |
| wave-1-12 | 141 | Sophie | John Rue | wrong | My father’s first question was, “Who is the beneficiary of your life insurance?” and my mother said, “Make sure you pass on your grandmother’s jewelry to me before you die.” |
| wave-1-12 | 142 | Sophie | John Rue | wrong | Later, when I chose to stop chemotherapy, my father responded, “Good. The treatment is a waste of money.” |
| wave-1-12 | 143 | Judge (ch. 12) | U | wrong | “The court rules in favor of the defendant,” the judge declared. |
| wave-1-12 | 144 | Lawyer (ch. 12) | Lawyer (ch. 12) | correct | “It’s over,” he said, leaning toward me. |
| wave-1-12 | 145 | Lawyer (ch. 12) | Lawyer (ch. 12) | correct | “They don’t have a case. The judge even advised against an appeal.” |
| wave-1-12 | 146 | John Rue | John Rue | correct | “Accept it,” I told the realtor. |
