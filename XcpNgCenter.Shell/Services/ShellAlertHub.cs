using System.ComponentModel;
using Avalonia.Threading;
using XenAdmin.Alerts;
using XenAdmin.Network;
using XenAPI;
using XcpNgCenter.Shell.Alerts;

namespace XcpNgCenter.Shell.Services;

/// <summary>
/// Wires XAPI <see cref="Message"/> cache changes into the shared XenModel <see cref="Alert"/> collection.
/// </summary>
public sealed class ShellAlertHub : IDisposable
{
    private readonly Dictionary<IXenConnection, MessageSubscription> _subscriptions =
        new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    public void Attach(IXenConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (_disposed || _subscriptions.ContainsKey(connection))
            return;

        var subscription = new MessageSubscription();
        _subscriptions.Add(connection, subscription);
        // Subscribe before taking the snapshot so changes during the seed are delivered too.
        connection.Cache.RegisterCollectionChanged<Message>(subscription.OnChanged);
        var messages = connection.Cache.Messages.Where(ShouldShow).ToArray();
        if (messages.Length == 0)
            return;

        var known = new HashSet<string>(messages.Length, StringComparer.Ordinal);
        foreach (var alert in Alert.Alerts)
            if (alert is ShellMessageAlert existing && ReferenceEquals(existing.Connection, connection))
                known.Add(existing.Message.opaque_ref);

        var added = new List<Alert>(messages.Length);
        foreach (var message in messages)
            if (known.Add(message.opaque_ref))
                added.Add(ShellMessageAlert.ParseMessage(message));

        if (added.Count == 1)
            Alert.AddAlert(added[0]);
        else if (added.Count > 1)
            Alert.AddAlertRange(added);
    }

    public void Detach(IXenConnection connection)
    {
        if (!_subscriptions.Remove(connection, out var subscription))
            return;

        // A reconnect can reuse the connection while old callbacks are still queued.
        subscription.Detached = true;
        try
        {
            connection.Cache.DeregisterCollectionChanged<Message>(subscription.OnChanged);
        }
        catch
        {
            // Connection may already be torn down.
        }

        Alert.RemoveAlert(a => ReferenceEquals(a.Connection, connection));
    }

    private sealed class MessageSubscription
    {
        private int _queued;
        public bool Detached { get; set; }

        public void OnChanged(object? sender, CollectionChangeEventArgs e)
        {
            // Cache notifications are serialized per collection. Don't let a UI-thread
            // change overtake a worker's queued change for the same message reference.
            if (Dispatcher.UIThread.CheckAccess() && Volatile.Read(ref _queued) == 0)
                Apply(e);
            else
            {
                Interlocked.Increment(ref _queued);
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Decrement(ref _queued);
                    Apply(e);
                });
            }
        }

        private void Apply(CollectionChangeEventArgs e)
        {
            if (Detached || e.Element is not Message m)
                return;

            if (e.Action == CollectionChangeAction.Add)
                ConsiderAdd(m);
            else if (e.Action == CollectionChangeAction.Remove && !m.ShowOnGraphs())
                ShellMessageAlert.RemoveAlert(m);
        }
    }

    private static bool ShouldShow(Message message) => !message.ShowOnGraphs() && !message.IsSquelched();

    private static void ConsiderAdd(Message m)
    {
        if (!ShouldShow(m))
            return;

        if (Alert.FindAlert(a => a is ShellMessageAlert sa
                                 && sa.Message.opaque_ref == m.opaque_ref
                                 && sa.Connection == m.Connection) != null)
            return;

        Alert.AddAlert(ShellMessageAlert.ParseMessage(m));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (var connection in _subscriptions.Keys.ToList())
            Detach(connection);
    }
}
