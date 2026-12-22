using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Home.Settings.Interfaces;

internal interface ISettingsUpdater
{
    HarnessSettings Update(
        HarnessSettings baseline,
        Func<HarnessSettings, HarnessSettings> update,
        ProviderCatalog additionalCatalog);

    Task<HarnessSettings> UpdateAsync(
        HarnessSettings baseline,
        Func<HarnessSettings, HarnessSettings> update,
        CancellationToken cancellationToken,
        ProviderCatalog additionalCatalog);
}
