using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Estimation;

public sealed record EstimatorStatus(
    EstimatorSelection Active,
    EstimatorSelection Configured,
    EstimatorSelection Resolved,
    string Provider,
    string Model)
{
    public bool RestartRequired => Active != Configured;
}
