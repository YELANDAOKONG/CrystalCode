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
    private Guid? _generation;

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
        var current = Snapshot();
        _generation = current.Generation;
        return current.State;
    }

    public EstimatorStatistics Statistics(int version)
    {
        var snapshot = Snapshot();
        return new(true, version, snapshot.Accepted, snapshot.Rejected, snapshot.MeanError, snapshot.Updated);
    }

    public void Reset()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var claim = SessionLock.TryAcquire("estimator", _path + ".lock")
            ?? throw new InvalidOperationException("Estimator state is in use.");
        // Retain only a generation marker so an in-flight turn cannot undo the reset.
        Save(new EstimatorSnapshot([], Generation: Guid.NewGuid(), Revision: Guid.NewGuid()));
    }

    private void Save(EstimatorSnapshot snapshot) =>
        AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(snapshot), ownerOnly: true);

    private EstimatorSnapshot Snapshot()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new([]);
            }

            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length <= 128 * 1024)
            {
                using var json = JsonDocument.Parse(file);
                var root = json.RootElement;
                // Earlier snapshots contained only the numeric array.
                var snapshot = root.ValueKind == JsonValueKind.Array
                    ? new EstimatorSnapshot(root.Deserialize<ImmutableArray<double>>())
                    : root.Deserialize<EstimatorSnapshot>();
                if (snapshot is { Accepted: >= 0, Rejected: >= 0, Measured: >= 0 }
                    && snapshot.Accepted < long.MaxValue - snapshot.Rejected && snapshot.Measured <= snapshot.Accepted
                    && Valid(snapshot.State)
                    && (snapshot.MeanError is null || double.IsFinite(snapshot.MeanError.Value) && snapshot.MeanError >= 0))
                {
                    return snapshot;
                }
            }
        }
        catch (JsonException)
        {
            // A truncated or malformed snapshot can be replaced on the next update.
        }

        return new([]);
    }

    public async ValueTask<ImmutableArray<double>> UpdateAsync(
        Func<ImmutableArray<double>, ImmutableArray<double>> learn,
        Func<ImmutableArray<double>, double?>? measureError = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(Random.Shared.Next(2, 12), cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var previous = Snapshot();
            _generation ??= previous.Generation;
            if (previous.Generation != _generation)
            {
                return previous.State;
            }

            // Plugin callbacks are pure and may be repeated if another session wins.
            var next = learn(previous.State);
            var accepted = Valid(next) && next != previous.State;
            var mean = previous.MeanError;
            var measured = previous.Measured;
            if (accepted && measureError?.Invoke(previous.State) is double error && double.IsFinite(error))
            {
                measured++;
                mean = mean is double old ? old + (error - old) / measured : error;
            }

            var updated = new EstimatorSnapshot(accepted ? next : previous.State,
                previous.Accepted + (accepted ? 1 : 0), previous.Rejected + (accepted ? 0 : 1),
                mean, DateTimeOffset.UtcNow, measured, previous.Generation, Guid.NewGuid());
            cancellationToken.ThrowIfCancellationRequested();
            using var claim = SessionLock.TryAcquire("estimator", _path + ".lock");
            if (claim is null || Snapshot().Revision != previous.Revision)
            {
                continue;
            }

            Save(updated);
            return updated.State;
        }

        return Snapshot().State;
    }

    private static bool Valid(ImmutableArray<double> state) =>
        !state.IsDefault && state.Length <= MaximumValues && state.All(double.IsFinite);
}
