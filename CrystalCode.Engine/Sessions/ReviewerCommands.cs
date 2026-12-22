using Crystal;
using Crystal.Chat;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// <c>/approval</c> for the approval and extended approval reviewers: model,
/// thinking, tier, speed, context, trigger, and primary review. A choice made
/// while a turn runs waits here until the turn ends.
/// </summary>
internal sealed class ReviewerCommands(IReviewerHost host)
{
    private ThinkingSelection? _approvalThinking;
    private ThinkingSelection? _extendedThinking;
    private ReviewRiskLevel? _extendedTrigger;
    private bool? _extendedPrimary;

    public ReviewerPending Pending => new(_approvalThinking, _extendedThinking, _extendedTrigger, _extendedPrimary);

    /// <summary>Returns the pending choices and clears them.</summary>
    public ReviewerPending TakePending()
    {
        var pending = Pending;
        _approvalThinking = null;
        _extendedThinking = null;
        _extendedTrigger = null;
        _extendedPrimary = null;
        return pending;
    }

    /// <summary>Applies choices taken by <see cref="TakePending"/>, in a fixed order.</summary>
    public void ApplyPending(ReviewerPending pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (pending.ApprovalThinking is not null)
        {
            ChangeThinking(extended: false, pending.ApprovalThinking.Value);
        }

        if (pending.ExtendedThinking is not null)
        {
            ChangeThinking(extended: true, pending.ExtendedThinking.Value);
        }

        if (pending.ExtendedTrigger is not null)
        {
            ChangeTrigger(pending.ExtendedTrigger);
        }

        if (pending.ExtendedPrimary is bool include)
        {
            ChangePrimary(include);
        }
    }

    /// <summary>
    /// Runs the reviewer part of an <c>/approval</c> argument. Returns false
    /// when the argument is an approval mode, which the session handles.
    /// </summary>
    public bool TryHandle(string argument)
    {
        if (ExtendedApprovalArguments.IsExtendedCommand(argument))
        {
            if (!ExtendedApprovalArguments.TryParse(argument, out var extended, out var extendedError))
            {
                host.Error(extendedError);
                return true;
            }

            ChangeExtended(extended);
            return true;
        }

        if (ApprovalModelArguments.IsModelCommand(argument))
        {
            if (!ApprovalModelArguments.TryParse(argument, out var request, out var parseError))
            {
                host.Error(parseError);
                return true;
            }

            ChangeModel(extended: false, request.Show, request.Enabled, request.Selection);
            return true;
        }

        if (ApprovalThinkingArguments.IsThinkingCommand(argument))
        {
            ChangeThinking(extended: false, ApprovalThinkingArguments.Parse(argument).Effort);
            return true;
        }

        if (ApprovalSlotArguments.TryParse(argument, out var slot))
        {
            ChangeSlot(extended: false, slot);
            return true;
        }

        return false;
    }

    private void ChangeExtended(ExtendedApprovalArguments.Request request)
    {
        switch (request.Kind)
        {
            case ExtendedApprovalArguments.Kind.Show:
                ChangeModel(extended: true, show: true, enabled: null, selection: null);
                return;
            case ExtendedApprovalArguments.Kind.Switch:
                ChangeModel(extended: true, show: false, request.Enabled, selection: null);
                return;
            case ExtendedApprovalArguments.Kind.Model:
                ChangeModel(extended: true, show: false, enabled: null, request.Value);
                return;
            case ExtendedApprovalArguments.Kind.Thinking:
                ChangeThinking(extended: true, request.Value);
                return;
            case ExtendedApprovalArguments.Kind.Slot:
                ChangeSlot(extended: true, request.Slot);
                return;
            case ExtendedApprovalArguments.Kind.Trigger:
                if (!ReviewRiskLevel.TryParse(request.Value, out var trigger))
                {
                    host.Error("Extended approval trigger is low, medium, or high.");
                    return;
                }

                ChangeTrigger(trigger);
                return;
            case ExtendedApprovalArguments.Kind.Primary:
                ChangePrimary(request.Enabled == true);
                return;
            default:
                host.Error("Unknown extended approval command.");
                return;
        }
    }

    private void ChangeTrigger(ReviewRiskLevel trigger)
    {
        var note = "Extended approval trigger  " + DisplayCase.Token(trigger.Value);
        if (host.SettingsBusy)
        {
            _extendedTrigger = trigger == host.Settings.ExtendedApproval.Trigger ? null : trigger;
            ReportPendingReviewerSetting(_extendedTrigger is not null, note);
            return;
        }

        host.SaveSettings(current => current.WithExtendedApproval(current.ExtendedApproval.WithTrigger(trigger)));
        host.RebuildExecutors();
        host.RefreshChrome();
        host.Note(note);
    }

