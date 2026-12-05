using System.Text.Json;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

internal sealed partial class ReminderSettingsDialog : Form
{
    private readonly ReminderSettingsStore store;
    private ReminderSettings loadedSettings = new();
    private readonly CheckBox automaticEnabled = new() { Name = "reminderEnabled", Text = "Otomatik SMS gönderimi açık", AutoSize = true };
    private readonly CheckBox dueEnabled = new() { Name = "reminderDueEnabled", Text = "Vadeli hatırlatmalar da etkin", AutoSize = true };
    private readonly CheckBox startupEnabled = new() { Name = "reminderStartupEnabled", Text = "Windows ile başlat ve kapanırsa yeniden aç", AutoSize = true };
    private readonly CancellationTokenSource lifetime = new();
    private bool resourcesDisposed;

    internal ReminderSettingsDialog(ReminderSettingsStore? store = null)
    {
        this.store = store ?? new ReminderSettingsStore();
        InitializeComponent();
        fields.RowCount = 6;
        foreach (CheckBox toggle in new[] { automaticEnabled, dueEnabled, startupEnabled })
        {
            int row = fields.RowStyles.Count;
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fields.Controls.Add(toggle, 1, row);
        }
        MinimumSize = new Size(680, 560);
        ClientSize = new Size(680, 560);
        Text = AccessibleName = IntegrationText.Get("ReminderSettingsTitle");
        description.Text = AccessibleDescription = IntegrationText.Get("ReminderSettingsDescription");
        repeatLabel.Text = repeatDays.AccessibleName = IntegrationText.Get("ReminderRepeatDays");
        startLabel.Text = startTime.AccessibleName = IntegrationText.Get("ReminderStartTime");
        endLabel.Text = endTime.AccessibleName = IntegrationText.Get("ReminderEndTime");
        repeatDays.AccessibleDescription = IntegrationText.Get("ReminderDaysHelp");
        startTime.AccessibleDescription = endTime.AccessibleDescription = IntegrationText.Get("ReminderHoursHelp");
        notice.Text = IntegrationText.Get("ReminderSettingsNotice");
        status.Text = IntegrationText.Get("ReminderSettingsLoading");
        save.Text = save.AccessibleName = IntegrationText.Get("ReminderSettingsSave");
        save.AccessibleDescription = IntegrationText.Get("ReminderSettingsNotice");
        cancel.Text = cancel.AccessibleName = IntegrationText.Get("ReminderSettingsCancel");
        cancel.AccessibleDescription = cancel.Text.Replace("&", "");
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            ReminderSettings settings = await store.LoadAsync(lifetime.Token);
            loadedSettings = settings;
            if (lifetime.IsCancellationRequested)
            {
                return;
            }
            repeatDays.Value = settings.RepeatDays;
            automaticEnabled.Checked = settings.Enabled;
            dueEnabled.Checked = settings.DueRemindersEnabled;
            startupEnabled.Checked = settings.StartWithWindows;
            DateOnly date = new(2000, 1, 1);
            startTime.Value = date.ToDateTime(settings.StartTime);
            endTime.Value = date.ToDateTime(settings.EndTime);
            fields.Enabled = save.Enabled = true;
            status.Text = "";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            // Closing the dialog cancels pending file access.
        }
        catch (IOException) { SetStatus("ReminderSettingsLoadError"); }
        catch (UnauthorizedAccessException) { SetStatus("ReminderSettingsLoadError"); }
        catch (JsonException) { SetStatus("ReminderSettingsLoadError"); }
        catch (ArgumentException) { SetStatus("ReminderSettingsLoadError"); }
    }

    private async void SaveSettingsAsync(object? sender, EventArgs e)
    {
        fields.Enabled = save.Enabled = false;
        SetStatus("ReminderSettingsSaving");
        try
        {
            ReminderSettings settings = loadedSettings with
            {
                Enabled = automaticEnabled.Checked,
                DueRemindersEnabled = dueEnabled.Checked,
                StartWithWindows = startupEnabled.Checked,
                RepeatDays = decimal.ToInt32(repeatDays.Value),
                StartTime = new TimeOnly(startTime.Value.Hour, startTime.Value.Minute),
                EndTime = new TimeOnly(endTime.Value.Hour, endTime.Value.Minute)
            };
            await store.SaveAsync(settings, lifetime.Token);
            if (!lifetime.IsCancellationRequested)
            {
                DialogResult = DialogResult.OK;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            // Cancel leaves the dialog closed without touching disposed controls.
        }
        catch (ArgumentException exception)
        {
            if (!lifetime.IsCancellationRequested)
            {
                status.Text = exception.Message;
            }
        }
        catch (IOException) { SetStatus("ReminderSettingsSaveError"); }
        catch (UnauthorizedAccessException) { SetStatus("ReminderSettingsSaveError"); }
        finally
        {
            if (!lifetime.IsCancellationRequested)
            {
                fields.Enabled = save.Enabled = true;
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel)
        {
            lifetime.Cancel();
        }
    }

    private void SetStatus(string key)
    {
        if (!lifetime.IsCancellationRequested)
        {
            status.Text = IntegrationText.Get(key);
        }
    }
}
