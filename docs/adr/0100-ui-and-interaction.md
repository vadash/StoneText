# UI: in-window failures and dark default

Every app-owned modal is gone. Failures render as non-modal inline lines on the screen that owns the action and appear in the Activity dock; importing over an active book stages an in-window replace bar rather than a confirmation dialog. Only the OS file picker and the pre-window startup fatal keep system dialogs. `MessageBox` and app-owned modals were rejected because they steal focus, break UI Automation text reads, and make headless smoke verification brittle.

Dark is the startup default with one rail toggle to Light and back, persisted in `<DATA>/window.json` without consulting the Windows theme. Following Windows or adding a third System mode was rejected so first launch is deterministic and needs no extra state.

Screen layouts, the three-column fixed-table casting picker, Activity dock, palette tokens, and control styling live in [DESIGN.md](../../DESIGN.md).
