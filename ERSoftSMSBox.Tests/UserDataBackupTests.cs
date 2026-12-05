using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class UserDataBackupTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 17, 30, 0);
    private string directory = "";

    [SetUp]
    public void CreateDirectory()
    {
        directory = Path.Combine(Path.GetTempPath(), "ERSoftSMSBoxTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "sms-log"));
        File.WriteAllText(Path.Combine(directory, "templates.json"), """{"Due10":"Özel"}""");
        File.WriteAllText(Path.Combine(directory, "custom-templates.json"), """[{"Name":"Benim","Text":"Metin"}]""");
        File.WriteAllText(Path.Combine(directory, "database.dat"), "x");
        File.WriteAllText(Path.Combine(directory, "sms-log", "log.jsonl"), "{}");
    }

    [TearDown]
    public void RemoveDirectory()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    [Test]
    public void WhenANewVersionStartsThenTemplatesAndSettingsAreCopiedOnce()
    {
        File.WriteAllText(Path.Combine(directory, "last-version.txt"), "1.0.16");

        string? snapshot = UserDataBackup.SnapshotOnVersionChange(directory, "1.0.17", Now);

        Assert.That(snapshot, Is.Not.Null);
        Assert.That(Path.GetFileName(snapshot), Is.EqualTo("20261205-173000-1.0.16-to-1.0.17"));
        Assert.That(Directory.GetFiles(snapshot!).Select(Path.GetFileName),
            Is.EquivalentTo(new[] { "templates.json", "custom-templates.json", "database.dat" }));
        Assert.That(File.ReadAllText(Path.Combine(snapshot!, "custom-templates.json")), Does.Contain("Benim"));
        Assert.That(UserDataBackup.SnapshotOnVersionChange(directory, "1.0.17", Now.AddMinutes(1)), Is.Null);
    }

    [Test]
    public void WhenTheVersionWasNeverRecordedThenTheExistingDataIsStillCopied()
        => Assert.That(UserDataBackup.SnapshotOnVersionChange(directory, "1.0.17", Now), Does.EndWith("onceki-to-1.0.17"));

    [Test]
    public void WhenManyVersionsStartThenOnlyTheNewestSnapshotsAreKept()
    {
        for (int i = 0; i < UserDataBackup.KeptSnapshots + 3; i++)
        {
            UserDataBackup.SnapshotOnVersionChange(directory, $"1.0.{i}", Now.AddMinutes(i));
        }

        string[] kept = Directory.GetDirectories(Path.Combine(directory, "backups")).Select(Path.GetFileName).ToArray()!;
        Assert.That(kept, Has.Length.EqualTo(UserDataBackup.KeptSnapshots));
        Assert.That(kept, Has.Some.EndsWith($"-to-1.0.{UserDataBackup.KeptSnapshots + 2}"));
        Assert.That(kept, Has.None.EndsWith("-to-1.0.0"));
    }

    [Test]
    public void WhenThereIsNoDataFolderThenNothingHappens()
        => Assert.That(UserDataBackup.SnapshotOnVersionChange(Path.Combine(directory, "yok"), "1.0.17", Now), Is.Null);
}
