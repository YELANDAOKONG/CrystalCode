namespace CrystalCode.Engine.Home;

/// <summary>Copies saved sessions between JSON and SQLite without removing the source.</summary>
public static class SessionConverter
{
    public static SessionConversionResult Convert(
        CrystalHome home,
        SessionStorageKind from,
        SessionStorageKind to,
        bool overwrite = false)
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
        var converted = 0;
        var skipped = 0;
        var errors = new List<string>();
        foreach (var id in source.ListIds())
        {
            if (destination.Exists(id) && !overwrite)
            {
                skipped++;
                continue;
            }

            try
            {
                if (!source.TryLoad(id, out var document))
                {
                    skipped++;
                    errors.Add(id + ": could not read the session.");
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
        }

        return new SessionConversionResult(converted, skipped, errors);
    }
}