    private void ChangePrimary(bool include)
    {
        var note = "Extended approval primary review  " + (include ? "On" : "Off");
        if (host.SettingsBusy)
        {
            _extendedPrimary = include == host.Settings.ExtendedApproval.IncludePrimaryReview ? null : include;
            ReportPendingReviewerSetting(_extendedPrimary.HasValue, note);
            return;
        }

        host.SaveSettings(current => current.WithExtendedApproval(current.ExtendedApproval.WithIncludePrimaryReview(include)));
        host.RebuildExecutors();
        host.RefreshChrome();
        host.Note(note);
    }

    private void ReportPendingReviewerSetting(bool pending, string note)
    {
        if (pending)
        {
            host.Deferred(note);
        }
        else
        {
            host.KeepActive(note);
        }
    }

    private ApprovalModelSettings Reviewer(bool extended) => ReviewerOf(host.Settings, extended);

    private static ApprovalModelSettings ReviewerOf(HarnessSettings settings, bool extended) =>
        extended ? settings.ExtendedApproval.Reviewer : settings.ApprovalModel;

    private static HarnessSettings WithReviewer(
        HarnessSettings settings,
        bool extended,
        ApprovalModelSettings reviewer) =>
        extended
            ? settings.WithExtendedApproval(settings.ExtendedApproval.WithReviewer(reviewer))
            : settings.WithApprovalModel(reviewer);

    private static string ReviewerNoun(bool extended) =>
        extended ? "extended approval model" : "approval model";

    private static string ReviewerTitle(bool extended) =>
        extended ? "Extended approval" : "Approval";

    private string DescribeReviewer(bool extended) =>
        extended ? host.Settings.ExtendedApproval.Describe() : host.Settings.ApprovalModel.Describe();

    /// <summary>
    /// Takes the saved gear, and the saved tier and speed when the saved
    /// selection names the same model. A launch gear or slot stays process-only.
    /// </summary>
    private static ApprovalModelSettings Retune(ApprovalModelSettings next, ApprovalModelSettings saved)
    {
        var sameModel = string.Equals(next.Provider, saved.Provider, StringComparison.Ordinal)
            && string.Equals(next.Model, saved.Model, StringComparison.Ordinal);
        return sameModel
            ? next.WithTuningFrom(saved)
            : next.WithThinkingEffort(saved.ThinkingEffort);
    }

    private void ChangeModel(bool extended, bool show, bool? enabled, string? selection)
    {
        if (show)
        {
            host.Note(DescribeReviewer(extended));
            return;
        }

        if (host.TurnActive)
        {
            host.Error("Finish the current turn before changing the " + ReviewerNoun(extended) + ".");
            return;
        }

        var current = Reviewer(extended);
        var saved = ReviewerOf(host.Persisted, extended);
        var selectionText = selection ?? string.Empty;
        var selectionOnly = SideModelSelectionFlag.Take(ref selectionText);
        ApprovalModelSettings next;
        if (enabled is bool on)
        {
            if (on && !current.HasSelection)
            {
                host.Error("Set an " + ReviewerNoun(extended) + " before turning it on.");
                return;
            }

            next = on ? current.EnabledCopy() : current.DisabledCopy();
        }
        else if (!TrySelectReviewerModel(extended, selectionText, !selectionOnly || current.Enabled, out next, out var selectError))
        {
            host.Error(selectError);
            return;
        }

        if (!host.TryPrepareClient(next, extended, out var client, out var prepareError))
        {
            host.Error(prepareError);
            return;
        }

        // A launch gear or slot is process-only. This command changes the
        // switch or the selection, so the saved tuning stays what config.json held.
        var persistedNext = Retune(next, saved);
        if (selectionOnly)
        {
            persistedNext = saved.Enabled ? persistedNext.EnabledCopy() : persistedNext.DisabledCopy();
        }

        HarnessSettings updated;
        HarnessSettings persisted;
        try
        {
            updated = WithReviewer(host.Settings, extended, next);
            persisted = WithReviewer(host.Persisted, extended, persistedNext);
        }
        catch (InvalidOperationException exception)
        {
            host.DiscardClient(client);
            host.Error(exception.Message);
            return;
        }

        host.Settings = updated;
        host.UpdatePersisted(current => WithReviewer(current, extended, ReviewerOf(persisted, extended)));
        host.ReplaceClient(extended, next, client);
        host.RebuildExecutors();
        host.RefreshSlashCommands();
        host.RefreshChrome();
        host.Note(DescribeReviewer(extended));
    }

    private bool TryReviewerModel(bool extended, out ModelSettings model)
    {
        model = null!;
        var reviewer = Reviewer(extended);
        try
        {
            model = host.Settings.Catalog.GetModel(
                new ProviderName(reviewer.Provider!),
                reviewer.Model!);
            return true;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            host.Error(exception.Message);
            return false;
        }
    }

