namespace ERSoftSMSBox.Integrations;

/// <summary>
/// Supports the Eyfelsoft PHP endpoint and the AjansWebSMS ASMX send_sms endpoint.
/// The Eyfelsoft endpoint is built in: an empty address means "use <see cref="DefaultApiUrl"/>",
/// so a fresh installation can send SMS without typing an address.
/// </summary>
public sealed record EyfelSoftSettings(bool IsActive = true, string ApiUrl = "", string Sender = "",
    string Username = "", string Password = "", string Vendor = "", int SchemaVersion = 0)
{
    /// <summary>
    /// Gets the built-in Eyfelsoft SMS endpoint used whenever no address is saved.
    /// </summary>
    /// 
    /// 
    /// 
    public const string DefaultApiUrl = "https://www.eyfelsoft.com/api2/sms/developer/evdunyasi.send.php";
    public const string LegacyDostApiUrl = "https://www.eyfelsoft.com/api2/sms/developer/dost.send.php";
    public const string AjansWebSmsApiUrl = "http://g.ajanswebsms.com/sms_soap/sms.asmx/send_sms";
    public const string EvDunyasiApiUrl = "https://www.eyfelsoft.com/api2/sms/developer/evdunyasi.send.php";




    public bool UsesEvDunyasiEndpoint => string.Equals(EffectiveApiUrl, EvDunyasiApiUrl, StringComparison.OrdinalIgnoreCase);
    public string ServiceName => IntegrationText.Get(IsAsmx ? "AjansWebSms" : UsesEvDunyasiEndpoint ? "EyfelSoftEvDunyasi" : "EyfelSoft");

    internal static string NormalizeServiceUrl(string? address)
    {
        if (Uri.TryCreate(address?.Trim(), UriKind.Absolute, out Uri? eyfelUri)
            && eyfelUri.Scheme is "http" or "https" && eyfelUri.UserInfo.Length == 0
            && eyfelUri.Host.Equals("www.eyfelsoft.com", StringComparison.OrdinalIgnoreCase)
            && eyfelUri.AbsolutePath.Equals("/api2/sms/developer/evdunyasi.send.php", StringComparison.OrdinalIgnoreCase))
            return EvDunyasiApiUrl;
        if (Uri.TryCreate(address?.Trim(), UriKind.Absolute, out Uri? uri)
            && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0
            && (uri.AbsolutePath.EndsWith("/send_sms", StringComparison.OrdinalIgnoreCase)
                || uri.AbsolutePath.EndsWith(".asmx", StringComparison.OrdinalIgnoreCase)))
            return new UriBuilder(uri) { Query = "", Fragment = "" }.Uri.AbsoluteUri;
        return DefaultApiUrl;
    }

    /// <summary>
    /// Settings saved by v1.0.9 or later carry this version. Older files were written while the
    /// integration was optional; they are migrated once to the active built-in integration.
    /// </summary>
    internal const int CurrentSchemaVersion = 2;

    /// <summary>
    /// Gets the configuration used when nothing has been saved yet: active, built-in endpoint.
    /// </summary>
    public static EyfelSoftSettings BuiltIn { get; } = new(true, SchemaVersion: CurrentSchemaVersion);

    /// <summary>
    /// Gets the address requests are sent to: the saved address, or the built-in endpoint when empty.
    /// </summary>
    public string EffectiveApiUrl => string.IsNullOrWhiteSpace(ApiUrl) ? DefaultApiUrl : ApiUrl.Trim();

    /// <summary>
    /// Gets whether the built-in Eyfelsoft endpoint is in use.
    /// </summary>
    public bool UsesBuiltInEndpoint => UsesEvDunyasiEndpoint || string.Equals(EffectiveApiUrl, DefaultApiUrl, StringComparison.OrdinalIgnoreCase);

    public bool IsAsmx => Uri.TryCreate(EffectiveApiUrl, UriKind.Absolute, out Uri? uri)
        && (uri.AbsolutePath.EndsWith("/send_sms", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.EndsWith(".asmx", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Gets the host shown on screens; never includes query values or credentials.
    /// </summary>
    public string EndpointHost => Uri.TryCreate(EffectiveApiUrl, UriKind.Absolute, out Uri? uri) ? uri.Host : "";

    /// <summary>
    /// Upgrades settings written before the integration became permanent: they become active once.
    /// A later "inactive" choice is saved with the current version and is respected.
    /// </summary>
    internal EyfelSoftSettings Migrate() => SchemaVersion >= CurrentSchemaVersion
        ? this : this with { IsActive = true, SchemaVersion = CurrentSchemaVersion };

    internal void Validate()
    {
        if (!Uri.TryCreate(EffectiveApiUrl, UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0)
            throw new ArgumentException(IntegrationText.Get("EyfelSoftUrlRequired"));
        if (IsAsmx && (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password)
            || string.IsNullOrWhiteSpace(Vendor) || string.IsNullOrWhiteSpace(Sender)))
            throw new ArgumentException(IntegrationText.Get("EyfelSoftCredentialsRequired"));
    }

    public override string ToString() => $"EyfelSoftSettings {{ IsActive = {IsActive} }}";
}
