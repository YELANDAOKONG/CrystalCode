using CrystalCode.Storage.Infrastructure;
using CrystalCode.Storage.Sessions.Entities;

namespace CrystalCode.Storage.Sessions;

/// <summary>Content digests of the ordered rows, children included.</summary>
internal static class RowHashes
{
    public static long Of(TranscriptItemEntity item)
    {
        var hash = new ContentHash();
        hash.Add(item.Kind).Add(item.Role).Add(item.Text).Add(item.CallId).Add(item.Name)
            .Add(item.Arguments).Add(item.InputKind).Add(item.Status).Add(item.StateFormat);
        if (item.StateData is null)
        {
            hash.AddAbsent();
        }
        else
        {
            hash.Add(item.StateData);
        }

        if (item.Content.Count > 0)
        {
            hash.Add(item.Content.Count);
            foreach (var part in item.Content)
            {
                hash.Add(part.Text).Add(part.AttachmentKind).Add(part.AttachmentNumber);
            }
        }

        hash.Add(item.Segments.Count);
        foreach (var segment in item.Segments)
        {
            hash.Add(segment.Text).Add(segment.Kind);
        }

        return hash.Complete();
    }

    public static long Of(ActivitySample sample) => new ContentHash()
        .Add(sample.Kind).Add(sample.StartedUtc).Add(sample.TurnId).Add(sample.ChildId)
        .Add(sample.Scope).Add(sample.Provider).Add(sample.Model).Add(sample.Purpose)
        .Add(sample.Thinking).Add(sample.Tier).Add(sample.Speed).Add(sample.Name).Add(sample.Outcome)
        .Add(sample.DurationTicks).Add(sample.FirstTokenTicks).Add(sample.InputTokens)
        .Add(sample.OutputTokens).Add(sample.ReasoningTokens).Add(sample.HttpAttempts)
        .Add(sample.Retries).Add(sample.BeforeTokens).Add(sample.AfterTokens).Complete();

    public static long Of(CacheSampleEntity sample)
    {
        var hash = new ContentHash();
        hash.Add(sample.StartedUtc).Add(sample.InputTokens).Add(sample.ReadTokens).Add(sample.WriteTokens)
            .Add(sample.UncachedInputTokens).Add(sample.Scope).Add(sample.Provider).Add(sample.Model)
            .Add(sample.Writes.Count);
        foreach (var write in sample.Writes)
        {
            hash.Add(write.LifetimeSeconds).Add(write.Tokens).Add(write.Reports);
        }

        return hash.Complete();
    }

    public static long Of(PursueCheckEntity check)
    {
        var hash = new ContentHash();
        hash.Add(check.CheckId).Add(check.ObjectiveId).Add(check.RunId).Add(check.CheckIndex)
            .Add(check.CheckedUtc).Add(check.Verdict).Add(check.Reason).Add(check.NextStep)
            .Add(check.UsageInputTokens).Add(check.UsageOutputTokens).Add(check.UsageReasoningTokens)
            .Add(check.Evidence.Count);
        foreach (var evidence in check.Evidence)
        {
            hash.Add(evidence.Number).Add(evidence.Kind).Add(evidence.Text);
        }

        hash.Add(check.Waits.Count);
        foreach (var wait in check.Waits)
        {
            hash.Add(wait.Text);
        }

        return hash.Complete();
    }
}
