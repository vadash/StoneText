# Saved reference clips carry 300 ms clip edge silence, normalized automatically at save

Every saved reference clip holds exactly 300 ms of leading and trailing silence, detected at −40 dBFS with a short fade where padding meets speech, so synthesis prompts open and close uniformly; the Voice screen save normalizes edges automatically, and normalize_edges.py remains only as the one-off backfill for existing local-voices folders. ADR-0050 still owns the loudness contract, which this extends rather than restates.
