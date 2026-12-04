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

namespace ShareX.Tools;

/// <summary>
/// Tool currently selected in the annotation overlay above the video preview.
/// </summary>
public enum VideoAnnotationTool
{
    Select,
    Text,
    Rectangle
}

/// <summary>
/// Kind of annotation that can be burned into the recorded video.
/// </summary>
public enum VideoAnnotationKind
{
    Text,
    Rectangle
}

/// <summary>
/// A text or rectangle annotation placed on top of the video for a limited time range.
/// Geometry is stored in source video pixels, so the same values drive both the preview
/// overlay and the exported overlay images.
/// </summary>
public sealed class VideoAnnotation
{
    public const float MinimumSize = 4;

    public Guid Id { get; init; } = Guid.NewGuid();

    public VideoAnnotationKind Kind { get; set; } = VideoAnnotationKind.Rectangle;

    /// <summary>Start of the visible range in source video seconds.</summary>
    public double Start { get; set; }

    /// <summary>End of the visible range in source video seconds.</summary>
    public double End { get; set; }

    /// <summary>Rectangle or text box in source video pixels.</summary>
    public SKRect Bounds { get; set; }

    public string Text { get; set; } = "Text";

    public string FontFamily { get; set; } = "Microsoft YaHei UI";

    public float FontSize { get; set; } = 48;

    /// <summary>Text color for <see cref="VideoAnnotationKind.Text"/>.</summary>
    public string TextColor { get; set; } = "#FFFFFF";

    /// <summary>Border color for rectangles and for the optional text background box.</summary>
    public string StrokeColor { get; set; } = "#FFD60A";

    /// <summary>Fill color; keep the alpha channel at zero for an outline-only annotation.</summary>
    public string FillColor { get; set; } = "#59000000";

    public float StrokeWidth { get; set; } = 6;

    public float CornerRadius { get; set; } = 8;

    public float Padding { get; set; } = 16;

    public bool Shadow { get; set; } = true;

    public bool IsVisibleAt(double time)
    {
        return time >= Start - 0.000001 && time <= End + 0.000001;
    }

    public void SetTimeRange(double start, double end)
    {
        Start = Math.Max(0, Math.Min(start, end));
        End = Math.Max(Start, Math.Max(start, end));
    }

    public void NormalizeBounds()
    {
        float left = Math.Min(Bounds.Left, Bounds.Right);
        float top = Math.Min(Bounds.Top, Bounds.Bottom);
        float right = Math.Max(Bounds.Left, Bounds.Right);
        float bottom = Math.Max(Bounds.Top, Bounds.Bottom);

        if (right - left < MinimumSize)
        {
            right = left + MinimumSize;
        }

        if (bottom - top < MinimumSize)
        {
            bottom = top + MinimumSize;
        }

        Bounds = new SKRect(left, top, right, bottom);
    }

    public void MoveBy(float deltaX, float deltaY)
    {
        Bounds = new SKRect(Bounds.Left + deltaX, Bounds.Top + deltaY, Bounds.Right + deltaX, Bounds.Bottom + deltaY);
    }

    public bool HitTest(SKPoint point)
    {
        return Bounds.Contains(point);
    }

    public VideoAnnotation Clone()
    {
        return (VideoAnnotation)MemberwiseClone();
    }
}