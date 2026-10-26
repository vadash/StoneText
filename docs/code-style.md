# Code style

Two rules are enforced by tooling, not by taste. Both come from a failure that cost real debugging time; the reasoning is in [history.md](history.md).

- **No `//` comment inside a multi-line expression-bodied member, argument list, or collection/tuple literal.** `dotnet format --verify-no-changes` reports a phantom `error WHITESPACE` for it ([dotnet/format#1566](https://github.com/dotnet/format/issues/1566)) that no re-indent can fix. Put the rationale above the statement, or fold it into the XML doc comment.
- **LF line endings everywhere, on every platform.** `.gitattributes` pins `text=auto eol=lf` and the repo config sets `core.autocrlf=false` / `core.eol=lf`. Never convert a file to CRLF to make a check pass: CRLF masks the phantom error above, so a green format gate on a CRLF checkout proves nothing.

Everything else follows the surrounding code. Read the neighbours before adding a convention.
