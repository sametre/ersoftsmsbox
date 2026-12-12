using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Data;

internal sealed record ErSoftSourceSettings(string NebimDatabase,string SourceDatabase="EVDUNYASI");
internal sealed record OfficeSummary(string OfficeCode,string OfficeDescription,int CustomerCount,int WithPhoneCount,
    int DebtorCount,decimal TotalDebt,int LegalCount,int SentCount,DateTime? LastSentDate,bool FinanceReady=true,decimal Advance=0)
{
    public decimal? DisplayTotalDebt=>FinanceReady ? Math.Max(0,TotalDebt) : null;
    public decimal? DisplayAdvance=>FinanceReady ? Math.Abs(Advance) : null;
}
internal sealed record CustomerFilter(string OfficeCode,string Search,MessageCategory Category,bool RequirePhone,string NebimDatabase,bool ExcludeLegal=false,bool IncludeBlocked=false)
{
    internal void Validate()
    {
        if(OfficeCode.Length>50 || Search.Length>100 || NebimDatabase.Length>128 || NebimDatabase.Length>0 && !ErSoftSql.IsSafeIdentifier(NebimDatabase))
            throw new ArgumentException(IntegrationText.Get("DatabaseFilterInvalid"));
    }
}
internal sealed record PhoneEntry(string OfficeCode,string OfficeDescription,string CustomerCode,string FullName,string Description,string Phone);
internal sealed record SentMessageFilter(string OfficeCode,string Search,DateTime? FromDate,DateTime? ToDate)
{
    internal void Validate()
    {
        if(OfficeCode.Length>50 || Search.Length>100 || FromDate>ToDate)throw new ArgumentException(IntegrationText.Get("DatabaseFilterInvalid"));
    }
}
internal sealed record SentMessage(string CustomerCode,string FullName,string OfficeCode,string OfficeDescription,string Phone,
    string PhoneDescription,decimal Debt,DateTime? ReferenceDate,DateTime? SentDate,string SentTime,string SentId,
    string Message="",string Detail="",string PlanName="",decimal? RecordedAmount=null,string Currency="",string Source="")
{
    public string SourceText=>IntegrationText.Get(Source switch{"WhatsApp"=>"DeliveryWhatsApp","AutomaticDue"=>"DeliveryAutomatic","AutomaticBulk"=>"DeliveryAutomaticBulk","AutomaticReceipt"=>"DeliveryReceiptThanks","AutomaticPayment"=>"DeliveryAutomaticPayment","Test"=>"DeliveryTest",_=>"DeliveryManual"});
    public int Parts=>Source=="WhatsApp" ? 0 : SmsTextInfo.Analyze(Message).Parts;
    public int? DaysOverdue=>SentDate.HasValue && ReferenceDate.HasValue ? (SentDate.Value.Date-ReferenceDate.Value.Date).Days : null;
    public string Category=>MessageCategory.FindDueBucket(DaysOverdue,Debt)?.Name ?? MessageCategory.Find("AllCustomers").Name;
}
internal sealed record SentMessageSummary(string OfficeCode,string OfficeDescription,DateTime? SentDate,int Count);
internal sealed record Page<T>(IReadOnlyList<T> Items,bool HasMore);
