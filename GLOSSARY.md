# StoneText Build and Release

Build and release vocabulary. Product language lives in [CONTEXT.md](CONTEXT.md).

## Language

**Build cache**:
The area `Invoke-Fetch` leaves its fetch units in; no clear deletes it.
_Avoid_: Downloads folder, vendor folder

**Fetch unit**:
One artifact group Fetch materializes as a single directory under the build cache: a Python runtime, a model set, a tool pair, or a wheel closure.
_Avoid_: Download, package

**Ready marker**:
The `.ready` file a fetch unit carries only after Fetch finished writing it; its presence is the only freshness test the build performs.
_Avoid_: Stamp, checksum file

**Worker bundle**:
The runtime, worker source, and model trees a portable bundle carries.
_Avoid_: Runtime folder, Python folder

**Application folder**:
The folder the StoneText executable runs from: the portable bundle, or a development copy.
_Avoid_: Install directory, app directory, bundle root

**Portable bundle**:
The one versioned folder the build produces for distribution: large trees hard-linked from the build cache with the published application written over them, so it runs without a machine-wide .NET, Python, or FFmpeg install and costs no second copy on disk.
_Avoid_: Installer, package, output folder

**Portable config**:
The `config.json` a portable bundle ships, from the application's shipped sample with an empty `data_root` so the portable data folder sits beside the executable.
_Avoid_: User config

**Portable data folder**:
The `data` folder beside a portable bundle's executable, chosen by an empty `data_root` and created on first start.
_Avoid_: Default root, AppData folder

**Runtime component**:
One fetch unit that ships whole: its tools, its model set, and the runtime libraries it loads.
_Avoid_: Package, runtime folder

**Artifact release**:
A release that carries a runtime component this repository built, tagged per build and never overwritten.
_Avoid_: Latest release, nightly

**Proving machine**:
The machine a ticket names as the host where its acceptance row is proven. A run on another host records that host and leaves the proving machine's claim unproven.
_Avoid_: Target machine, test rig

**Development host**:
The machine an evidence entry was actually recorded on, named in the entry's host line. It never substitutes for a proving machine.
_Avoid_: This machine, local machine

**Fast path**:
The assemble and publish path that assumes NTFS on Windows 11 with admin and performs no filesystem checks.
_Avoid_: Quick mode, admin mode

**Source version**:
The version in `Directory.Build.props` that names the portable folder.
_Avoid_: Folder version

**Fetch script**:
The script that materializes fetch units in the build cache and skips every unit whose ready marker exists.
_Avoid_: Init script, setup script

**Assemble script**:
The script that hardlinks the build cache into the portable bundle and calls the publish script.
_Avoid_: Ship script, portable script

**Publish script**:
The script that publishes the application into the portable bundle.
_Avoid_: Publish lane

**Assemble marker**:
The file beside a portable bundle that records the source version, the time the link pass finished, and the input times that decide whether the next run may skip the link pass.
_Avoid_: Build stamp, lock file

**Disposal lane**:
The script or lane that deletes a disposable tree; an explicit never-delete reason counts as one.
_Avoid_: Cleanup step, clear script

**Test lane**:
The script that builds the solution once and runs the test tiers; it owns the test-run tree's disposal.
_Avoid_: Test script, test runner

**Test-run tree**:
The disposable per-case directories the test lane leaves under the scratch root.
_Avoid_: Test output, case folders
