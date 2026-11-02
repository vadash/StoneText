# A provider's native format is provider data, not conversion configuration

Each `ITtsProvider` declares the one native format it writes: container, rate, channels, and the shape the container carries (bitrate for MP3, sample width for WAV). Every consumer reads it from there — snapshot synthesis section, work-tree extension, measurer, recovery record — so the conversion names no container and no per-container constant sits beside the declaration.

Keeping `mp3` in the conversion and branching to `wav` for Phonon was rejected: a second, authoritative-looking statement of the same fact drifts, and the first patch that changes Edge's rate leaves the conversion writing `.mp3` files the measurer rejects — corrupt audio rather than a wrong constant.

The format therefore survives the speech contract, whose description and result types carry a `TtsAudioFormat`, and the measurer takes the declared format and is strict — a WAV header naming another rate, trailing bytes, and a declared bitrate for PCM are rejections, not coercions. Commit measures the file against the frozen section, so undescribed audio is never committed or reused on resume.

The synthetic identity is one section per synthesizing provider, so a provider assigned no voice neither gets a section nor blocks a resume, and an MP3-only book still resumes as before. The chunk limit is the narrowest participating provider's, taken before chunking, because the stream is planned once and a chunk is the unit of retry, not what an engine can take.
