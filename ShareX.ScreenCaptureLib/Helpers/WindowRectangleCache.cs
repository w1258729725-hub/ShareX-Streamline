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
using System.Collections.Generic;
using System.Drawing;

namespace ShareX.ScreenCaptureLib;

/// <summary>
/// Caches the window/control rectangle list between captures. Enumerating every window and child control
/// takes a few hundred milliseconds, which used to be a dead period right after the capture hotkey where
/// hovering showed nothing.
/// </summary>
internal static class WindowRectangleCache
{
    private static readonly object Gate = new();
    private static List<SimpleWindowInfo>? _items;
    private static DateTime _timestampUtc;
    private static bool _includeChildWindows;
    private static bool _loading;

    public static bool TryGet(TimeSpan maxAge, bool includeChildWindows, out List<SimpleWindowInfo> items)
    {
        lock (Gate)
        {
            items = [];

            if (_items == null || _includeChildWindows != includeChildWindows) return false;
            if (DateTime.UtcNow - _timestampUtc > maxAge) return false;

            items = [.. _items];
            return true;
        }
    }

    public static void Store(List<SimpleWindowInfo> items, bool includeChildWindows)
    {
        lock (Gate)
        {
            _items = [.. items];
            _timestampUtc = DateTime.UtcNow;
            _includeChildWindows = includeChildWindows;
            _loading = false;
        }
    }

    /// <summary>Lets one capture at a time enumerate the list; concurrent captures reuse the running result.</summary>
    public static bool TryBeginLoad()
    {
        lock (Gate)
        {
            if (_loading) return false;
            _loading = true;
            return true;
        }
    }

    public static void EndLoad()
    {
        lock (Gate)
        {
            _loading = false;
        }
    }
}