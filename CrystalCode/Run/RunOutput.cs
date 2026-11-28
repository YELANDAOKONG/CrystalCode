using System.Text;

namespace CrystalCode.Run;

/// <summary>Stops the run on a broken stdout and suppresses subsequent writes.</summary>
internal sealed class RunOutput(TextWriter output, CancellationTokenSource stop) : TextWriter
{
    public override Encoding Encoding => output.Encoding;

    public bool Failed { get; private set; }

    public override void WriteLine() => WriteLine(string.Empty);

    public override void WriteLine(string? value)
    {
        if (Failed)
        {
            return;
        }

        try
        {
            output.WriteLine(value);
            output.Flush();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            Failed = true;
            _ = stop.CancelAsync();
        }
    }
}
