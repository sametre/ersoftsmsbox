namespace ERSoftSMSBox.Integrations;

/// <summary>
/// The only SMS service of the application: the Eyfelsoft Ev Dünyası PHP endpoint. Its address is fixed;
/// the user only turns sending on or off.
/// </summary>
public sealed record EyfelSoftSettings(bool IsActive = true, int SchemaVersion = 0)
{
    /// <summary>
    /// Gets the Ev Dünyası endpoint every SMS is sent to.
    /// </summary>
    public const string ApiUrl = "https://www.eyfelsoft.com/api2/sms/developer/evdunyasi.send.php";

    /// <summary>
    /// Version 2 made the integration permanent (older files are activated once). Version 3 removed every other
    /// service: rewriting an older file drops the addresses and account credentials it still holds.
    /// </summary>
    internal const int CurrentSchemaVersion = 3;

    /// <summary>
    /// Gets the configuration used when nothing has been saved yet: active.
    /// </summary>
    public static EyfelSoftSettings BuiltIn { get; } = new(true, CurrentSchemaVersion);

    public string ServiceName => IntegrationText.Get("EyfelSoftEvDunyasi");

    /// <summary>
    /// Gets the host shown on screens.
    /// </summary>
    public string EndpointHost => new Uri(ApiUrl).Host;

    /// <summary>
    /// Upgrades settings written by an older version. Files saved before the integration became permanent are
    /// activated once; a later "inactive" choice is respected.
    /// </summary>
    internal EyfelSoftSettings Migrate() => SchemaVersion >= CurrentSchemaVersion ? this
        : this with { IsActive = IsActive || SchemaVersion < 2, SchemaVersion = CurrentSchemaVersion };

    public override string ToString() => $"EyfelSoftSettings {{ IsActive = {IsActive} }}";
}
