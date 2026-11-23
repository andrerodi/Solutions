namespace AndRod.Solutions.Infrastructure.S7Plus.Plc;

/// <summary>
/// The PLC connection failed in a way the driver's auto-reconnect cannot fix (e.g. the login or access level was
/// rejected), so polling on it has to end. The driver's exception is the inner exception.
/// </summary>
internal sealed class S7PlusConnectionLostException(string message, Exception innerException)
    : Exception(message, innerException);
