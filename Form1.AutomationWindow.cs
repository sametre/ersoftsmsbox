using ERSoftSMSBox.Messaging;
using ERSoftSMSBox.Data;

namespace ERSoftSMSBox;

public partial class Form1
{
    private AutomaticMessagesForm? automationWindow;

    private string[] GetCentralOfficeCodes(ReminderSettings settings)
        => settings.CentralOfficeCodes.Concat(officeSummaries
                .Where(office => OfficeAutomationPolicy.IsCentral(office.OfficeCode, office.OfficeDescription))
                .Select(office => office.OfficeCode))
            .Select(code => code.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private void ShowAutomaticMessages()
    {
        if (automationWindow is { IsDisposed: false })
        {
            automationWindow.Show();
            automationWindow.Activate();
            return;
        }
        automationWindow = new AutomaticMessagesForm(reminderStore,
            officeSummaries.Select(office => new OfficeOption(office.OfficeCode, office.OfficeDescription)).ToArray());
        automationWindow.SettingsSaved += async (_, _) =>
        {
            reminderOperation?.Cancel();
            automaticIdleChecks.Clear();
            StartAutomaticReminders();
            if (ConnectDatabaseOnStartup) await ConfigureContinuousRunAsync();
        };
        automationWindow.EditTemplates += (_, _) => { ShowModule("Templates"); Activate(); };
        automationWindow.CheckRequested += async (_, _) => await CheckAutomaticRemindersAsync();
        automationWindow.SetStatus(reminderStatus);
        automationWindow.Show(this);
    }

    private async Task<bool> ValidateAutomaticOfficeAsync(SmsOutgoing message, CancellationToken token)
    {
        if (!AutomaticSmsPlanner.IsAutomatic(message.Source)) return true;
        ReminderSettings settings = await reminderStore.LoadAsync(token);
        if((settings.OfficeAutomationPolicy||settings.CustomSendWindow)&&!OfficeAutomationPolicy.InWindow(settings,AutomaticClock()))return false;
        if(message.CategoryKey!="Campaign"&&settings.OnlyOverdueBalances&&!await HasCurrentAutomaticBalanceAsync(message,token))return false;
        if (!settings.OfficeAutomationPolicy) return true;
        if (!OfficeAutomationPolicy.InWindow(settings, AutomaticClock())) return false;
        string[] central = GetCentralOfficeCodes(settings);
        if (central.Length == 0 || !OfficeAutomationPolicy.Allows(message.OfficeCode, message.OfficeDescription, central)) return false;
        if (message.Source == "AutomaticReceipt") return settings.PaymentThanksEnabled;
        if (!settings.Enabled) return false;
        if (message.PlanId == OfficeAutomationPolicy.BirthdayId) return settings.BirthdayEnabled;
        if (message.PlanId == OfficeAutomationPolicy.CampaignId) return settings.TuesdayCampaignEnabled && AutomaticClock().DayOfWeek == DayOfWeek.Tuesday;
        if (message.Source == "AutomaticDue") return settings.DueRemindersEnabled
            && (message.CategoryKey != "LegalOverdue" || settings.IncludeLegal)
            && (message.CategoryKey != "ExecutionOverdue" || settings.IncludeExecution);
        return settings.PeriodicPlansEnabled;
    }

    private async Task<bool> HasCurrentAutomaticBalanceAsync(SmsOutgoing message,CancellationToken token)
    {
        if(connectedDatabase is not {} database)return false;
        if(ErSoftDatabaseSetup.IsTarget(database.Database))
            return await repository.ReadCurrentBalanceAsync(database,message.CustomerCode,token)>0
                &&(await repository.ReadCurrentOverdueAsync(database,message.CustomerCode,token)).Amount>0;
        var fresh=await ReadAutomaticCustomersAsync(database,new CustomerFilter(message.OfficeCode,message.CustomerCode,MessageCategory.Find("Overdue"),true,screenSettings?.NebimDatabase??""),token);
        return fresh.Items.Any(customer=>customer.CustomerCode==message.CustomerCode&&customer.OfficeCode==message.OfficeCode&&OfficeAutomationPolicy.HasOverdueBalance(customer));
    }
}
