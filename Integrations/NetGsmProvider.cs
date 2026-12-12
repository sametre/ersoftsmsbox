namespace ERSoftSMSBox.Integrations;

public sealed class NetGsmProvider : SmsProvider
{
    private readonly IntegrationSettingsStore<NetGsmSettings> store;
    private readonly NetGsmTokenStore tokens;

    public NetGsmProvider() : this(null) { }

    internal NetGsmProvider(string? storageDirectory)
    {
        store = new("netgsm.dat", () => new NetGsmSettings(), storageDirectory);
        tokens = new(storageDirectory);
    }

    public override string Key => "NetGsm";
    public override string ApiUrl => NetGsmSettings.ApiUrl;

    public override async Task<SmsProviderDraft> LoadAsync(CancellationToken cancellationToken = default)
        => (await store.LoadAsync(cancellationToken).ConfigureAwait(false)).ToDraft();

    public override async Task SaveAsync(SmsProviderDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        NetGsmSettings saved = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        await store.SaveAsync(new NetGsmSettings(draft.IsActive,
            (draft.ApiKey ?? saved.ApiKey).Trim(),
            (draft.Sender ?? saved.Sender).Trim()), cancellationToken).ConfigureAwait(false);
    }

    public override async Task<SmsProviderAccount> GetAccountAsync(HttpClient httpClient, SmsProviderDraft draft,
        CancellationToken cancellationToken)
        => await new NetGsmClient(httpClient, tokens).CheckAsync(await ResolveAsync(draft, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public override Task<string> SendAsync(HttpClient httpClient, SmsProviderDraft draft, string phone,
        string message, CancellationToken cancellationToken, bool campaign = false)
        => new NetGsmClient(httpClient, tokens).SendAsync(draft, phone, message, cancellationToken, campaign);

    public override string ReadMessageId(string response) => NetGsmClient.ReadMessageId(response);

    internal NetGsmClient CreateClient(HttpClient http) => new(http, tokens);

    private async Task<SmsProviderDraft> ResolveAsync(SmsProviderDraft draft, CancellationToken token)
    {
        SmsProviderDraft saved = await LoadAsync(token).ConfigureAwait(false);
        return draft with { ApiKey = draft.ApiKey ?? saved.ApiKey,
            Sender = draft.Sender ?? saved.Sender };
    }
}
