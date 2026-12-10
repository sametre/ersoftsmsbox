using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

/// <summary>
/// A customer field the editor can insert, shown with a readable name.
/// </summary>
internal sealed record SmsField(string Placeholder, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The SMS text editor used by the composers and the template screen: a message box with a formatting toolbar
/// (bold, plain, Turkish-to-Latin), a customer field picker, a live length/part counter and a sample message.
/// </summary>
internal sealed class SmsMessageEditor : XtraUserControl
{
    private readonly LabelControl info = new();
    private readonly LabelControl sample = new();

    internal SmsMessageEditor(MemoEdit memo, string prefix)
    {
        ArgumentNullException.ThrowIfNull(memo);
        Memo = memo;
        Name = prefix + "Editor";
        Padding = new Padding(0);
        MinimumSize = new Size(0, 160);

        ConfigureButton(Bold, prefix + "Bold", "SmsEditorBold", "SmsEditorBoldTip");
        Bold.Appearance.FontStyleDelta = FontStyle.Bold;
        Bold.Click += (_, _) => Transform(SmsTextStyle.ToBold);
        ConfigureButton(Plain, prefix + "Plain", "SmsEditorPlain", "SmsEditorPlainTip");
        Plain.Click += (_, _) => Transform(SmsTextStyle.ToPlain);
        ConfigureButton(Latin, prefix + "Latin", "SmsEditorLatin", "SmsEditorLatinTip");
        Latin.Click += (_, _) => Transform(SmsTextStyle.ToLatin);

        Fields.Name = prefix + "Fields";
        Fields.Width = 170;
        Fields.Margin = new Padding(12, 3, 3, 3);
        Fields.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        Fields.Properties.NullText = IntegrationText.Get("SmsEditorFields");
        Fields.AccessibleName = IntegrationText.Get("SmsEditorFields");
        Fields.ToolTip = IntegrationText.Get("SmsEditorFieldsTip");
        Fields.Properties.Items.AddRange(new object[]
        {
            new SmsField("{AdSoyad}", IntegrationText.Get("SmsFieldName")),
            new SmsField("{CariKodu}", IntegrationText.Get("SmsFieldCode")),
            new SmsField("{Borc}", IntegrationText.Get("SmsFieldDebt")),
            new SmsField("{Gun}", IntegrationText.Get("SmsFieldDays")),
            new SmsField("{Ofis}", IntegrationText.Get("SmsFieldOffice")),
            new SmsField("{DogumGunu}", IntegrationText.Get("SmsFieldBirthday")),
            new SmsField("{DogumTarihi}","Doğum tarihi"),
            new SmsField("{GecikenTaksitTutari}", "Geciken taksit tutarı"),
            new SmsField("{GecikenTaksitSayisi}", "Geciken taksit sayısı"),
            new SmsField("{TaksitParaBirimi}", "Taksit para birimi")
        });
        Fields.SelectedIndexChanged += (_, _) =>
        {
            if (Fields.SelectedItem is SmsField field)
            {
                Insert(field.Placeholder);
                BeginInvokeIfReady(() => Fields.EditValue = null);
            }
        };

        FlowLayoutPanel toolbar = new()
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 2), Name = prefix + "EditorToolbar"
        };
        toolbar.Controls.AddRange([Bold, Plain, Latin, Fields]);

        memo.Dock = DockStyle.Fill;
        memo.Margin = new Padding(3, 2, 3, 2);
        memo.Properties.Appearance.Font = new Font("Segoe UI", 10.5f);
        memo.Properties.ScrollBars = ScrollBars.Vertical;
        memo.EditValueChanged += (_, _) => UpdateInfo();

        info.Name = prefix + "EditorInfo";
        info.AutoSizeMode = LabelAutoSizeMode.Vertical;
        info.Dock = DockStyle.Fill;
        info.Margin = new Padding(3, 2, 3, 2);
        info.Appearance.ForeColor = Color.DimGray;

        sample.Name = prefix + "Sample";
        sample.AutoSizeMode = LabelAutoSizeMode.Vertical;
        sample.Dock = DockStyle.Fill;
        sample.Padding = new Padding(10, 6, 10, 6);
        sample.Margin = new Padding(3, 4, 3, 2);
        sample.Appearance.BackColor = SampleBack;
        sample.Appearance.ForeColor = Color.FromArgb(30, 30, 30);
        sample.Appearance.Options.UseBackColor = true;
        sample.Appearance.TextOptions.WordWrap = DevExpress.Utils.WordWrap.Wrap;
        sample.Visible = false;

        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(memo, 0, 1);
        layout.Controls.Add(info, 0, 2);
        layout.Controls.Add(sample, 0, 3);
        Controls.Add(layout);
        UpdateInfo();
    }

    internal MemoEdit Memo { get; }

    internal void SetPaymentFields(bool enabled)
    {
        Fields.EditValue = null;
        foreach (SmsField field in Fields.Properties.Items.Cast<object>().OfType<SmsField>()
            .Where(field => SmsDraftService.PaymentPlaceholders.Contains(field.Placeholder)).ToArray())
            Fields.Properties.Items.Remove(field);
        if (enabled) Fields.Properties.Items.AddRange(new object[]
        {
            new SmsField("{OdemeTutari}", "Ödeme tutarı"), new SmsField("{ParaBirimi}", "Ödeme para birimi"),
            new SmsField("{OdemeTarihi}", "Ödeme tarihi"), new SmsField("{OdemeBelgeNo}", "Ödeme belge no")
        });
    }

    internal SimpleButton Bold { get; } = new();

    internal SimpleButton Plain { get; } = new();

    internal SimpleButton Latin { get; } = new();

    internal ComboBoxEdit Fields { get; } = new();

    /// <summary>Shows a message from the editor (for example a too-long result) in the owner's status line.</summary>
    internal Action<string>? Report { get; set; }

    /// <summary>Gets the measured length of the current text.</summary>
    internal SmsTextInfo TextInfo { get; private set; } = SmsTextInfo.Analyze("");

    /// <summary>
    /// Shows how the message looks for one customer, or a problem with the text when <paramref name="warning"/> is set;
    /// an empty text hides the box.
    /// </summary>
    internal void ShowSample(string text, bool warning = false)
    {
        sample.Text = text.Length == 0 ? "" : warning ? text : IntegrationText.Format("SmsEditorSample", text);
        sample.Appearance.BackColor = warning ? WarningBack : SampleBack;
        sample.Visible = text.Length > 0;
        IsWarning = warning && text.Length > 0;
    }

    /// <summary>Gets the text shown under the editor (used by tests).</summary>
    internal string SampleText => sample.Visible ? sample.Text : "";

    /// <summary>Gets whether the box under the editor shows a problem instead of a sample.</summary>
    internal bool IsWarning { get; private set; }

    private static readonly Color SampleBack = Color.FromArgb(220, 248, 198);
    private static readonly Color WarningBack = Color.FromArgb(255, 228, 225);

    /// <summary>
    /// Inserts text at the caret, replacing the selection.
    /// </summary>
    internal void Insert(string text)
    {
        if (Memo.Properties.ReadOnly || !Memo.Enabled) return;
        Memo.SelectedText = text;
    }

    internal void SetReadOnly(bool readOnly)
    {
        Memo.Properties.ReadOnly = readOnly;
        Bold.Enabled = Plain.Enabled = Latin.Enabled = Fields.Enabled = !readOnly;
    }

    /// <summary>
    /// Applies a conversion to the selection, or to the whole text when nothing is selected, and keeps the result selected.
    /// </summary>
    internal void Transform(Func<string, string> transform)
    {
        if (Memo.Properties.ReadOnly || !Memo.Enabled) return;
        string current = Memo.Text ?? "";
        int start = Math.Clamp(Memo.SelectionStart, 0, current.Length);
        int length = Math.Clamp(Memo.SelectionLength, 0, current.Length - start);
        if (length == 0)
        {
            start = 0;
            length = current.Length;
        }
        // Never split a bold letter (a surrogate pair) at the selection edges.
        if (start > 0 && start < current.Length && char.IsLowSurrogate(current[start])) { start--; length++; }
        int end = start + length;
        if (end < current.Length && char.IsLowSurrogate(current[end])) length++;
        string replaced = transform(current.Substring(start, length));
        string result = current[..start] + replaced + current[(start + length)..];
        if (Memo.Properties.MaxLength > 0 && result.Length > Memo.Properties.MaxLength)
        {
            Report?.Invoke(IntegrationText.Format("SmsEditorTooLong", Memo.Properties.MaxLength));
            return;
        }
        Memo.Text = result;
        Memo.SelectionStart = start;
        Memo.SelectionLength = replaced.Length;
    }

    private void UpdateInfo()
    {
        TextInfo = SmsTextInfo.Analyze(Memo.Text);
        string encoding = IntegrationText.Format("SmsEncoding" + TextInfo.Encoding, TextInfo.SingleLimit, TextInfo.PartLimit);
        info.Text = IntegrationText.Format("SmsEditorInfo", TextInfo.Characters, TextInfo.Parts, encoding);
    }

    private static void ConfigureButton(SimpleButton button, string name, string textKey, string tipKey)
    {
        button.Name = name;
        button.Text = IntegrationText.Get(textKey);
        button.ToolTip = IntegrationText.Get(tipKey);
        button.AccessibleName = IntegrationText.Get(textKey);
        button.AutoSize = true;
        button.MinimumSize = new Size(0, 26);
        button.Margin = new Padding(2, 3, 4, 2);
    }

    private void BeginInvokeIfReady(Action action)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
        else action();
    }
}
