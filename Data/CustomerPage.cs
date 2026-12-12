using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Data;

internal sealed record CustomerPageRequest(int Number = 1, int Size = 100)
{
    internal static IReadOnlyList<int> Sizes { get; } = [50, 100, 250, 500];
    internal long Skip => ((long)Number - 1) * Size;
    internal void Validate()
    {
        if (Number < 1 || !(Sizes.Contains(Size) || Size == int.MaxValue && Number == 1)) throw new ArgumentException("Sayfa numarasını ve sayfa boyutunu kontrol edin.");
    }
}

internal sealed record CustomerPage(IReadOnlyList<SmsRecipient> Items, long TotalCount, int Number, int Size)
{
    internal int TotalPages => (int)Math.Min(int.MaxValue, Math.Max(1, TotalCount / Size + (TotalCount % Size > 0 ? 1 : 0)));
    internal long FirstRow => Items.Count == 0 ? 0 : ((long)Number - 1) * Size + 1;
    internal long LastRow => Items.Count == 0 ? 0 : FirstRow + Items.Count - 1;
}
