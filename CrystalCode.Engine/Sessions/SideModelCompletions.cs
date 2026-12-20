using Crystal;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Slash argument completions for the compaction, topic, and resource
/// description models.
/// </summary>
internal static class SideModelCompletions
{
    public static IReadOnlyList<SlashCompletion> CompactionModel(HarnessSettings settings)
    {
        var options = new List<SlashCompletion>
        {
            new("on", "Turn the compaction model on", ["on"]),
            new("session", "Use the session model", ["session", "off"])
        };
        options.AddRange(Models(settings, settings.CompactionModel.Provider));
        return options;
    }

    private static IReadOnlyList<SlashCompletion> Models(HarnessSettings settings, string? providerName)
    {
        var provider = settings.Provider;
        if (providerName is string stored)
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

        return ModelCompletions.For(settings.Catalog, provider);
    }

    public static IReadOnlyList<SlashCompletion> Pursue(HarnessSettings settings, IReadOnlyList<SlashCompletion> arguments)
    {
        var checker = settings.PursueModel;
        var summary = checker.Compaction;
        var options = arguments.Where(item => item.Name is not ("model" or "thinking" or "tier" or "speed" or "context" or "compaction")).ToList();
        options.AddRange(PursueModel(settings, checker.Provider, checker.Model, false));
        options.Add(new("compaction", "Configure checker compaction", ["compaction"],
            PursueModel(settings, summary.Provider, summary.Model, true)));
        return options;
    }

    private static IReadOnlyList<SlashCompletion> PursueModel(
        HarnessSettings settings, string? provider, string? name, bool compaction)
    {
        var inherit = compaction ? "Follow session compaction" : "Use the session model";
        var options = new List<SlashCompletion>
        {
            new("model", "Select a model", ["model"],
                [new("session", inherit, ["session"]), .. Models(settings, provider)], ArgumentsOptional: true)
        };
        if (provider is null && compaction)
        {
            return options;
        }

        ModelSettings model;
        try
        {
            model = provider is null ? settings.ActiveModel : settings.Catalog.GetModel(new ProviderName(provider), name!);
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return options;
        }

        Add("thinking", ThinkingCompletions.ForSideModel(model));
        if (provider is not null)
        {
            Add("tier", CatalogSlotCompletions.For(model.ServiceTiers));
            Add("speed", CatalogSlotCompletions.For(model.Speeds));
            Add("context", model.ContextWindows.Count > 1 ? ContextWindowSelection.Completions(model) : []);
        }

        return options;

        void Add(string key, IReadOnlyList<SlashCompletion> choices)
        {
            if (choices.Count > 0)
            {
                options.Add(new(key, "Cycle or set " + key, [key], choices, ArgumentsOptional: true));
            }
        }
    }

    public static IReadOnlyList<SlashCompletion> CompactionSlot(HarnessSettings settings, bool serviceTier)
    {
        var compaction = settings.CompactionModel;
        if (compaction.Provider is null || compaction.Model is null)
        {
            return [];
        }

        try
        {
            var model = settings.Catalog.GetModel(new ProviderName(compaction.Provider), compaction.Model);
            return CatalogSlotCompletions.For(serviceTier ? model.ServiceTiers : model.Speeds);
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return [];
        }
    }

    public static IReadOnlyList<SlashCompletion> CompactionThinking(HarnessSettings settings)
    {
        var compaction = settings.CompactionModel;
        if (compaction.Provider is null || compaction.Model is null)
        {
            return [];
        }

        try
        {
            return ThinkingCompletions.ForSideModel(
                settings.Catalog.GetModel(
                    new ProviderName(compaction.Provider),
                    compaction.Model));
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return [];
        }
    }

    public static IReadOnlyList<SlashCompletion> CompactionContext(HarnessSettings settings)
    {
        var compaction = settings.CompactionModel;
        if (compaction.Provider is null || compaction.Model is null)
        {
            return [];
        }

        try
        {
            var model = settings.Catalog.GetModel(new ProviderName(compaction.Provider), compaction.Model);
            return model.ContextWindows.Count > 1 ? ContextWindowSelection.Completions(model) : [];
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return [];
        }
    }

