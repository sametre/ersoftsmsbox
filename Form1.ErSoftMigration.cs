using System.Security.Cryptography;
using System.Text;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    internal static AutomaticSmsPlan[] RebindLegacyPlans(IReadOnlyList<AutomaticSmsPlan> plans,DatabaseSettings database)
    {
        string previous=AutomationDatabaseScope(database with { Database="BBSoft" }),current=AutomationDatabaseScope(database);
        return plans.Select(plan=>plan.DatabaseScope==previous ? plan with { DatabaseScope=current } : plan).ToArray();
    }

    internal static IReadOnlyList<SmsLogEntry> NormalizeLegacyAutomationHistory(IReadOnlyList<SmsLogEntry> rows,DatabaseSettings database)
    {
        if(!ErSoftDatabaseSetup.IsTarget(database.Database))return rows;
        string previous=AutomationDatabaseScope(database with { Database="BBSoft" }),current=AutomationDatabaseScope(database);
        string DueScope(string name)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{database.Server}|{name}|{database.OfficeCode}".ToUpperInvariant())));
        string oldDue=DueScope("BBSoft"),newDue=DueScope(database.Database);
        // In-memory aliases preserve repeat protection; the original encrypted send ledger is unchanged.
        return rows.Select(row=>row.Scope==previous ? row with { Scope=current } : row.Scope==oldDue ? row with { Scope=newDue } : row).ToArray();
    }

    private async Task MigrateLegacyPlansAsync(DatabaseSettings database,CancellationToken token)
    {
        var previous=await automaticPlanStore.LoadAsync(token);
        var current=RebindLegacyPlans(previous,database);
        if(current.Where((plan,index)=>plan.DatabaseScope!=previous[index].DatabaseScope).Any())
            await automaticPlanStore.SaveAsync(current,token);
    }
}
