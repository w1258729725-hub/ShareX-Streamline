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
using SkiaSharp;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ShareX.Tools;

/// <summary>A click-through layered window that shows the latest inputs at the recording area's bottom-left corner.</summary>
internal sealed class RecordingInputOverlayWindow : IDisposable
{
    private readonly Rectangle _captureBounds;
    private readonly WindowsNativeWindow _window;
    private readonly float _scale;
    private readonly float _chipHeight;
    private readonly float _paddingX;
    private readonly float _gap;
    private readonly float _margin;
    private readonly float _corner;
    private readonly float _fontSize;
    private readonly Color _backgroundColor;
    private readonly Color _textColor;
    private readonly Color _highlightColor;
    private readonly SKTypeface _typeface;
    private readonly bool _ownsTypeface;
    private SKSurface? _surface;
    private IntPtr _dc;
    private IntPtr _bitmap;
    private IntPtr _previousBitmap;
    private int _bufferWidth;
    private int _bufferHeight;
    private bool _visible;

    public RecordingInputOverlayWindow(Rectangle captureBounds, RecordingInputOverlayOptions options)
    {
        options.Validate();
        _captureBounds = captureBounds;
        _backgroundColor = options.BackgroundColor;
        _textColor = options.TextColor;
        _highlightColor = options.HighlightColor;
        _window = new WindowsNativeWindow("ShareX - Recording input hints",
            new Rectangle(captureBounds.X, captureBounds.Bottom - 1, 1, 1),
            WindowStyles.WS_EX_LAYERED | WindowStyles.WS_EX_TRANSPARENT | WindowStyles.WS_EX_TOOLWINDOW | WindowStyles.WS_EX_NOACTIVATE);
        _window.MessageReceived += OnNativeMessage;

        uint dpi = GetDpiForWindow(_window.Handle);
        _scale = dpi > 0 ? dpi / 96f : 1f;
        _fontSize = options.FontSize * _scale;
        _chipHeight = Math.Max(16, _fontSize * 2f);
        _paddingX = _fontSize * 0.68f;
        _gap = Math.Max(2, _fontSize * 0.4f);
        _margin = _fontSize * 0.95f;
        _corner = _fontSize * 0.45f;
        SKTypeface? typeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.SemiBold,
            SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        _ownsTypeface = typeface != null;
        _typeface = typeface ?? SKTypeface.Default;
    }

    public void Render(IReadOnlyList<RecordingInputChip> chips)
    {
        if (chips.Count == 0)
        {
            Hide();
            return;
        }

        using SKFont font = new(_typeface, _fontSize);
        List<(RecordingInputChip Chip, float Width)> items = new(chips.Count);
        foreach (RecordingInputChip chip in chips)
        {
            float textWidth = font.MeasureText(chip.Text);
            float measuredWidth = Math.Max(textWidth + 2 * _paddingX, _chipHeight * 1.2f);
            items.Add((chip, measuredWidth));
        }

        // Keep the newest chips when the recording area is too narrow for all of them.
        int maxWidth = Math.Max((int)_chipHeight, _captureBounds.Width - 2 * (int)_margin);
        float totalWidth = TotalWidth(items);
        while (items.Count > 1 && totalWidth > maxWidth)
        {
            int index = items.FindIndex(item => !item.Chip.Pressed);
            if (index < 0) index = 0;
            totalWidth -= items[index].Width;
            if (index < items.Count - 1) totalWidth -= _gap;
            items.RemoveAt(index);
        }

        int width = Math.Max(1, (int)Math.Ceiling(totalWidth));
        int height = Math.Max(1, (int)Math.Ceiling(_chipHeight));
        EnsureBuffer(width, height);

        SKCanvas canvas = _surface!.Canvas;
        canvas.Clear(SKColors.Transparent);
        SKFontMetrics metrics = font.Metrics;
        float baseline = (height - (metrics.Descent - metrics.Ascent)) / 2f - metrics.Ascent;
        float x = 0;

        foreach ((RecordingInputChip item, float chipWidth) in items)
        {
            float opacity = (float)Math.Clamp(item.Opacity, 0, 1);
            if (opacity <= 0) continue;

            SKRect rect = new(x, 0, x + chipWidth, height);
            byte background = (byte)Math.Round(_backgroundColor.A * (item.Pressed ? 1 : 0.84) * opacity);
            using (SKPaint fill = new()
            {
                IsAntialias = true,
                Color = new SKColor(_backgroundColor.R, _backgroundColor.G, _backgroundColor.B, background)
            })
            {
                canvas.DrawRoundRect(rect, _corner, _corner, fill);
            }

            byte borderAlpha = (byte)Math.Round(_highlightColor.A * (item.Pressed ? 1 : 0.22) * opacity);
            using (SKPaint border = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Math.Max(1f, _scale),
                Color = new SKColor(_highlightColor.R, _highlightColor.G, _highlightColor.B, borderAlpha)
            })
            {
                canvas.DrawRoundRect(rect, _corner, _corner, border);
            }

            using SKPaint text = new()
            {
                IsAntialias = true,
                Color = new SKColor(_textColor.R, _textColor.G, _textColor.B, (byte)Math.Round(_textColor.A * opacity))
            };
            canvas.DrawText(item.Text, x + _paddingX, baseline, font, text);
            x += chipWidth + _gap;
        }

