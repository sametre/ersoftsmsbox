using Microsoft.Data.SqlClient;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Data;

/// <summary>
/// ERSoftSMS connection profile. Windows authentication is the default; SQL credentials are optional.
/// DatabaseSettingsStore encrypts the persisted profile for the current Windows user.
/// </summary>
internal sealed record DatabaseSettings(
    string Server = "", string Database = "ERSoftSMS", string UserName = "", string Password = "",
    bool WindowsAuthentication = true, bool TrustServerCertificate = false, string OfficeCode = "", string PreviousDatabase = "")
{
    /// <summary>Maximum duration of a background data refresh.</summary>
    internal const int QueryTimeoutSeconds = 300;

    internal string CreateConnectionString()
    {
        if (string.IsNullOrWhiteSpace(Server) || string.IsNullOrWhiteSpace(Database)
            || (!WindowsAuthentication && (string.IsNullOrWhiteSpace(UserName) || string.IsNullOrWhiteSpace(Password))))
        {
            throw new ArgumentException(IntegrationText.Get("DatabaseSettingsRequired"));
        }

        SqlConnectionStringBuilder builder = new()
        {
            DataSource = Server.Trim(), InitialCatalog = Database.Trim(),
            IntegratedSecurity = WindowsAuthentication, Encrypt = SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = TrustServerCertificate, PersistSecurityInfo = false,
            ApplicationName = "ERSoftSMSBox", PacketSize = 4096, CurrentLanguage = "Turkish",
            ConnectTimeout = 15
        };
        if (!WindowsAuthentication)
        {
            builder.UserID = UserName.Trim();
            builder.Password = Password;
        }

        return builder.ConnectionString;
    }

    public override string ToString() => nameof(DatabaseSettings);
}

/// <summary>
/// Office entry for filters; an empty code means "all offices".
/// </summary>
internal sealed record OfficeOption(string Code, string Description)
{
    public override string ToString() => string.IsNullOrEmpty(Code) ? Description : $"{Code} — {Description}";
}
