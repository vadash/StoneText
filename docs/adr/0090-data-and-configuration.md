# Data and configuration: user data under the data root, strict schema

**User data lives under `<data>/`.** Custom voices (`voices/<provider>/`) and pronunciation lexicons (`pronunciations.json` and per-book overrides) stay outside the application folder so cleanup, discard, and unzipping upgrades never delete them; shipped catalogs stay read-only beside the exe. Malformed voice packages report visibly and convert nothing.

**The voice catalog is not a book fact.** Import clears cast and analysis while keeping the catalog, caching merged rows under `<data>/catalog/voices.json`. That cache is derived and expendable; recovery launches skip publishing stale cache so catalog failures stay visible.

**Immediate atomic settings writes.** Settings write the whole validated document on field commit (lost focus, Enter, toggle, or picker) with no save button, avoiding half-typed writes or lost edits. Refused values keep their text while the file keeps the last valid value.

**Strict launch schema, relaxed import.** Launch accepts only the current schema with no in-place migration (additive optional fields carry explicit read-back defaults). Import is the only relaxed reader: it ignores schema version, maps valid fields, never imports `data_root`, and saves through the validator. Export writes an empty `data_root`.
