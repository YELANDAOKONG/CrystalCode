using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Sessions.Children;

internal sealed class ChildModels(CredentialStore credentials, SessionEvents events)
{
    private readonly object _gate = new();
    private readonly HashSet<string> _agentNotes = new(StringComparer.Ordinal);

    private void AgentNote(string text)
    {
        lock (_gate)
        {
            if (!_agentNotes.Add(text))
            {
                return;
            }
        }

        events.Publish(new NoteWritten(text));
    }

    public IEnumerable<AgentDefinition> Available(AgentCatalog catalog, HarnessSettings settings,
        ThinkingSelection thinking, IReadOnlySet<string>? planNames)
    {
        foreach (var note in catalog.Notes)
        {
            AgentNote(note);
        }

        foreach (var definition in catalog.Definitions)
        {
            if (planNames is not null && (definition.Name == "work" || definition.ManifestPath is not null && definition.Tools?.Any(name =>
                !planNames.Contains(name)) == true))
            {
                continue;
            }
            HarnessSettings selected;
            try
            {
                selected = ResolveForNewChild(definition.Model, settings, thinking);
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                AgentNote($"Agent '{definition.Name}' unavailable: {exception.Message}");
                continue;
            }
            if (!credentials.TryResolve(selected.ActiveProvider, out _, out var error))
            {
                AgentNote($"Agent '{definition.Name}' unavailable: {error}");
                continue;
            }
            yield return definition;
        }
    }

    public HarnessSettings ResolveForNewChild(AgentModelSettings model, HarnessSettings settings, ThinkingSelection parentThinking)
    {
        if (model.Provider is null && model.Model is null && settings.Agents.DefaultModelEnabled)
        {
            var defaultModel = settings.Agents.DefaultModel;
            if (defaultModel is null || string.IsNullOrWhiteSpace(defaultModel.Provider) || string.IsNullOrWhiteSpace(defaultModel.Model))
            {
                throw new InvalidOperationException("Set a default Agent provider and model before turning it on.");
            }

            return Resolve(defaultModel, settings, parentThinking);
        }

        return Resolve(model, settings, parentThinking);
    }

    public HarnessSettings Resolve(AgentModelSettings model, HarnessSettings settings, ThinkingSelection parentThinking)
    {
        if (model.Provider is null && model.Model is null)
        {
            if (model.Thinking is not null || model.Context is not null || model.Tier is not null || model.Speed is not null)
            {
                AgentNote("Agent model options ignored while inheriting the parent model.");
            }
            return settings.WithThinkingEffort(parentThinking);
        }
        if (string.IsNullOrWhiteSpace(model.Provider) || string.IsNullOrWhiteSpace(model.Model))
        {
            throw new ArgumentException("Agent provider and model must be specified together.", nameof(model));
        }
        // An Agent with its own model is configured on its own: unset tier and
        // speed are not sent, and unset context is the model's first budget,
        // whatever the session chose for the same model.
        var provider = new ProviderName(model.Provider);
        var selected = settings.WithSelection(provider, model.Model)
            .WithThinkingEffort(ThinkingSelection.Default)
            .WithTier(provider, model.Model, null)
            .WithSpeed(provider, model.Model, null);
        selected = selected.WithContextWindow(provider, model.Model, selected.ActiveModel.ContextWindows[0]);
        if (model.Thinking is string thinking)
        {
            try
            {
                var gear = ThinkingSelection.Parse(thinking);
                if (gear == ThinkingSelection.Default || gear == ThinkingSelection.Off && selected.ActiveModel.ThinkingCanDisable
                    || selected.ActiveModel.Thinking && selected.ActiveModel.AllowsEffort(gear.Value))
                {
                    selected = selected.WithThinkingEffort(gear);
                }
                else
                {
                    AgentNote($"Agent thinking '{thinking}' is unavailable; using the model default.");
                }
            }
            catch (ArgumentException)
            {
                AgentNote("Invalid Agent thinking gear ignored; using the model default.");
            }
        }
        if (model.Context is int context)
        {
            if (selected.ActiveModel.ContextWindows.Contains(context))
            {
                selected = selected.WithContextWindow(selected.Provider, selected.Model, context);
            }
            else
            {
                AgentNote("Unavailable Agent context window ignored.");
            }
        }
        if (model.Tier is string tier)
        {
            if (selected.ActiveModel.ServiceTiers.Contains(tier))
            {
                selected = selected.WithTier(selected.Provider, selected.Model, tier);
            }
            else
            {
                AgentNote("Unavailable Agent service tier ignored.");
            }
        }
        if (model.Speed is string speed)
        {
            if (selected.ActiveModel.Speeds.Contains(speed))
            {
                selected = selected.WithSpeed(selected.Provider, selected.Model, speed);
            }
            else
            {
                AgentNote("Unavailable Agent speed ignored.");
            }
        }
        return selected;
    }

    public static AgentModelSettings Snapshot(HarnessSettings model) => new()
    {
        Provider = model.Provider.Value, Model = model.Model, Thinking = model.ThinkingEffort.Value,
        Context = model.ContextWindow, Tier = model.ServiceTier, Speed = model.Speed
    };
}
