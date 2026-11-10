# Clip edge silence is a post-encode file step with re-statted durations

Voice package save normalizes clip edge silence after the encode: each encoded clip file is rewritten with the script-exact detect-at-−40-dBFS, trim-or-zero-pad-to-300-ms, and 128-sample fade where padding meets speech, and voice.json durations are re-statted from the rewritten headers rather than passed through. Existing packages keep their old edges until their next save, an unprocessable clip saves un-normalized with a warning instead of failing the save, the slicer's ±0.15 s pad stays as review-audition context, and row preview keeps playing the raw source span while a saved custom voice preview plays the normalized pool file.

## Considered Options

- FFmpeg `-af` graph extension in the encode: rejected, exact-300-ms needs a detect pass to compute trim/pad amounts anyway, and a file step leaves ADR-0050's loudnorm graph untouched.
- Pre-save edge simulation in row preview: rejected, per-click encode plus detect cost for 300 ms of near-silence at each end.
