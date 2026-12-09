using ERSoftSMSBox.Data;

namespace ERSoftSMSBox.Messaging;

internal sealed record ReceiptSkip(SmsOutgoing Message, string Reason);
internal sealed record PaymentThanksPlan(ReminderPlan Summary, IReadOnlyList<ReceiptSkip> Skipped);

internal static class PaymentThanksPlanner
{
    internal const string DefaultTemplate = "Sayın {AdSoyad}, {OdemeTutari} {ParaBirimi} tutarındaki ödemeniz kayıtlara alınmıştır. Teşekkür ederiz. {Ofis}";

    internal static PaymentThanksPlan Prepare(AutomaticSmsPlan plan, IReadOnlyList<PaymentReceipt> receipts,
        IReadOnlyList<SmsRecipient> customers, IReadOnlyList<SmsLogEntry> history, DateTime now, string scope,
        IReadOnlyDictionary<string, string>? officeNames = null)
    {
        plan.Validate();
        if (plan.Mode != AutomaticSmsMode.PaymentThanks || !AutomaticSmsPlanner.InWindow(plan, now))
            return new(new([], 0, 0, 0, 0, 0, 0, 0), []);
        var contacts = customers.ToLookup(customer => customer.CustomerCode, StringComparer.Ordinal);
        HashSet<string> shared = customers.Select(customer => (customer.CustomerCode, Phone: SmsDraftService.NormalizePhone(customer.Phone)))
            .Where(item => item.Phone is not null).GroupBy(item => item.Phone!)
            .Where(group => group.Select(item => item.CustomerCode).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        HashSet<string> handled = history.Where(entry => entry.Scope == scope && entry.PaymentEventId.Length > 0
            && entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown or SmsLogStatus.Failed)
            .Select(entry => entry.PaymentEventId).ToHashSet(StringComparer.Ordinal);
        HashSet<string> planned = [];
        List<SmsOutgoing> messages = [];
        List<ReceiptSkip> skipped = [];
        int scanned = 0, invalid = 0, conflicts = 0, repeats = 0, ineligible = 0, duplicates = 0;
        foreach (PaymentReceipt receipt in receipts)
        {
            if (receipt.Created < plan.ReceiptSince || !plan.AllOffices && !plan.OfficeCodes.Contains(receipt.OfficeCode)) continue;
            scanned++;
            string eventId = receipt.EventKey(plan.ReceiptDatabase);
            if (handled.Contains(eventId)) { repeats++; continue; }
            if (!planned.Add(eventId)) { duplicates++; continue; }
            SmsRecipient[] candidates = contacts[receipt.CustomerCode].ToArray();
            string[] phones = candidates.Select(customer => SmsDraftService.NormalizePhone(customer.Phone)).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            SmsRecipient? customer = phones.Length == 1
                ? candidates.FirstOrDefault(candidate => SmsDraftService.NormalizePhone(candidate.Phone) == phones[0]) : candidates.FirstOrDefault();
            string phone = phones.Length == 1 ? phones[0] : "";
            string office = officeNames?.GetValueOrDefault(receipt.OfficeCode) ?? receipt.OfficeCode;
            SmsOutgoing draft = new(receipt.CustomerCode, customer?.FullName ?? "", receipt.OfficeCode, office, phone, plan.Template,
                Source: "AutomaticReceipt", CategoryKey: "AllCustomers", Scope: scope, PlanId: plan.Id, PlanName: plan.Name,
                ScheduleWindow: AutomaticSmsPlanner.WindowText(plan), BalanceAtSend: customer?.BalanceVerified==true ? customer.Debt : null,
                PaymentDateAtSend: receipt.Time, PaymentEventId: eventId, PaymentAmount: receipt.Amount,
                PaymentCurrency: receipt.Currency, PaymentDocument: receipt.DocumentNumber.Length > 0 ? receipt.DocumentNumber : receipt.PaymentNumber,
                PaymentSourceDatabase: plan.ReceiptDatabase);
            if (!receipt.CanThank || receipt.Amount is null or <= 0)
            { ineligible++; skipped.Add(new(draft, receipt.ExclusionReason)); continue; }
            if (phones.Length > 1 || phone.Length > 0 && shared.Contains(phone))
            { conflicts++; skipped.Add(new(draft, "Telefon birden fazla cariyle eşleşiyor; ödeme bilgisi gönderilmedi.")); continue; }
            if (customer is null || phone.Length == 0)
            { invalid++; skipped.Add(new(draft, "Cari/telefon kaydı bulunamadı veya telefon geçersiz; güncel müşteri kaydı bekleniyor.")); continue; }
            SmsRecipient person = customer with { OfficeCode = receipt.OfficeCode, OfficeDescription = office };
            string text = SmsDraftService.RenderPayment(person, plan.Template, receipt.Amount.Value, receipt.Currency, receipt.Time, draft.PaymentDocument);
            if (text.Length > 1000) throw new ArgumentException("Ödeme teşekkür mesajı 1.000 karakteri aşıyor.");
            messages.Add(draft with { Text = text });
        }
        return new(new(messages, scanned, invalid, conflicts, repeats, 0, ineligible, duplicates), skipped);
    }
}
