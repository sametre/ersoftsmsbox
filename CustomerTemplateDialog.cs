using DevExpress.XtraEditors;

namespace ERSoftSMSBox;

internal sealed record CustomerTemplateOption(string Key, string Name, string Text)
{
    public override string ToString() => Name;
}

internal sealed class CustomerTemplateDialog : XtraForm
{
    private readonly ComboBoxEdit templates = new() { Name = "campaignTemplateChoice", Dock = DockStyle.Top };
    private readonly MemoEdit preview = new() { Name = "campaignTemplatePreview", Dock = DockStyle.Fill };
    internal string SelectedText => (templates.SelectedItem as CustomerTemplateOption)?.Text ?? "";

    internal CustomerTemplateDialog(IReadOnlyList<CustomerTemplateOption> choices, int recipients)
    {
        Name = "campaignTemplateDialog"; Text = "Kampanya mesaj şablonunu seç";
        Size = new Size(650, 420); StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false; MaximizeBox = false;
        templates.Properties.TextEditStyle = DevExpress.XtraEditors.Controls.TextEditStyles.DisableTextEditor;
        templates.Properties.Items.AddRange(choices.ToArray());
        preview.Properties.ReadOnly = true;
        templates.SelectedIndexChanged += (_, _) => preview.Text = SelectedText;
        LabelControl hint = new() { Text = $"{recipients:n0} uygun müşteri · Mesaj kişiye göre doldurulacak.", Dock = DockStyle.Top, AutoSizeMode = LabelAutoSizeMode.Vertical };
        SimpleButton use = new() { Text = "Şablonu kullan ve devam et", AutoSize = true, DialogResult = DialogResult.OK };
        SimpleButton cancel = new() { Text = "Vazgeç", AutoSize = true, DialogResult = DialogResult.Cancel };
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, use]);
        Panel root = new() { Dock = DockStyle.Fill, Padding = new Padding(12) };
        root.Controls.Add(preview); root.Controls.Add(templates); root.Controls.Add(hint); root.Controls.Add(buttons);
        Controls.Add(root); AcceptButton = use; CancelButton = cancel;
        if (choices.Count > 0) templates.SelectedIndex = 0;
    }
}
