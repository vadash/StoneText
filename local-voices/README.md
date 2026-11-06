# Local voice work

Point a local install's absolute `data_root` at this folder.
The check lane's clear step never touches this folder; it wipes only `.work/scratch` and `.work/portable`.
The portable assembly never copies this folder; it ships an empty data dir.
Share voices between machines with voice export files, not the bundle.
See [ADR-0054](../docs/adr/0054-local-voice-work-lives-outside-work.md).
