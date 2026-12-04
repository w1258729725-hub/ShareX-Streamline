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

#nullable enable

using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ShareX.ScreenCaptureLib;

/// <summary>
/// Walks the HWND tree down to the deepest child under the cursor with
/// <c>ChildWindowFromPointEx</c>. The enumerated window list can miss child controls, so this gives the
/// smallest available window node without needing UI Automation.
/// </summary>
internal static class DeepestWindowFinder
{
    private const uint GaRoot = 2;
    private const uint CwpSkipInvisible = 0x0001;
    private const uint CwpSkipDisabled = 0x0002;
    private const uint CwpSkipTransparent = 0x0004;
    private const int MinimumEdge = 8;
    private const int MinimumArea = 256;

    /// <summary>Top-level window at the point, honouring z-order so a covered window is never picked.</summary>
    public static IntPtr GetTopLevelWindowAt(int screenX, int screenY)
    {
        IntPtr handle = WindowFromPoint(new Point32 { X = screenX, Y = screenY });
        return handle == 0 ? IntPtr.Zero : GetAncestor(handle, GaRoot);
    }

    public static System.Drawing.Rectangle GetWindowRectangle(IntPtr handle)
    {
        return GetWindowRect(handle, out RawRect rect)
            ? System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)
            : System.Drawing.Rectangle.Empty;
    }

    public static IntPtr GetRootWindow(IntPtr handle)
    {
        return handle == 0 ? IntPtr.Zero : GetAncestor(handle, GaRoot);
    }

    public static SimpleWindowInfo? Find(int screenX, int screenY, uint excludedProcessId)
    {
        Point32 point = new() { X = screenX, Y = screenY };
        IntPtr handle = WindowFromPoint(point);

        if (handle == 0) return null;

        for (int depth = 0; depth < 16; depth++)
        {
            Point32 client = point;

            if (ScreenToClient(handle, ref client) == 0 && Marshal.GetLastWin32Error() != 0)
            {
                break;
            }

            IntPtr child = ChildWindowFromPointEx(handle, client,
                CwpSkipInvisible | CwpSkipDisabled | CwpSkipTransparent);

            if (child == 0 || child == handle) break;

            handle = child;
        }

        GetWindowThreadProcessId(handle, out uint processId);
        if (processId == excludedProcessId) return null;

        if (!GetWindowRect(handle, out RawRect rect)) return null;

        Rectangle rectangle = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);

        if (rectangle.Width < MinimumEdge || rectangle.Height < MinimumEdge) return null;
        if (rectangle.Width * rectangle.Height < MinimumArea) return null;

        return new SimpleWindowInfo(handle, rectangle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point32 point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr ChildWindowFromPointEx(IntPtr parent, Point32 point, uint flags);

    [DllImport("user32.dll")]
    private static extern int ScreenToClient(IntPtr window, ref Point32 point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out RawRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}