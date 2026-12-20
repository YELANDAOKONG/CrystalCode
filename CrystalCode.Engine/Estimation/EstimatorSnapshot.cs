using System.Collections.Immutable;

namespace CrystalCode.Engine.Estimation;

internal sealed record EstimatorSnapshot(
    ImmutableArray<double> State,
    long Accepted = 0,
    long Rejected = 0,
    double? MeanError = null,
    DateTimeOffset? Updated = null,
    long Measured = 0,
    Guid Generation = default,
    Guid Revision = default);
