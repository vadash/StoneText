# Per-voice bans and notes live in the configuration file

Bans and notes live in the executable-adjacent `config.json` as a `voices` array keyed by provider and voice id, so a portable build carries its settings and its voice judgements in one file and one export. The data root was rejected because an export would have to cross two roots; per-book storage was rejected because a ban is about a voice, not one book.
