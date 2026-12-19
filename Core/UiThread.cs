using Windows.System;

namespace GlassShell.Core;

/// <summary>
/// Composition objects belong to the thread that owns the DispatcherQueue. Installing this context makes every
/// <c>await</c> started on the UI thread resume there, and <see cref="Post"/> brings WinRT event callbacks back.
/// </summary>
internal sealed class UiThread : SynchronizationContext
{
    private static DispatcherQueue? _queue;

    /// <summary>Call once on the UI thread, after the DispatcherQueue exists.</summary>
    public static void Install()
    {
        _queue = DispatcherQueue.GetForCurrentThread() ?? throw new InvalidOperationException("No DispatcherQueue on this thread");
        SetSynchronizationContext(new UiThread());
    }

    public static void Post(Action action) => _queue!.TryEnqueue(() => action());

    public override void Post(SendOrPostCallback d, object? state) => _queue!.TryEnqueue(() => d(state));

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("Synchronous send to the UI thread would deadlock");

    public override SynchronizationContext CreateCopy() => this;
}
