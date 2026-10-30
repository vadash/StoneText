---
status: accepted
date: 2026-10-30
---

# Require any .NET 10 SDK at or above the tested floor

The build accepts any .NET 10 SDK at or above the tested 10.0.303 floor, instead of one exact patch. `global.json` names 10.0.303 and `rollForward: latestMinor`, so a machine with a newer 10.x SDK builds without an edit. `build/publish.json` records the floor as `sdkMinVersion`, and one rule, `Test-BuildSdkVersion`, judges the version the host reports for both Verify and Publish. A malformed version and every other major fail the rule.

The shipped runtime stays pinned at 10.0.13. The SDK is build tooling, so the app's runtime patch is an independent pin: a newer SDK in the accepted range does not move the runtime a release carries.

The bundle manifest records the SDK identity as `minimum` and `observed`, never one pinned value. The verifier applies the same range rule and names the version it found and the floor it required.

The risks are real and accepted. `AnalysisLevel = latest` with warnings as errors can fail a newer SDK on an analyzer the pinned one did not run. `dotnet format` ships with the SDK, so its formatting or analyzers can change with the version. A different SDK can emit different app bytes, so a release built on a newer 10.x is reproducible only against that SDK. Each risk surfaces as a named failure in a build the user controls, which is cheaper than refusing a working SDK.
