namespace CrystalCode.Engine.Estimation;

public sealed record EstimatorStatistics(
    bool Supported,
    int? StateVersion = null,
    long AcceptedSamples = 0,
    long RejectedSamples = 0,
    double? MeanAbsolutePercentageError = null,
    DateTimeOffset? LastUpdated = null);
