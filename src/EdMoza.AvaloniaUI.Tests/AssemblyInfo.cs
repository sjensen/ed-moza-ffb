// The EffectTuning.Overlay / default-config catalog is a global mutable
// single-source-of-truth that MANY test classes both read (Config catalog
// construction consults it) and write (RecordDefault*, overlay swap). xUnit runs
// test classes in parallel by default, racing overlay writes across classes and
// producing intermittent SingleSourceOfTruth / Config failures. Serialize the
// suite so the SOT stays deterministic. (The MozaEventSuppression failures are a
// separate, KNOWN pre-existing debt — intentionally left untouched.)
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]