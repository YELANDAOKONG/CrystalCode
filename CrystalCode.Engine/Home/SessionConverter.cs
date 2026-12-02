namespace CrystalCode.Engine.Home;

/// <summary>Copies saved sessions between JSON and SQLite without removing the source.</summary>
public static class SessionConverter
{
    public static SessionConversionResult Convert(
        CrystalHome home,
        SessionStorageKind from,
        SessionStorageKind to,
        bool overwrite = false,
        Action<SessionConversionProgress>? reportProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(home);
        if (!Enum.IsDefined(from))
        {
            throw new ArgumentOutOfRangeException(nameof(from));
        }

        if (!Enum.IsDefined(to))
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }

        if (from == to)
        {
            throw new ArgumentException("Source and destination storage must differ.");
        }

        var source = new SessionStore(home, new SessionStorageOptions(from));
        var destination = new SessionStore(home, new SessionStorageOptions(to));
        var ids = source.ListIds();
        var converted = 0;
        var skipped = 0;
        var errors = new List<string>();
        reportProgress?.Invoke(new SessionConversionProgress(0, ids.Count, null, converted, skipped));
        for (var index = 0; index < ids.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = ids[index];
            reportProgress?.Invoke(new SessionConversionProgress(index, ids.Count, id, converted, skipped));
            if (destination.Exists(id) && !overwrite)
            {
                skipped++;
                reportProgress?.Invoke(new SessionConversionProgress(index + 1, ids.Count, null, converted, skipped));
                continue;
            }

            try
            {
                if (!source.TryLoad(id, out var document))
                {
                    skipped++;
                    errors.Add(id + ": could not read the session.");
                    reportProgress?.Invoke(new SessionConversionProgress(index + 1, ids.Count, null, converted, skipped));
                    continue;
                }

                destination.SavePreservingTimestamps(document);
                converted++;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or System.Text.Json.JsonException
                or InvalidDataException
                or ArgumentException)
            {
                skipped++;
                errors.Add(id + ": " + exception.Message);
            }

            reportProgress?.Invoke(new SessionConversionProgress(index + 1, ids.Count, null, converted, skipped));
        }

        return new SessionConversionResult(converted, skipped, errors);
    }
}
