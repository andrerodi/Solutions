namespace AndRod.Solutions.Infrastructure.S7Plus.Health;

/// <summary>How a completed read's refresh period relates to the poll and max poll intervals.</summary>
internal enum ReadClass
{
    OnTime,
    Near,
    Late,
}
