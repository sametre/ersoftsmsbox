using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
public class ReceiptFinanceUiTests
{
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void Wait(Func<bool> completed)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!completed())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("UI operation timed out");
            UiTestPump.DoEvents();
            Thread.Sleep(10);
        }
        UiTestPump.DoEvents();
    }
    private static void Image(Form form, string name)
    {
        using Bitmap bitmap = new(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
        bitmap.Save(Path.Combine(TestContext.CurrentContext.TestDirectory, name));
    }

    [Test]
    public void ReceiptPlanShowsPaymentFieldsAndSavesServerActivationOncePreservingEdits()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReceiptUi", Guid.NewGuid().ToString("N"));
        AutomaticSmsPlanStore store = new(Path.Combine(directory, "plans.json"));
        ReminderSettingsStore settings = new(Path.Combine(directory, "settings.json"));
        int clockReads = 0;
        DateTime server = ReceiptThanksTests.Now;
        using AutomaticSmsPlanDialog dialog = new(store, settings, "db", [new OfficeOption("01", "İzmir")],
            PaymentThanksPlanner.DefaultTemplate, "", "AllCustomers", "NebimV3", (source, _) =>
            { Assert.That(source, Is.EqualTo("NebimV3")); clockReads++; return Task.FromResult(server); }, AutomaticSmsMode.PaymentThanks);
        dialog.Show();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        Assert.That(Find<System.Windows.Forms.ComboBox>(dialog, "automaticPlanBalance").Enabled, Is.False);
        Assert.That(Find<System.Windows.Forms.ComboBox>(dialog, "automaticPlanBalance").SelectedIndex, Is.EqualTo((int)SmsBalanceFilter.Any));
        Assert.That(Find<ComboBoxEdit>(dialog, "automaticPlanFields").Properties.Items.Cast<SmsField>().Select(field => field.Placeholder),
            Does.Contain("{OdemeTutari}").And.Contain("{OdemeBelgeNo}"));
        Assert.That(Find<SmsMessageEditor>(dialog, "automaticPlanEditor").SampleText, Does.Contain("1.250,00"));
        Find<CheckBox>(dialog, "automaticMasterEnabled").Checked = true;
        Find<Button>(dialog, "automaticPlanSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        AutomaticSmsPlan saved = store.LoadAsync().GetAwaiter().GetResult().Single();
        Assert.That(saved.ReceiptSince, Is.EqualTo(server));
        Assert.That(saved.Mode, Is.EqualTo(AutomaticSmsMode.PaymentThanks));
        Assert.That(saved.ReceiptDatabase, Is.EqualTo("NebimV3"));
        Assert.That(settings.LoadAsync().GetAwaiter().GetResult().Enabled, Is.True);
        Find<MemoEdit>(dialog, "automaticPlanMessage").Text = "{AdSoyad}, {OdemeTutari} {ParaBirimi} ödemeniz için teşekkür ederiz.";
        Find<Button>(dialog, "automaticPlanSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        Assert.That(store.LoadAsync().GetAwaiter().GetResult().Single().ReceiptSince, Is.EqualTo(server));
        Assert.That(clockReads, Is.EqualTo(1));
        Image(dialog, "receipt-thanks-plan.png");
    }

    [Test]
    public void FailedSourceValidationDoesNotSaveOrEnableReceiptPlan()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReceiptUi", Guid.NewGuid().ToString("N"));
        AutomaticSmsPlanStore store = new(Path.Combine(directory, "plans.json"));
        ReminderSettingsStore settings = new(Path.Combine(directory, "settings.json"));
        using AutomaticSmsPlanDialog dialog = new(store, settings, "db", [], PaymentThanksPlanner.DefaultTemplate, "", "AllCustomers", "NebimV3",
            (_, _) => throw new IOException("source unavailable"), AutomaticSmsMode.PaymentThanks);
        dialog.Show();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        Find<CheckBox>(dialog, "automaticMasterEnabled").Checked = true;
        Find<Button>(dialog, "automaticPlanSave").PerformClick();
        Wait(() => Find<Button>(dialog, "automaticPlanSave").Enabled);
        Assert.That(store.LoadAsync().GetAwaiter().GetResult(), Is.Empty);
        Assert.That(settings.LoadAsync().GetAwaiter().GetResult().Enabled, Is.False);
        Assert.That(Find<Label>(dialog, "automaticPlanStatus").Text, Is.Not.Empty);
    }

    [Test]
    public void CariScreenLoadsReadOnlyMovementsAndReceiptStatusWithExactFilters()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReceiptUi", Guid.NewGuid().ToString("N"));
        SmsLogStore log = new(Path.Combine(directory, "log"));
        using Form1 form = new(new EyfelSoftProvider(directory), new HttpClient(), log);
        DatabaseSettings db = new("test", "BBSoft");
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        form.UseAutomaticDatabase(db);
        form.AutomaticCustomerReader = (_, _, _) => Task.FromResult(new Page<SmsRecipient>([ReceiptThanksTests.Customer()], false));
        FinanceFilter? observed = null;
        form.FinanceMovementReader = (_, source, filter, _) =>
        {
            Assert.That(source, Is.EqualTo("NebimV3"));
            observed = filter;
            return Task.FromResult(new Page<AccountMovement>([new(Guid.NewGuid(), ReceiptThanksTests.Now, "A", "01", "BELGE", "Paym",
                Guid.NewGuid(), "Tahsilat", "TRY", 0m, 150m)], false));
        };
        form.Show();
        form.Ribbon.Items["AccountMovements"].PerformClick();
        Find<TextEdit>(form, "financeDatabase").Text = "NebimV3";
        Find<TextEdit>(form, "financeCustomer").Text = "A";
        Find<SimpleButton>(form, "financeList").PerformClick();
        Wait(() => form.FinanceCompletion.IsCompleted);
        form.FinanceCompletion.GetAwaiter().GetResult();
        Assert.That(observed?.CustomerCode, Is.EqualTo("A"));
        GridControl grid = Find<GridControl>(form, "financeGrid");
        GridView view = (GridView)grid.MainView;
        FinanceDisplayRow movement = ((IEnumerable<FinanceDisplayRow>)grid.DataSource).Single();
        Assert.That(movement.FullName, Is.EqualTo("Ali"));
        Assert.That(movement.Difference, Is.EqualTo(-150m));
        Assert.That(view.OptionsBehavior.Editable, Is.False);
        Image(form, "cari-movements.png");
        PaymentReceipt receipt = ReceiptThanksTests.Receipt;
        string scope = Form1.AutomationDatabaseScope(db with { Database = "NebimV3" });
        log.AppendAsync([new SmsLogEntry(Guid.NewGuid(), DateTime.Now, "b", "test", "A", "Ali", "01", "", "905321234567", "teşekkür",
            SmsLogStatus.Sent, "", Source: "AutomaticReceipt", Scope: scope, PaymentEventId: receipt.EventKey("NebimV3"))]).GetAwaiter().GetResult();
        form.AutomaticPaymentReader = (_, _, _, _) => Task.FromResult<IReadOnlyList<PaymentReceipt>>([receipt]);
        Find<ComboBoxEdit>(form, "financeKind").SelectedIndex = 1;
        Find<SimpleButton>(form, "financeList").PerformClick();
        Wait(() => form.FinanceCompletion.IsCompleted);
        form.FinanceCompletion.GetAwaiter().GetResult();
        FinanceDisplayRow payment = ((IEnumerable<FinanceDisplayRow>)grid.DataSource).Single();
        Assert.That(payment.Payment, Is.EqualTo(150m));
        Assert.That(payment.SmsState, Does.Contain("servis onayı"));
        Assert.That(view.Columns[nameof(FinanceDisplayRow.Debit)].Visible, Is.False);
        Assert.That(view.Columns[nameof(FinanceDisplayRow.Payment)].Visible, Is.True);
        Image(form, "receipt-status.png");
    }
}
