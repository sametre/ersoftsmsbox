namespace ERSoftSMSBox.Messaging;

internal static class BulkCustomerPolicy
{
    internal static bool Allows(SmsRecipient customer)
        => !customer.LegalFollowUp && !customer.ExecutionFollowUp && customer.CollectionStatusCode is not (2 or 4);
}
