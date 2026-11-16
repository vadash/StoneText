# Excluded providers are volatile casting state

Automatic casting gains a per-provider exclusion beside the per-voice ban, because excluding OmniVoice voice-by-voice is the wrong shape for "none from this provider"; the exclusion lives only in Casting screen memory for the loaded book and resets on book switch or restart, since the ask was single-book speed with zero migration or cross-session intent.

## Considered Options

- Persist per-book beside Accent selection: rejected, no cross-session need stated and adds book-facts migration.
- Persist globally beside Banned voice: rejected, leaks one book's choice into every book.

## Consequences

- Casting screen owns the exclusion flags; Randomize filters candidates through them like bans.
