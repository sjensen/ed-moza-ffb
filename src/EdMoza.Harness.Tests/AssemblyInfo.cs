// The EffectTuning.Overlay is a process-global mutable single-source-of-truth that
// MANY test classes read AND write (RecordDefault*, Scoop*Sequence, Any_Effect_*,
// and the pre-existing Gear/Hardpoint/Latency/Startup classes whose ForFlag(2)/(6)
// now consult the overlay). xUnit runs test classes in parallel by default, which
// races overlay writes (e.g. a generic record of "HardpointsDeploy") against reads
// in other classes and produces intermittent failures. Serialize the suite so the
// SOT stays deterministic under test.
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]