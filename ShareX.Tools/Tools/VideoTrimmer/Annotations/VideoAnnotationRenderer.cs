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
/// Draws <see cref="VideoAnnotation"/> elements with SkiaSharp. The preview overlay converts the
/// resulting bitmap for Avalonia, and the exporter encodes the very same bitmap as a PNG that
/// FFmpeg overlays onto the video, so what the user sees is what gets burned in.
/// </summary>
public static class VideoAnnotationRenderer
{
    private const float LineSpacing = 1.25f;
    private const float ShadowSigma = 6f;
    private const float ShadowOffset = 3f;

    public static bool HasVisibleAnnotations(IReadOnlyList<VideoAnnotation> annotations, double time)
    {
        foreach (VideoAnnotation annotation in annotations)
        {
            if (annotation.IsVisibleAt(time))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Renders every annotation visible at <paramref name="time"/> onto a transparent bitmap of the
    /// video size. Returns null when nothing is visible, so callers can skip the work entirely.
    /// </summary>
    public static SKBitmap? RenderToBitmap(IReadOnlyList<VideoAnnotation> annotations, double time, int width, int height)
    {
        if (!HasVisibleAnnotations(annotations, time))
        {
            return null;
        }

        SKImageInfo info = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        SKBitmap bitmap = new(info);

        using (SKCanvas canvas = new(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            Draw(canvas, annotations, time);
        }

        return bitmap;
    }

    public static void Draw(SKCanvas canvas, IReadOnlyList<VideoAnnotation> annotations, double time)
    {
        foreach (VideoAnnotation annotation in annotations)
        {
            if (!annotation.IsVisibleAt(time))
            {
                continue;
            }

            switch (annotation.Kind)
            {
                case VideoAnnotationKind.Text:
                    DrawText(canvas, annotation);
                    break;
                case VideoAnnotationKind.Rectangle:
                    DrawRectangle(canvas, annotation);
                    break;
            }
        }
    }

    public static void Draw(SKCanvas canvas, VideoAnnotation annotation)
    {
        switch (annotation.Kind)
        {
            case VideoAnnotationKind.Text:
                DrawText(canvas, annotation);
                break;
            case VideoAnnotationKind.Rectangle:
                DrawRectangle(canvas, annotation);
                break;
        }
    }

    private static void DrawRectangle(SKCanvas canvas, VideoAnnotation annotation)
    {
        SKRect bounds = annotation.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        float radius = Math.Max(0, Math.Min(annotation.CornerRadius, Math.Min(bounds.Width, bounds.Height) / 2));

        SKColor fillColor = ParseColor(annotation.FillColor);
        if (fillColor.Alpha > 0)
        {
            // The shadow belongs to the filled surface; an outline-only annotation must stay completely clean.
            if (annotation.Shadow)
            {
                using SKPaint shadowPaint = new()
                {
                    Style = SKPaintStyle.Fill,
                    IsAntialias = true,
                    Color = new SKColor(0, 0, 0, 120),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, ShadowSigma)
                };

                canvas.Save();
                canvas.Translate(ShadowOffset, ShadowOffset);
                canvas.DrawRoundRect(bounds, radius, radius, shadowPaint);
                canvas.Restore();
            }

            using SKPaint fillPaint = new()
            {
                Style = SKPaintStyle.Fill,
                IsAntialias = true,
                Color = fillColor
            };

            canvas.DrawRoundRect(bounds, radius, radius, fillPaint);
        }

        if (annotation.StrokeWidth > 0)
        {
            using SKPaint strokePaint = new()
            {
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
                Color = ParseColor(annotation.StrokeColor),
                StrokeWidth = annotation.StrokeWidth,
                StrokeJoin = SKStrokeJoin.Round
            };

            // Keep the outline inside the drawn area so the marker does not look clipped at the edges.
            float inset = annotation.StrokeWidth / 2;
            SKRect strokeBounds = new(bounds.Left + inset, bounds.Top + inset, bounds.Right - inset, bounds.Bottom - inset);

            if (strokeBounds.Width > 0 && strokeBounds.Height > 0)
            {
                canvas.DrawRoundRect(strokeBounds, Math.Max(0, radius - inset), Math.Max(0, radius - inset), strokePaint);
            }
        }
    }

    private static void DrawText(SKCanvas canvas, VideoAnnotation annotation)
    {
        SKRect bounds = annotation.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        float radius = Math.Max(0, Math.Min(annotation.CornerRadius, Math.Min(bounds.Width, bounds.Height) / 2));
        SKColor fillColor = ParseColor(annotation.FillColor);

        if (fillColor.Alpha > 0)
        {
            // Background box behind the text. Without a fill there is no box and no shadow: "None" must be clean.
            if (annotation.Shadow)
            {
                using SKPaint shadowPaint = new()
                {
                    Style = SKPaintStyle.Fill,
                    IsAntialias = true,
                    Color = new SKColor(0, 0, 0, 110),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, ShadowSigma)
                };

                canvas.Save();
                canvas.Translate(ShadowOffset, ShadowOffset);
                canvas.DrawRoundRect(bounds, radius, radius, shadowPaint);
                canvas.Restore();
            }

            using SKPaint boxPaint = new()
            {
                Style = SKPaintStyle.Fill,
                IsAntialias = true,
                Color = fillColor
            };

            canvas.DrawRoundRect(bounds, radius, radius, boxPaint);
        }

        if (annotation.StrokeWidth > 0)
        {
            using SKPaint borderPaint = new()
            {
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
                Color = ParseColor(annotation.StrokeColor),
                StrokeWidth = annotation.StrokeWidth,
                StrokeJoin = SKStrokeJoin.Round
            };

            float inset = annotation.StrokeWidth / 2;
            SKRect strokeBounds = new(bounds.Left + inset, bounds.Top + inset, bounds.Right - inset, bounds.Bottom - inset);

            if (strokeBounds.Width > 0 && strokeBounds.Height > 0)
            {
                canvas.DrawRoundRect(strokeBounds, Math.Max(0, radius - inset), Math.Max(0, radius - inset), borderPaint);
            }
        }

        string[] lines = SplitLines(annotation.Text);
        if (lines.Length == 0)
        {
            return;
        }

        float fontSize = Math.Max(6, annotation.FontSize);
        using SKTypeface typeface = ResolveTypeface(annotation.FontFamily);
        using SKFont font = new(typeface, fontSize)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
            Hinting = SKFontHinting.Normal
        };

        using SKPaint textPaint = new()
        {
            IsAntialias = true,
            Color = ParseColor(annotation.TextColor)
        };

        SKFontMetrics metrics = font.Metrics;
        float lineHeight = fontSize * LineSpacing;
        float blockHeight = lineHeight * (lines.Length - 1) + (metrics.Descent - metrics.Ascent);
        float top = bounds.MidY - blockHeight / 2;
        float maxWidth = Math.Max(1, bounds.Width - annotation.Padding * 2);

        for (int i = 0; i < lines.Length; i++)
        {
            float baseline = top - metrics.Ascent + i * lineHeight;
            canvas.DrawText(lines[i], bounds.MidX, baseline, SKTextAlign.Center, font, textPaint);
        }

        // Nothing to do with maxWidth today; kept for future auto-shrink of long lines.
        _ = maxWidth;
    }

