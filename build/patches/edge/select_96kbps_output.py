"""Owned narrow edge-tts patch: pin the native output to 24 kHz 96 kbps mono MP3.

The StoneText Edge contract commits `audio-24khz-96kbitrate-mono-mp3` as the native output.
Upstream edge-tts hardcodes the 48 kbps variant in the speech.config payload and mirrors it in
the CBR byte-to-tick compensation (constant, arithmetic, and comments). This patch changes
exactly those spots — the hardcoded output-format string, the related bitrate constant, and
the dependent calculations/comments — and nothing else: no protocol client, no monkey-patching,
no other package change. 96 kbps is the quality target; a service refusal stays a synthesis
failure and is never downgraded.

The patch fails loudly unless each target snippet matches exactly once.
"""

FILE_SNIPPETS = [
    (
        "edge_tts/communicate.py",
        '"outputFormat":"audio-24khz-48kbitrate-mono-mp3"',
        '"outputFormat":"audio-24khz-96kbitrate-mono-mp3"',
    ),
    (
        "edge_tts/communicate.py",
        "The output format is audio-24khz-48kbitrate-mono-mp3 (48 kbps CBR).",
        "The output format is audio-24khz-96kbitrate-mono-mp3 (96 kbps CBR).",
    ),
    (
        "edge_tts/communicate.py",
        "arithmetic:  ticks = total_bytes * 8 * 10_000_000 // 48_000.",
        "arithmetic:  ticks = total_bytes * 8 * 10_000_000 // 96_000.",
    ),
    (
        "edge_tts/constants.py",
        '# The output format "audio-24khz-48kbitrate-mono-mp3" is a 48 kbps constant',
        '# The output format "audio-24khz-96kbitrate-mono-mp3" is a 96 kbps constant',
    ),
    (
        "edge_tts/constants.py",
        "MP3_BITRATE_BPS = 48_000",
        "MP3_BITRATE_BPS = 96_000",
    ),
]


def apply(vendor_root):
    from pathlib import Path

    vendor_root = Path(vendor_root)
    applied = []
    for relative, old, new in FILE_SNIPPETS:
        path = vendor_root / relative
        text = path.read_text(encoding="utf-8")
        if new in text:
            applied.append(relative + " (already applied)")
            continue
        count = text.count(old)
        if count != 1:
            raise RuntimeError(f"patch target matched {count} times (expected 1): {path}")
        path.write_text(text.replace(old, new), encoding="utf-8")
        applied.append(relative)
    return applied
