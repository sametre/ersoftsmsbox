using System.Text.Json;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// Stores the user's preferred reminder interval and same-day local-time window.
/// Saving with Enabled activates automatic due reminders while the application is running.
/// </summary>
public sealed record ReminderSettings
{
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string,JsonElement>? AdditionalData { get; init; }
    public bool Enabled { get; init; }
    public int ContinuousActivationVersion { get; init; }
    public bool OfficeAutomationPolicy { get; init; }
    /// <summary>
    /// The user chose the automatic send hours (Ayarlar or Otomatik Mesajlar). Older office-policy files without it keep
    /// the fixed 09:00–21:00 window.
    /// </summary>
    public bool CustomSendWindow { get; init; }
    public bool OnlyOverdueBalances { get; init; }
    public int AutomaticTemplateVersion { get; init; }
    public string[] CentralOfficeCodes { get; init; } = [];
    public bool BirthdayEnabled { get; init; } = true;
    public bool TuesdayCampaignEnabled { get; init; } = true;
    public string TuesdayCampaignTemplate { get; init; } = Messaging.OfficeAutomationPolicy.DefaultCampaign;
    public bool DueRemindersEnabled { get; init; } = true;
    public bool PeriodicPlansEnabled { get; init; } = true;
    public bool StartWithWindows { get; init; } = true;
    public bool PaymentThanksEnabled { get; init; } = true;
    public string PaymentThanksTemplate { get; init; } = PaymentThanksPlanner.DefaultTemplate;
    public string PaymentThanksTemplateKey { get; init; } = PlanTemplates.CategoryPrefix+"PaymentThanks";
    public string PaymentSourceScope { get; init; } = "";
    public DateTime? PaymentThanksSince { get; init; }
    public bool IncludeLegal { get; init; } = true;
    public bool IncludeExecution { get; init; } = true;
    /// <summary>Gets the minimum number of days between reminders.</summary>
    public int RepeatDays { get; init; } = 1;

    /// <summary>Gets the start of the preferred local-time window.</summary>
    public TimeOnly StartTime { get; init; } = new(10, 0);

    /// <summary>Gets the end of the preferred local-time window.</summary>
    public TimeOnly EndTime { get; init; } = new(18, 0);
}

/// <summary>
/// Persists validated reminder preferences atomically for the current Windows user.
/// </summary>
public sealed class ReminderSettingsStore
{
    private readonly string filePath;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,SemaphoreSlim> Gates=new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates a store in the current user's local application data folder.</summary>
    public ReminderSettingsStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ERSoftSMSBox", "reminder-settings.json"))
    {
    }

    /// <summary>Creates a store at the specified file path.</summary>
    public ReminderSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.filePath = Path.GetFullPath(filePath);
    }

    /// <summary>Loads validated preferences, or defaults when the file does not exist.</summary>
    public async Task<ReminderSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous);
            ReminderSettings settings = await JsonSerializer.DeserializeAsync<ReminderSettings>(stream,
                cancellationToken: cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException(IntegrationText.Get("ReminderSettingsInvalid"));
            // Older files stored only the interval and hours. Absence of the switch is not an explicit opt-out.
            stream.Position = 0;
            using JsonDocument saved = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!saved.RootElement.TryGetProperty(nameof(ReminderSettings.Enabled), out _))
                settings = settings with { Enabled = settings.DueRemindersEnabled };
            Validate(settings);

            return settings;
        }
        catch (FileNotFoundException)
        {
            return new ReminderSettings();
        }
        catch (DirectoryNotFoundException)
        {
            return new ReminderSettings();
        }
    }

    /// <summary>Validates preferences before replacing the saved file atomically.</summary>
    public async Task SaveAsync(ReminderSettings settings, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SemaphoreSlim gate=Gates.GetOrAdd(filePath,_=>new(1,1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try{await SaveCoreAsync(settings,cancellationToken).ConfigureAwait(false);}finally{gate.Release();}
    }

    public async Task<ReminderSettings> UpdateAsync(Func<ReminderSettings,ReminderSettings> update,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SemaphoreSlim gate=Gates.GetOrAdd(filePath,_=>new(1,1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ReminderSettings current=await LoadAsync(cancellationToken).ConfigureAwait(false);
            ReminderSettings changed=update(current);
            await SaveCoreAsync(changed,cancellationToken).ConfigureAwait(false);
            return changed;
        }
        finally{gate.Release();}
    }

    internal Task<ReminderSettings> EnableContinuousOnUpgradeAsync(CancellationToken token=default)
        => File.Exists(filePath) ? LoadAsync(token) : UpdateAsync(current=>File.Exists(filePath) ? current : current with{
            Enabled=true,DueRemindersEnabled=true,PeriodicPlansEnabled=true,PaymentThanksEnabled=true,
            StartWithWindows=true,RepeatDays=1,ContinuousActivationVersion=33,OfficeAutomationPolicy=true,
            StartTime=new(9,0),EndTime=new(21,0),IncludeLegal=true,IncludeExecution=true,
            BirthdayEnabled=true,TuesdayCampaignEnabled=true
        },token);

    private async Task SaveCoreAsync(ReminderSettings settings,CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Validate(settings);
        cancellationToken.ThrowIfCancellationRequested();
        string directory = Path.GetDirectoryName(filePath) ?? throw new InvalidOperationException();
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, settings, new JsonSerializerOptions { WriteIndented = true },
                    cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(filePath)) File.Copy(filePath, filePath + ".bak", true);
            File.Move(temporary, filePath, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static void Validate(ReminderSettings settings)
    {
        SmsDraftService.ValidateTemplate(settings.PaymentThanksTemplate);
        SmsDraftService.ValidateTemplate(settings.TuesdayCampaignTemplate);
        if (SmsDraftService.PaymentPlaceholders.Any(field => settings.TuesdayCampaignTemplate.Contains(field, StringComparison.Ordinal)))
            throw new ArgumentException("Salı kampanya mesajında ödeme fişine ait alanlar kullanılamaz. {AdSoyad} ve {Ofis} alanlarını kullanabilirsiniz.");
        if (settings.CentralOfficeCodes is null || settings.CentralOfficeCodes.Any(code => string.IsNullOrWhiteSpace(code) || code.Length > 50))
            throw new ArgumentException("Merkez ofis kodlarını kontrol edin.");
        if (settings.RepeatDays is < 1 or > 365)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), IntegrationText.Get("ReminderDaysInvalid"));
        }
        if (settings.StartTime >= settings.EndTime
            || settings.StartTime.Ticks % TimeSpan.TicksPerMinute != 0
            || settings.EndTime.Ticks % TimeSpan.TicksPerMinute != 0)
        {
            throw new ArgumentException(IntegrationText.Get("ReminderHoursInvalid"), nameof(settings));
        }
    }
}
