# StoneText Build and Release

Build and release vocabulary. Product language lives in [CONTEXT.md](CONTEXT.md).

## Language

**Build cache**:
The build area that a scratch clear keeps.
_Avoid_: Downloads folder, vendor folder

**Scratch root**:
The build area that a scratch clear deletes.
_Avoid_: Temp folder, work root

**Worker bundle**:
The staged Python runtime, worker source, and models that the release carries.
_Avoid_: Runtime folder, Python folder

**Release folder**:
The self-contained application folder Publish stages and verifies under the scratch root; it is torn down and rebuilt whole by the next publish.
_Avoid_: Output folder, publish folder

**Application folder**:
The folder the StoneText executable runs from; it carries the staged runtime components, the worker sources, the models, and the FFmpeg pair. It is the release folder once deployed, or the portable bundle when one is run.
_Avoid_: Install directory, app directory, bundle root

**Portable bundle**:
The folder assembled from the published release folder for distribution: one versioned folder whose files are hard links into the release, so it runs without a machine-wide .NET, Python, or FFmpeg install and costs no second copy on disk.
_Avoid_: Installer, package, output folder

**Portable config**:
The `config.json` a portable bundle ships, copied from the application's shipped sample with an empty `data_root` so the portable data folder sits beside the executable. It is not the release folder's copy.
_Avoid_: Release config, user config

**Portable data folder**:
The `data` folder beside a portable bundle's executable, chosen by an empty `data_root` and created on first start.
_Avoid_: Default root, AppData folder

**Staging**:
Placing build outputs into the release folder.
_Avoid_: Deployment, install

**Runtime component**:
One archive that the pin names and the bundle stages as a unit: its tools, its model set, and the runtime libraries it loads, sized and hashed apart from every other component.
_Avoid_: Package, runtime folder

**Artifact release**:
A release that carries a runtime component this repository built, tagged per build and never overwritten, so the pinned bytes stay the bytes the pin names.
_Avoid_: Latest release, nightly

**Proving machine**:
The machine a ticket names as the host where its acceptance row is proven. A run on another host records that host and leaves the proving machine's claim unproven.
_Avoid_: Target machine, test rig

**Development host**:
The machine an evidence entry was actually recorded on, named in the entry's host line. It never substitutes for a proving machine.
_Avoid_: This machine, local machine

**Fast path**:
The publish and portable path that assumes NTFS on Windows 11 with admin and performs no filesystem checks.
_Avoid_: Quick mode, admin mode

**No-change re-publish**:
A publish with no source, pin, or model change that finishes within 120 seconds wall clock.
_Avoid_: Incremental build, cached publish

**Source version**:
The version in `Directory.Build.props` that names the portable folder and the bundle manifest.
_Avoid_: Manifest version, folder version

**Rare publish**:
A publish that runs only on empty `.work`, a broken tree, or a TTS pin change.
_Avoid_: Regular publish, auto publish

**Init script**:
The script that downloads pins and seeds the cache on empty `.work`.
_Avoid_: Bootstrap, setup script

**Check script**:
The fast verify script that passes size-plus-mtime within 120 seconds and owns clear-scratch-but-cache.
_Avoid_: Verify lane, test lane

**Ship script**:
The script that builds the app and assembles the portable bundle from the source version and cleans staging trash first.
_Avoid_: Publish lane, release script
