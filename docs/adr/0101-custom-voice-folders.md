# Custom voice folders: storage, identity, and transfer

A custom voice is an ordinary folder under `<data>/voices/omnivoice/`. The folder name is the voice identity, and copying whole folders is the supported transfer path. There is no packaged exchange file, import picker, manifest-indexed clip list, or persisted clip length.

**Folder storage and identity.** Metadata is descriptive only and lives beside the clips; the folder name supplies both voice identity and custom-voice status. Older metadata stays readable while its legacy identity and clip-index fields are ignored, and the next save upgrades it.

**Filesystem clip discovery.** Usable clips are immediate WAV files with same-stem transcript sidecars, discovered in natural filename order. Transcript text comes from the sidecar, duration comes from the WAV header, and audio is never rewritten by editing. A voice remains usable with at least one playable, transcribed clip; damaged entries stay visible with reasons instead of hiding the voice.

**Folder transfer.** Users move or copy voice folders and refresh the saved-voice list; the list shows copied folders without importing them. Export, import, and `.stonevoice` handling were removed because folder copying is simpler, preserves file timestamps, and avoids a second package format.

**Local work stays separate.** Source chapters, in-progress pools, and transfer copies remain ordinary user files outside the repository. A local install points at an absolute `data_root`; the portable assembly ships an empty data directory. Application binaries never come from the data tree.

**Creation normalization is unchanged.** New clips still match a temporary golden clip's loudness and still receive normalized 300 ms edges; golden selection stays in creation and is never persisted. Existing clips keep their edges until they are recreated.

**Considered Options.** Restore `.stonevoice` export/import for a single-file transfer artifact: rejected because it duplicates folder copying and hides manual repairs. Restore `voice.json` as the clip manifest and transcript authority: rejected because it duplicates sidecars, goes stale when folders are edited, and prevents free WAV/transcript deletion.
