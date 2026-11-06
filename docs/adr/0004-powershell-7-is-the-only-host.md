# PowerShell 7.4 is the only host, and the build tooling stays Windows-only

Every script under `build/` runs on PowerShell 7.4 or later; `build/BuildKit.ps1` refuses any other host by name before a part loads. The Windows-only mechanisms stay: Job Objects for the bounded process runner, `robocopy /MIR` clears, and the separate Win32 desktop the smoke workers run on.

Dual-host buys nothing: nothing outside this repository runs these scripts, so supporting 5.1 would keep two dialects of every build rule. Cross-platform would mean replacing every mechanism above — a different project, and mixing it in would have shipped neither.

PowerShell files are plain UTF-8 without a byte-order mark, so the git index and every editor compare the same bytes. A mark existed only so 5.1 could decode non-ASCII UTF-8, and the host floor is 7.4.
