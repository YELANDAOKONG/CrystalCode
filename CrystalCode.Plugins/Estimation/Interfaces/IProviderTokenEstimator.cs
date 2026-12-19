namespace CrystalCode.Plugins.Estimation.Interfaces;

/// <summary>Optional capability on a built-in or plugin chat client factory.</summary>
public interface IProviderTokenEstimator
{
    ITokenEstimator TokenEstimator { get; }
}
