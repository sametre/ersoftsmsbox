namespace ERSoftSMSBox.Integrations;

/// <summary>The request reached the endpoint, but its response does not establish whether SMS was accepted.</summary>
public sealed class SmsSendUnconfirmedException(string message) : Exception(message);
