# Portable uses the source version and publish is rare

Portable names the folder from `Directory.Build.props` (`<Version>`), never from the staged manifest. A release whose manifest version differs from source is stale: assembly refuses with `release is X, source is Y — run publish` and never auto-publishes.

Publish runs only when `.work` is empty, the tree is broken beyond repair, or a TTS pin changes. The recovery for any other drift is nuke `scratch` and re-link from cache, not a re-publish.
