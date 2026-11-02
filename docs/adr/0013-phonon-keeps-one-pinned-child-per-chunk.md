# Phonon keeps one pinned child per chunk, not a resident worker

Phonon keeps one `ptts` process per chunk (`PhononChild.cs`), launched suspended with its scheduling
read back before its first instruction. The width is the plan's child count, capped by topology
and the machine's remaining physical cores: `phonon.gpu_requests` on CUDA, or the cores a
`phonon.cpu_threads` budget covers on CPU. Each child is pinned to one physical core's siblings at
the planned thread count and below-normal priority (`ChildLaunchPlan.cs`).

Residency cannot pay. Per-chunk start plus model load is 0.125–0.144 s on CPU and 0.460–1.513 s on
CUDA against whole-chunk walls of 6.847–19.566 s and 3.685–9.833 s, so a resident worker could save
under one percent of CPU wall time and at most about six percent of a CUDA chunk. The tool reason
decides it independently: `ptts` has no server, batch or stdin mode — one positional TEXT and one
`-o` output — so a resident shape would need a protocol added to a component this repository only
builds and pins by hash. OmniVoice's resident client speaks a different tool's versioned JSON-lines
protocol and does not transfer to Phonon.

What would reopen it: a measured startup share large enough to matter — in practice the CUDA figure
past a tenth of a chunk's generation time — or an upstream `ptts` release that gains a batch or
protocol mode. Until then no resident Phonon worker is built.

The same run makes CUDA a single-child-speed win, not a throughput win: at four children
a twenty-hour book takes 1.43 h on CPU against 1.67 h on CUDA, because four CPU children are 2.47×
one child while four CUDA children are 1.02× and each CUDA child's RTF degrades from 0.074 to 0.320.
At width 1 CUDA is 1.71 h against 3.54 h, so a GPU selector is not justified at four children.
