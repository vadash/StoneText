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
