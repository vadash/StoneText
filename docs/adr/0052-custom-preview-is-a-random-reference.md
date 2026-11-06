# Custom voice previews play a random reference clip, never synthesis

A custom voice's preview draws uniform-random from its own reference pool and plays through the single preview player, with no worker call, no preview-cache entry, and no GPU. What the user hears is literally what synthesis draws from per chunk. Designed voices keep the synthesize-and-cache fixed-sentence path; the preview cache stays keyed to catalog voices with exact transcripts, and custom rows never write it.

## Considered Options

- Synthesize the fixed preview sentence per custom voice: rejected, it spends GPU to prove less than the pool itself plays.
- Random reference playback: picked, zero synthesis, honest by construction.
