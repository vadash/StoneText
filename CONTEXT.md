# StoneText Audiobook Creation

An audiobook pairs a book's narration and dialogue with chosen voices. A book project keeps the user's work on one book.

## Language

**Book project**:
A saved work item for one imported book, its character analysis, voice assignments, and generated audio.
_Avoid_: Session

**Character**:
A person or other speaking entity in the book. A character may be referred to by several aliases.

**Alias**:
A name or reference that identifies a character in the book.
_Avoid_: Duplicate character

**Narrator**:
The speaking role for non-dialogue text, with a voice chosen separately from character voices.

**Unknown speaker**:
The speaking role for dialogue not attributed to a character. Its voice is chosen separately from the narrator's voice.

**Dialogue passage**:
A span of text identified as spoken dialogue, attributed to a character or left with an unknown speaker.
_Avoid_: Dialogue line

**Synthesis chunk**:
A contiguous part of an included chapter spoken with one voice. A longer narration or dialogue passage may contain several synthesis chunks.

**Voice assignment**:
The voice selected for a character, the narrator, or an unknown speaker, either by the user or through automatic casting.
_Avoid_: Speaker assignment

**Manual voice assignment**:
A voice assignment chosen explicitly by the user.

**Automatic voice assignment**:
A character's voice assignment chosen by automatic casting rather than explicitly by the user.

**Automatic casting**:
Choosing voices for characters without a manual voice assignment, with a preference for distinct voices for characters who speak near each other.
_Avoid_: Shuffle

**Casting preference**:
A character's male, female, or unrestricted voice preference for automatic casting. It is not a claim about the character's gender identity.

**Reserved voice**:
A voice chosen by the user for the narrator, the unknown speaker, or a character. It is unavailable for assignment to another role by automatic casting.

**TTS provider**:
The synthesis system that produces speech with a voice, such as Edge or Phonon. A voice's identity includes its provider, not only its name.

**Fallback voice assignment**:
An explicit alternative voice for a speaking role when its primary provider fails. It preserves the role instead of replacing every role with one emergency voice.

**Custom voice**:
A saved voice based on a user-supplied synthesis asset. Its identity stays the same when its display name changes; replacing the asset changes its content, not its identity.

**Voice package**:
A custom voice's synthesis asset and descriptive metadata saved together. The metadata describes the voice, not the book's characters or their aliases.

**Chapter**:
A section of the source book. A chapter may produce more than one output audio file.
