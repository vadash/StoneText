using Xunit;

// The log capture relays every product static logger through one process-wide sink. A parallel
// test would write into whichever capture is active, so the whole assembly runs serially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
