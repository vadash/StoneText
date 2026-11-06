# Require any .NET 10 SDK at or above the tested floor

Superseded in part by [ADR-0060](0060-build-is-three-scripts-that-trust-the-cache.md): `global.json` alone carries the floor; no build script checks the reported version and no manifest records it.

The build accepts any .NET 10 SDK at or above the tested 10.0.303 floor instead of one exact patch. `global.json` names 10.0.303 with `rollForward: latestMinor`, so a machine with a newer 10.x SDK builds without an edit. A malformed version and every other major fail when the SDK itself refuses to run, not in a build gate.

The shipped runtime stays pinned at 10.0.13 in `build/BuildKit.ps1`. The SDK is build tooling, so the app's runtime patch is an independent pin: a newer SDK in the accepted range does not move the runtime a publish carries.

Three risks are accepted. `AnalysisLevel = latest` with warnings as errors can fail a newer SDK on an analyzer the pinned one did not run; `dotnet format` ships with the SDK, so its formatting can change with the version; and a different SDK can emit different app bytes, so a bundle built on a newer 10.x is reproducible only against that SDK. Each is visible in the developer's own run, which is cheaper than refusing a working SDK.
