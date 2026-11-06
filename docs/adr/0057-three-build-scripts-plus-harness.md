# Three build scripts plus the harness

Six root entry points collapse to three: `Invoke-Init` downloads and seeds the cache, `Invoke-Check` fast-verifies within 120 seconds and owns clear-scratch-but-cache as a step, `Invoke-Ship` builds the app and assembles the portable bundle from the source version. `BuildHarness` stays the shared library; the standalone clear script is deleted and folded into `Check`. Smoke stays out because it drives the shipped app, not the build.
