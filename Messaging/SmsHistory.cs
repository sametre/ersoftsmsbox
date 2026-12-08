namespace ERSoftSMSBox.Messaging;

internal sealed record SmsAttemptThread(SmsLogEntry Original,SmsLogEntry Result);

internal static class SmsHistory
{
    internal static IReadOnlyList<SmsAttemptThread> Threads(IEnumerable<SmsLogEntry> records)
    {
        Dictionary<Guid,SmsLogEntry> entries=records.GroupBy(row=>row.Id).ToDictionary(group=>group.Key,group=>SmsLogStore.Settled(group.Last()));
        Guid Root(SmsLogEntry row)
        {
            HashSet<Guid> visited=[];
            while (row.RetryOf is { } parent && entries.TryGetValue(parent,out SmsLogEntry? previous))
            {
                if (!visited.Add(row.Id)) return visited.Min();
                row=previous;
            }
            return row.Id;
        }
        return entries.Values.GroupBy(Root).Select(group=>
        {
            SmsLogEntry[] ordered=group.OrderByDescending(row=>row.Attempt).ThenByDescending(row=>row.Time).ToArray();
            SmsLogEntry result=ordered.FirstOrDefault(row=>row.Status==SmsLogStatus.Sent)
                ?? ordered.FirstOrDefault(row=>row.Status==SmsLogStatus.Unknown) ?? ordered[0];
            return new SmsAttemptThread(entries[group.Key],result);
        }).ToArray();
    }
}
