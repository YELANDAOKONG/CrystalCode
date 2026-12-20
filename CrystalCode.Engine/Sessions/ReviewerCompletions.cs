using Crystal;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Slash argument completions for the approval and extended approval reviewers.
/// </summary>
internal static class ReviewerCompletions
{
    public static IReadOnlyList<SlashCompletion> Model(
        HarnessSettings settings,
        ApprovalModelSettings reviewer,
        bool extended)
    {
        var noun = extended ? "extended approval" : "the approval model";
        var options = new List<SlashCompletion>
        {
            new("on", "Turn " + noun + " on", ["on"]),
            new("off", "Turn " + noun + " off", ["off"])
        };
        var provider = settings.Provider;
        if (reviewer.Provider is string stored)
        {
            try
            {
                var parsed = ProviderName.Parse(stored);
                _ = settings.Catalog.Get(parsed);
                provider = parsed;
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
            {
                provider = settings.Provider;
            }
        }

        options.AddRange(ModelCompletions.For(settings.Catalog, provider));
        return options;
    }

    public static IReadOnlyList<SlashCompletion> Thinking(HarnessSettings settings, ApprovalModelSettings reviewer)
    {
        if (CatalogModel(settings, reviewer) is not { } model)
        {
            return [];
        }

        return ThinkingCompletions.ForSideModel(model);
    }

    public static IReadOnlyList<SlashCompletion> Slot(
        HarnessSettings settings,
        ApprovalModelSettings reviewer,
        bool serviceTier)
    {
        if (CatalogModel(settings, reviewer) is not { } model)
        {
            return [];
        }

        return CatalogSlotCompletions.For(serviceTier ? model.ServiceTiers : model.Speeds);
    }

    public static IReadOnlyList<SlashCompletion> Context(HarnessSettings settings, ApprovalModelSettings reviewer) =>
        CatalogModel(settings, reviewer) is { ContextWindows.Count: > 1 } model
            ? ContextWindowSelection.Completions(model)
            : [];

    public static IReadOnlyList<SlashCompletion> Extended(HarnessSettings settings)
    {
        var reviewer = settings.ExtendedApproval.Reviewer;
        var options = new List<SlashCompletion>(Model(settings, reviewer, extended: true));
        options.Add(Nested("thinking", "Cycle or set the extended reviewer thinking gear",
            Thinking(settings, reviewer)));
        options.Add(Nested("tier", "Cycle or set the extended reviewer service tier",
            Slot(settings, reviewer, serviceTier: true)));
        options.Add(Nested("speed", "Cycle or set the extended reviewer speed",
            Slot(settings, reviewer, serviceTier: false)));
        options.Add(Nested("context", "Cycle or set the extended reviewer context budget",
            Context(settings, reviewer)));
        options.Add(Nested("trigger", "Lowest primary risk level that runs the extended check",
        [
            new("low", "Every review allow", ["low"]),
            new("medium", "Primary risk medium or high", ["medium"]),
            new("high", "Primary risk high only", ["high"])
        ]));
        options.Add(Nested("primary", "Show the primary verdict to the extended reviewer",
        [
            new("on", "Include the primary verdict", ["on"]),
            new("off", "Judge the action on its own", ["off"])
        ]));
        return options;

        static SlashCompletion Nested(string name, string help, IReadOnlyList<SlashCompletion> arguments) =>
            arguments.Count > 0
                ? new SlashCompletion(name, help, [name], arguments, ArgumentsOptional: name is "thinking" or "tier" or "speed" or "context")
                : new SlashCompletion(name, help, [name]);
    }

    private static ModelSettings? CatalogModel(HarnessSettings settings, ApprovalModelSettings reviewer)
    {
        if (reviewer.Provider is null || reviewer.Model is null)
        {
            return null;
        }

        try
        {
            return settings.Catalog.GetModel(new ProviderName(reviewer.Provider), reviewer.Model);
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return null;
        }
    }
}
