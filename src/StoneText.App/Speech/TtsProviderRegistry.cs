namespace StoneText.App.Speech;

/// <summary>
/// The speech providers one process holds. A host assembles it once at startup and every caller
/// resolves a provider by the provider id a voice names, which is the only thing that picks a
/// provider: the registry holds no preferred provider, applies no ordering when it resolves, and
/// falls back to no default. An id the registry does not hold resolves to null, so the caller
/// reports that the voice cannot be synthesized instead of substituting another provider.
/// </summary>
public sealed class TtsProviderRegistry
{
    private readonly Dictionary<string, ITtsProvider> _byId;
    private readonly Dictionary<string, TtsProviderDescription> _descriptions;
    private readonly ITtsProvider[] _providers;

    /// <summary>
    /// Captures each provider's static description once, so a description the registry reports is
    /// the one the provider gave at startup. Two providers that report the same provider id are
    /// rejected, because a lookup by id would otherwise pick one of them arbitrarily.
    /// </summary>
    /// <exception cref="ArgumentNullException">The array or one of its elements is null.</exception>
    /// <exception cref="ArgumentException">Two providers report the same provider id.</exception>
    public TtsProviderRegistry(params ITtsProvider[] providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToArray();
        _byId = new Dictionary<string, ITtsProvider>(_providers.Length, StringComparer.Ordinal);
        _descriptions = new Dictionary<string, TtsProviderDescription>(_providers.Length, StringComparer.Ordinal);
        var descriptions = new List<TtsProviderDescription>(_providers.Length);
        foreach (ITtsProvider provider in _providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            TtsProviderDescription description = provider.Describe();
            if (!_byId.TryAdd(description.ProviderId, provider))
            {
                throw new ArgumentException(
                    $"Two speech providers report the provider id '{description.ProviderId}'; one id names one provider.",
                    nameof(providers));
            }
            _descriptions.Add(description.ProviderId, description);
            descriptions.Add(description);
        }
        Descriptions = descriptions;
        UsableConcurrency = descriptions.Count == 0
            ? null
            : descriptions.Min(description => description.UsableConcurrency);
    }

    /// <summary>The registry that holds no provider.</summary>
    public static TtsProviderRegistry Empty { get; } = new();

    /// <summary>The held providers in assembly order, which is not a preference.</summary>
    public IReadOnlyList<ITtsProvider> Providers => _providers;

    /// <summary>The held providers' descriptions, in the same assembly order.</summary>
    public IReadOnlyList<TtsProviderDescription> Descriptions { get; }

    /// <summary>
    /// The smallest usable concurrency any held provider reports, which is the width one run may
    /// use comfortably across every provider it may call. Null when the registry holds no provider,
    /// because nothing bounds the width.
    /// </summary>
    public int? UsableConcurrency { get; }

    /// <summary>The provider that reports the given provider id, or null when the registry holds none.</summary>
    public ITtsProvider? Resolve(string providerId) =>
        _byId.TryGetValue(providerId, out ITtsProvider? provider) ? provider : null;

    /// <summary>
    /// The description the provider with this id gave at startup, or null when the registry holds
    /// no such provider. It is the same captured description <see cref="Descriptions"/> reports.
    /// </summary>
    public TtsProviderDescription? Description(string providerId) =>
        _descriptions.TryGetValue(providerId, out TtsProviderDescription? description) ? description : null;
}
