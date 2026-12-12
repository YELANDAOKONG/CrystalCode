using Crystal.Chat;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the approval reviewer commands need from the session that hosts them.</summary>
internal interface IReviewerHost : ISettingsHost
{
    /// <summary>Builds the client for an enabled reviewer, or reports why it cannot.</summary>
    bool TryPrepareClient(ApprovalModelSettings settings, bool extended, out IStreamingChatClient? client, out string error);

    /// <summary>Makes <paramref name="client"/> the reviewer's client and releases the previous one.</summary>
    void ReplaceClient(bool extended, ApprovalModelSettings settings, IStreamingChatClient? client);
}
