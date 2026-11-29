using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinV;

// Takes Win+V (and only Win+V) before Windows sees it. Ctrl+Win+V, Shift+Win+V and Alt+Win+V stay with Windows.
// The hook lives on its own thread so a busy window never delays typing; when the app exits or crashes the
// hook goes with it and Win+V belongs to Windows again.
public sealed class KeyHook : IDisposable
{
    public event Action? Pressed;
    IntPtr hook;
    uint threadId;
    HookProc? proc; // kept so the collector never takes it while Windows still calls it
    bool held;

    public KeyHook()
    {
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            proc = OnKey;
            hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, proc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) Log.Note("the keyboard hook could not be set: " + Marshal.GetLastWin32Error());
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "KeyHook" };
        thread.Start();
        ready.Wait();
    }

    IntPtr OnKey(int code, IntPtr msg, IntPtr data)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(data);
            bool down = (int)msg is 0x0100 or 0x0104;
            if (info.vkCode == 0x56 /* V */)
            {
                // a key we took: its auto-repeat and its release are ours too
                if (held) { if (!down) held = false; return (IntPtr)1; }
                if (down && (Down(0x5B) || Down(0x5C)) && !Down(0x10) && !Down(0x11) && !Down(0x12))
                {
                    // A stray key keeps the lone Win release from opening Start.
                    keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                    keybd_event(0xE8, 0, 2, UIntPtr.Zero);
                    held = true;
                    Pressed?.Invoke();
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, msg, data);
    }

    static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public void Dispose()
    {
        if (threadId != 0) PostThreadMessage(threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        threadId = 0;
    }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
