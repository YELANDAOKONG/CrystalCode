using Crystal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// <c>/compact</c> settings: the compaction model, its thinking, tier, speed,
/// and context, the summary display, and microcompaction.
/// </summary>
internal sealed class CompactionCommands(ICompactionHost host)
{
    /// <summary>Runs a <c>/compact</c> argument that changes a setting.</summary>
    public void Handle(string argument)
    {
        if (CompactionModelArguments.IsModelCommand(argument))
        {
            if (!CompactionModelArguments.TryParse(argument, out var request, out var parseError))
            {
                host.Error(parseError);
                return;
            }

            ChangeModel(request);
            return;
        }

        if (CompactionThinkingArguments.IsThinkingCommand(argument))
        {
            ChangeThinking(CompactionThinkingArguments.Parse(argument));
            return;
        }

        if (ApprovalSlotArguments.TryParse(argument, out var slot))
        {
            ChangeSlot(slot);
            return;
        }

        if (CompactionSummaryArguments.IsSummaryCommand(argument)
            || CompactionSummaryArguments.IsAutomaticCommand(argument))
        {
            ChangeSummary(argument);
            return;
        }

        if (CompactionMicroArguments.IsMicroCommand(argument))
        {
            if (!CompactionMicroArguments.TryParse(argument, out var enabled, out var parseError))
            {
                host.Error(parseError);
                return;
            }

            ChangeMicro(enabled);
            return;
        }

        host.Error("Compact accepts no argument, or full, model, thinking, tier, speed, context, summary, auto, and micro.");
    }

    public void ChangeSummary(string argument)
    {
        var automatic = CompactionSummaryArguments.IsAutomaticCommand(argument);
        if (!CompactionSummaryArguments.TryParse(argument, automatic, out var request, out var error))
        {
            host.Error(error);
            return;
        }

        var enabled = request.Enabled ?? !(request.Automatic
            ? host.Settings.ShowAutomaticCompactionSummary
            : host.Settings.ShowCompactionSummary);
        host.SaveSettings(current => request.Automatic
            ? current.WithShowAutomaticCompactionSummary(enabled)
            : current.WithShowCompactionSummary(enabled));
        host.Note(request.Automatic
            ? "Automatic compaction summary  " + (enabled ? "On" : "Off")
            : "Compaction summary  " + (enabled ? "On" : "Off"));
    }

    private void ChangeMicro(bool? enabled)
    {
        if (host.TurnActive || host.CompactionRunning)
        {
            host.Error("Finish the current turn before changing microcompaction.");
            return;
        }

        var next = enabled ?? !host.Settings.MicroCompaction.Enabled;
        host.SaveSettings(current => current.WithMicroCompaction(current.MicroCompaction.WithEnabled(next)));
        host.PublishOptions();
        host.Note("Microcompaction  " + (next ? "On" : "Off"));
    }

    private void ChangeModel(CompactionModelArguments.Request request)
    {
        if (request.Show)
        {
            host.Note(host.Settings.CompactionModel.Describe());
            return;
        }

        if (host.TurnActive || host.CompactionRunning)
        {
            host.Error("Finish the current turn before changing the compaction model.");
            return;
        }

        var current = host.Settings.CompactionModel;
        var selection = request.Selection ?? string.Empty;
        var selectionOnly = SideModelSelectionFlag.Take(ref selection);
        CompactionModelSettings next;
        if (request.Enabled is bool enabled)
        {
            if (enabled && !current.HasSelection)
            {
                host.Error("Set a compaction model before turning it on.");
                return;
            }

            next = enabled ? current.EnabledCopy() : current.DisabledCopy();
        }
        else if (!TrySelectModel(selection, !selectionOnly || current.Enabled, out next, out var selectError))
        {
            host.Error(selectError);
            return;
        }

        if (!host.TryPrepareCompactionClient(next, out var client, out var prepareError))
        {
            host.Error(prepareError);
            return;
        }

        // A launch gear or slot is process-only. This command changes the
        // switch or the selection, so the saved gear stays whatever
        // config.json held, and so do the saved slots while the model is the same.
        var saved = host.Persisted.CompactionModel;
        var sameModel = string.Equals(next.Provider, saved.Provider, StringComparison.Ordinal)
            && string.Equals(next.Model, saved.Model, StringComparison.Ordinal);
        var persistedNext = sameModel
            ? next.WithTuningFrom(saved)
            : next.WithThinkingEffort(saved.ThinkingEffort);
        if (selectionOnly)
        {
            persistedNext = saved.Enabled ? persistedNext.EnabledCopy() : persistedNext.DisabledCopy();
        }

        HarnessSettings updated;
        try
        {
            updated = host.Settings.WithCompactionModel(next);
        }
        catch (InvalidOperationException exception)
        {
            host.DiscardClient(client);
            host.Error(exception.Message);
            return;
        }

        host.Settings = updated;
        host.UpdatePersisted(current => current.WithCompactionModel(persistedNext));
        host.ReplaceCompactionClient(next, client);
        host.RefreshSlashCommands();
        host.RefreshChrome();
        host.Note(next.Describe());
    }

