using DevExpress.XtraEditors;

namespace ERSoftSMSBox;

internal sealed class UpdateNotificationForm : XtraForm
{
    private readonly LabelControl title = new() { Dock = DockStyle.Fill, AutoSizeMode = LabelAutoSizeMode.Vertical };
    private readonly LabelControl detail = new() { Dock = DockStyle.Fill, AutoSizeMode = LabelAutoSizeMode.Vertical };
    private readonly ProgressBarControl progress = new() { Dock = DockStyle.Fill, Height = 18 };
    protected override bool ShowWithoutActivation => true;

    internal UpdateNotificationForm(Action showDetails, Action postpone)
    {
        Name = "updateNotification";
        Text = "ERSoftSMSBox — Güncelleme var";
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        CloseBox = MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(440, 220);
        title.Name = "updateNotificationTitle";
        title.Appearance.FontSizeDelta = 3;
        title.Appearance.FontStyleDelta = FontStyle.Bold;
        detail.Name = "updateNotificationDetail";
        SimpleButton details = new() { Name = "updateNotificationDetails", Text = "Güncelleme detayları", AutoSize = true };
        SimpleButton later = new() { Name = "updateNotificationLater", Text = "15 dakika sonra", AutoSize = true };
        details.Click += (_, _) => showDetails();
        later.Click += (_, _) => postpone();
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Fill, AutoSize = true };
        buttons.Controls.AddRange([details, later]);
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(detail, 0, 1);
        layout.Controls.Add(progress, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
    }

    internal void Report(string version, string text, int percent)
    {
        title.Text = "Güncelleme var: " + version;
        detail.Text = text;
        progress.EditValue = Math.Clamp(percent, 0, 100);
        if (!Visible)
        {
            Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
            Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
            Show();
        }
    }
}
