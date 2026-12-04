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

using System.Drawing;

namespace ShareX.Tools;

/// <summary>Appearance of the keyboard and mouse hint chips shown while recording.</summary>
public sealed class RecordingInputOverlayOptions
{
    public int FontSize { get; set; } = 15;
    /// <summary>How long a released key stays visible before it fades out.</summary>
    public int HoldDuration { get; set; } = 650;
    public int MaxChips { get; set; } = 10;
    public Color BackgroundColor { get; set; } = Color.FromArgb(225, 22, 22, 22);
    public Color TextColor { get; set; } = Color.FromArgb(255, 245, 245, 245);
    public Color HighlightColor { get; set; } = Color.FromArgb(200, 96, 170, 255);

    public RecordingInputOverlayOptions Copy() => (RecordingInputOverlayOptions)MemberwiseClone();

    public void Validate()
    {
        FontSize = Math.Clamp(FontSize, 8, 48);
        HoldDuration = Math.Clamp(HoldDuration, 0, 10000);
        MaxChips = Math.Clamp(MaxChips, 1, 20);
    }
}