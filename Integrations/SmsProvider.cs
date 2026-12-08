namespace ERSoftSMSBox.Integrations;

/// <summary>
/// Result of a connection check. The Eyfelsoft endpoint reports neither balance nor sender IDs, so
/// <see cref="CredentialsVerified"/> stays false: the check only proves the service answers.
/// </summary>
public sealed record SmsProviderAccount(decimal Balance, long Sms, IReadOnlyList<string> Senders,
    bool CredentialsVerified = true);

/// <summary>
/// Values edited on the settings screens: whether sending is on, and the fixed service address shown to the user.
/// </summary>
public sealed record SmsProviderDraft(bool IsActive = false, string Identifier = "")
{
    public override string ToString() => $"SmsProviderDraft {{ IsActive = {IsActive} }}";
}

/// <summary>
/// Describes the SMS provider: its resource texts, encrypted settings storage and read-only connection check.
/// Resource keys follow the <c>{Key}{Suffix}</c> convention, e.g. <c>EyfelSoftDescription</c>.
/// </summary>
public abstract class SmsProvider
{
    /// <summary>
    /// Gets every provider in menu order: only Eyfelsoft Ev Dünyası.
    /// </summary>
    public static IReadOnlyList<SmsProvider> All { get; } = [new EyfelSoftProvider()];

    /// <summary>
    /// Gets the provider shown when the integration screen opens.
    /// </summary>
    public static SmsProvider Default => All[0];

    /// <summary>
    /// Finds a provider by its key, e.g. <c>EyfelSoft</c>.
    /// </summary>
    public static SmsProvider Find(string key)
        => All.FirstOrDefault(provider => string.Equals(provider.Key, key, StringComparison.Ordinal))
            ?? throw new ArgumentException($"Unknown SMS provider '{key}'.", nameof(key));

    /// <summary>
    /// Gets the stable identifier used for resource keys, ribbon buttons and the settings file name.
    /// </summary>
    public abstract string Key { get; }

    /// <summary>
    /// Gets the localized display name.
    /// </summary>
    public string Name => IntegrationText.Get(Key);

    /// <summary>
    /// Builds a provider-specific resource key such as <c>EyfelSoftDescription</c>.
    /// </summary>
    public string TextKey(string suffix) => Key + suffix;

    /// <summary>
    /// Reads the saved configuration.
    /// </summary>
    public abstract Task<SmsProviderDraft> LoadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Persists the configuration encrypted for the current Windows user.
    /// </summary>
    public abstract Task SaveAsync(SmsProviderDraft draft, CancellationToken cancellationToken);

    public bool CanCheckAccount(SmsProviderDraft draft) => draft.IsActive;

    /// <summary>
    /// Checks that the service answers; never sends SMS.
    /// </summary>
    public abstract Task<SmsProviderAccount> GetAccountAsync(HttpClient httpClient, SmsProviderDraft draft,
        CancellationToken cancellationToken);

    /// <inheritdoc />
    public override string ToString() => Key;
}
