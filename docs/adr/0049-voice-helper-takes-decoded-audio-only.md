# Voice helper takes decoded audio only and never strips DRM

Kindle and Audible `.aax` sources carry DRM the bundled FFmpeg cannot decode, and stripping it is a legal boundary, not a codec gap. The Voice screen therefore accepts one decoded chapter file (`.mp3/.wav/.m4a/.ogg/.flac`) the user supplies and refuses `.aax` and video with the same non-modal in-window line the EPUB drop uses; the helper never downloads, decodes, or removes protection itself.

## Considered Options

- Accept AAX and decode inside the helper: rejected, it needs DRM removal the portable bundle must not do.
- Decoded drop plus refusal line: picked, it keeps the helper a slice-normalize-package tool with no legal surface.
