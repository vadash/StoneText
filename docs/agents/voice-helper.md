# Voice helper

The custom-voice helper ships lightly tested: unit coverage for slicing, normalization, and package merge only. No UI-simulation or full end-to-end proofs for helper flows; helper failures surface as in-window lines, never dialogs.

The helper is an in-app Voice screen. It takes decoded audio only and never strips DRM. See [ADR 0097](../adr/0097-voice-helper.md) and [ADR 0098](../adr/0098-custom-voice-package.md).
