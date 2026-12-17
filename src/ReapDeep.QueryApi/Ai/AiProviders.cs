namespace ReapDeep.QueryApi.Ai;

public sealed record AiProviderInfo(string Name, string Label, string Model);

public sealed class AiProviders
{
    public sealed record Entry(string Name, AiProviderOptions Options, IChatModel Model);

    readonly Dictionary<string, Entry> _entries = [];
    readonly List<Entry> _available = [];
    readonly string _defaultName;

    public AiProviders(AiOptions options, Func<AiProviderOptions, IChatModel> modelFactory)
    {
        _defaultName = options.DefaultProvider;
        foreach (var (name, provider) in options.Providers)
        {
            var entry = new Entry(name, provider, modelFactory(provider));
            _entries[name] = entry;
            if (provider.IsAvailable) _available.Add(entry);
        }
        Available = _available;
        AvailableInfos = [.. _available.Select(e => new AiProviderInfo(e.Name, e.Options.Label, e.Options.Model))];
    }

    public string DefaultName => _defaultName;
    public IReadOnlyList<Entry> Available { get; }
    public IReadOnlyList<AiProviderInfo> AvailableInfos { get; }

    public static AiProviders CreateDefault(AiOptions options) =>
        new(options, provider => provider.NormalizedKind switch
        {
            AiKinds.Fake => new FakeChatModel(),
            AiKinds.OpenAi or AiKinds.Ollama => new OpenAiCompatibleChatModel(
                new HttpClient { Timeout = options.Timeout + TimeSpan.FromSeconds(10) }, provider),
            AiKinds.Anthropic => new AnthropicChatModel(
                new HttpClient { Timeout = options.Timeout + TimeSpan.FromSeconds(10) }, provider),
            _ => throw new InvalidOperationException($"Unknown AI provider kind: {provider.Kind}"),
        });

    public bool IsAvailable(string? name) => !string.IsNullOrWhiteSpace(name) && _available.Any(e => e.Name == name);

    public Entry? ResolveEffective(string? choice, out bool fellBack)
    {
        fellBack = false;
        if (!string.IsNullOrWhiteSpace(choice))
        {
            if (_available.FirstOrDefault(e => e.Name == choice) is { } chosen) return chosen;
            fellBack = true;
        }
        return _entries.TryGetValue(_defaultName, out var fallback) && fallback.Options.IsAvailable ? fallback : null;
    }
}
