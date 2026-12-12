using System.Security.Cryptography;
using System.Text.Json;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private async Task ShowWhatsAppAsync(string? key = null)
    {
        try
        {
            await EnsureTemplatesLoadedAsync();
            key ??= activeOfficePageKey is "Customers" or "BulkSms" or "NewSms" ? activeOfficePageKey : "BulkSms";
            GridSearch search = gridSearches[key];
            SmsRecipient[] selected = SelectedRows<SmsRecipient>(search).Where(BulkCustomerPolicy.Allows).ToArray();
            if (selected.Length == 0 && search.View.GetFocusedRow() is SmsRecipient focused && BulkCustomerPolicy.Allows(focused)) selected = [focused];
            CustomerTemplateOption[] choices = BuildTemplateChoices().Select(choice => new CustomerTemplateOption(choice.Key, choice.Display, choice.Text)).ToArray();
            using NetGsmWhatsAppForm form = new(new NetGsmWhatsAppSettingsStore(),
                new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }), smsLogStore, selected, choices,
                async (customer, campaign, token) =>
                {
                    if (connectedDatabase is not { } database) return false;
                    if (campaign)
                        return await ValidateOutgoingFinanceAsync(new(customer.CustomerCode, customer.FullName, customer.OfficeCode, customer.OfficeDescription,
                            SmsDraftService.NormalizePhone(customer.Phone) ?? "", "", CategoryKey: "Campaign"), token);
                    var fresh = await ReadAutomaticCustomersAsync(database, new(customer.OfficeCode, customer.CustomerCode,
                        MessageCategory.Find("AllCustomers"), false, screenSettings?.NebimDatabase ?? "", ExcludeLegal: true), token);
                    return fresh.Items.Any(row => row.CustomerCode == customer.CustomerCode && row.OfficeCode == customer.OfficeCode
                        && BulkCustomerPolicy.Allows(row) && SmsDraftService.NormalizePhone(row.Phone) == SmsDraftService.NormalizePhone(customer.Phone));
                });
            form.ShowDialog(this);
            deliveryLoaded = false; InvalidateDashboard();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or CryptographicException or ArgumentException)
        { if (!IsDisposed) statusText.Caption = error.Message; }
    }
}
