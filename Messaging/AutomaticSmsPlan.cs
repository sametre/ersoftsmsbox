using System.Text.Json;
using System.Text.Json.Serialization;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

public enum SmsBalanceFilter { Zero, Positive, Any }

public sealed record AutomaticSmsPlan
{
    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public string DatabaseScope { get; init; } = "";
    public string[] OfficeCodes { get; init; } = [];
    public bool AllOffices { get; init; } = true;
    public string CategoryKey { get; init; } = "AllCustomers";
    public SmsBalanceFilter Balance { get; init; } = SmsBalanceFilter.Zero;
    public string Template { get; init; } = "";
    public TimeOnly StartTime { get; init; } = new(10, 0);
    public TimeOnly EndTime { get; init; } = new(18, 0);
    public int RepeatDays { get; init; } = 3;
    /// <summary>
    /// The template the plan follows (see <see cref="PlanTemplates"/>); when set, the template's current text, and for the
    /// user's own templates its date and day count, are used each time the plan runs. Null: the plan's own text.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TemplateKey { get; init; }
    public override string ToString() => (Enabled ? "● " : "○ ") + Name;

    public void Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 100 || string.IsNullOrWhiteSpace(DatabaseScope)
            || OfficeCodes is null || !AllOffices && OfficeCodes.Length == 0
            || OfficeCodes.Any(code => string.IsNullOrWhiteSpace(code) || code.Length > 50)
            || !Enum.IsDefined(Balance) || RepeatDays is < 1 or > 365 || StartTime >= EndTime
            || StartTime.Ticks % TimeSpan.TicksPerMinute != 0 || EndTime.Ticks % TimeSpan.TicksPerMinute != 0
            || TemplateKey is not null && !PlanTemplates.CanLink(TemplateKey))
            throw new ArgumentException(IntegrationText.Get("AutomaticPlanInvalid"));
        MessageCategoryKind kind = MessageCategory.Find(CategoryKey).Kind;
        if (kind == MessageCategoryKind.MissingPhone)
            throw new ArgumentException(IntegrationText.Get("AutomaticPlanInvalid"));
        if (kind == MessageCategoryKind.DueRange && Balance == SmsBalanceFilter.Zero)
            throw new ArgumentException("Vadeli kategorilerde yalnızca borçlu müşteriler bulunur. Bakiye koşulunu Borcu olanlar veya Tüm bakiyeler olarak seçin.");
        SmsDraftService.ValidateTemplate(Template);
    }
}

internal sealed class AutomaticSmsPlanStore(string? filePath = null)
{
    private readonly string filePath = filePath ?? Path.Combine(ReminderRunStore.DirectoryPath, "automatic-sms-plans.json");
    internal async Task<IReadOnlyList<AutomaticSmsPlan>> LoadAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(filePath)) return [];
        await using FileStream stream = File.OpenRead(filePath);
        List<AutomaticSmsPlan> plans = await JsonSerializer.DeserializeAsync<List<AutomaticSmsPlan>>(stream, cancellationToken: token).ConfigureAwait(false)
            ?? throw new InvalidDataException(IntegrationText.Get("AutomaticPlanInvalid"));
        Validate(plans);
        return plans;
    }

    private static void Validate(IReadOnlyList<AutomaticSmsPlan> plans)
    {
        if (plans.Count > 100 || plans.Any(plan => plan is null) || plans.Select(plan => plan.Id).Distinct().Count() != plans.Count)
            throw new ArgumentException(IntegrationText.Get("AutomaticPlanInvalid"));
        foreach (AutomaticSmsPlan plan in plans) plan.Validate();
    }

    internal async Task SaveAsync(IReadOnlyList<AutomaticSmsPlan> plans, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Validate(plans);
        string directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(plans, new JsonSerializerOptions { WriteIndented = true }), token).ConfigureAwait(false);
            File.Move(temporary, filePath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