    private void ChangeThinking(CompactionThinkingArguments.Request request)
    {
        if (host.TurnActive || host.CompactionRunning)
        {
            host.Error("Finish the current turn before changing the compaction model.");
            return;
        }

        var compaction = host.Settings.CompactionModel;
        if (!compaction.HasSelection)
        {
            host.Error("Set a compaction model before changing its thinking gear.");
            return;
        }

        if (!TryCatalogModel(compaction, out var model)
            || !host.TrySelectThinking(model, compaction.ThinkingEffort, request.Effort, "compaction model", out var selection))
        {
            return;
        }

        host.SaveSettings(current => current.WithCompactionModel(
            current.CompactionModel.WithThinkingEffort(selection)));
        host.RefreshCompactor();
        host.RefreshSlashCommands();
        host.RefreshChrome();
        host.Note("Compaction thinking  " + ThinkingLabel.For(selection));
    }

    private void ChangeSlot(ApprovalSlotArguments.Request request)
    {
        var label = SlotSelection.Label(request.Slot);
        if (host.TurnActive || host.CompactionRunning)
        {
            host.Error("Finish the current turn before changing the compaction model " + label.ToLowerInvariant() + ".");
            return;
        }

        var compaction = host.Settings.CompactionModel;
        if (!compaction.HasSelection)
        {
            host.Error("Set a compaction model before changing its " + label.ToLowerInvariant() + ".");
            return;
        }

        if (!TryCatalogModel(compaction, out var model)
            || !host.TrySelectSlot(
                request,
                model,
                compaction.ServiceTier,
                compaction.Speed,
                compaction.ContextWindow,
                "compaction model",
                out var selected))
        {
            return;
        }

        CompactionModelSettings Apply(CompactionModelSettings value) => SlotSelection.Apply(
            request.Slot, selected, value.WithServiceTier, value.WithSpeed, value.WithContextWindow);

        host.Settings = host.Settings.WithCompactionModel(Apply(compaction));
        // A launch selection of another model keeps this slot process-only.
        var saved = host.Persisted.CompactionModel;
        if (string.Equals(saved.Provider, compaction.Provider, StringComparison.Ordinal)
            && string.Equals(saved.Model, compaction.Model, StringComparison.Ordinal))
        {
            host.UpdatePersisted(current =>
            {
                var currentSaved = current.CompactionModel;
                var sameSavedModel = string.Equals(currentSaved.Provider, compaction.Provider, StringComparison.Ordinal)
                    && string.Equals(currentSaved.Model, compaction.Model, StringComparison.Ordinal);
                return sameSavedModel
                    ? current.WithCompactionModel(Apply(currentSaved))
                    : current;
            });
        }

        if (compaction.Enabled)
        {
            host.EnsureCompactionClient();
        }

        host.RefreshSlashCommands();
        host.RefreshChrome();
        host.Note("Compaction " + SlotSelection.Note(request.Slot, selected));
    }

    private bool TryCatalogModel(CompactionModelSettings compaction, out ModelSettings model)
    {
        model = null!;
        try
        {
            model = host.Settings.Catalog.GetModel(
                new ProviderName(compaction.Provider!),
                compaction.Model!);
            return true;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            host.Error(exception.Message);
            return false;
        }
    }

    private bool TrySelectModel(
        string selectionText,
        bool enabled,
        out CompactionModelSettings settings,
        out string error)
    {
        settings = CompactionModelSettings.Off;
        var current = host.Settings.CompactionModel;
        if (!SideModelPicker.TryResolve(
                host.Settings, current.Provider, selectionText, "/compact model", out var selection, out error))
        {
            return false;
        }

        var sameModel = string.Equals(current.Provider, selection.Provider.Value, StringComparison.Ordinal)
            && string.Equals(current.Model, selection.Model, StringComparison.Ordinal);
        settings = new CompactionModelSettings(
            enabled,
            selection.Provider.Value,
            selection.Model,
            current.ThinkingEffort,
            sameModel ? current.ServiceTier : null,
            sameModel ? current.Speed : null,
            sameModel ? current.ContextWindow : null);
        error = string.Empty;
        return true;
    }
}
