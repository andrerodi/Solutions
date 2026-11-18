using Microsoft.Extensions.Options;
using Opc.Ua.Client.Subscriptions;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// Options of one OPC UA subscription that can be changed after it was added to a session. The subscription
/// applies every <see cref="Update"/>, e.g. <c>Disabled = true</c> deletes it on the server.
/// </summary>
internal sealed class SubscriptionOptionsMonitor(SubscriptionOptions initial) : IOptionsMonitor<SubscriptionOptions>
{
    private readonly Lock _lock = new();
    private readonly List<Action<SubscriptionOptions, string?>> _listeners = [];
    private SubscriptionOptions _current = initial ?? throw new ArgumentNullException(nameof(initial));

    public SubscriptionOptions CurrentValue => Volatile.Read(ref _current);

    public SubscriptionOptions Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<SubscriptionOptions, string?> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);

        lock (_lock)
        {
            _listeners.Add(listener);
        }

        return new Registration(this, listener);
    }

    /// <summary>Replaces the options and notifies the subscription.</summary>
    public void Update(SubscriptionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        Action<SubscriptionOptions, string?>[] listeners;

        lock (_lock)
        {
            Volatile.Write(ref _current, options);
            listeners = [.. _listeners];
        }

        foreach (Action<SubscriptionOptions, string?> listener in listeners)
        {
            listener(options, Options.DefaultName);
        }
    }

    private sealed class Registration(SubscriptionOptionsMonitor monitor, Action<SubscriptionOptions, string?> listener)
        : IDisposable
    {
        public void Dispose()
        {
            lock (monitor._lock)
            {
                monitor._listeners.Remove(listener);
            }
        }
    }
}
