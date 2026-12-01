// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using Kitbar.App.Interop;

namespace Kitbar.App.Services;

/// <summary>
/// A dedicated thread with its own message loop for low-level keyboard/mouse hooks.
/// Hooks on the UI thread would make the whole system's pointer stutter whenever the UI is busy.
/// </summary>
public sealed class InputHookThread : IDisposable
{
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _thread;
    private uint _threadId;

    public InputHookThread()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "Kitbar input hooks", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait();
    }

    public bool IsCurrent => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    /// <summary>Runs <paramref name="action"/> on the hook thread and waits for it.</summary>
    public void Invoke(Action action)
    {
        if (IsCurrent) { action(); return; }
        using var done = new ManualResetEventSlim();
        Exception? error = null;
        _work.Enqueue(() =>
        {
            try { action(); } catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        });
        Native.PostThreadMessageW(_threadId, Native.WM_APP, IntPtr.Zero, IntPtr.Zero);
        if (!done.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("The input hook thread did not respond");
        if (error is not null) throw new InvalidOperationException("Hook thread action failed", error);
    }

    private void Loop()
    {
        _threadId = Native.GetCurrentThreadId();
        // Make sure the thread has a message queue before anyone posts to it.
        Native.PostThreadMessageW(_threadId, Native.WM_APP, IntPtr.Zero, IntPtr.Zero);
        _ready.Set();
        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == Native.WM_APP)
            {
                while (_work.TryDequeue(out var a)) a();
                continue;
            }
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
    }

    public void Dispose() => Native.PostThreadMessageW(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
}