    /// <summary>
    /// <c>/topic</c> subcommands. <c>model</c> offers the session model and
    /// every catalog model; <c>thinking</c> follows the topic model, and
    /// <c>tier</c>, <c>speed</c>, and <c>context</c> appear only for an own
    /// model that offers a choice.
    /// </summary>
    public static IReadOnlyList<SlashCompletion> Topic(HarnessSettings settings)
    {
        var topic = settings.TopicModel;
        var models = Models(settings, topic.Provider);
        ModelSettings? model = null;
        try
        {
            model = SideModelCatalog.Topic(settings);
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            model = null;
        }

        var options = new List<SlashCompletion>
        {
            new("set", "Name the session", ["set"]),
            new("clear", "Remove the session topic", ["clear"]),
            new("regenerate", "Ask the topic model again", ["regenerate"]),
            new("on", "Turn topic naming on", ["on"]),
            new("off", "Turn topic naming off", ["off"]),
            new(
                "resume",
                "Name resumed sessions that have no topic",
                ["resume"],
                [
                    new SlashCompletion("on", "Name a resumed session without a topic", ["on"]),
                    new SlashCompletion("off", "Leave a resumed session unnamed", ["off"])
                ]),
            new(
                "model",
                "Select the topic model, or session for the session model",
                ["model"],
                [new SlashCompletion("session", "Name topics with the session model", ["session"]), .. models],
                ArgumentsOptional: true)
        };
        if (model is not null)
        {
            AddNested("thinking", "Cycle or set the topic model thinking gear", ThinkingCompletions.ForSideModel(model));
            if (!topic.UsesSessionModel)
            {
                AddNested("tier", "Cycle or set the topic model service tier", CatalogSlotCompletions.For(model.ServiceTiers));
                AddNested("speed", "Cycle or set the topic model speed", CatalogSlotCompletions.For(model.Speeds));
                AddNested(
                    "context",
                    "Cycle or set the topic model context budget",
                    model.ContextWindows.Count > 1 ? ContextWindowSelection.Completions(model) : []);
            }
        }

        return options;

        void AddNested(string name, string help, IReadOnlyList<SlashCompletion> values)
        {
            if (values.Count > 0)
            {
                options.Add(new SlashCompletion(name, help, [name], values, ArgumentsOptional: true));
            }
        }
    }

    /// <summary>
    /// <c>/describe image|audio|video|document</c> with switch, model, and that
    /// model's own thinking, tier, speed, and context completions.
    /// </summary>
    public static IReadOnlyList<SlashCompletion> Resource(HarnessSettings settings)
    {
        var options = new List<SlashCompletion>();
        foreach (var kind in ResourceKinds.All)
        {
            var resource = settings.ResourceModels.For(kind);
            var word = ResourceKinds.Word(kind);
            ModelSettings? model = null;
            if (resource.HasSelection)
            {
                try
                {
                    model = settings.Catalog.GetModel(new ProviderName(resource.Provider!), resource.Model!);
                }
                catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
                {
                    model = null;
                }
            }

            var provider = resource.Provider is string stored && ProviderName.TryParse(stored, out var parsed) && parsed is not null
                ? parsed
                : settings.Provider;
            IReadOnlyList<SlashCompletion> models;
            try
            {
                models = ModelCompletions.For(settings.Catalog, provider);
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
            {
                models = ModelCompletions.For(settings.Catalog, settings.Provider);
            }

            var nested = new List<SlashCompletion>
            {
                new("on", "Turn the " + word + " model on", ["on"]),
                new("off", "Turn the " + word + " model off", ["off"]),
                new("model", "Select the " + word + " model", ["model"], models)
            };
            if (model is not null)
            {
                AddNested(nested, "thinking", "Cycle or set the " + word + " model thinking gear", ThinkingCompletions.ForSideModel(model));
                AddNested(nested, "tier", "Cycle or set the " + word + " model service tier", CatalogSlotCompletions.For(model.ServiceTiers));
                AddNested(nested, "speed", "Cycle or set the " + word + " model speed", CatalogSlotCompletions.For(model.Speeds));
                AddNested(
                    nested,
                    "context",
                    "Cycle or set the " + word + " model context budget",
                    model.ContextWindows.Count > 1 ? ContextWindowSelection.Completions(model) : []);
            }

            var help = "Show or set the " + word + " description model";
            options.Add(new SlashCompletion(word, help, [word], nested, ArgumentsOptional: true));
        }

        return options;

        static void AddNested(List<SlashCompletion> into, string name, string help, IReadOnlyList<SlashCompletion> values)
        {
            if (values.Count > 0)
            {
                into.Add(new SlashCompletion(name, help, [name], values, ArgumentsOptional: true));
            }
        }
    }
}
