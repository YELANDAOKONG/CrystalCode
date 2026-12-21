using System.Collections.ObjectModel;

namespace CrystalCode.Engine.Configuration;

/// <summary>Groups endpoints by provider name and routes models to their protocols.</summary>
public sealed class ProviderCatalog
{
    private readonly Dictionary<string, IReadOnlyList<ProviderDefinition>> _providers;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<ProviderDefinition>> _readOnlyProviders;

    public ProviderCatalog(IEnumerable<ProviderDefinition> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = new Dictionary<string, IReadOnlyList<ProviderDefinition>>(StringComparer.Ordinal);
        _readOnlyProviders = new ReadOnlyDictionary<string, IReadOnlyList<ProviderDefinition>>(
            _providers);
        foreach (var provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            Add(provider, overlay: false, mergeProtocol: false);
        }
    }

    public IReadOnlyDictionary<string, IReadOnlyList<ProviderDefinition>> Providers =>
        _readOnlyProviders;

    public ProviderCatalog Overlay(IEnumerable<ProviderDefinition> replacements)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        var merged = new ProviderCatalog(_providers.Values.SelectMany(static variants => variants));
        var endpoints = replacements.ToArray();
        var replacementModels = new HashSet<(string Name, string Model)>();
        foreach (var replacement in endpoints)
        {
            ArgumentNullException.ThrowIfNull(replacement);
            foreach (var model in replacement.Models.Keys)
            {
                if (!replacementModels.Add((replacement.Name.Value, model)))
                {
                    throw new InvalidOperationException(
                        $"Model '{model}' is configured more than once for provider "
                        + $"'{replacement.Name.Value}'. Use a unique model id for each endpoint.");
                }
            }
        }

        var byProtocol = endpoints.ToLookup(static endpoint => (endpoint.Name, endpoint.Protocol));
        foreach (var replacement in endpoints)
        {
            var mergeProtocol = byProtocol[(replacement.Name, replacement.Protocol)].Count() == 1;
            merged.Add(replacement, overlay: true, mergeProtocol: mergeProtocol);
        }

        return merged;
    }

    public IReadOnlyList<ProviderDefinition> Get(ProviderName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_providers.TryGetValue(name.Value, out var variants))
        {
            return variants;
        }

        throw new KeyNotFoundException(
            $"Provider '{name.Value}' is not configured. "
            + "Add it to providers.json or a file under providers/ in the Crystal home.");
    }

    public IReadOnlyList<string> GetModelNames(ProviderName name) =>
        Get(name).SelectMany(static variant => variant.Models.Keys).ToArray();

    public ProviderDefinition GetModelProvider(ProviderName name, string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        foreach (var variant in Get(name))
        {
            if (variant.TryGetModel(model, out _))
            {
                return variant;
            }
        }

        throw new KeyNotFoundException(
            $"Model '{model}' is not configured for provider '{name.Value}'. "
            + "Add it under that provider's models, including contextWindow.");
    }

    public ModelSettings GetModel(ProviderName name, string model) =>
        GetModelProvider(name, model).Models[model];

    private void Add(ProviderDefinition provider, bool overlay, bool mergeProtocol)
    {
        var name = provider.Name.Value;
        if (!_providers.TryGetValue(name, out var existing))
        {
            _providers[name] = new List<ProviderDefinition> { provider }.AsReadOnly();
            return;
        }

        var variants = existing.ToList();
        var matching = mergeProtocol
            ? variants.Where(variant => variant.Protocol == provider.Protocol).Take(2).ToArray()
            : [];
        var mergeTarget = matching.Length == 1 ? matching[0] : null;
        if (overlay)
        {
            // The operator's list is usually newer than the built-in one, so a
            // model they list replaces the built-in model of the same id, even
            // under another protocol.
            variants = DropShadowedModels(variants, provider, mergeTarget);
        }

        if (mergeTarget is not null)
        {
            variants[variants.IndexOf(mergeTarget)] = Merge(mergeTarget, provider);
        }
        else
        {
            variants.Add(provider);
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variant in variants)
        {
            foreach (var model in variant.Models.Keys)
            {
                if (!names.Add(model))
                {
                    throw new InvalidOperationException(
                        $"Model '{model}' is configured more than once for provider '{name}'. "
                        + "Use a unique model id for each endpoint.");
                }
            }
        }

        _providers[name] = variants.AsReadOnly();
    }

    private static List<ProviderDefinition> DropShadowedModels(
        List<ProviderDefinition> variants,
        ProviderDefinition replacement,
        ProviderDefinition? mergeTarget)
    {
        var kept = new List<ProviderDefinition>(variants.Count);
        foreach (var variant in variants)
        {
            // The merge target replaces overlapping models in Merge instead.
            if (ReferenceEquals(variant, mergeTarget)
                || !variant.Models.Keys.Any(replacement.Models.ContainsKey))
            {
                kept.Add(variant);
                continue;
            }

            var remaining = variant.Models
                .Where(pair => !replacement.Models.ContainsKey(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            if (remaining.Count > 0)
            {
                kept.Add(variant.WithModels(remaining));
            }
        }

        return kept;
    }

    private static ProviderDefinition Merge(
        ProviderDefinition existing,
        ProviderDefinition replacement)
    {
        var models = new Dictionary<string, ModelSettings>(existing.Models, StringComparer.Ordinal);
        foreach (var (model, settings) in replacement.Models)
        {
            models[model] = settings;
        }

        return new ProviderDefinition(
            replacement.Name,
            replacement.Protocol,
            replacement.BaseUri,
            models,
            replacement.Organization ?? existing.Organization,
            replacement.Project ?? existing.Project,
            replacement.ReplayReasoningContent,
            replacement.TokenLimit,
            replacement.ApiKeyEnvironment ?? existing.ApiKeyEnvironment,
            replacement.ApiKey ?? existing.ApiKey,
            replacement.RequiresApiKey,
            replacement.ThinkingDisplay ?? existing.ThinkingDisplay,
            replacement.ResourceTrim ?? existing.ResourceTrim,
            replacement.RequireAssistantContent,
            HeaderSettings.Merge(existing.HttpHeaders, replacement.HttpHeaders),
            replacement.Type,
            replacement.Integration,
            BodySettings.Merge(existing.Body, replacement.Body),
            replacement.FilesApi,
            replacement.NativeTools ?? existing.NativeTools,
            replacement.TokenCounting,
            replacement.FileReuse,
            replacement.FileExpiryHours,
            replacement.FileUploadStrategy,
            replacement.FileUploadThreshold);
    }
}
