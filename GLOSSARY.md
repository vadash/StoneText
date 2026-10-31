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
The self-contained application folder produced by Publish.
_Avoid_: Output folder, publish folder

**Portable bundle**:
The release folder in its shipped role: it runs without a machine-wide .NET, Python, or FFmpeg install.
_Avoid_: Installer, package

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
