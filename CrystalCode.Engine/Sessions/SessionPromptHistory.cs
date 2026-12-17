using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Sessions;

internal sealed class SessionPromptHistory(PromptHistoryStore store)
{
    private Task _promptHistoryTail = Task.CompletedTask;
    private bool _promptHistoryAvailable = true;

    public async Task<SessionEvent> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            return new PromptHistoryLoaded(await store.LoadAsync(cancellationToken));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _promptHistoryAvailable = false;
            return new NoteWritten("Prompt history is unavailable");
        }
    }

    public async Task<NoteWritten?> SaveAsync(string text, CancellationToken cancellationToken)
    {
        if (!_promptHistoryAvailable)
        {
            return null;
        }

        try
        {
            await store.AppendAsync(text, cancellationToken);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _promptHistoryAvailable = false;
            return new NoteWritten("Prompt history could not be saved");
        }
    }

    public Task<NoteWritten?> Enqueue(string text)
    {
        if (!_promptHistoryAvailable || string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult<NoteWritten?>(null);
        }

        var pending = AppendAfterAsync(_promptHistoryTail, text);
        _promptHistoryTail = pending;
        return pending;
    }

    private async Task<NoteWritten?> AppendAfterAsync(Task previous, string text)
    {
        await previous;
        try
        {
            return await SaveAsync(text, CancellationToken.None);
        }
        catch (Exception)
        {
            // Background history must not fault a turn or prevent the session from closing.
            _promptHistoryAvailable = false;
            return new NoteWritten("Prompt history could not be saved");
        }
    }

    public async Task FlushAsync()
    {
        while (true)
        {
            var pending = _promptHistoryTail;
            await pending;

            if (ReferenceEquals(pending, _promptHistoryTail))
            {
                return;
            }
        }
    }
}
