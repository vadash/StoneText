# Launch reads schema 6 strictly; import is the only legacy reader

`schema_version` moves to 6 and the loader keeps its one-schema rule: only 6 is accepted, with no migration, because the app is still in development. Import is the only relaxed reader: it ignores the version, maps known fields with the same field table the loader validates, overrides what it can, keeps the rest, never imports `data_root`, and saves the merged document through the validator. Export writes 6 with an empty `data_root`.
