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

using System.Globalization;
using System.Text;

namespace ShareX.Tools;

/// <summary>
/// FFmpeg filter graph that burns pre-rendered annotation images into the video.
/// </summary>
/// <param name="FilterComplex">Value for <c>-filter_complex</c>.</param>
/// <param name="OutputLabel">Label of the resulting video stream, to be used with <c>-map</c>.</param>
/// <param name="Annotations">Annotations in input order; annotation <c>i</c> is FFmpeg input <c>i + 1</c>.</param>
public sealed record VideoAnnotationOverlayFilter(
    string FilterComplex,
    string OutputLabel,
    IReadOnlyList<VideoAnnotation> Annotations)
{
    public int OverlayCount => Annotations.Count;

    public bool HasOverlays => Annotations.Count > 0;
}

/// <summary>
/// Builds the <c>-filter_complex</c> chain that overlays one transparent PNG per annotation and
/// switches each one on only inside its time range. All times are expressed on the trimmed
/// timeline, matching the <c>-ss</c>/<c>-t</c> input options used by the trimmer.
/// </summary>
public static class VideoAnnotationOverlayFilterBuilder
{
    private const double MinimumWindow = 0.001;

    public static VideoAnnotationOverlayFilter Build(IReadOnlyList<VideoAnnotation> annotations, double trimStart, double trimEnd)
    {
        List<VideoAnnotation> visible = [];
        StringBuilder filter = new("[0:v]pad=ceil(iw/2)*2:ceil(ih/2)*2[base]");
        string lastLabel = "[base]";

        if (annotations.Count > 0 && trimEnd > trimStart)
        {
            foreach (VideoAnnotation annotation in annotations)
            {
                double start = Math.Max(0, annotation.Start - trimStart);
                double end = Math.Min(trimEnd - trimStart, annotation.End - trimStart);

                if (end - start < MinimumWindow)
                {
                    continue;
                }

                visible.Add(annotation);
                int inputIndex = visible.Count;
                string label = $"[v{inputIndex}]";

                filter.Append(';')
                    .Append(lastLabel)
                    .Append('[').Append(inputIndex).Append(":v]")
                    .Append("overlay=0:0:format=auto")
                    .Append(":enable=between(t\\,").Append(FormatSeconds(start))
                    .Append("\\,").Append(FormatSeconds(end)).Append(')')
                    .Append(label);

                lastLabel = label;
            }
        }

        return new VideoAnnotationOverlayFilter(filter.ToString(), lastLabel, visible);
    }

    public static string FormatSeconds(double seconds)
    {
        return Math.Clamp(seconds, 0, 86400).ToString("0.###", CultureInfo.InvariantCulture);
    }
}