# Custom voice folders: storage, identity, and transfer

Custom voices are ordinary folders under `<data>/voices/<provider>/`. OmniVoice uses the folder name as voice identity; Phonon uses the safetensors asset identity (basename without `.safetensors` and `@epoch`). Copying whole folders is the supported transfer path — there is no packaged exchange file, import picker, manifest-indexed clip list, or persisted clip length.

**Storage and discovery.** Metadata (`voice.json`) is descriptive (`name`, `gender`, `accent`, `note`, plus optional `age`) beside the synthesis assets, except OmniVoice's optional `golden_clip` basename. OmniVoice discovers immediate WAV files with same-stem transcript sidecars in natural filename order, reading durations from WAV headers and keeping damaged entries visible with reasons rather than hiding a usable voice. Phonon requires `voice.json` plus one `.safetensors` file (validated by `ptts`, not a second parser); replacing weights keeps identity and is unsupported mid-conversion.

**Golden-clip pinning.** Creation persists the starred golden clip filename as `golden_clip` in `voice.json` (absent or unusable pointers fall back to the first usable clip in natural order). Synthesis attempt 0 pins that clip for consistent speaking rate and timbre across chunks, while retry/pop attempts rotate to other usable clips in the pool (single-clip pools keep their only clip). Saved-voice edits preserve `golden_clip` until that clip is removed; Phonon never writes it.

**Local work stays separate.** Source audio, in-progress pools, and transfer copies stay outside the repository; local installs point `data_root` at an external folder while portable assemblies ship an empty `data/` directory.

**Rejected alternatives.** Re-introducing `.stonevoice` export/import (duplicates folder copy and hides repairs), making `voice.json` a clip manifest (drifts from sidecars), using Phonon folder names or `@epoch` as identity (churns assignments and carry-over), or hashing Phonon tensors into synthesis identity.
