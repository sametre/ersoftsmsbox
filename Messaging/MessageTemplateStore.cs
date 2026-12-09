using System.Text.Json;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// Stores one SMS template per message category in %LocalAppData%\ERSoftSMSBox\templates.json.
/// Defaults follow the wording of the saved reminder.
/// </summary>
public sealed class MessageTemplateStore
{
    internal const string LegacyDueDefault="Sayın {AdSoyad}, {Ofis} mağazamıza {Gun} günden beri ödeme yapılmamıştır. Toplam bakiyeniz {Borc} TL'dir. Lütfen 15 gün içinde gecikmiş borcunuzu ödeyiniz.";
    private readonly string filePath;
    internal string FilePath => filePath;
    internal static string PresetKey(string name) => "Preset:" + name;
    private static bool IsPresetKey(string key) => SmsPresets.All.Any(preset => PresetKey(preset.Name) == key);

    /// <summary>
    /// Creates a store at the default location.
    /// </summary>
    public MessageTemplateStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ERSoftSMSBox", "templates.json"))
    {
    }

    /// <summary>
    /// Creates a store at a custom path (used by tests).
    /// </summary>
    public MessageTemplateStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.filePath = filePath;
    }

    /// <summary>
    /// Gets the built-in template for a category.
    /// </summary>
    public static string DefaultFor(MessageCategory category)
    {
        ArgumentNullException.ThrowIfNull(category);
        if(category.Key=="PaymentThanks")return PaymentThanksPlanner.DefaultTemplate;
        if(category.Key=="LegalOverdue")return "Sayın {AdSoyad}, {Ofis} kaydınızda avukat takibindeki geciken taksit tutarı {GecikenTaksitTutari} {TaksitParaBirimi} olarak görünmektedir. Bilgi ve ödeme için mağazamızla iletişime geçebilirsiniz.";
        if(category.Key=="ExecutionOverdue")return "Sayın {AdSoyad}, {Ofis} kaydınızda icra takibindeki geciken taksit tutarı {GecikenTaksitTutari} {TaksitParaBirimi} olarak görünmektedir. Güncel ödeme bilgisi için mağazamızla iletişime geçebilirsiniz.";

        return category.Kind switch
        {
            MessageCategoryKind.Birthday => IntegrationText.Get("TemplateDefaultBirthday"),
            MessageCategoryKind.DueRange => IntegrationText.Get("TemplateDefaultDue"),
            _ => IntegrationText.Get("TemplateDefaultGeneral")
        };
    }

    /// <summary>
    /// Loads saved templates merged over the defaults for every category that carries a template.
    /// A value this version cannot use is skipped without affecting the others.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> LoadAsync(CancellationToken cancellationToken = default)
    {
        Dictionary<string, string> templates = MessageCategory.WithTemplates.ToDictionary(category => category.Key, DefaultFor, StringComparer.Ordinal);
        if (await UserDataFile.ReadAsync(filePath, JsonValueKind.Object, cancellationToken).ConfigureAwait(false) is not { } saved)
        {
            return templates;
        }
        foreach (JsonProperty property in saved.EnumerateObject())
        {
            if (IsKnownKey(property.Name) && property.Value.ValueKind == JsonValueKind.String
                && property.Value.GetString() is { } template
                && (template.Length == 0 || !string.IsNullOrWhiteSpace(template) && template.Length <= 1000))
            {
                templates[property.Name] = template==LegacyDueDefault && MessageCategory.WithTemplates.Any(category=>category.Key==property.Name && category.Kind==MessageCategoryKind.DueRange)
                    ? DefaultFor(MessageCategory.Find(property.Name)) : template;
            }
        }

        return templates;
    }

    /// <summary>
    /// Whether this version shows the key on the template screen; other saved keys belong to another version.
    /// </summary>
    private static bool IsKnownKey(string key)
        => MessageCategory.WithTemplates.Any(category => category.Key == key) || IsPresetKey(key);

    /// <summary>
    /// Validates and saves the templates atomically. Saved entries this version does not know, for example from
    /// another version of the application, are written back unchanged so that they are never lost.
    /// </summary>
    public async Task SaveAsync(IReadOnlyDictionary<string, string> templates, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(templates);
        Dictionary<string, string> valid = [];
        foreach ((string key, string template) in templates)
        {
            // An empty value is a persistent deletion marker; missing keys retain legacy defaults.
            if (template == "")
            {
                if (!IsPresetKey(key)) MessageCategory.Find(key);
                valid[key] = "";
                continue;
            }
            MessageCategory category = MessageCategory.Find(key);
            SmsDraftService.ValidateTemplate(template);
            valid[category.Key] = template;
        }
        JsonElement? existing = await UserDataFile.ReadBeforeReplaceAsync(filePath, JsonValueKind.Object, cancellationToken).ConfigureAwait(false);
        await UserDataFile.WriteAsync(filePath, writer =>
        {
            writer.WriteStartObject();
            foreach ((string key, string template) in valid)
            {
                writer.WriteString(key, template);
            }
            if (existing is { } previous)
            {
                foreach (JsonProperty property in previous.EnumerateObject())
                {
                    if (!IsKnownKey(property.Name) && !valid.ContainsKey(property.Name))
                    {
                        property.WriteTo(writer);
                    }
                }
            }
            writer.WriteEndObject();
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
    }
}
