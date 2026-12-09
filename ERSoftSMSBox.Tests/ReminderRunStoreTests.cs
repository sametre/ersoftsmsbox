using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class ReminderRunStoreTests
{
    [Test]
    public async Task CompletionReplacesRunningTotalsAndDateFilterAppliesAfterRestart()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReminderTests", Guid.NewGuid().ToString("N"));
        ReminderRunStore store = new(directory);
        DateTime start = new(2026, 12, 5, 10, 0, 0);
        ReminderRun run = new(start, start, "10:00–18:00", "running", 5, 0, 0, 0, 0, "");
        await store.SaveAsync(run);
        ReminderRun completed = run with { Finished = start.AddMinutes(5), Status = "completed", Sent = 4, Unknown = 1,
            AttemptIds=[Guid.NewGuid(),Guid.NewGuid()],AttemptsTracked=true };
        await store.SaveAsync(completed);
        await store.SaveAsync(run with { Started = start.AddDays(-2) });

        var rows=await new ReminderRunStore(directory).ReadAsync(start.Date,start.Date,CancellationToken.None);
        Assert.That(rows,Has.Count.EqualTo(1));Assert.That(rows[0].AttemptIds,Is.EqualTo(completed.AttemptIds));
        Assert.That(rows[0] with{AttemptIds=completed.AttemptIds},Is.EqualTo(completed));
    }

    [Test]
    public void TwoInstancesCannotScheduleTheSameCustomersConcurrently()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReminderTests", Guid.NewGuid().ToString("N"));
        using FileStream first = new ReminderRunStore(directory).Lock();
        Assert.Throws<IOException>(() => new ReminderRunStore(directory).Lock());
    }
}
