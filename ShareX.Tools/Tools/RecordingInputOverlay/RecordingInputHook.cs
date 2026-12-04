#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using ShareX.HelpersLib;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ShareX.Tools;

/// <summary>Low-level keyboard and mouse hooks used only while a recording wants input hints.</summary>
internal sealed class RecordingInputHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MBUTTONUP = 0x0208;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSEHWHEEL = 0x020E;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_XBUTTONUP = 0x020C;
    private const int WM_QUIT = 0x0012;

    private readonly HookProc _keyboardCallback;
    private readonly HookProc _mouseCallback;
    private readonly RecordingInputBuffer _input;
    private readonly Thread _thread;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private uint _threadId;
    private int _stopRequested;
    private int _disposed;
    private Exception? _failure;

    public Exception? Failure => Volatile.Read(ref _failure);

    public RecordingInputHook(RecordingInputBuffer input)
    {
        _input = input;
        _keyboardCallback = OnKeyboardInput;
        _mouseCallback = OnMouseInput;
        TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => Run(initialized))
        {
            IsBackground = true,
            Name = "ShareX recording input hints",
            Priority = ThreadPriority.AboveNormal
        };
        _thread.Start();
        try { initialized.Task.GetAwaiter().GetResult(); }
        catch
        {
            _thread.Join();
            throw;
        }
    }

    private void Run(TaskCompletionSource initialized)
    {
        try
        {
            _threadId = GetCurrentThreadId();
            // Create the queue before reporting readiness, so Dispose can post
            // WM_QUIT even immediately after construction.
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            IntPtr module = NativeMethods.GetModuleHandle(null);
            _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardCallback, module, 0);
            if (_keyboardHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseCallback, module, 0);
            if (_mouseHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            initialized.SetResult();

            while (Volatile.Read(ref _stopRequested) == 0)
            {
                int result = GetMessage(out NativeMessage message, IntPtr.Zero, 0, 0);
                if (result == -1) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (result == 0) break;
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _failure, ex);
            initialized.TrySetException(ex);
        }
        finally
        {
            if (_mouseHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
            if (_keyboardHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
            GC.KeepAlive(_keyboardCallback);
            GC.KeepAlive(_mouseCallback);
        }
    }

    private IntPtr OnKeyboardInput(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            // KBDLLHOOKSTRUCT starts with the virtual-key code. The callback only
            // publishes values; it never invokes or waits for the UI.
            int keyCode = Marshal.ReadInt32(data);
            int mouseMessage = message.ToInt32();
            RecordingInputEventKind kind = mouseMessage is WM_KEYDOWN or WM_SYSKEYDOWN
                ? RecordingInputEventKind.KeyDown : RecordingInputEventKind.KeyUp;
            _input.Publish(new RecordingInputEvent(kind, keyCode, default, Stopwatch.GetTimestamp()));
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, code, message, data);
    }

    private IntPtr OnMouseInput(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            int mouseMessage = message.ToInt32();
            RecordingInputEventKind? kind = null;
            RecordingInputMouseButton button = default;

            switch (mouseMessage)
            {
                case WM_LBUTTONDOWN: kind = RecordingInputEventKind.MouseDown; button = RecordingInputMouseButton.Left; break;
                case WM_LBUTTONUP: kind = RecordingInputEventKind.MouseUp; button = RecordingInputMouseButton.Left; break;
                case WM_RBUTTONDOWN: kind = RecordingInputEventKind.MouseDown; button = RecordingInputMouseButton.Right; break;
                case WM_RBUTTONUP: kind = RecordingInputEventKind.MouseUp; button = RecordingInputMouseButton.Right; break;
                case WM_MBUTTONDOWN: kind = RecordingInputEventKind.MouseDown; button = RecordingInputMouseButton.Middle; break;
                case WM_MBUTTONUP: kind = RecordingInputEventKind.MouseUp; button = RecordingInputMouseButton.Middle; break;
                case WM_XBUTTONDOWN:
                case WM_XBUTTONUP:
                {
                    int xButton = (Marshal.ReadInt32(data, 8) >> 16) & 0xFFFF;
                    kind = mouseMessage == WM_XBUTTONDOWN
                        ? RecordingInputEventKind.MouseDown : RecordingInputEventKind.MouseUp;
                    button = xButton == 1 ? RecordingInputMouseButton.Back : RecordingInputMouseButton.Forward;
                    break;
                }
                case WM_MOUSEWHEEL:
                case WM_MOUSEHWHEEL:
                {
                    short delta = (short)((Marshal.ReadInt32(data, 8) >> 16) & 0xFFFF);
                    if (mouseMessage == WM_MOUSEWHEEL)
                    {
                        kind = delta > 0 ? RecordingInputEventKind.WheelUp : RecordingInputEventKind.WheelDown;
                    }
                    else
                    {
                        kind = delta > 0 ? RecordingInputEventKind.WheelRight : RecordingInputEventKind.WheelLeft;
                    }
                    break;
                }
            }

            if (kind.HasValue)
            {
                _input.Publish(new RecordingInputEvent(kind.Value, 0, button, Stopwatch.GetTimestamp()));
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, code, message, data);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Volatile.Write(ref _stopRequested, 1);
        // The hooks are removed by their owning thread. No UI dispatch is involved.
        PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        if (Thread.CurrentThread != _thread)
        {
            _thread.Join();
        }
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Window;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public POINT Position;
        public uint Private;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetMessage(out NativeMessage message, IntPtr window, uint min, uint max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref NativeMessage message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref NativeMessage message);
}