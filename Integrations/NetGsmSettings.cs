namespace ERSoftSMSBox.Integrations;

public sealed record NetGsmSettings(bool IsActive = true, string ApiKey = "", string Sender = "")
{
    public const string ApiUrl = "https://ext-api.netgsm.com.tr/sms/v3/send";

    internal SmsProviderDraft ToDraft() => new(IsActive, ApiUrl, ApiKey, Sender);

    public override string ToString() => $"NetGsmSettings {{ IsActive = {IsActive} }}";
}
