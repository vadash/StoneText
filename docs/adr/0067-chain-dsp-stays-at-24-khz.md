# Chain DSP stays at the concat's 24 kHz

All three natives are 24 kHz mono, the concat graph already normalizes to 24 kHz, and the preview chain already runs at 24 kHz native, so the export second pass at decoded 48 kHz was the outlier. We run the merged chain at 24 kHz with no resample: the graph tail is `concat,…,chain[out]`, `libopus` still emits 48 kHz, and export DSP matches preview DSP. The `lowpass=11000` corner reshapes versus the old 48 kHz pass, which the single-pass byte change already covers.
