using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Shell;

namespace GlassShell.Core;

/// <summary>Event-driven (no polling): re-checks only when the foreground window changes.</summary>
internal static unsafe class FullscreenDetector
{
    private static Action<bool>? _changed;
    private static bool _last;
    private static HWINEVENTHOOK _hook;

    /// <summary>True when a D3D exclusive-fullscreen app, a presentation, or a fullscreen "busy" app owns the screen.</summary>
    public static bool IsFullscreenActive()
    {
        if (PInvoke.SHQueryUserNotificationState(out var state).Failed) return false;
        return state is QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
                     or QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                     or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
    }

    // shortcut: only foreground switches trigger a check, so F11 inside an already-focused app is missed; add EVENT_OBJECT_LOCATIONCHANGE filtered to the foreground hwnd if that matters.
    /// <summary>Calls <paramref name="changed"/> on the UI thread (out-of-context hook) when the state flips. Must be called from a thread with a message loop.</summary>
    public static void Start(Action<bool> changed)
    {
        _changed = changed;
        _last = IsFullscreenActive();
        _hook = PInvoke.SetWinEventHook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND, HMODULE.Null, &OnForeground, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT);
        changed(_last);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnForeground(HWINEVENTHOOK hook, uint evt, HWND hwnd, int idObject, int idChild, uint thread, uint time)
    {
        bool now = IsFullscreenActive();
        if (now == _last) return;
        _last = now;
        _changed?.Invoke(now);
    }
}
