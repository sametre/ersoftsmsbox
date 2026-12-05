namespace ERSoftSMSBox.Integrations;

/// <summary>
/// Eyfelsoft SMS PHP API'sini paylaşılan SmsProvider sözleşmesine bağlar.
/// Eyfelsoft uygulamanın yerleşik SMS servisidir: kayıt yoksa aktif ve yerleşik adresle çalışır.
/// </summary>
public sealed class EyfelSoftProvider : SmsProvider
{
    private readonly IntegrationSettingsStore<EyfelSoftSettings> store;

    public EyfelSoftProvider() : this(null) { }

    internal EyfelSoftProvider(string? storageDirectory)
        => store = new("eyfelsoft.dat", () => EyfelSoftSettings.BuiltIn, storageDirectory);

    public override string Key => "EyfelSoft";

    public override async Task<SmsProviderDraft> LoadAsync(CancellationToken cancellationToken)
    {
        EyfelSoftSettings settings = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        return new SmsProviderDraft(settings.IsActive, settings.EffectiveApiUrl, settings.Password, settings.Sender,
            settings.Username, settings.Vendor);
    }

    public override Task SaveAsync(SmsProviderDraft draft, CancellationToken cancellationToken)
    {
        ValidateDraft(draft);
        return store.SaveAsync(ToSettings(draft), cancellationToken);
    }

    public override void ValidateDraft(SmsProviderDraft draft)
    {
        if (draft.IsActive) ToSettings(draft).Validate();
    }

    public async Task<EyfelSoftSettings> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        EyfelSoftSettings saved = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        EyfelSoftSettings migrated = saved.Migrate() with { ApiUrl = EyfelSoftSettings.NormalizeServiceUrl(saved.EffectiveApiUrl) };
        if (migrated != saved)
            await store.SaveAsync(migrated, cancellationToken).ConfigureAwait(false);
        return migrated;
    }

    public Task SaveSettingsAsync(EyfelSoftSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        EyfelSoftSettings builtIn = settings with
        {
            ApiUrl = EyfelSoftSettings.NormalizeServiceUrl(settings.EffectiveApiUrl),
            SchemaVersion = EyfelSoftSettings.CurrentSchemaVersion
        };
        if (builtIn.IsActive) builtIn.Validate();
        return store.SaveAsync(builtIn, cancellationToken);
    }

    public override Task<SmsProviderAccount> GetAccountAsync(HttpClient httpClient, SmsProviderDraft draft,
        CancellationToken cancellationToken)
        => new EyfelSoftClient(httpClient).CheckAsync(ToSettings(draft), cancellationToken);

    internal async Task<SmsProviderAccount> CheckAsync(HttpClient httpClient, CancellationToken cancellationToken)
        => await new EyfelSoftClient(httpClient).CheckAsync(
            await LoadSettingsAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    private static EyfelSoftSettings ToSettings(SmsProviderDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return new EyfelSoftSettings(draft.IsActive, EyfelSoftSettings.NormalizeServiceUrl(draft.Identifier), draft.Sender,
            draft.Username, draft.Secret, draft.Vendor, EyfelSoftSettings.CurrentSchemaVersion);
    }
}
