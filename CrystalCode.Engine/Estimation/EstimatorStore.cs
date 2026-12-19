using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using CrystalCode.Engine.Home;
using CrystalCode.Plugins.Models;

namespace CrystalCode.Engine.Estimation;

internal sealed class EstimatorStore
{
    private const int MaximumValues = 4096;
    private readonly string _path;

    public EstimatorStore(CrystalHome home, PluginModel model, string owner, string name, int version)
    {
        var key = JsonSerializer.Serialize(new
        {
            Format = 1, owner, name, version, model.Provider, model.Protocol, Model = model.Name,
            Endpoint = model.BaseUri?.GetLeftPart(UriPartial.Path)
        });
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        _path = Path.Combine(home.Root, "estimators", id + ".json");
    }

    public ImmutableArray<double> Read()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return [];
            }

            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length <= 128 * 1024)
            {
                var state = JsonSerializer.Deserialize<ImmutableArray<double>>(file);
                if (Valid(state))
                {
                    return state;
                }
            }
        }
        catch (JsonException)
        {
            // A truncated or malformed snapshot can be replaced on the next update.
        }

        return [];
    }

    public ImmutableArray<double> Update(Func<ImmutableArray<double>, ImmutableArray<double>> learn)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var claim = SessionLock.TryAcquire("estimator", _path + ".lock");
            if (claim is null)
            {
                Thread.Sleep(5);
                continue;
            }

            var previous = Read();
            var next = learn(previous);
            if (!Valid(next) || next == previous)
            {
                return previous;
            }

            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(next), ownerOnly: true);
            return next;
        }

        return Read();
    }

    private static bool Valid(ImmutableArray<double> state) =>
        !state.IsDefault && state.Length <= MaximumValues && state.All(double.IsFinite);
}
