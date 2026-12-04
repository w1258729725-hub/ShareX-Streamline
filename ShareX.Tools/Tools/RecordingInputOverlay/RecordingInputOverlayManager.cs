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

using Avalonia.Threading;
using ShareX.AvaloniaUI.Integration;
using System.Drawing;

namespace ShareX.Tools;

/// <summary>Owns the recording input hint overlay for the duration of one recording.</summary>
public static class RecordingInputOverlayManager
{
    private static RecordingInputOverlayService? _service;
    private static volatile bool _shutdown;

    public static bool IsRecordingActive => _service != null;

    /// <summary>Shows keyboard and mouse input hints at the bottom-left corner of the captured area.</summary>
    /// <returns>A lease that hides the hints when disposed, or null when the hints are unavailable.</returns>
    public static async Task<IDisposable?> TryBeginRecordingAsync(Rectangle captureBounds,
        RecordingInputOverlayOptions? options = null)
    {
        // Leave tiny regions alone: the hint chips would cover a large part of the recording.
        if (captureBounds.Width < 120 || captureBounds.Height < 64) return null;

        RecordingInputOverlayOptions effectiveOptions = (options ?? new RecordingInputOverlayOptions()).Copy();
        effectiveOptions.Validate();

        try
        {
            AvaloniaBootstrapper.EnsureInitialized();
            return await Dispatcher.UIThread.InvokeAsync<IDisposable?>(() =>
            {
                if (_shutdown || _service != null) return null;
                try
                {
                    RecordingInputOverlayService service = new(captureBounds, effectiveOptions);
                    _service = service;
                    return new RecordingLease(service);
                }
                catch (Exception ex)
                {
                    ToolsDiagnostics.ReportWarning(nameof(RecordingInputOverlayManager),
                        "Keyboard and mouse input hints could not be shown.", ex);
                    return null;
                }
            });
        }
        catch (Exception ex)
        {
            ToolsDiagnostics.ReportWarning(nameof(RecordingInputOverlayManager),
                "Keyboard and mouse input hints could not be shown.", ex);
            return null;
        }
    }

    internal static void StopOnError(RecordingInputOverlayService service, Exception exception)
    {
        if (!ReferenceEquals(_service, service)) return;
        ToolsDiagnostics.ReportWarning(nameof(RecordingInputOverlayManager),
            "Keyboard and mouse input hints stopped.", exception);
        _service = null;
        service.Dispose();
    }

    public static void Shutdown()
    {
        _shutdown = true;
        void Close()
        {
            _service?.Dispose();
            _service = null;
        }
        if (Dispatcher.UIThread.CheckAccess()) Close();
        else Dispatcher.UIThread.Invoke(Close);
    }

    private sealed class RecordingLease(RecordingInputOverlayService service) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            void End()
            {
                if (!ReferenceEquals(_service, service)) return;
                _service = null;
                service.Dispose();
            }
            if (Dispatcher.UIThread.CheckAccess()) End();
            else Dispatcher.UIThread.Invoke(End);
        }
    }
}