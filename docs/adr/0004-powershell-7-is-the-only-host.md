---
status: accepted
date: 2026-10-27
---

# PowerShell 7.4 is the only host, and the build tooling stays Windows-only

Every script under `build/` runs on PowerShell 7.4 or later; `build/BuildHarness.ps1` refuses any other host by name before a part loads, and `PSUseCompatibleSyntax` targets `7.4`. The Windows-only mechanisms stay: Job Objects for the bounded process runner, UI Automation and `System.Drawing` screenshots, `robocopy /MIR` clears, the registry P/Invoke in the containment probe, and the separate Win32 desktop the smoke workers run on.

Dual-host was the real alternative and it buys nothing. Nothing outside this repository runs these scripts — no CI, no consumer — so supporting 5.1 and 7 at once would keep two dialects of every gate, and `PSUseCompatibleSyntax` would forbid the 7-only forms the rest of the tree may now use. Cross-platform was the other alternative: it would mean replacing every mechanism above, which is a different project with its own decisions, and mixing it into this one would have shipped neither.

Two consequences are deliberate. The byte-order mark rule is gone — `PSUseBOMForUnicodeEncodedFile` is excluded and the formatter strips a mark instead of writing one — because a mark existed only so 5.1 could decode non-ASCII UTF-8. And `bundle-manifest.json` records `powershell_version` as a 7.x string from here on; a manifest written by 5.1 is not comparable, and a section that predates this change is a named failure telling you to re-publish.
