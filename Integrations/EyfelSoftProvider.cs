namespace ERSoftSMSBox.Integrations;

/// <summary>
/// Eyfelsoft Ev Dünyası SMS servisini paylaşılan SmsProvider sözleşmesine bağlar.
/// Uygulamanın tek SMS servisidir: kayıt yoksa aktif ve sabit adresle çalışır.
/// </summary>
public sealed class EyfelSoftProvider : SmsProvider
{
    private readonly IntegrationSettingsStore<EyfelSoftSettings> store;

    public EyfelSoftProvider() : this(null) { }

    internal EyfelSoftProvider(string? storageDirectory)
        => store = new("eyfelsoft.dat", () => EyfelSoftSettings.BuiltIn, storageDirectory);

    public override string Key => "EyfelSoft";
    public override string ApiUrl => EyfelSoftSettings.ApiUrl;

    public override Task<string> SendAsync(HttpClient httpClient, SmsProviderDraft draft, string phone,
        string message, CancellationToken cancellationToken, bool campaign = false)
        => campaign ? throw new InvalidOperationException("Kampanya gönderimi için Netgsm servisini kullanın.")
            : new EyfelSoftClient(httpClient).SendAsync(new EyfelSoftSettings(draft.IsActive), phone, message, cancellationToken);

    public override string ReadMessageId(string response) => EyfelSoftClient.ReadMessageId(response);

    public override async Task<SmsProviderDraft> LoadAsync(CancellationToken cancellationToken)
        => new((await LoadSettingsAsync(cancellationToken).ConfigureAwait(false)).IsActive, EyfelSoftSettings.ApiUrl);

    public override Task SaveAsync(SmsProviderDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveSettingsAsync(new EyfelSoftSettings(draft.IsActive), cancellationToken);
    }

    /// <summary>
    /// Reads the settings; a file written by an older version is rewritten once without its old addresses and credentials.
    /// </summary>
    public async Task<EyfelSoftSettings> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        EyfelSoftSettings saved = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        EyfelSoftSettings migrated = saved.Migrate();
        if (migrated != saved)
            await store.SaveAsync(migrated, cancellationToken).ConfigureAwait(false);
        return migrated;
    }

    public Task SaveSettingsAsync(EyfelSoftSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return store.SaveAsync(settings with { SchemaVersion = EyfelSoftSettings.CurrentSchemaVersion }, cancellationToken);
    }

    public override Task<SmsProviderAccount> GetAccountAsync(HttpClient httpClient, SmsProviderDraft draft,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return new EyfelSoftClient(httpClient).CheckAsync(new EyfelSoftSettings(draft.IsActive), cancellationToken);
    }
}
