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

namespace ShareX.Tools;

internal enum RecordingInputMouseButton
{
    Left = 0,
    Right = 1,
    Middle = 2,
    Back = 3,
    Forward = 4
}

internal enum RecordingInputEventKind
{
    KeyDown,
    KeyUp,
    MouseDown,
    MouseUp,
    WheelUp,
    WheelDown,
    WheelLeft,
    WheelRight
}

internal readonly record struct RecordingInputEvent(RecordingInputEventKind Kind, int KeyCode,
    RecordingInputMouseButton Button, long Timestamp);

internal readonly record struct RecordingInputChip(string Text, double Opacity, bool Pressed);

// Single producer (the hook thread), single consumer (the animation thread).
// The producer never waits for the consumer, allocates, or calls UI code.
internal sealed class RecordingInputBuffer
{
    public const int Capacity = 256;

    private readonly RecordingInputEvent[] _events = new RecordingInputEvent[Capacity];
    private int _readIndex;
    private int _writeIndex;
    private int _overflowed;

    public void Publish(RecordingInputEvent input)
    {
        int writeIndex = _writeIndex;
        int nextIndex = (writeIndex + 1) % Capacity;
        if (nextIndex == Volatile.Read(ref _readIndex))
        {
            // The consumer resets the visible state after an overflow, so a lost
            // release can never leave a key or button shown as held forever.
            Interlocked.Exchange(ref _overflowed, 1);
            return;
        }
        _events[writeIndex] = input;
        Volatile.Write(ref _writeIndex, nextIndex);
    }

    public bool TryRead(out RecordingInputEvent input)
    {
        int readIndex = _readIndex;
        if (readIndex == Volatile.Read(ref _writeIndex))
        {
            input = default;
            return false;
        }
        input = _events[readIndex];
        Volatile.Write(ref _readIndex, (readIndex + 1) % Capacity);
        return true;
    }

    public bool ConsumeOverflow() => Interlocked.Exchange(ref _overflowed, 0) != 0;

    public void DiscardPendingEvents() => Volatile.Write(ref _readIndex, Volatile.Read(ref _writeIndex));
}

internal static class RecordingInputKeyMap
{
    public static string? GetKeyName(int keyCode)
    {
        if (keyCode is >= 0x41 and <= 0x5A) return ((char)keyCode).ToString();
        if (keyCode is >= 0x30 and <= 0x39) return ((char)keyCode).ToString();
        if (keyCode is >= 0x60 and <= 0x69) return "Num " + (keyCode - 0x60);
        if (keyCode is >= 0x70 and <= 0x87) return "F" + (keyCode - 0x6F);

        return keyCode switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x10 or 0xA0 or 0xA1 => "Shift",
            0x11 or 0xA2 or 0xA3 => "Ctrl",
            0x12 or 0xA4 or 0xA5 => "Alt",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrtSc",
            0x2D => "Insert",
            0x2E => "Delete",
            0x5B or 0x5C => "Win",
            0x5D => "Menu",
            0x6A => "Num *",
            0x6B => "Num +",
            0x6D => "Num -",
            0x6E => "Num .",
            0x6F => "Num /",
            0x90 => "NumLock",
            0x91 => "ScrollLock",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => null
        };
    }

    public static string GetMouseButtonName(RecordingInputMouseButton button) => button switch
    {
        RecordingInputMouseButton.Left => "LMB",
        RecordingInputMouseButton.Right => "RMB",
        RecordingInputMouseButton.Middle => "MMB",
        RecordingInputMouseButton.Back => "X1",
        _ => "X2"
    };
}