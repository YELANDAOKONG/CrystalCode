namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the topic commands need from the session that hosts them.</summary>
internal interface ITopicHost : ISettingsHost
{
    /// <summary>Asks the topic model to name the session. <paramref name="announce"/> reports the outcome.</summary>
    void StartNaming(bool announce);

    /// <summary>Saves the conversation when it has content, then refreshes the chrome.</summary>
    void SaveTopicChange();

    /// <summary>Reports that a command cannot run while a turn runs.</summary>
    void Refuse(string command);
}
