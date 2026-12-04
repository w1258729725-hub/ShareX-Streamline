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

using ShareX.Tools.Localization;
using SkiaSharp;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ShareX.Tools;

/// <summary>Cancellable FFmpeg exports. Preview, metadata and playback use Windows Media Foundation.</summary>
internal sealed class VideoTrimmerService(string ffmpegPath)
{
    public string FFmpegPath { get; set; } = ffmpegPath;

    internal static string Timestamp(double seconds) => seconds.ToString("0.######", CultureInfo.InvariantCulture);

    internal static string[] BuildTrimArguments(string input, string output, double start, double end, bool precise,
        IReadOnlyList<string>? overlayImages = null, VideoAnnotationOverlayFilter? overlayFilter = null)
    {
        bool annotated = overlayFilter is { HasOverlays: true } && overlayImages is { Count: > 0 };

        List<string> args = ["-v", "error", "-ss", Timestamp(start), "-i", input];

        if (annotated)
        {
            // One transparent PNG per annotation; input index i + 1 matches the filter graph.
            foreach (string overlayImage in overlayImages!)
            {
                args.AddRange(["-i", overlayImage]);
            }
        }

        args.AddRange(["-t", Timestamp(end - start), "-map", annotated ? overlayFilter!.OutputLabel : "0:V:0",
            "-map", "0:a?", "-map_chapters", "-1"]);

        if (annotated)
        {
            // Burning annotations in always needs a re-encode, whatever the trim mode is.
            args.AddRange(["-filter_complex", overlayFilter!.FilterComplex]);
            args.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "18"]);
            args.AddRange(["-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"]);
        }
        else if (precise)
        {
            args.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "18"]);
            args.AddRange(["-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2"]);
            args.AddRange(["-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"]);
        }
        else
        {
            args.AddRange(["-map", "0:s?", "-c", "copy", "-avoid_negative_ts", "make_zero"]);
        }

        args.AddRange(["-progress", "pipe:1", "-nostats", "-n", output]);
        return args.ToArray();
    }

    public async Task TrimAsync(string input, string output, double start, double end, double duration, bool precise,
        IProgress<double> progress, CancellationToken token, IReadOnlyList<VideoAnnotation>? annotations = null,
        int videoWidth = 0, int videoHeight = 0)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start || end > duration)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }

        if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(Strings.VideoTrimmer_SourceOverwrite);
        }

        VideoAnnotationOverlayFilter? overlayFilter = null;
        List<string> overlayImages = [];
        bool hasAnnotations = annotations is { Count: > 0 } && videoWidth > 1 && videoHeight > 1;

        if (hasAnnotations)
        {
            // Annotations are burned in during a re-encode, so the output is always an mp4.
            overlayFilter = VideoAnnotationOverlayFilterBuilder.Build(annotations!, start, end);
            if (!overlayFilter.HasOverlays)
            {
                hasAnnotations = false;
            }
        }

        // A selection that covers the whole video still needs FFmpeg when annotations exist.
        bool reencode = precise || hasAnnotations;
        string extension = reencode ? ".mp4" : Path.GetExtension(input);
        if (!string.Equals(Path.GetExtension(output), extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(string.Format(Strings.VideoTrimmer_OutputExtension, extension));
        }

        // Publish only after success; cancellation or a muxer failure leaves an existing destination intact.
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".sharex-trim-{Guid.NewGuid():N}{extension}");
        string? overlayDirectory = null;
        try
        {
            if (overlayFilter is { HasOverlays: true })
            {
                overlayDirectory = Path.Combine(Path.GetTempPath(), $"sharex-annotations-{Guid.NewGuid():N}");
                Directory.CreateDirectory(overlayDirectory);

                for (int i = 0; i < overlayFilter.Annotations.Count; i++)
                {
                    string imagePath = Path.Combine(overlayDirectory, $"annotation-{i + 1:000}.png");
                    SaveOverlayImage(overlayFilter.Annotations[i], imagePath, videoWidth, videoHeight);
                    overlayImages.Add(imagePath);
                }
            }

            await RunAsync(BuildTrimArguments(input, temporary, start, end, reencode, overlayImages, overlayFilter), token,
                progress: progress, duration: end - start);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(temporary) || new FileInfo(temporary).Length == 0)
            {
                throw new InvalidOperationException(Strings.VideoTrimmer_EmptyOutput);
            }

            File.Move(temporary, output, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            if (overlayDirectory != null) TryDeleteDirectory(overlayDirectory);
        }
    }

    /// <summary>
    /// Renders one annotation to a transparent, video-sized PNG. FFmpeg then overlays this image for the
    /// annotation's time range, which keeps the SkiaSharp preview and the export pixel-identical.
    /// </summary>
    private static void SaveOverlayImage(VideoAnnotation annotation, string path, int width, int height)
    {
        SKImageInfo info = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKBitmap bitmap = new(info);
        using (SKCanvas canvas = new(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            VideoAnnotationRenderer.Draw(canvas, annotation);
        }

        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        data.SaveTo(stream);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    internal static string[] BuildGifArguments(string input, string output, double start, double end,
        IReadOnlyList<string>? overlayImages = null, VideoAnnotationOverlayFilter? overlayFilter = null)
    {
        const string paletteFilter = "fps=15,scale='min(iw,1280)':-2:flags=lanczos,split[s0][s1];[s0]palettegen=stats_mode=diff[p];[s1][p]paletteuse=dither=sierra2_4a[out]";

        bool annotated = overlayFilter is { HasOverlays: true } && overlayImages is { Count: > 0 };

        // The overlay chain ends with its own label, so the palette filter can be appended directly.
        string filter = annotated ? $"{overlayFilter!.FilterComplex};{overlayFilter.OutputLabel}{paletteFilter}" : paletteFilter;

        List<string> args = ["-v", "error", "-ss", Timestamp(start), "-i", input];

        if (annotated)
        {
            foreach (string overlayImage in overlayImages!)
            {
                args.AddRange(["-i", overlayImage]);
            }
        }

        args.AddRange(["-t", Timestamp(end - start), "-filter_complex", filter, "-map", "[out]",
            "-loop", "0", "-progress", "pipe:1", "-nostats", "-n", output]);
        return args.ToArray();
    }

    public async Task ExportGifAsync(string input, string output, double start, double end, double duration,
        IProgress<double> progress, CancellationToken token, IReadOnlyList<VideoAnnotation>? annotations = null,
        int videoWidth = 0, int videoHeight = 0)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start || end > duration)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }

        if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(Strings.VideoTrimmer_SourceOverwrite);
        }

        if (!string.Equals(Path.GetExtension(output), ".gif", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(string.Format(Strings.VideoTrimmer_OutputExtension, ".gif"));
        }

        VideoAnnotationOverlayFilter? overlayFilter = null;
        List<string> overlayImages = [];
        bool hasAnnotations = annotations is { Count: > 0 } && videoWidth > 1 && videoHeight > 1;

        if (hasAnnotations)
        {
            overlayFilter = VideoAnnotationOverlayFilterBuilder.Build(annotations!, start, end);
            hasAnnotations = overlayFilter.HasOverlays;
        }

        // Publish only after success; cancellation or a muxer failure leaves an existing destination intact.
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".sharex-gif-{Guid.NewGuid():N}.gif");
        string? overlayDirectory = null;
        try
        {
            if (hasAnnotations)
            {
                overlayDirectory = Path.Combine(Path.GetTempPath(), $"sharex-annotations-{Guid.NewGuid():N}");
                Directory.CreateDirectory(overlayDirectory);

                for (int i = 0; i < overlayFilter!.Annotations.Count; i++)
                {
                    string imagePath = Path.Combine(overlayDirectory, $"annotation-{i + 1:000}.png");
                    SaveOverlayImage(overlayFilter.Annotations[i], imagePath, videoWidth, videoHeight);
                    overlayImages.Add(imagePath);
                }
            }

            await RunAsync(BuildGifArguments(input, temporary, start, end, overlayImages, overlayFilter), token,
                progress: progress, duration: end - start);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(temporary) || new FileInfo(temporary).Length == 0)
            {
                throw new InvalidOperationException(Strings.VideoTrimmer_EmptyOutput);
            }

            File.Move(temporary, output, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            if (overlayDirectory != null) TryDeleteDirectory(overlayDirectory);
        }
    }

    private async Task RunAsync(IEnumerable<string> arguments, CancellationToken token,
        IProgress<double> progress, double duration)
    {
        token.ThrowIfCancellationRequested();
        using Process process = new();
        process.StartInfo = new ProcessStartInfo(FFmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "-hide_banner", "-nostdin" }.Concat(arguments))
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        process.Start();
        using CancellationTokenRegistration registration = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        StringBuilder log = new();
        async Task ReadErrorsAsync()
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                log.AppendLine(line);
                if (log.Length > 32768) log.Remove(0, log.Length - 32768);
            }
        }

        async Task ReadOutputAsync()
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out long microseconds))
                {
                    progress.Report(Math.Clamp(microseconds / 1000000d / duration * 100, 0, 100));
                }
            }
        }

        await Task.WhenAll(ReadErrorsAsync(), ReadOutputAsync(), process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(log.ToString().Trim());
        }

    }
}
