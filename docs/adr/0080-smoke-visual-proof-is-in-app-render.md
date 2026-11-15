# Smoke visual proof is in-app render

Ghost-desktop smoke keeps its isolation (`CreateDesktopW`, no `SwitchDesktop`), so `PrintWindow` screenshots stay blank on the hardware-rendered WPF surface; the app renders its own dock and receipt PNGs via `RenderTargetBitmap` beside the JSON evidence, and DWM thumbnails or Desktop Duplication stay fallbacks only if in-app render fails.
