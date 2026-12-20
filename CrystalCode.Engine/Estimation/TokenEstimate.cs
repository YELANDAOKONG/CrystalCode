using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Estimation;

public sealed record TokenEstimate(
    int Tokens,
    EstimatorSelection Estimator,
    string Provider,
    string Model,
    bool Fallback);
