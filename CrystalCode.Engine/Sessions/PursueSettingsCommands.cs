using Crystal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;
using CrystalCode.Engine.Sessions.Pursue;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// <c>/pursue limit</c>, <c>/pursue model</c>, and <c>/pursue compaction</c>:
/// the limits and the models a pursue run uses.
/// </summary>
internal sealed class PursueSettingsCommands(IPursueSettingsHost host)
{
    public void ChangeLimit(PursueArguments.Request request)
    {
        PursueLimits next;
        try
        {
            next = host.Settings.PursueLimits.With(request.Value!, request.Number);
        }
        catch (ArgumentException exception)
        {
            host.Error(exception.Message);
            return;
        }

        host.SaveSettings(settings => settings.WithPursueLimits(next));
        host.ShowStatus();
    }

    public void ChangeCompaction(PursueArguments.Request request)
    {
        var current = host.Settings.PursueModel.Compaction;
        CompactionModelSettings next;
        switch (request.Number)
        {
            case 0:
                if (request.Value is null)
                {
                    next = CompactionModelSettings.Off;
                    break;
                }

                if (!SideModelPicker.TryResolve(
                        host.Settings, current.Provider, request.Value, "/pursue compaction model", out var selection, out var error))
                {
                    host.Error(error);
                    return;
                }

                next = new CompactionModelSettings(true, selection!.Provider.Value, selection.Model, current.ThinkingEffort);
                break;
            case 1:
                if (!current.HasSelection)
                {
                    host.Error(SelectCompactionFirst);
                    return;
                }

                var model = host.Settings.Catalog.GetModel(new ProviderName(current.Provider!), current.Model!);
                if (!host.TrySelectThinking(model, current.ThinkingEffort, request.Value, "pursue compaction model", out var gear))
                {
                    return;
                }

                next = current.WithThinkingEffort(gear);
                break;
            default:
                if (!current.HasSelection)
                {
                    host.Error(SelectCompactionFirst);
                    return;
                }

                if (!host.TrySelectSlot(
                        request.Slot,
                        host.Settings.Catalog.GetModel(new ProviderName(current.Provider!), current.Model!),
                        current.ServiceTier,
                        current.Speed,
                        current.ContextWindow,
                        "pursue compaction model",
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

        var updated = host.Settings.PursueModel.WithCompaction(next);
        Save(updated);
    }

    public void ChangeModel(PursueArguments.Request request)
    {
        var current = host.Settings.PursueModel;
        PursueModelSettings next;
        switch (request.Action)
        {
            case PursueArguments.Action.Model:
                if (request.Value is null)
                {
                    next = current.WithModel(null, null);
                    break;
                }

                if (!SideModelPicker.TryResolve(
                        host.Settings, current.Provider, request.Value, "/pursue model", out var selection, out var error))
                {
                    host.Error(error);
                    return;
                }

                next = current.WithModel(selection!.Provider.Value, selection.Model);
                break;
            case PursueArguments.Action.Thinking:
                if (!host.TrySelectThinking(SideModelCatalog.Pursue(host.Settings), current.ThinkingEffort, request.Value, "pursue model", out var gear))
                {
                    return;
                }

                next = current.WithThinkingEffort(gear);
                break;
            default:
                if (current.UsesSessionModel)
                {
                    host.Error("The pursue model uses the session model and its /tier, /speed, and /context choice. "
                        + "Select its own model with /pursue model <provider model> first.");
                    return;
                }

                if (!host.TrySelectSlot(
                        request.Slot,
                        SideModelCatalog.Pursue(host.Settings),
                        current.ServiceTier,
                        current.Speed,
                        current.ContextWindow,
                        "pursue model",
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

        Save(next);
    }

    private const string SelectCompactionFirst =
        "Select a pursue compaction model first with /pursue compaction model <provider model>.";

    private void Save(PursueModelSettings next)
    {
        try
        {
            host.SaveSettings(settings => settings.WithPursueModel(next));
        }
        catch (InvalidOperationException exception)
        {
            host.Error(exception.Message);
            return;
        }

        host.PublishOptions();
        host.ShowStatus();
    }
}