        canvas.Flush();

        int margin = (int)Math.Round(_margin);
        int windowX = _captureBounds.X + margin;
        int windowY = _captureBounds.Bottom - margin - height;
        int maximumX = _captureBounds.Right - 2 - width;
        if (windowX > maximumX) windowX = Math.Max(_captureBounds.X + 2, maximumX);
        if (windowY < _captureBounds.Y + 2) windowY = _captureBounds.Y + 2;

        POINT destination = new(windowX, windowY);
        POINT source = new(0, 0);
        SIZE size = new(width, height);
        BLENDFUNCTION blend = new() { SourceConstantAlpha = 255, AlphaFormat = NativeConstants.AC_SRC_ALPHA };
        if (!UpdateLayeredWindow(_window.Handle, IntPtr.Zero, ref destination, ref size, _dc, ref source, 0, ref blend, NativeConstants.ULW_ALPHA))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        if (!_visible)
        {
            NativeMethods.SetWindowPos(_window.Handle, new IntPtr(NativeConstants.HWND_TOPMOST), windowX, windowY, width, height,
                SetWindowPosFlags.SWP_NOACTIVATE | SetWindowPosFlags.SWP_SHOWWINDOW);
            _visible = true;
        }
    }

    private float TotalWidth(List<(RecordingInputChip Chip, float Width)> items)
    {
        float total = 0;
        foreach ((_, float width) in items) total += width;
        if (items.Count > 1) total += _gap * (items.Count - 1);
        return total;
    }

    private void Hide()
    {
        if (!_visible) return;
        NativeMethods.ShowWindow(_window.Handle, 0); // SW_HIDE
        _visible = false;
    }

    private void EnsureBuffer(int width, int height)
    {
        if (_surface != null && width <= _bufferWidth && height <= _bufferHeight &&
            width >= _bufferWidth / 4 && height >= _bufferHeight / 4) return;
        ReleaseBuffer();
        // Round the capacity up so small width changes do not allocate every frame.
        _bufferWidth = (width + 63) / 64 * 64;
        _bufferHeight = (height + 63) / 64 * 64;
        _dc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
        BITMAPINFOHEADER info = new(_bufferWidth, _bufferHeight, 32) { biHeight = -_bufferHeight };
        _bitmap = NativeMethods.CreateDIBSection(_dc, ref info, 0, out IntPtr pixels, IntPtr.Zero, 0);
        if (_dc == IntPtr.Zero || _bitmap == IntPtr.Zero || pixels == IntPtr.Zero)
        {
            ReleaseBuffer();
            throw new InvalidOperationException("Could not allocate the recording input hint bitmap.");
        }
        _previousBitmap = NativeMethods.SelectObject(_dc, _bitmap);
        _surface = SKSurface.Create(new SKImageInfo(_bufferWidth, _bufferHeight, SKColorType.Bgra8888, SKAlphaType.Premul), pixels, _bufferWidth * 4)
            ?? throw new InvalidOperationException("Could not create the recording input hint surface.");
    }

    private void ReleaseBuffer()
    {
        _surface?.Dispose();
        _surface = null;
        if (_previousBitmap != IntPtr.Zero) NativeMethods.SelectObject(_dc, _previousBitmap);
        if (_bitmap != IntPtr.Zero) NativeMethods.DeleteObject(_bitmap);
        if (_dc != IntPtr.Zero) NativeMethods.DeleteDC(_dc);
        _previousBitmap = _bitmap = _dc = IntPtr.Zero;
    }

    private void OnNativeMessage(object? sender, NativeWindowMessageEventArgs message)
    {
        if (message.Message == 0x0084) { message.Result = new IntPtr(-1); message.Handled = true; } // HTTRANSPARENT
        if (message.Message == 0x0021) { message.Result = new IntPtr(3); message.Handled = true; } // MA_NOACTIVATE
    }

    public void Dispose()
    {
        ReleaseBuffer();
        if (_ownsTypeface) _typeface.Dispose();
        _window.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destinationDc, ref POINT destination,
        ref SIZE size, IntPtr sourceDc, ref POINT source, uint colorKey, ref BLENDFUNCTION blend, uint flags);
}