    private void ChangeThinking(bool extended, string? effort)
    {
        var reviewer = Reviewer(extended);
        var noun = ReviewerNoun(extended);
        if (!reviewer.HasSelection)
        {
            host.Error("Set an " + noun + " before changing its thinking gear.");
            return;
        }

        if (!TryReviewerModel(extended, out var model))
        {
            return;
        }

        if (!model.Thinking)
        {
            host.Error("The " + noun + " does not support thinking.");
            return;
        }

        ref var pending = ref (extended ? ref _extendedThinking : ref _approvalThinking);
        var selection = pending ?? reviewer.ThinkingEffort;
        if (effort is null)
        {
            selection = ThinkingSelection.Next(selection, model);
        }
        else
        {
            ThinkingSelection parsed;
            try
            {
                parsed = ThinkingSelection.Parse(effort);
            }
            catch (ArgumentException exception)
            {
                host.Error(exception.Message);
                return;
            }

            if (parsed == ThinkingSelection.Off && !model.ThinkingCanDisable)
            {
                host.Error("The " + noun + " cannot disable thinking.");
                return;
            }

            if (parsed.Value != "session"
                && parsed != ThinkingSelection.Default
                && parsed != ThinkingSelection.Off
                && !model.AllowsEffort(parsed.Value))
            {
                host.Error(
                    $"Thinking effort '{parsed.Value}' is not available for the {noun}.");
                return;
            }

            selection = parsed;
        }

        var note = ReviewerTitle(extended) + " thinking  " + ThinkingLabel.For(selection);
        if (host.SettingsBusy)
        {
            pending = selection == reviewer.ThinkingEffort ? null : selection;
            ReportPendingReviewerSetting(pending is not null, note);
            return;
        }

        host.SaveSettings(current => WithReviewer(
            current,
            extended,
            ReviewerOf(current, extended).WithThinkingEffort(selection)));
        host.RebuildExecutors();
        host.RefreshSlashCommands();
        host.RefreshChrome();
        host.Note(note);
    }

    private void ChangeSlot(bool extended, ApprovalSlotArguments.Request request)
    {
        var reviewer = Reviewer(extended);
        var noun = ReviewerNoun(extended);
        var label = SlotSelection.Label(request.Slot);
        if (!reviewer.HasSelection)
        {
            host.Error("Set an " + noun + " before changing its " + label.ToLowerInvariant() + ".");
            return;
        }

        if (host.TurnActive || host.CompactionRunning)
        {
            host.Error("Finish the current turn before switching the " + noun + " " + label.ToLowerInvariant() + ".");
            return;
        }

        if (!TryReviewerModel(extended, out var model))
        {
            return;
        }

        if (!SlotSelection.TryResolve(
                request,
                model,
                reviewer.ServiceTier,
                reviewer.Speed,
                reviewer.ContextWindow,
                noun,
                out var selected,
                out var slotError))
        {
            host.Error(slotError);
            return;
        }

        ApprovalModelSettings Apply(ApprovalModelSettings value) => SlotSelection.Apply(
            request.Slot, selected, value.WithServiceTier, value.WithSpeed, value.WithContextWindow);

        host.Settings = WithReviewer(host.Settings, extended, Apply(reviewer));
        // A launch selection of another model keeps this slot process-only.
        var saved = ReviewerOf(host.Persisted, extended);
        if (string.Equals(saved.Provider, reviewer.Provider, StringComparison.Ordinal)
            && string.Equals(saved.Model, reviewer.Model, StringComparison.Ordinal))
        {
            host.UpdatePersisted(current =>
            {
                var currentSaved = ReviewerOf(current, extended);
                var sameSavedModel = string.Equals(currentSaved.Provider, reviewer.Provider, StringComparison.Ordinal)
                    && string.Equals(currentSaved.Model, reviewer.Model, StringComparison.Ordinal);
                return sameSavedModel
                    ? WithReviewer(current, extended, Apply(currentSaved))
                    : current;
            });
        }

        host.RebuildExecutors();
        host.RefreshSlashCommands();
        host.RefreshChrome();
        host.Note(ReviewerTitle(extended) + " " + SlotSelection.Note(request.Slot, selected));
    }

    private bool TrySelectReviewerModel(
        bool extended,
        string selectionText,
        bool enabled,
        out ApprovalModelSettings settings,
        out string error)
    {
        settings = ApprovalModelSettings.Off;
        var current = Reviewer(extended);
        if (!SideModelPicker.TryResolve(
                host.Settings,
                current.Provider,
                selectionText,
                extended ? "/approval extended" : "/approval model",
                out var selection,
                out error))
        {
            return false;
        }

        var sameModel = string.Equals(current.Provider, selection.Provider.Value, StringComparison.Ordinal)
            && string.Equals(current.Model, selection.Model, StringComparison.Ordinal);
        settings = new ApprovalModelSettings(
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
