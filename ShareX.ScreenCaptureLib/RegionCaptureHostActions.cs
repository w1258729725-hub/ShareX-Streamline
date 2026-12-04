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
using SkiaSharp;

namespace ShareX.ScreenCaptureLib;

/// <summary>
/// Hooks the host application fills in, because pinning lives in the ShareX layer while the capture
/// overlay lives in this library.
/// </summary>
public static class RegionCaptureHostActions
{
    /// <summary>
    /// Pins an image to the screen. Set by the host at startup. <paramref name="location"/> is the screen
    /// position the image must appear at, or null to use the configured placement.
    /// </summary>
    public static Action<SKBitmap, Point?>? PinToScreen { get; set; }
}