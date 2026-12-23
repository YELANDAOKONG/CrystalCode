using Crystal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Shows or changes a resource description model. The image model backs
/// <c>describe_image</c>, the audio model <c>describe_audio</c>, the video model
/// <c>describe_video</c>, and the document model <c>describe_document</c>.
/// </summary>
internal sealed class ResourceModelCommands(IResourceModelHost host)
{
    public void Handle(string? argument)
    {
        if (!ResourceModelArguments.TryParse(argument, out var request, out var parseError))
        {
            host.Error(parseError);
            return;
        }

        if (request.Action == ResourceModelArguments.Action.List)
        {
            foreach (var kind in ResourceKinds.All)
            {
                host.Note(host.Settings.ResourceModels.For(kind).Describe(kind));
            }

            return;
        }

        var current = host.Settings.ResourceModels.For(request.Kind);
        if (request.Action == ResourceModelArguments.Action.Show)
        {
            host.Note(current.Describe(request.Kind));
            return;
        }

        ChangeModel(request, current);
    }

    public void ChangeModel(ResourceModelArguments.Request request, ModelSelection? picked = null) =>
        ChangeModel(request, host.Settings.ResourceModels.For(request.Kind), picked);

    private void ChangeModel(ResourceModelArguments.Request request, ResourceModelSettings current, ModelSelection? picked = null)
    {
        var noun = ResourceKinds.Word(request.Kind) + " model";
        if (host.TurnActive || host.CompactionRunning)
        {
            host.Error("Finish the current turn before changing the " + noun + ".");
            return;
        }

        var selectionOnly = false;
        ResourceModelSettings next;
        switch (request.Action)
        {
            case ResourceModelArguments.Action.Switch:
                if (request.Enabled && !current.HasSelection)
                {
                    host.Error("Set the " + noun + " before turning it on.");
                    return;
                }

                next = request.Enabled ? current.EnabledCopy() : current.DisabledCopy();
                break;
            case ResourceModelArguments.Action.Model:
                var selection = request.Value ?? string.Empty;
                selectionOnly = picked is not null || SideModelSelectionFlag.Take(ref selection);
                if (picked is null && !SideModelPicker.TryResolve(host.Settings, current.Provider, selection,
                        "/describe " + ResourceKinds.Word(request.Kind) + " model", out picked, out var error))
                {
                    host.Error(error);
                    return;
                }

                if (!TrySelectModel(request.Kind, current, picked, !selectionOnly || current.Enabled, out next))
                {
                    return;
                }

                break;
            case ResourceModelArguments.Action.Thinking:
                if (!TryCatalogModel(current, noun, out var thinkingModel)
                    || !host.TrySelectThinking(thinkingModel, current.ThinkingEffort, request.Value, noun, out var gear))
                {
                    return;
                }

                next = current.WithThinkingEffort(gear);
                break;
            default:
                if (!TryCatalogModel(current, noun, out var slotModel)
                    || !host.TrySelectSlot(
                        request.Slot,
                        slotModel,
                        current.ServiceTier,
                        current.Speed,
                        current.ContextWindow,
                        noun,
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

        var saved = host.Persisted.ResourceModels.For(request.Kind);
        var sameModel = string.Equals(saved.Provider, next.Provider, StringComparison.Ordinal)
            && string.Equals(saved.Model, next.Model, StringComparison.Ordinal);
        var persisted = host.Persisted;
        HarnessSettings updated;
        try
        {
            updated = host.Settings.WithResourceModel(request.Kind, next);
            if (request.Action is ResourceModelArguments.Action.Switch or ResourceModelArguments.Action.Model)
            {
                // A launch gear or slot stays process-only. Saved slots belong to the saved model.
                var persistedNext = sameModel ? next.WithTuningFrom(saved) : next.WithThinkingEffort(saved.ThinkingEffort);
                if (selectionOnly)
                {
                    persistedNext = saved.Enabled ? persistedNext.EnabledCopy() : persistedNext.DisabledCopy();
                }

                persisted = host.Persisted.WithResourceModel(request.Kind, persistedNext);
            }
            else if (sameModel)
            {
                // A launch selection of another model keeps this tuning process-only.
                persisted = host.Persisted.WithResourceModel(request.Kind, saved.WithTuningFrom(next));
            }
        }
        catch (InvalidOperationException exception)
        {
            host.Error(exception.Message);
            return;
        }

        host.Settings = updated;
        if (!ReferenceEquals(persisted, host.Persisted))
        {
            host.UpdatePersisted(current => current.WithResourceModel(
                request.Kind,
                persisted.ResourceModels.For(request.Kind)));
        }

        // The describer and its client were built for the previous model.
        host.ReleaseDescriptionClient(request.Kind);
        host.RebuildExecutors();

        host.RefreshSlashCommands();
        host.RefreshChrome();
        host.Note(next.Describe(request.Kind));
    }

    private bool TrySelectModel(
        ResourceKind kind,
        ResourceModelSettings current,
        ModelSelection selection,
        bool enabled,
        out ResourceModelSettings next)
    {
        next = current;
        var model = host.Settings.Catalog.GetModel(selection.Provider, selection.Model);
        if (!ResourceKinds.Accepts(model, kind))
        {
            host.Error($"{ResourceKinds.Title(kind)} model '{selection.Model}' does not accept {ResourceKinds.Word(kind)} input. "
                + $"Set {ResourceKinds.InputFlag(kind)} on that model in providers.json.");
            return false;
        }

        // A stored gear stays; a tier, speed, or context budget belongs to the stored model only.
        var sameModel = string.Equals(current.Provider, selection.Provider.Value, StringComparison.Ordinal)
            && string.Equals(current.Model, selection.Model, StringComparison.Ordinal);
        next = new ResourceModelSettings(
            enabled,
            selection.Provider.Value,
            selection.Model,
            current.ThinkingEffort,
            sameModel ? current.ServiceTier : null,
            sameModel ? current.Speed : null,
            sameModel ? current.ContextWindow : null);
        return true;
    }

    private bool TryCatalogModel(ResourceModelSettings resource, string noun, out ModelSettings model)
    {
        model = null!;
        if (!resource.HasSelection)
        {
            host.Error("Set the " + noun + " before changing it.");
            return false;
        }

        try
        {
            model = host.Settings.Catalog.GetModel(new ProviderName(resource.Provider!), resource.Model!);
            return true;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            host.Error(exception.Message);
            return false;
        }
    }
}
