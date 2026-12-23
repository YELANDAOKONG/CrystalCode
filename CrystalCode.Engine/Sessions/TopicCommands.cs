using Crystal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// <c>/topic</c> and <c>/title</c>: show, set, clear, or regenerate the session
/// topic, or configure topic naming with <c>on</c>, <c>off</c>, <c>model</c>,
/// <c>thinking</c>, <c>tier</c>, <c>speed</c>, and <c>context</c>.
/// </summary>
internal sealed class TopicCommands(ITopicHost host, TopicNaming naming)
{
    /// <summary>
    /// <c>/title &lt;text&gt;</c> always names the session. It is not a bare
    /// <c>/topic</c>, where words such as clear or on would be read as switches.
    /// </summary>
    public void ChangeTitle(string argument)
    {
        if (host.SettingsBusy)
        {
            host.Refuse("/title");
            return;
        }

        if (SessionTopic.Normalize(argument) is null)
        {
            host.Error("Use /title <text>.");
            return;
        }

        Handle("set " + argument);
    }

    public void Handle(string? argument)
    {
        if (!TopicArguments.TryParse(argument, out var request, out var parseError))
        {
            host.Error(parseError);
            return;
        }

        switch (request.Action)
        {
            case TopicArguments.Action.Show:
                host.Note("Topic  " + (naming.Snapshot().Text ?? "not set"));
                host.Note(host.Settings.TopicModel.Describe());
                return;
            case TopicArguments.Action.Set:
                SetTitle(SessionTopic.Normalize(request.Value));
                host.Note("Topic  " + naming.Snapshot().Text);
                return;
            case TopicArguments.Action.Clear:
                // The operator removed the name on purpose; do not name it again unasked.
                naming.Reset(null, byOperator: false, attempted: true);
                host.SaveTopicChange();
                host.Note("Topic  not set");
                return;
            case TopicArguments.Action.Regenerate:
                if (!host.Settings.TopicModel.Enabled)
                {
                    host.Error("Turn topic naming on with /topic on before regenerating.");
                    return;
                }

                host.StartNaming(announce: true);
                return;
            default:
                ChangeModel(request);
                return;
        }
    }

    public void SetTitle(string? title)
    {
        naming.Reset(title, byOperator: true);
        host.SaveTopicChange();
    }

    public void ChangeModel(TopicArguments.Request request, ModelSelection? picked = null)
    {
        var current = host.Settings.TopicModel;
        TopicModelSettings next;
        switch (request.Action)
        {
            case TopicArguments.Action.Switch:
                next = current.WithEnabled(request.Enabled);
                break;
            case TopicArguments.Action.Resume:
                next = current.WithNameOnResume(request.Enabled);
                break;
            case TopicArguments.Action.Model:
                if (picked is null && request.Value is null)
                {
                    next = current.WithModel(null, null);
                    break;
                }

                if (picked is null && !SideModelPicker.TryResolve(
                        host.Settings, current.Provider, request.Value!, "/topic model", out picked, out var error))
                {
                    host.Error(error);
                    return;
                }

                next = current.WithModel(picked.Provider.Value, picked.Model);
                break;
            case TopicArguments.Action.Thinking:
                if (!host.TrySelectThinking(SideModelCatalog.Topic(host.Settings), current.ThinkingEffort, request.Value, "topic model", out var gear))
                {
                    return;
                }

                next = current.WithThinkingEffort(gear);
                break;
            default:
                if (current.UsesSessionModel)
                {
                    host.Error("The topic model uses the session model and its /tier, /speed, and /context choice. "
                        + "Select its own model with /topic model <provider model> first.");
                    return;
                }

                if (!host.TrySelectSlot(
                        request.Slot,
                        SideModelCatalog.Topic(host.Settings),
                        current.ServiceTier,
                        current.Speed,
                        current.ContextWindow,
                        "topic model",
                        out var selected))
                {
                    return;
                }

                next = SlotSelection.Apply(
                    request.Slot.Slot,
                    selected,
                    current.WithServiceTier,
                    current.WithSpeed,
                    current.WithContextWindow);
                break;
        }

        var saved = host.Persisted.TopicModel;
        var persistedNext = request.Action switch
        {
            TopicArguments.Action.Switch => saved.WithEnabled(next.Enabled),
            TopicArguments.Action.Resume => saved.WithNameOnResume(next.NameOnResume),
            TopicArguments.Action.Model => saved.WithModel(next.Provider, next.Model),
            TopicArguments.Action.Thinking => saved.WithThinkingEffort(next.ThinkingEffort),
            _ when saved.Provider != current.Provider || saved.Model != current.Model => saved,
            _ => request.Slot.Slot switch
            {
                SideModelSlot.ServiceTier => saved.WithServiceTier(next.ServiceTier),
                SideModelSlot.Speed => saved.WithSpeed(next.Speed),
                _ => saved.WithContextWindow(next.ContextWindow)
            }
        };

        try
        {
            var updated = host.Settings.WithTopicModel(next);
            if (persistedNext != saved)
            {
                host.UpdatePersisted(current => current.WithTopicModel(persistedNext));
            }

            host.Settings = updated;
        }
        catch (InvalidOperationException exception)
        {
            host.Error(exception.Message);
            return;
        }

        if (!next.Enabled)
        {
            naming.Cancel();
        }

        host.RefreshSlashCommands();
        host.PublishOptions();
        host.Note(next.Describe());
    }
}
