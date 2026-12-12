namespace ERSoftSMSBox.Messaging;

internal sealed record OfficeMessageReport(string OfficeCode,string Office,int Total,int Sent,int Failed,int Unknown,int NotSent,int Pending=0)
{
    public int NotDelivered=>Failed+Unknown+NotSent+Pending;
    public decimal SuccessRate=>Total==0?0:(decimal)Sent/Total;
}
