using System.Text.Json;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private MessageTemplateStore templateStore = new();
    private CustomTemplateStore customTemplateStore = new();
    private TemplateScheduleStore templateScheduleStore = new();
    private readonly Dictionary<string, string> templates = [];
    private readonly Dictionary<string, TemplateSchedule> templateSchedules = new(StringComparer.Ordinal);
    private readonly List<CustomTemplate> customTemplates = [];
    private Task? templateLoading;
    private bool templatesLoaded;
    private void MarkTemplatesUnsaved()
    {
        templateChangesPending=true;
        tabStatus["Templates"].Text=GetText("IntegrationUnsaved");
    }
    // Set when a saved template file could not be read (locked or no access): the screen then shows defaults or an
    // empty list, and saving that would overwrite the user's own templates.
    private bool templateFilesUnreadable;

    private readonly ListBoxControl templateList = new();
    private readonly TextEdit templateName = new();
    private readonly MemoEdit templateEditor = new();
    private SmsMessageEditor templateTextEditor = null!;
    private readonly SimpleButton templateNew = new();
    private readonly SimpleButton templateCopy = new();
    private readonly SimpleButton templateDelete = new();
    private readonly SimpleButton templateSave = new();
    private readonly SimpleButton templateReset = new();
    private readonly SimpleButton templateRestore = new();
    private readonly DateEdit templateSendDate = new();
    private readonly SpinEdit templateRepeatDays = new();
    private readonly LabelControl templateScheduleHint = new();
    private bool templatePopulating;
    /// <summary>The user's templates renamed since the last save: saved name → new name.</summary>
    private readonly Dictionary<string, string> templateRenames = [];

    private enum TemplateKind { Category, Custom, Preset }

    /// <summary>One row of the template list: a category template, one of the user's own templates, or a read-only preset.</summary>
    private sealed class TemplateEntry(TemplateKind kind, string name, string text, MessageCategory? category = null)
    {
        internal TemplateKind Kind { get; } = kind;
        internal MessageCategory? Category { get; } = category;
        internal string Name { get; set; } = name;
        internal string Text { get; set; } = text;

        public override string ToString() => IntegrationText.Format(Kind switch
        {
            TemplateKind.Category => "TemplateChoiceCategory",
            TemplateKind.Custom => "TemplateChoiceCustom",
            _ => "TemplateChoicePreset"
        }, Name);
    }

    /// <summary>Test hook: keeps the template files out of the user's profile.</summary>
    internal void UseTemplateStores(MessageTemplateStore categoryStore, CustomTemplateStore customStore)
    {
        templateStore = categoryStore;
        customTemplateStore = customStore;
        templateScheduleStore = new TemplateScheduleStore(Path.Combine(Path.GetDirectoryName(categoryStore.FilePath)!, "template-schedules.json"));
        reminderStore = new ReminderSettingsStore(Path.Combine(Path.GetDirectoryName(categoryStore.FilePath)!, "reminder-settings.json"));
        automaticPlanStore = new AutomaticSmsPlanStore(Path.Combine(Path.GetDirectoryName(categoryStore.FilePath)!, "automatic-sms-plans.json"));
        reminderRuns = new ReminderRunStore(Path.GetDirectoryName(categoryStore.FilePath)!);
    }

    /// <summary>Gets the load of the saved templates (used by tests).</summary>
    internal Task TemplatesCompletion => templateLoading ?? Task.CompletedTask;

    private Control CreateTemplatesTab()
    {
        templateList.Name = "templateList";
        templateList.Dock = DockStyle.Fill;
        templateList.SelectedIndexChanged += (_, _) => ShowSelectedTemplate();
        templateName.Name = "templateName";
        templateName.Properties.MaxLength = CustomTemplateStore.MaxNameLength;
        templateName.Width = 340;
        templateName.AccessibleName = GetText("TemplateName");
        templateName.EditValueChanged += (_, _) => RenameSelectedTemplate();
        templateEditor.Name = "templateEditor";
        templateEditor.Properties.MaxLength = 1000;
        templateEditor.AccessibleName = GetText("DatabaseTemplate");
        templateEditor.EditValueChanged += (_, _) => TemplateTextChanged();
        templateTextEditor = new SmsMessageEditor(templateEditor, "template") { Dock = DockStyle.Fill };
        templateTextEditor.Report = text => tabStatus["Templates"].Text = text;

        ConfigureToolbarButton(templateNew, "templateNew", "TemplateNew", "Templates");
        templateNew.Text = "+ " + GetText("TemplateNew");
        ConfigureToolbarButton(templateCopy, "templateCopy", "TemplateCopy", "Templates");
        ConfigureToolbarButton(templateDelete, "templateDelete", "TemplateDelete", "Exit");
        templateDelete.Text = "− " + GetText("TemplateDelete");
        ConfigureToolbarButton(templateSave, "templateSave", "TemplateSave", "Ready");
        ConfigureToolbarButton(templateReset, "templateReset", "TemplateReset", "Templates");
        ConfigureToolbarButton(templateRestore, "templateRestore", "TemplateRestoreDeleted", "Templates");
        templateRestore.Click += (_, _) =>
        {
            foreach (string key in templates.Where(pair => pair.Value == "").Select(pair => pair.Key).ToArray())
                templates.Remove(key);
            RebuildTemplateList();
            MarkTemplatesUnsaved();
        };
        templateSave.Appearance.FontStyleDelta = FontStyle.Bold;
        templateNew.Click += (_, _) => AddCustomTemplate(GetText("TemplateNewName"), GetText("TemplateNewText"));
        templateCopy.Click += (_, _) =>
        {
            if (templateList.SelectedItem is TemplateEntry entry) AddCustomTemplate(IntegrationText.Format("TemplateCopyName", entry.Name), entry.Text);
        };
        templateDelete.Click += (_, _) => DeleteSelectedTemplate();
        templateSave.Click += async (_, _) => await SaveTemplatesAsync();
        templateReset.Click += (_, _) =>
        {
            if (templateList.SelectedItem is TemplateEntry { Kind: TemplateKind.Category, Category: { } category })
            {
                templateEditor.Text = MessageTemplateStore.DefaultFor(category);
            }
        };

        LabelControl help = new()
        {
            Text = IntegrationText.Format("TemplateHelp", string.Join(", ", SmsDraftService.Placeholders)),
            AutoSizeMode = LabelAutoSizeMode.Vertical, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3, 6, 3, 6)
        };
        LabelControl nameLabel = new() { Text = GetText("TemplateName"), Margin = new Padding(3, 9, 6, 3) };
        FlowLayoutPanel nameRow = CreateToolbar(nameLabel, templateName);

        // The user's own templates carry the date and the day count automatic plans follow.
        templateSendDate.Name = "templateSendDate";
        ConfigureReportDate(templateSendDate,"templateSendDate");
        templateSendDate.Width = 150;
        templateSendDate.Margin = new Padding(3, 5, 3, 3);
        templateSendDate.AccessibleName = GetText("TemplateSendDate");
        templateSendDate.Properties.NullText = GetText("TemplateNoDate");
        templateSendDate.Properties.AllowNullInput = DevExpress.Utils.DefaultBoolean.True;
        templateSendDate.Properties.DisplayFormat.FormatType = DevExpress.Utils.FormatType.DateTime;
        templateSendDate.Properties.DisplayFormat.FormatString = "dd.MM.yyyy";
        templateSendDate.Properties.EditFormat.FormatType = DevExpress.Utils.FormatType.DateTime;
        templateSendDate.Properties.EditFormat.FormatString = "dd.MM.yyyy";
        templateSendDate.EditValueChanged += (_, _) => TemplateScheduleChanged();
        templateRepeatDays.Name = "templateRepeatDays";
        templateRepeatDays.Width = 80;
        templateRepeatDays.Margin = new Padding(3, 5, 3, 3);
        templateRepeatDays.AccessibleName = GetText("TemplateRepeatDays");
        templateRepeatDays.Properties.IsFloatValue = false;
        templateRepeatDays.Properties.MinValue = 0;
        templateRepeatDays.Properties.MaxValue = CustomTemplateStore.MaxRepeatDays;
        templateRepeatDays.EditValue = 0m;
        templateRepeatDays.EditValueChanged += (_, _) => TemplateScheduleChanged();
        templateScheduleHint.Name = "templateScheduleHint";
        templateScheduleHint.Margin = new Padding(6, 9, 3, 3);
        templateScheduleHint.Appearance.ForeColor = Color.DimGray;
        FlowLayoutPanel scheduleRow = CreateToolbar(
            new LabelControl { Text = GetText("TemplateSendDate"), Margin = new Padding(3, 9, 6, 3) }, templateSendDate,
            new LabelControl { Text = GetText("TemplateRepeatDays"), Margin = new Padding(15, 9, 6, 3) }, templateRepeatDays,
            templateScheduleHint);
        GroupControl editorGroup = Section("templateEditorSection", "TemplateEditorTitle", [nameRow, scheduleRow, templateTextEditor]);
        GroupControl listGroup = Section("templateListSection", "TemplateListTitle", [CreateToolbar(templateNew, templateDelete), templateList]);

        SplitContainerControl split = new() { Dock = DockStyle.Fill, Horizontal = true, SplitterPosition = 320, MinimumSize = new Size(0, 340) };
        split.Panel1.Controls.Add(listGroup);
        split.Panel2.Controls.Add(editorGroup);

        Control layout = CreateTabLayout("Templates", help,
            CreateToolbar(templateCopy, templateSave, templateReset, templateRestore), split);
        tabStatus["Templates"].Text = GetText("TemplateReady");
        RebuildTemplateList();

        return layout;
    }

    private Task EnsureTemplatesLoadedAsync() => templateLoading ??= LoadTemplatesAsync();

    private async Task LoadTemplatesAsync()
    {
        if (templatesLoaded)
        {
            return;
        }
        try
        {
            IReadOnlyDictionary<string, string> loaded = await templateStore.LoadAsync();
            if (IsDisposed) return;
            foreach ((string key, string template) in loaded)
            {
                templates[key] = template;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // A file that is not valid JSON is set aside by the store before it is replaced, so saving stays allowed.
            templateFilesUnreadable = true;
            if (IsDisposed) return;
            foreach (MessageCategory category in MessageCategory.WithTemplates)
            {
                templates[category.Key] = MessageTemplateStore.DefaultFor(category);
            }
            tabStatus["Templates"].Text = GetText("TemplateLoadError");
        }
        try
        {
            IReadOnlyList<CustomTemplate> own = await customTemplateStore.LoadAsync();
            if (IsDisposed) return;
            customTemplates.Clear();
            customTemplates.AddRange(own);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            templateFilesUnreadable = true;
            if (IsDisposed) return;
            tabStatus["Templates"].Text = GetText("TemplateLoadError");
        }
        try
        {
            IReadOnlyDictionary<string, TemplateSchedule> schedules = await templateScheduleStore.LoadAsync();
            if (IsDisposed) return;
            templateSchedules.Clear();
            foreach ((string key, TemplateSchedule schedule) in schedules) templateSchedules[key] = schedule;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            templateFilesUnreadable = true;
            if (IsDisposed) return;
            tabStatus["Templates"].Text = GetText("TemplateLoadError");
        }
        templatesLoaded = true;
        RebuildTemplateList();
        CustomerCategoryChanged(null, EventArgs.Empty);
        RefreshTemplatePickers();
        UpdateComposerControls(singleSms);
        UpdateComposerControls(bulkSms);
    }

    private static string EntryKey(TemplateEntry entry) => $"{entry.Kind}:{entry.Category?.Key ?? entry.Name}";

    /// <summary>
    /// Fills the list from the category templates, the user's templates and the presets, keeping the selection.
    /// </summary>
    private void RebuildTemplateList(string? selectKey = null)
    {
        selectKey ??= templateList.SelectedItem is TemplateEntry selected ? EntryKey(selected) : null;
        List<TemplateEntry> entries = [];
        foreach (MessageCategory category in MessageCategory.WithTemplates)
        {
            string text = templates.TryGetValue(category.Key, out string? saved) ? saved : MessageTemplateStore.DefaultFor(category);
            if (text.Length == 0) continue;
            entries.Add(new TemplateEntry(TemplateKind.Category, category.Name, text, category));
        }
        entries.AddRange(customTemplates.Select(template => new TemplateEntry(TemplateKind.Custom, template.Name, template.Text)));
        entries.AddRange(SmsPresets.All.Where(preset => !templates.ContainsKey(MessageTemplateStore.PresetKey(preset.Name)))
            .Select(preset => new TemplateEntry(TemplateKind.Preset, preset.Name, preset.Text)));

        templatePopulating = true;
        try
        {
            templateList.BeginUpdate();
            templateList.Items.Clear();
            templateList.Items.AddRange(entries.ToArray());
            templateList.EndUpdate();
            int index = selectKey is null ? 0 : Math.Max(0, entries.FindIndex(entry => EntryKey(entry) == selectKey));
            templateList.SelectedIndex = entries.Count == 0 ? -1 : index;
        }
        finally
        {
            templatePopulating = false;
        }
        ShowSelectedTemplate();
        templateRestore.Enabled = templates.Any(pair => pair.Value == "");
    }

    private int CustomIndex(TemplateEntry entry)
        => entry.Kind == TemplateKind.Custom ? templateList.Items.Cast<TemplateEntry>().TakeWhile(item => item != entry)
            .Count(item => item.Kind == TemplateKind.Custom) : -1;

    private void ShowSelectedTemplate()
    {
        if (templatePopulating) return;
        if (templateList.SelectedItem is not TemplateEntry entry)
        {
            templatePopulating = true;
            try
            {
                templateName.Text = templateEditor.Text = "";
                ShowTemplateSchedule(null);
            }
            finally { templatePopulating = false; }
            templateName.Properties.ReadOnly = true;
            templateTextEditor.SetReadOnly(true);
            templateDelete.Enabled = templateCopy.Enabled = templateReset.Enabled = false;
            return;
        }
        templatePopulating = true;
        try
        {
            templateName.Text = entry.Name;
            templateName.Properties.ReadOnly = entry.Kind != TemplateKind.Custom;
            templateEditor.Text = entry.Text;
            templateTextEditor.SetReadOnly(entry.Kind == TemplateKind.Preset);
            ShowTemplateSchedule(entry);
        }
        finally
        {
            templatePopulating = false;
        }
        templateDelete.Enabled = templateCopy.Enabled = true;
        templateReset.Enabled = entry.Kind == TemplateKind.Category;
        UpdateTemplateSample();
    }

    /// <summary>The date and day count of a category or user template; read-only presets have none.</summary>
    private TemplateSchedule? ScheduleOf(TemplateEntry? entry) => entry switch
    {
        { Category: { } category } => templateSchedules.GetValueOrDefault(category.Key) ?? TemplateSchedule.None,
        { Kind: TemplateKind.Custom } when CustomIndex(entry) is >= 0 and int index
            => new TemplateSchedule(customTemplates[index].SendDate, customTemplates[index].RepeatDays),
        _ => null
    };

    private void ShowTemplateSchedule(TemplateEntry? entry)
    {
        TemplateSchedule? schedule = ScheduleOf(entry);
        templateSendDate.EditValue = schedule?.SendDate is { } date ? date.ToDateTime(TimeOnly.MinValue) : null;
        templateRepeatDays.EditValue = (decimal)(schedule?.RepeatDays ?? 0);
        templateSendDate.Enabled = templateRepeatDays.Enabled = schedule is not null;
        string? hint = entry switch
        {
            null => null,
            { Category: null } => schedule is null ? "TemplateScheduleCustomOnly" : "TemplateScheduleHint",
            { Category.Key: "Overdue" } => "TemplateScheduleOverdueHint",
            { Category.Kind: MessageCategoryKind.DueRange } => "TemplateScheduleDueHint",
            _ => "TemplateScheduleHint"
        };
        templateScheduleHint.Text = hint is null ? "" : GetText(hint);
        if (entry?.Category?.Kind == MessageCategoryKind.Campaign)
            templateScheduleHint.Text = GetText("CampaignHelp") + Environment.NewLine + templateScheduleHint.Text;
    }

    private void TemplateScheduleChanged()
    {
        if (templatePopulating || templateList.SelectedItem is not TemplateEntry entry) return;
        TemplateSchedule schedule = new(templateSendDate.EditValue is DateTime date ? DateOnly.FromDateTime(date) : null,
            (int)templateRepeatDays.Value);
        if (entry.Category is { } category)
        {
            if (schedule.IsSet) templateSchedules[category.Key] = schedule;
            else templateSchedules.Remove(category.Key);
        }
        else if (CustomIndex(entry) is >= 0 and int index)
        {
            customTemplates[index] = customTemplates[index] with { SendDate = schedule.SendDate, RepeatDays = schedule.RepeatDays };
        }
        else return;
        MarkTemplatesUnsaved();
    }

    private void UpdateTemplateSample()
    {
        string text = templateEditor.Text ?? "";
        if (text.Trim().Length == 0)
        {
            templateTextEditor.ShowSample("");
            return;
        }
        try
        {
            string preview=SmsDraftService.PaymentPlaceholders.Any(field=>text.Contains(field,StringComparison.Ordinal))
                ? SmsDraftService.RenderPayment(SampleRecipient,text,350,"TRY",DateTime.Today,"Örnek ödeme")
                : SmsDraftService.Render(SampleRecipient,text);
            templateTextEditor.ShowSample(IntegrationText.Format("SmsSampleWithExample",preview));
        }
        catch (ArgumentException)
        {
            templateTextEditor.ShowSample(GetText("SmsTemplateInvalid"), warning: true);
        }
    }

    private void TemplateTextChanged()
    {
        UpdateTemplateSample();
        if (templatePopulating || templateList.SelectedItem is not TemplateEntry entry || entry.Kind == TemplateKind.Preset)
        {
            return;
        }
        entry.Text = templateEditor.Text;
        if (entry.Category is { } category)
        {
            templates[category.Key] = entry.Text;
            if (customerCategory.SelectedItem is MessageCategory current && current.Key == category.Key && !customerTemplateEdited)
            {
                templatePopulating = true;
                try { customerTemplate.Text = entry.Text; }
                finally { templatePopulating = false; }
            }
        }
        else if (CustomIndex(entry) is >= 0 and int index)
        {
            customTemplates[index] = customTemplates[index] with { Text = entry.Text };
        }
        MarkTemplatesUnsaved();
    }

    private void RenameSelectedTemplate()
    {
        if (templatePopulating || templateList.SelectedItem is not TemplateEntry { Kind: TemplateKind.Custom } entry
            || CustomIndex(entry) is not (>= 0 and int index))
        {
            return;
        }
        // Remember saved name → new name, so plans and screens linked to the template follow it once it is saved.
        string previous = customTemplates[index].Name;
        string? origin = templateRenames.FirstOrDefault(pair => CustomTemplateStore.SameName(pair.Value, previous)).Key;
        templateRenames[origin ?? previous] = templateName.Text.Trim();
        entry.Name = templateName.Text;
        customTemplates[index] = customTemplates[index] with { Name = templateName.Text };
        templateList.Refresh();
        MarkTemplatesUnsaved();
    }

    private string UniqueTemplateName(string name)
    {
        string candidate = name.Length > CustomTemplateStore.MaxNameLength ? name[..CustomTemplateStore.MaxNameLength] : name;
        for (int number = 2; customTemplates.Any(template => CustomTemplateStore.SameName(template.Name, candidate)); number++)
        {
            string suffix = $" ({number})";
            candidate = (name.Length + suffix.Length > CustomTemplateStore.MaxNameLength
                ? name[..(CustomTemplateStore.MaxNameLength - suffix.Length)] : name) + suffix;
        }

        return candidate;
    }

    private void AddCustomTemplate(string name, string text)
    {
        if (customTemplates.Count >= CustomTemplateStore.MaxTemplates)
        {
            tabStatus["Templates"].Text = IntegrationText.Format("CustomTemplateLimit", CustomTemplateStore.MaxTemplates);
            return;
        }
        CustomTemplate template = new(UniqueTemplateName(name), text);
        customTemplates.Add(template);
        RebuildTemplateList($"{TemplateKind.Custom}:{template.Name}");
        MarkTemplatesUnsaved();
        templateName.Focus();
        templateName.SelectAll();
    }

    private void DeleteSelectedTemplate()
    {
        if (templateList.SelectedItem is not TemplateEntry entry
            || !ConfirmReplace(IntegrationText.Format("TemplateDeleteConfirm", entry.Name), GetText("Templates")))
        {
            return;
        }
        int listIndex = templateList.SelectedIndex;
        if (entry.Kind == TemplateKind.Custom) customTemplates.RemoveAt(CustomIndex(entry));
        else templates[entry.Category?.Key ?? MessageTemplateStore.PresetKey(entry.Name)] = "";
        RebuildTemplateList();
        templateList.SelectedIndex = Math.Min(listIndex, templateList.ItemCount - 1);
        MarkTemplatesUnsaved();
    }

    private async Task SaveTemplatesAsync()
    {
        templateSave.Enabled = false;
        try
        {
            if (templateFilesUnreadable)
            {
                tabStatus["Templates"].Text = GetText("TemplateSaveBlocked");
                return;
            }
            CustomTemplateStore.Validate(customTemplates);
            await templateStore.SaveAsync(templates);
            await customTemplateStore.SaveAsync(customTemplates);
            await templateScheduleStore.SaveAsync(templateSchedules);
            if (templateList.SelectedItem is TemplateEntry { Category.Key: "Campaign" }
                && templates.TryGetValue("Campaign", out string? campaignTemplate) && !string.IsNullOrWhiteSpace(campaignTemplate))
                await reminderStore.UpdateAsync(current => current with { TuesdayCampaignTemplate = campaignTemplate });
            Dictionary<string, string> renames = new(templateRenames);
            templateRenames.Clear();
            string? planError = await FollowRenamedTemplatesAsync(renames);
            templateChangesPending=false;
            RebuildTemplateList();
            tabStatus["Templates"].Text = planError ?? GetText("TemplateSaved");
            customerTemplateEdited = false;
            CustomerCategoryChanged(null, EventArgs.Empty);
            RefreshTemplatePickers(renames);
        }
        catch (ArgumentException exception) { tabStatus["Templates"].Text = exception.Message; }
        catch (IOException) { tabStatus["Templates"].Text = GetText("DatabaseStorageError"); }
        catch (UnauthorizedAccessException) { tabStatus["Templates"].Text = GetText("DatabaseStorageError"); }
        catch (JsonException) { tabStatus["Templates"].Text = GetText("ReminderSettingsLoadError"); }
        finally { if (!IsDisposed) templateSave.Enabled = true; }
    }

    /// <summary>
    /// Points automatic plans tied to a renamed template at its new name. Returns an error text when the plans could not be
    /// updated; the templates themselves are already saved then.
    /// </summary>
    private async Task<string?> FollowRenamedTemplatesAsync(IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0) return null;
        try
        {
            IReadOnlyList<AutomaticSmsPlan> plans = await automaticPlanStore.LoadAsync();
            if (PlanTemplates.Renamed(plans, renames) is { } updated) await automaticPlanStore.SaveAsync(updated);
            await reminderStore.UpdateAsync(current=>current with{
                PaymentThanksTemplateKey=PlanTemplates.Renamed(current.PaymentThanksTemplateKey,renames)??""
            });
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or InvalidDataException)
        {
            return GetText("TemplateSavedPlansNotRenamed");
        }
    }

    /// <summary>
    /// Saves a message as one of the user's templates (replacing one with the same name after asking) and returns the status text.
    /// </summary>
    private async Task<string> SaveCustomTemplateAsync(string name, string text)
    {
        await EnsureTemplatesLoadedAsync();
        if (templateFilesUnreadable)
        {
            return GetText("TemplateSaveBlocked");
        }
        int existing = customTemplates.FindIndex(template => CustomTemplateStore.SameName(template.Name, name));
        if (existing >= 0 && !ConfirmReplace(IntegrationText.Format("TemplateOverwrite", name), GetText("Templates")))
        {
            return GetText("TemplateNotSaved");
        }
        List<CustomTemplate> updated = [.. customTemplates];
        if (existing >= 0) updated[existing] = updated[existing] with { Text = text };
        else updated.Add(new CustomTemplate(name, text));
        try
        {
            await customTemplateStore.SaveAsync(updated);
        }
        catch (ArgumentException exception) { return exception.Message; }
        catch (IOException) { return GetText("DatabaseStorageError"); }
        catch (UnauthorizedAccessException) { return GetText("DatabaseStorageError"); }
        customTemplates.Clear();
        customTemplates.AddRange(updated);
        RebuildTemplateList();
        RefreshTemplatePickers();

        return IntegrationText.Format("TemplateSavedAs", name);
    }
}
