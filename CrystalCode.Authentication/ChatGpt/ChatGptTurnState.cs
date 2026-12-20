namespace CrystalCode.Authentication.ChatGpt;

/// <summary>Keep the first successful route for this turn and login.</summary>
internal sealed class ChatGptTurnState
{
    private readonly object _gate = new();
    private string? _subject;
    private string? _route;

    public string? Read(string subject)
    {
        lock (_gate)
        {
            if (_subject != subject)
            {
                _subject = subject;
                _route = null;
            }

            return _route;
        }
    }

    public void Remember(string subject, string route)
    {
        lock (_gate)
        {
            if (_subject == subject)
            {
                _route ??= route;
            }
        }
    }
}
