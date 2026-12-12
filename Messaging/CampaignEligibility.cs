namespace ERSoftSMSBox.Messaging;

public static class CampaignEligibility
{
    public static bool Allows(SmsRecipient customer)
        => customer.BalanceVerified && customer.Debt == 0 && (customer.RemainingInstallment ?? customer.Debt) == 0 && customer.OverdueAmount == 0
            && customer.OverdueInstallmentCount == 0 && customer.LastPaymentDate.HasValue
            && customer.CaseInfoVerified && !customer.LegalFollowUp && !customer.ExecutionFollowUp
            && customer.CollectionStatusCode == 0;
}
