using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
public class AutomationUiTests
{
    [Test]
    public void SavingOnlyHoursPreservesDisabledFeatureChoicesAndAnUnavailableTemplateLink()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftHourPreferences",Guid.NewGuid().ToString("N"));
        var store=new ReminderSettingsStore(Path.Combine(directory,"reminder-settings.json"));
        store.SaveAsync(new(){Enabled=false,DueRemindersEnabled=true,PeriodicPlansEnabled=true,PaymentThanksEnabled=true,
            PaymentThanksTemplateKey="Custom:Özel teşekkür",PaymentThanksTemplate="Kendi teşekkürüm {AdSoyad}",OnlyOverdueBalances=false,
            BirthdayEnabled=false,StartTime=new(11,15),EndTime=new(16,45)}).GetAwaiter().GetResult();
        using Form1 form=new();form.UseTemplateStores(new(Path.Combine(directory,"templates.json")),new(Path.Combine(directory,"custom.json")));
        form.Show();form.Ribbon.Items["ApplicationSettings"].PerformClick();
        Wait(()=>Find<SimpleButton>(form,"settingsSave").Enabled&&Find<ComboBoxEdit>(form,"settingsThanksTemplate").Properties.Items.Count>0);
        Find<TimeEdit>(form,"settingsDueFrom").Time=DateTime.Today.AddHours(12);
        Find<TimeEdit>(form,"settingsDueTo").Time=DateTime.Today.AddHours(17);
        Find<SimpleButton>(form,"settingsSave").PerformClick();Wait(()=>Find<SimpleButton>(form,"settingsSave").Enabled);
        var saved=store.LoadAsync().GetAwaiter().GetResult();
        Assert.That(saved.Enabled,Is.False);Assert.That(saved.DueRemindersEnabled&&saved.PeriodicPlansEnabled,Is.True);
        Assert.That(saved.PaymentThanksTemplateKey,Is.EqualTo("Custom:Özel teşekkür"));
        Assert.That(saved.PaymentThanksTemplate,Is.EqualTo("Kendi teşekkürüm {AdSoyad}"));
        Assert.That(saved.BirthdayEnabled||saved.OnlyOverdueBalances,Is.False);
        Assert.That(saved.StartTime,Is.EqualTo(new TimeOnly(12,0)));Assert.That(saved.EndTime,Is.EqualTo(new TimeOnly(17,0)));
    }

    [Test]
    public void PaymentOnlyModeDoesNotDisplayTheOtherAutomationAsEnabledAndPreservesIndependentSwitches()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftAutomationWindow", Guid.NewGuid().ToString("N"));
        var store = new ReminderSettingsStore(Path.Combine(directory, "settings.json"));
        store.SaveAsync(new() { Enabled = false, PaymentThanksEnabled = true, PeriodicPlansEnabled = false,
            CentralOfficeCodes = ["HQ"] }).GetAwaiter().GetResult();
        using AutomaticMessagesForm dialog = new(store, [new OfficeOption("HQ", "Merkez")]);
        int checks = 0;
        dialog.CheckRequested += (_, _) => checks++;
        dialog.Show();
        Wait(() => Find<Button>(dialog, "automationSave").Enabled);
        Assert.That(Find<CheckBox>(dialog, "automationEnabled").Checked, Is.False);
        Assert.That(Find<CheckBox>(dialog, "automationPeriodic").Checked, Is.False);
        Assert.That(Find<CheckBox>(dialog, "automationPayment").Checked, Is.True);
        Find<Button>(dialog, "automationCheckNow").PerformClick();
        Assert.That(checks, Is.EqualTo(1));
        Find<CheckBox>(dialog, "automationPeriodic").Checked = true;
        Find<Button>(dialog, "automationCheckNow").PerformClick();
        Assert.That(checks, Is.EqualTo(1));
        Find<Button>(dialog, "automationSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automationSave").Enabled);
        ReminderSettings saved = store.LoadAsync().GetAwaiter().GetResult();
        Assert.That(saved.Enabled, Is.False);
        Assert.That(saved.PaymentThanksEnabled && saved.PeriodicPlansEnabled, Is.True);
    }

    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void Wait(Func<bool> completed)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!completed())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("UI operation timed out.");
            UiTestPump.DoEvents();
            Thread.Sleep(10);
        }
        UiTestPump.DoEvents();
    }

    [Test]
    public void AutomaticMessagesHasItsOwnWindowAndPersistsCentralExclusionAndTuesdayText()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftAutomationWindow", Guid.NewGuid().ToString("N"));
        var store = new ReminderSettingsStore(Path.Combine(directory, "reminder-settings.json"));
        store.SaveAsync(new(){StartTime=new(9,0),EndTime=new(21,0),OnlyOverdueBalances=false}).GetAwaiter().GetResult();
        using AutomaticMessagesForm dialog = new(store, [new OfficeOption("HQ", "Merkez Ofis"), new OfficeOption("01", "İzmir"), new OfficeOption("NEW", "Yeni ofis")]);
        dialog.Show();
        Wait(() => Find<Button>(dialog, "automationSave").Enabled);
        Assert.That(Find<CheckedListBox>(dialog, "automationCentralOffices").CheckedItems.Cast<OfficeOption>().Select(o => o.Code), Is.EqualTo(new[] { "HQ" }));
        Find<CheckBox>(dialog, "automationEnabled").Checked = true;
        Find<TextBox>(dialog, "automationCampaignText").Text = "Sayın {AdSoyad}, salı fırsatları için {Ofis} mağazamıza bekleriz.";
        Find<Button>(dialog, "automationSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automationSave").Enabled);
        ReminderSettings saved = store.LoadAsync().GetAwaiter().GetResult();
        Assert.That(saved.CentralOfficeCodes, Is.EqualTo(new[] { "HQ" }));
        Assert.That(saved.OfficeAutomationPolicy && saved.BirthdayEnabled && saved.TuesdayCampaignEnabled && saved.StartWithWindows, Is.True);
        Assert.That(saved.StartTime, Is.EqualTo(new TimeOnly(9, 0))); Assert.That(saved.EndTime, Is.EqualTo(new TimeOnly(21, 0)));
        Assert.That(saved.TuesdayCampaignTemplate, Does.Contain("salı fırsatları"));
        Assert.That(saved.OnlyOverdueBalances,Is.False,"editing hours or campaign text must preserve the existing balance preference");
        Find<DateTimePicker>(dialog, "automationStartTime").Value = DateTime.Today.AddHours(10).AddMinutes(30);
        Find<DateTimePicker>(dialog, "automationEndTime").Value = DateTime.Today.AddHours(19);
        Find<Button>(dialog, "automationSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automationSave").Enabled);
        saved = store.LoadAsync().GetAwaiter().GetResult();
        Assert.That(saved.CustomSendWindow, Is.True);
        Assert.That(OfficeAutomationPolicy.Window(saved), Is.EqualTo((new TimeOnly(10, 30), new TimeOnly(19, 0))));
        Assert.That(Find<Label>(dialog, "automationStatus").Text, Does.Contain("10:30–19:00"));
        Find<DateTimePicker>(dialog, "automationStartTime").Value = DateTime.Today.AddHours(20);
        Find<Button>(dialog, "automationSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automationSave").Enabled);
        Assert.That(Find<Label>(dialog, "automationStatus").Text, Does.Contain("başlangıç saati"));
        Assert.That(OfficeAutomationPolicy.Window(store.LoadAsync().GetAwaiter().GetResult()), Is.EqualTo((new TimeOnly(10, 30), new TimeOnly(19, 0))));
        SaveImage(dialog, "automatic-messages-window.png");
    }

    [Test]
    public void RibbonOpensAutomaticMessagesInAnOwnedWindow()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftAutomationNavigation", Guid.NewGuid().ToString("N"));
        using Form1 form = new();
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        form.Show(); form.Ribbon.Items["AutomaticMessages"].PerformClick();
        Wait(() => form.OwnedForms.Any(f => f.Name == "AutomaticMessagesWindow"));
        Assert.That(form.OwnedForms.Single(f => f.Name == "AutomaticMessagesWindow").Visible, Is.True);
    }

    [Test]
    public void PaymentAndDailySettingsAreInlineAndHaveFixedEditableTemplates()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftSettingsUi",Guid.NewGuid().ToString("N"));
        using Form1 form=new();
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory,"templates.json")),new CustomTemplateStore(Path.Combine(directory,"custom.json")));
        form.Show();form.Ribbon.Items["ApplicationSettings"].PerformClick();
        Wait(()=>Find<ComboBoxEdit>(form,"settingsThanksTemplate").Properties.Items.Count>0&&Find<SimpleButton>(form,"settingsSave").Enabled);
        Assert.That(Find<Control>(form,"applicationSettingsPanel").Visible,Is.True);
        Assert.That(Find<CheckEdit>(form,"settingsPaymentThanks").Checked,Is.True);
        Assert.That(form.Ribbon.Items.Cast<DevExpress.XtraBars.BarItem>().Any(item=>item.Name=="AccountMovements"),Is.False);
        Assert.That(Application.OpenForms.Cast<Form>().Count(f=>f.Owner==form),Is.Zero);
        Assert.That(Find<TimeEdit>(form,"settingsDueFrom").Text,Is.EqualTo("10:00"));
        Assert.That(Find<TimeEdit>(form,"settingsDueTo").Text,Is.EqualTo("18:00"));
        SaveImage(form,"settings-payment-daily.png");
        Find<CheckEdit>(form,"settingsPaymentThanks").Checked=false;
        Find<CheckEdit>(form,"settingsDailyDue").Checked=true;
        Find<CheckEdit>(form,"settingsPeriodic").Checked=false;
        Find<SimpleButton>(form,"settingsSave").PerformClick();
        Wait(()=>Find<SimpleButton>(form,"settingsSave").Enabled);
        var saved=new ReminderSettingsStore(Path.Combine(directory,"reminder-settings.json")).LoadAsync().GetAwaiter().GetResult();
        Assert.That(saved.Enabled,Is.True);Assert.That(saved.RepeatDays,Is.EqualTo(1));
        Assert.That(Find<TimeEdit>(form,"settingsDueFrom").Enabled&&Find<TimeEdit>(form,"settingsDueTo").Enabled,Is.True);
        Assert.That(saved.CustomSendWindow,Is.False,"feature switches alone must not rewrite the saved window preference");
        Assert.That(saved.PeriodicPlansEnabled,Is.False);Assert.That(saved.PaymentThanksEnabled,Is.False);
        var templates=new MessageTemplateStore(Path.Combine(directory,"templates.json")).LoadAsync().GetAwaiter().GetResult();
        Assert.That(templates.Keys,Is.SupersetOf(new[]{"PaymentThanks","LegalOverdue","ExecutionOverdue"}));
    }

    [Test]
    public void DashboardShowsNamedOutcomeTilesAndMainWindowHasCloseAndMaximize()
    {
        using Form1 form = new();
        form.Show();
        Wait(() => Find<LabelControl>(form, "dashboardStatus").Text != IntegrationText.Get("DashboardLoading"));
        form.BuildDeliveryChart([
            new SmsLogEntry(Guid.NewGuid(), DateTime.Now, "b", "test", "", "", "", "", "", "", SmsLogStatus.Sent, "", Source: "AutomaticBulk"),
            new SmsLogEntry(Guid.NewGuid(), DateTime.Now, "b", "test", "", "", "", "", "", "", SmsLogStatus.Failed, "")]);
        UiTestPump.DoEvents();
        Assert.That(form.CloseBox, Is.True);
        Assert.That(form.MaximizeBox, Is.True);
        Assert.That(form.MinimizeBox, Is.True);
        foreach (string name in new[] { "dashboardSentValue", "dashboardUnsentValue", "dashboardAutomaticValue", "dashboardUnknownValue" })
        {
            LabelControl value = Find<LabelControl>(form, name);
            LabelControl caption = Find<LabelControl>(form, "caption" + name);
            Assert.That(value.Height, Is.GreaterThan(20));
            Assert.That(caption.Text, Is.Not.Empty);
            Assert.That(caption.Visible, Is.True);
            Assert.That(caption.Height, Is.GreaterThan(5));
        }
        Assert.That(Find<LabelControl>(form, "dashboardAutomaticValue").Text, Is.EqualTo("1"));
        Assert.That(Find<LabelControl>(form, "dashboardUnsentValue").Text, Is.EqualTo("1"));
        SaveImage(form, "dashboard-automation.png");
        form.Ribbon.Items["Templates"].PerformClick();
        Assert.That(Find<SimpleButton>(form, "templateNew").Text, Does.StartWith("+"));
        Assert.That(Find<SimpleButton>(form, "templateDelete").Text, Does.StartWith("−"));
        form.Ribbon.Items["BulkSms"].PerformClick();
        Assert.That(Find<SimpleButton>(form, "BulkSmsAutomatic").Visible, Is.True);
    }

    [Test]
    public void CustomPlanDialogDefaultsToAllBalancesAndSavesTwoOfficesTemplateAndHoursAndCanDelete()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftAutomationUi", Guid.NewGuid().ToString("N"));
        AutomaticSmsPlanStore store = new(Path.Combine(directory, "plans.json"));
        ReminderSettingsStore settings = new(Path.Combine(directory, "settings.json"));
        using AutomaticSmsPlanDialog dialog = new(store, settings, "db", [new OfficeOption("01", "İzmir"), new OfficeOption("02", "Ankara")],
            "Merhaba {AdSoyad}, {Ofis} mağazamızdaki bakiyeniz {Borc} TL.", "", "AllCustomers");
        dialog.Show();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        Assert.That(Find<System.Windows.Forms.ComboBox>(dialog, "automaticPlanBalance").SelectedIndex, Is.EqualTo(2));
        Find<TextBox>(dialog, "automaticPlanName").Text = "İki mağaza";
        Find<CheckBox>(dialog, "automaticAllOffices").Checked = false;
        CheckedListBox offices = Find<CheckedListBox>(dialog, "automaticPlanOffices");
        offices.SetItemChecked(0, true);
        offices.SetItemChecked(1, true);
        Find<CheckBox>(dialog, "automaticMasterEnabled").Checked = true;
        Find<DateTimePicker>(dialog, "automaticPlanFrom").Value = new DateTime(2000, 1, 1, 11, 30, 0);
        Find<DateTimePicker>(dialog, "automaticPlanTo").Value = new DateTime(2000, 1, 1, 17, 45, 0);
        Find<Button>(dialog, "automaticPlanSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        AutomaticSmsPlan plan = store.LoadAsync().GetAwaiter().GetResult().Single();
        Assert.That(plan.OfficeCodes, Is.EqualTo(new[] { "01", "02" }));
        Assert.That(plan.AllOffices, Is.False);
        Assert.That(plan.Balance, Is.EqualTo(SmsBalanceFilter.Any));
        Assert.That(plan.StartTime, Is.EqualTo(new TimeOnly(11, 30)));
        Assert.That(plan.EndTime, Is.EqualTo(new TimeOnly(17, 45)));
        Assert.That(settings.LoadAsync().GetAwaiter().GetResult().Enabled, Is.True);
        Assert.That(settings.LoadAsync().GetAwaiter().GetResult().DueRemindersEnabled, Is.False);
        SaveImage(dialog, "bulk-automation-plans.png");
        dialog.ConfirmDeleteOverride = () => true;
        Find<Button>(dialog, "automaticPlanDelete").PerformClick();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        Assert.That(store.LoadAsync().GetAwaiter().GetResult(), Is.Empty);
    }

    [Test]
    public void PlanTiedToATemplateShowsItsCurrentTextReadOnlyAndSavesTheLink()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftAutomationUi", Guid.NewGuid().ToString("N"));
        AutomaticSmsPlanStore store = new(Path.Combine(directory, "plans.json"));
        PlanTemplateOption[] options = [new("Custom:Vade", "Şablonum: Vade", "Güncel vade metni {AdSoyad}", new DateOnly(2026, 12, 20), 80)];
        using AutomaticSmsPlanDialog dialog = new(store, new ReminderSettingsStore(Path.Combine(directory, "settings.json")), "db",
            [new OfficeOption("01", "İzmir")], "Güncel vade metni {AdSoyad}", "", "AllCustomers",
            templateOptions: options, initialTemplateKey: "Custom:Vade");
        dialog.Show();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);

        Assert.That(Find<System.Windows.Forms.ComboBox>(dialog, "automaticPlanTemplate").SelectedItem, Is.EqualTo(options[0]));
        Assert.That(Find<MemoEdit>(dialog, "automaticPlanMessage").Properties.ReadOnly, Is.True);
        Assert.That(Find<NumericUpDown>(dialog, "automaticPlanRepeat").Enabled, Is.False);
        Assert.That(Find<Label>(dialog, "automaticPlanTemplateInfo").Text, Does.Contain("20.12.2026").And.Contain("80 günde bir"));
        Find<Button>(dialog, "automaticPlanSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        Assert.That(store.LoadAsync().GetAwaiter().GetResult().Single().TemplateKey, Is.EqualTo("Custom:Vade"));

        Find<System.Windows.Forms.ComboBox>(dialog, "automaticPlanTemplate").SelectedIndex = 0;
        Assert.That(Find<MemoEdit>(dialog, "automaticPlanMessage").Properties.ReadOnly, Is.False);
    }

    [Test]
    public void StartupTaskEscapesPathsAndRunsWithoutTimeLimitOrDuplicateInstances()
    {
        XDocument xml = XDocument.Parse(ContinuousRunSupport.CreateTaskXml(@"C:\Samet's & files\ERSoftSMSBox.exe", "S-1-5-21-test", new DateTime(2026, 12, 5, 10, 0, 0)));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.That(xml.Descendants(ns + "Command").Single().Value, Is.EqualTo(@"C:\Samet's & files\ERSoftSMSBox.exe"));
        Assert.That(xml.Descendants(ns + "Interval").Single().Value, Is.EqualTo("PT1M"));
        Assert.That(xml.Descendants(ns + "ExecutionTimeLimit").Single().Value, Is.EqualTo("PT0S"));
        Assert.That(xml.Descendants(ns + "MultipleInstancesPolicy").Single().Value, Is.EqualTo("IgnoreNew"));
        Assert.That(xml.Descendants(ns + "LogonType").Single().Value, Is.EqualTo("InteractiveToken"));
    }

    [Test]
    public void WindowsTaskSchedulerAcceptsTheGeneratedDefinitionWithoutRegisteringATask()
    {
        object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        object? definition = null;
        try
        {
            dynamic scheduler = service;
            scheduler.Connect();
            definition = scheduler.NewTask(0);
            dynamic task = definition;
            task.XmlText = ContinuousRunSupport.CreateTaskXml(@"C:\Program Files\ERSoftSMSBox\ERSoftSMSBox.exe",
                System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value, DateTime.Now.AddMinutes(1));
            Assert.That((int)task.Triggers.Count, Is.EqualTo(2));
            Assert.That((int)task.Actions.Count, Is.EqualTo(1));
        }
        finally
        {
            if (definition is not null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(definition);
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(service);
        }
    }

    private static void SaveImage(Form form, string name)
    {
        using Bitmap bitmap = new(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
        string file = Path.Combine(TestContext.CurrentContext.TestDirectory, name);
        bitmap.Save(file);
        TestContext.Progress.WriteLine(file);
    }
}
