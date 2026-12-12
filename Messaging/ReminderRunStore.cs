using System.Text.Json;

namespace ERSoftSMSBox.Messaging;

internal sealed record ReminderRun(DateTime Started, DateTime Finished, string Window, string Status,
    int Eligible, int Sent, int Failed, int Unknown, int NotSent, string Detail, int Scanned = 0, int Excluded = 0,
    string PlanName = "", Guid? PlanId = null)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid[] AttemptIds {get;init;}=[];
    public bool AttemptsTracked {get;init;}
    public int Pending {get;init;}
    public string OriginalDetail {get;init;}="";
}

/// <summary>Persists operational totals without recipient data, including interrupted runs.</summary>
internal sealed class ReminderRunStore
{
    internal static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ERSoftSMSBox");
    private readonly string directory;
    internal ReminderRunStore(string? directory = null) => this.directory = directory ?? DirectoryPath;

    internal FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        return new FileStream(Path.Combine(directory, "reminder.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal async Task SaveAsync(ReminderRun run)
    {
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, $"reminder-run-{run.Started:yyyyMMddHHmmssfffffff}-{run.Id:N}.json");
        string temporary = file + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(run)).ConfigureAwait(false);
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal async Task<IReadOnlyList<ReminderRun>> ReadAsync(DateTime? from, DateTime? to, CancellationToken token)
    {
        List<ReminderRun> runs = [];
        if (!Directory.Exists(directory)) return runs;
        foreach (string file in Directory.EnumerateFiles(directory, "reminder-run-*.json"))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                ReminderRun? run = JsonSerializer.Deserialize<ReminderRun>(await File.ReadAllTextAsync(file, token).ConfigureAwait(false));
                if (run is not null && (from is null || run.Started >= from.Value.Date)
                    && (to is null || run.Started < to.Value.Date.AddDays(1))) runs.Add(run);
            }
            catch (JsonException) { /* Other runs remain readable if one file is damaged. */ }
        }
        return runs.OrderByDescending(run => run.Started).ToArray();
    }
}
