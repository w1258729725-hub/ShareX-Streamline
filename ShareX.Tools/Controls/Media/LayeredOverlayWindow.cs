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

using SkiaSharp;
using System.Runtime.InteropServices;

namespace ShareX.Tools;

/// <summary>
/// A layered child window that sits on top of the native video window and draws the annotations with
/// per-pixel alpha. Avalonia visuals can never paint above a native child HWND, so this is the only way to
/// show annotations during smooth native playback.
/// </summary>
internal sealed class LayeredOverlayWindow : IDisposable
{
    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsClipSiblings = 0x04000000;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExNoActivate = 0x08000000;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint UlwAlpha = 0x00000002;
    private const int AcSrcOver = 0x00;
    private const int AcSrcAlpha = 0x01;

    private nint _window;

    public void Update(nint parent, nint videoWindow, SKBitmap? bitmap)
    {
        if (parent == 0 || videoWindow == 0)
        {
            return;
        }

        if (bitmap == null)
        {
            if (_window != 0) ShowWindow(_window, SwHide);
            return;
        }

        if (_window == 0)
        {
            _window = CreateWindowEx(WsExLayered | WsExTransparent | WsExNoActivate, "STATIC", string.Empty,
                WsChild | WsVisible | WsClipSiblings, 0, 0, 1, 1, parent, 0, 0, 0);
            if (_window == 0) return;
        }

        if (!GetWindowRect(videoWindow, out RawRect videoRect)) return;

        Point32 origin = new() { X = videoRect.Left, Y = videoRect.Top };
        if (ScreenToClient(parent, ref origin) == 0 && Marshal.GetLastWin32Error() != 0) return;

        int width = Math.Max(1, videoRect.Right - videoRect.Left);
        int height = Math.Max(1, videoRect.Bottom - videoRect.Top);

        if (!DrawBitmap(parent, bitmap, origin, width, height)) return;

        ShowWindow(_window, SwShowNoActivate);
        SetWindowPos(_window, 0, origin.X, origin.Y, width, height, 0x0010 | 0x0040); // SWP_NOACTIVATE | SWP_SHOWWINDOW
    }

    private unsafe bool DrawBitmap(nint parent, SKBitmap bitmap, Point32 origin, int width, int height)
    {
        BitmapInfo info = new()
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = bitmap.Width,
                Height = -bitmap.Height, // top-down
                Planes = 1,
                BitCount = 32,
                Compression = 0 // BI_RGB
            }
        };

        nint screenDc = GetDC(0);
        nint memoryDc = CreateCompatibleDC(screenDc);
        nint dib = CreateDIBSection(memoryDc, ref info, 0, out nint bits, 0, 0);

        if (dib == 0 || bits == 0)
        {
            if (dib != 0) DeleteObject(dib);
            DeleteDC(memoryDc);
            ReleaseDC(0, screenDc);
            return false;
        }

        nint previous = SelectObject(memoryDc, dib);
        try
        {
            int sourceStride = bitmap.RowBytes;
            int targetStride = bitmap.Width * 4;

            for (int y = 0; y < bitmap.Height; y++)
            {
                nint source = bitmap.GetPixels() + y * sourceStride;
                nint target = bits + y * targetStride;
                Buffer.MemoryCopy((void*)source, (void*)target, targetStride, bitmap.Width * 4);
            }

            BlendFunction blend = new()
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };

            Size32 size = new() { Width = width, Height = height };
            Point32 sourcePoint = new() { X = 0, Y = 0 };
            Point32 targetPoint = origin;

            bool ok = UpdateLayeredWindow(_window, screenDc, ref targetPoint, ref size, memoryDc, ref sourcePoint,
                0, ref blend, UlwAlpha);
            return ok;
        }
        finally
        {
            SelectObject(memoryDc, previous);
            DeleteObject(dib);
            DeleteDC(memoryDc);
            ReleaseDC(0, screenDc);
        }
    }

    public void Dispose()
    {
        if (_window == 0) return;
        DestroyWindow(_window);
        _window = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size32
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint extendedStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out RawRect rect);

    [DllImport("user32.dll")]
    private static extern int ScreenToClient(nint window, ref Point32 point);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll", EntryPoint = "CreateDIBSection")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits,
        nint section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint obj);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(nint window, nint targetDc, ref Point32 targetPoint,
        ref Size32 size, nint sourceDc, ref Point32 sourcePoint, uint colorKey, ref BlendFunction blend, uint flags);
}