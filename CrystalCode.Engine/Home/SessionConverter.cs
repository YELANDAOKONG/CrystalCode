using System.Data.Common;
using System.Text.Json;

using CrystalCode.Engine.Tools;

namespace CrystalCode.Engine.Home;

/// <summary>Copies saved sessions without removing the source.</summary>
public static class SessionConverter
{
    public static SessionConversionResult Convert(
        CrystalHome home,
        SessionStorageKind from,
        SessionStorageKind to,
        bool overwrite = false,
        Action<SessionConversionProgress>? reportProgress = null,
        CancellationToken cancellationToken = default) =>
        Convert(home, from, home, to, new SessionConversionOptions(Overwrite: overwrite), reportProgress, cancellationToken);

    public static SessionConversionResult Convert(
        CrystalHome sourceHome,
        SessionStorageKind from,
        CrystalHome destinationHome,
        SessionStorageKind to,
        SessionConversionOptions options,
        Action<SessionConversionProgress>? reportProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceHome);
        ArgumentNullException.ThrowIfNull(destinationHome);
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(from))
        {
            throw new ArgumentOutOfRangeException(nameof(from));
        }

        if (!Enum.IsDefined(to))
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }

        var selectedId = options.SessionId;
        if (selectedId is not null && !IsConversionId(selectedId))
        {
            throw new ArgumentException("Session id is invalid.", nameof(options));
        }

        var source = new SessionStore(sourceHome, new SessionStorageOptions(from));
        var destination = new SessionStore(destinationHome, new SessionStorageOptions(to));
        var converted = 0;
        var skipped = 0;
        var occupied = new List<string>();
        var errors = new List<string>();
        try
        {
            var sharedLocks = SamePath(sourceHome.SessionsDirectory, destinationHome.SessionsDirectory);
            if (from == to && (from == SessionStorageKind.Json
                ? sharedLocks
                : SamePath(sourceHome.Root, destinationHome.Root)))
            {
                throw new ArgumentException("Source and destination must identify different session stores.");
            }

            var media = new SessionConversionMedia(
                sourceHome, destinationHome, SamePath(sourceHome.MediaDirectory, destinationHome.MediaDirectory), options.DryRun);
            var ids = cancellationToken.IsCancellationRequested ? [] : source.ListConversionIds(selectedId);
            if (selectedId is not null && ids.Count == 0 && !cancellationToken.IsCancellationRequested)
            {
                errors.Add($"{selectedId}: The source session was not found.");
            }

            reportProgress?.Invoke(new SessionConversionProgress(0, ids.Count, null, converted, skipped));
            for (var index = 0; index < ids.Count && !cancellationToken.IsCancellationRequested; index++)
            {
                var id = ids[index];
                var label = SafeLabel(id);
                reportProgress?.Invoke(new SessionConversionProgress(index, ids.Count, label, converted, skipped));
                try
                {
                    switch (ConvertOne(source, destination, media, id, options, sharedLocks))
                    {
                        case Outcome.Occupied:
                            occupied.Add(id);
                            break;
                        case Outcome.Skipped:
                            skipped++;
                            break;
                        case Outcome.Converted:
                            converted++;
                            break;
                        default:
                            throw new InvalidOperationException("Unknown session conversion outcome.");
                    }
                }
                catch (Exception exception) when (IsStorageError(exception))
                {
                    errors.Add($"{label}: {exception.Message}");
                }

                reportProgress?.Invoke(new SessionConversionProgress(index + 1, ids.Count, null, converted, skipped));
            }
        }
        catch (Exception exception) when (IsStorageError(exception))
        {
            errors.Add(exception.Message);
        }

        return new SessionConversionResult(options.DryRun ? 0 : converted, skipped, errors.AsReadOnly())
        {
            WouldConvert = options.DryRun ? converted : 0,
            OccupiedIds = occupied.AsReadOnly(),
            Cancelled = cancellationToken.IsCancellationRequested
        };
    }

    public static bool IsConversionId(string id) =>
        SessionStore.IsValidId(id) && id == id.Trim() && !id.Any(char.IsControl);

    private static Outcome ConvertOne(
        SessionStore source, SessionStore destination, SessionConversionMedia media,
        string id, SessionConversionOptions options, bool sharedLocks)
    {
        if (!IsConversionId(id))
        {
            throw new InvalidDataException("The source storage contains an invalid session id.");
        }

        using var sourceLock = TakeLock(source, id, options.DryRun, out var sourceBusy);
        if (sourceBusy)
        {
            return Outcome.Occupied;
        }

        using var destinationLock = TakeLock(destination, id, options.DryRun || sharedLocks, out var destinationBusy);
        if (destinationBusy)
        {
            return Outcome.Occupied;
        }

        var document = source.LoadForConversion(id);
        if (destination.ConversionDestinationExists(id, options.Overwrite) && !options.Overwrite)
        {
            return Outcome.Skipped;
        }

        media.Prepare(document);
        if (options.DryRun)
        {
            destination.ValidateConversion(document);
            return Outcome.Converted;
        }

        return destination.TrySaveConversion(document, options.Overwrite) ? Outcome.Converted : Outcome.Skipped;
    }

    private static string SafeLabel(string id) =>
        string.Concat(id.Select(character => char.IsControl(character) ? '?' : character));

    private static SessionLock? TakeLock(SessionStore store, string id, bool skip, out bool busy)
    {
        busy = false;
        if (skip)
        {
            return null;
        }

        if (store.TryLock(id, out var held))
        {
            return held;
        }

        busy = true;
        return null;
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(
            Workspace.Canonicalize(left),
            Workspace.Canonicalize(right),
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    private static bool IsStorageError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
            or ArgumentException or NotSupportedException or DbException;

    private enum Outcome
    {
        Occupied,
        Skipped,
        Converted
    }
}
