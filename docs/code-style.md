# Code style

- Never put a comment (`//`) inside a multi-line expression-bodied member, argument list, or collection/tuple literal: `dotnet format --verify-no-changes` reports a phantom `error WHITESPACE` for it ([dotnet/format#1566](https://github.com/dotnet/format/issues/1566)) that no re-indent can fix. Put the rationale above the statement, or fold it into the XML doc comment. Hits so far: `WorkerLaunchOptions.Arguments`, `AutomaticCasting`'s ranking tuple (2026-10-26).
- Line endings are LF everywhere, on every platform: `.gitattributes` pins `text=auto eol=lf`, and the repo config sets `core.autocrlf=false`/`core.eol=lf`. Never convert a file to CRLF — a CRLF copy can mask the phantom error above and passes only by accident.