    public static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }

    /// <summary>
    /// Estimates the box a text annotation needs, so a freshly placed annotation already has a
    /// sensible size before the user drags its handles.
    /// </summary>
    public static SKSize MeasureText(string text, float fontSize, string fontFamily, float padding)
    {
        string[] lines = SplitLines(text);
        if (lines.Length == 0)
        {
            lines = [string.Empty];
        }

        using SKTypeface typeface = ResolveTypeface(fontFamily);
        using SKFont font = new(typeface, Math.Max(6, fontSize))
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias
        };

        float width = 0;
        foreach (string line in lines)
        {
            width = Math.Max(width, font.MeasureText(line));
        }

        SKFontMetrics metrics = font.Metrics;
        float lineHeight = Math.Max(6, fontSize) * LineSpacing;
        float height = lineHeight * (lines.Length - 1) + (metrics.Descent - metrics.Ascent);

        return new SKSize(width + padding * 2, height + padding * 2);
    }

    private static SKTypeface ResolveTypeface(string? family)
    {
        if (!string.IsNullOrWhiteSpace(family))
        {
            SKTypeface? typeface = SKTypeface.FromFamilyName(family);
            if (typeface != null)
            {
                return typeface;
            }
        }

        return SKTypeface.Default;
    }

    private static SKColor ParseColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return SKColors.White;
        }

        return SKColor.TryParse(value, out SKColor color) ? color : SKColors.White;
    }
}