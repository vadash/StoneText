# Single-pass audio chain in the concat graph

The export paid two lossy Opus generations for every chain-on part: the concat graph encoded to Opus, then the chain decoded that Opus and re-encoded it with the same Opus settings. We apply the frozen chain inside the single concat-graph pass and delete the second encode, because the chain adds ~354 chars to the graph file and zero chars to the measured command line, so the 30,000-char planning budget and the 32,767-char OS cap are untouched while every chain-on part keeps one full generation.
