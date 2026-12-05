using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class PlanTemplatesTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly AutomaticSmsPlan Plan = new() { Name = "Plan", DatabaseScope = "db", Template = "Eski kopya {AdSoyad}", RepeatDays = 7 };
    private static readonly Dictionary<string, string> Categories = new() { ["AllCustomers"] = "Güncel kategori {AdSoyad}", ["Due10"] = "" };

    [Test]
    public void PlansFollowARenamedOwnTemplateAndOtherLinksStayAsTheyAre()
    {
        Dictionary<string, string> renames = new() { ["Vade"] = "Vade hatırlatma", ["Eski"] = "Yeni" };
        AutomaticSmsPlan[] plans =
        [
            Plan with { TemplateKey = "Custom:VADE" }, Plan with { TemplateKey = "Category:AllCustomers" }, Plan
        ];

        IReadOnlyList<AutomaticSmsPlan>? renamed = PlanTemplates.Renamed(plans, renames);

        Assert.That(renamed?.Select(plan => plan.TemplateKey), Is.EqualTo(new[] { "Custom:Vade hatırlatma", "Category:AllCustomers", null }));
        Assert.That(PlanTemplates.Renamed([Plan with { TemplateKey = "Custom:Başka" }], renames), Is.Null);
        Assert.That(PlanTemplates.Renamed(plans, new Dictionary<string, string>()), Is.Null);
    }

    [Test]
    public void APlanWithoutATemplateKeepsItsOwnText()
        => Assert.That(PlanTemplates.Resolve(Plan, Categories, [], Today).Plan, Is.SameAs(Plan));

    [Test]
    public void APlanTiedToACategorySendsItsCurrentText()
    {
        (AutomaticSmsPlan? plan, _) = PlanTemplates.Resolve(Plan with { TemplateKey = "Category:AllCustomers" }, Categories, [], Today);

        Assert.That(plan!.Template, Is.EqualTo("Güncel kategori {AdSoyad}"));
        Assert.That(plan.RepeatDays, Is.EqualTo(7));
    }

    [TestCase("Category:Due10")]
    [TestCase("Custom:Silinen")]
    public void APlanWhoseTemplateWasDeletedDoesNotSend(string key)
    {
        (AutomaticSmsPlan? plan, string? reason) = PlanTemplates.Resolve(Plan with { TemplateKey = key }, Categories, [], Today);

        Assert.That(plan, Is.Null);
        Assert.That(reason, Does.Contain("bulunamadı"));
    }

    [Test]
    public void AUserTemplateWaitsForItsDateThenUsesItsTextAndDayCount()
    {
        CustomTemplate template = new("vade", "Güncel {AdSoyad}") { SendDate = Today, RepeatDays = 3 };
        AutomaticSmsPlan linked = Plan with { TemplateKey = PlanTemplates.CustomKey("Vade") };

        (AutomaticSmsPlan? before, string? reason) = PlanTemplates.Resolve(linked, Categories, [template], Today.AddDays(-1));
        (AutomaticSmsPlan? onDate, _) = PlanTemplates.Resolve(linked, Categories, [template], Today);

        Assert.That(before, Is.Null);
        Assert.That(reason, Does.Contain("20.12.2026"));
        Assert.That(onDate!.Template, Is.EqualTo("Güncel {AdSoyad}"));
        Assert.That(onDate.RepeatDays, Is.EqualTo(3));
    }

    [Test]
    public void ZeroDaysSendsOncePerCustomerCountedFromTheDate()
    {
        CustomTemplate template = new("Vade", "Bir kez {AdSoyad}") { SendDate = Today };
        AutomaticSmsPlan linked = Plan with { TemplateKey = PlanTemplates.CustomKey("Vade") };

        Assert.That(PlanTemplates.Resolve(linked, Categories, [template], Today).Plan!.RepeatDays, Is.EqualTo(1));
        Assert.That(PlanTemplates.Resolve(linked, Categories, [template], Today.AddDays(9)).Plan!.RepeatDays, Is.EqualTo(10));
    }

    [Test]
    public void ACategoryTemplateWithADateAndDayCountIsFollowedToo()
    {
        AutomaticSmsPlan linked = Plan with { TemplateKey = "Category:AllCustomers" };
        Dictionary<string, TemplateSchedule> schedules = new() { ["AllCustomers"] = new(Today, 80) };

        (AutomaticSmsPlan? before, string? reason) = PlanTemplates.Resolve(linked, Categories, [], Today.AddDays(-1), schedules);
        (AutomaticSmsPlan? onDate, _) = PlanTemplates.Resolve(linked, Categories, [], Today, schedules);

        Assert.That(before, Is.Null);
        Assert.That(reason, Does.Contain("20.12.2026"));
        Assert.That(onDate!.Template, Is.EqualTo("Güncel kategori {AdSoyad}"));
        Assert.That(onDate.RepeatDays, Is.EqualTo(80));
    }

    [Test]
    public void AUserTemplateWithoutADateOrDaysKeepsThePlansDayCount()
        => Assert.That(PlanTemplates.Resolve(Plan with { TemplateKey = "Custom:Genel" }, Categories, [new CustomTemplate("Genel", "Metin")], Today)
            .Plan!.RepeatDays, Is.EqualTo(7));

    [Test]
    public void OnlyCategoryAndUserTemplatesCanBeFollowed()
    {
        Assert.That(PlanTemplates.CanLink("Category:Due10"), Is.True);
        Assert.That(PlanTemplates.CanLink("Custom:Vade"), Is.True);
        Assert.That(PlanTemplates.CanLink("Preset:Bayram"), Is.False);
        Assert.Throws<ArgumentException>(() => (Plan with { TemplateKey = "Preset:Bayram" }).Validate());
    }
}
