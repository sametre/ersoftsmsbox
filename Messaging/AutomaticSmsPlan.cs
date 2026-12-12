using System.Text.Json;
using System.Text.Json.Serialization;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

public enum SmsBalanceFilter { Zero, Positive, Any }
public enum AutomaticSmsMode { Periodic, PaymentThanks }
public sealed record SmsCustomerKey(string OfficeCode, string CustomerCode);

public sealed record AutomaticSmsPlan
{
    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public string DatabaseScope { get; init; } = "";
    public string[] OfficeCodes { get; init; } = [];
    public bool AllOffices { get; init; } = true;
    public string[] ExcludedOfficeCodes { get; init; } = [];
    public bool ExcludeCentralOffice { get; init; }
    public DayOfWeek? SendDay { get; init; }
    public bool CalendarDayRepeat { get; init; }
    public bool OnlyOverdueBalances { get; init; }
    public SmsCustomerKey[] Recipients { get; init; } = [];
    public DateTime? ScheduledAt { get; init; }
    public bool SendOnce { get; init; }
    public string CategoryKey { get; init; } = "AllCustomers";
    public SmsBalanceFilter Balance { get; init; } = SmsBalanceFilter.Any;
    public int BalancePolicyVersion { get; init; }
    public string Template { get; init; } = "";
    public TimeOnly StartTime { get; init; } = new(10, 0);
    public TimeOnly EndTime { get; init; } = new(18, 0);
    public int RepeatDays { get; init; } = 3;
    /// <summary>
    /// The template the plan follows (see <see cref="PlanTemplates"/>); when set, the template's current text, date and
    /// day count are used each time the plan runs. Null: the plan's own text.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TemplateKey { get; init; }
    public AutomaticSmsMode Mode { get; init; }
    public string ReceiptDatabase { get; init; } = "";
    public DateTime? ReceiptSince { get; init; }
    public bool? AllDay { get; init; }
    [JsonIgnore]
    public bool RunsAllDay => AllDay ?? Mode==AutomaticSmsMode.PaymentThanks;
    public override string ToString() => (Enabled ? "● " : "○ ") + Name + (Mode == AutomaticSmsMode.PaymentThanks ? " — ödeme teşekkürü" : "");

    public void Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 100 || string.IsNullOrWhiteSpace(DatabaseScope)
            || OfficeCodes is null || ExcludedOfficeCodes is null || Recipients is null || !AllOffices && OfficeCodes.Length == 0
            || Recipients.Any(key => key is null || string.IsNullOrWhiteSpace(key.CustomerCode) || key.CustomerCode.Length > 50 || key.OfficeCode.Length > 50)
            || SendOnce && ScheduledAt is null
            || SendDay.HasValue && !Enum.IsDefined(SendDay.Value)
            || OfficeCodes.Any(code => string.IsNullOrWhiteSpace(code) || code.Length > 50)
            || !Enum.IsDefined(Balance) || RepeatDays is < 1 or > 365 || !RunsAllDay && StartTime >= EndTime
            || StartTime.Ticks % TimeSpan.TicksPerMinute != 0 || EndTime.Ticks % TimeSpan.TicksPerMinute != 0
            || TemplateKey is not null && !PlanTemplates.CanLink(TemplateKey))
            throw new ArgumentException(IntegrationText.Get("AutomaticPlanInvalid"));
        MessageCategoryKind kind = MessageCategory.Find(CategoryKey).Kind;
        if (kind == MessageCategoryKind.Campaign && Balance != SmsBalanceFilter.Zero
            || TemplateKey == PlanTemplates.CategoryPrefix + "Campaign" && CategoryKey != "Campaign")
            throw new ArgumentException("Kampanya planında Kampanya kategorisini ve yalnızca bakiye 0 koşulunu seçin.");
        if (kind == MessageCategoryKind.MissingPhone)
            throw new ArgumentException(IntegrationText.Get("AutomaticPlanInvalid"));
        if (kind == MessageCategoryKind.DueRange && Balance == SmsBalanceFilter.Zero)
            throw new ArgumentException("Vadeli kategorilerde yalnızca borçlu müşteriler bulunur. Bakiye koşulunu Borcu olanlar veya Tüm bakiyeler olarak seçin.");
        if (!Enum.IsDefined(Mode) || Mode == AutomaticSmsMode.PaymentThanks
            && (string.IsNullOrWhiteSpace(ReceiptDatabase) || !Data.ErSoftSql.IsSafeIdentifier(ReceiptDatabase)
                || ReceiptSince is null || CategoryKey != "AllCustomers" || Balance != SmsBalanceFilter.Any))
            throw new ArgumentException("Ödeme teşekkürü için Nebim veritabanını, başlangıç zamanını ve Tüm müşteriler/Tüm bakiyeler kapsamını kontrol edin.");
        SmsDraftService.ValidateTemplate(Template);
        if (Mode != AutomaticSmsMode.PaymentThanks && SmsDraftService.PaymentPlaceholders.Any(field => Template.Contains(field, StringComparison.Ordinal)))
            throw new ArgumentException("Ödeme alanları içeren şablon için Yeni ödeme sonrası teşekkür modunu seçin.");
    }
}

internal sealed class AutomaticSmsPlanStore(string? filePath = null)
{
    private const int CurrentBalancePolicyVersion = 1;
    private readonly string filePath = filePath ?? Path.Combine(ReminderRunStore.DirectoryPath, "automatic-sms-plans.json");
    internal async Task<IReadOnlyList<AutomaticSmsPlan>> LoadAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(filePath)) return [];
        await using FileStream stream = File.OpenRead(filePath);
        List<AutomaticSmsPlan> plans = await JsonSerializer.DeserializeAsync<List<AutomaticSmsPlan>>(stream, cancellationToken: token).ConfigureAwait(false)
            ?? throw new InvalidDataException(IntegrationText.Get("AutomaticPlanInvalid"));
        // Loading a new application version must preserve the saved balance filter.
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
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(plans.Select(plan => plan with { BalancePolicyVersion = CurrentBalancePolicyVersion }),
                new JsonSerializerOptions { WriteIndented = true }), token).ConfigureAwait(false);
            File.Move(temporary, filePath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
