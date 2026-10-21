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

**Voice assignment**:
The voice selected for a character, the narrator, or an unknown speaker, either by the user or through automatic casting.
_Avoid_: Speaker assignment

**Manual voice assignment**:
A voice assignment chosen explicitly by the user.

**Automatic voice assignment**:
A character's voice assignment chosen by automatic casting rather than explicitly by the user.

**Chapter**:
A section of the source book. A chapter may produce more than one output audio file.
