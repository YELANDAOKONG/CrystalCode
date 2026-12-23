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
    public void ChangeLimit(string name, int? value)
    {
        if (TrySelectLimit(name, value, out var next, out var error))
        {
            ApplyLimits(next);
        }
        else
        {
            host.Error(error);
        }
    }

    public bool TrySelectLimit(string name, int? value, out PursueLimits next, out string error)
    {
        try
        {
            next = host.Settings.PursueLimits.With(name, value);
            error = string.Empty;
            return true;
        }
        catch (ArgumentException exception)
        {
            next = host.Settings.PursueLimits;
            error = exception.Message;
            return false;
        }
    }

    public void ApplyLimits(PursueLimits next)
    {
        host.SaveSettings(settings => settings.WithPursueLimits(next));
        host.ShowStatus();
    }

    public void ChangeCompaction(PursueArguments.Request request, ModelSelection? picked = null)
    {
        var current = host.Settings.PursueModel.Compaction;
        CompactionModelSettings next;
        switch (request.Number)
        {
            case PursueArguments.CompactionModel:
                if (picked is null && request.Value is null)
                {
                    next = CompactionModelSettings.Off;
                    break;
                }

                if (picked is null && !SideModelPicker.TryResolve(
                        host.Settings, current.Provider, request.Value!, "/pursue compaction model", out picked, out var error))
                {
                    host.Error(error);
                    return;
                }

                next = new CompactionModelSettings(true, picked.Provider.Value, picked.Model, current.ThinkingEffort);
                break;
            case PursueArguments.CompactionThinking:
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

    public void ChangeModel(PursueArguments.Request request, ModelSelection? picked = null)
    {
        var current = host.Settings.PursueModel;
        PursueModelSettings next;
        switch (request.Action)
        {
            case PursueArguments.Action.Model:
                if (picked is null && request.Value is null)
                {
                    next = current.WithModel(null, null);
                    break;
                }

                if (picked is null && !SideModelPicker.TryResolve(
                        host.Settings, current.Provider, request.Value!, "/pursue model", out picked, out var error))
                {
                    host.Error(error);
                    return;
                }

                next = current.WithModel(picked.Provider.Value, picked.Model);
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
