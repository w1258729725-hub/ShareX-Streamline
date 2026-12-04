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

using ShareX.ScreenRecordingLib.Native;
using ShareX.ScreenRecordingLib.Video;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace ShareX.ScreenRecordingLib.Encoding;

internal sealed unsafe class MediaFoundationWriter : IDisposable
{
    // Hardware H.264 encoders reject very small frames (NVENC needs at least 145x49, most drivers
    // need even dimensions). Windows then silently falls back to the "Microsoft AVC DX12 Encoder HMFT",
    // which fails every WriteSample with MF_E_UNEXPECTED. Keep a safe minimum and scale the capture up.
    private const int MinimumEncoderWidth = 192;
    private const int MinimumEncoderHeight = 108;
    private const int MaximumFrameSide = 4096;
    private const int MaximumFramePixels = 4096 * 2304;

    private IMFSinkWriter writer = null!;
    private IMFDXGIDeviceManager deviceManager = null!;
    private int videoStream, audioStream;
    private bool started, finalized;
    public VideoEncoderInfo Encoder { get; private set; } = null!;
    public BindFlags EncoderBindFlags { get; private set; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>H.264 when the capture fits its limits. Otherwise HEVC at full size, or H.264 downscaled to fit
    /// when Windows has no HEVC encoder that accepts the size. Tiny captures are scaled up to the encoder minimum.</summary>
    public static MediaFoundationWriter Create(GraphicsDevice graphics, RecordingOptions options, int width, int height)
    {
        (int h264Width, int h264Height) = FitSize(width, height, MaximumFrameSide, MaximumFramePixels); // H.264 Level 5.2 and common hardware limits
        if (h264Width != width || h264Height != height)
        {
            (int hevcWidth, int hevcHeight) = FitSize(width, height, 8192, 8192 * 4352); // HEVC Level 6.2 and common hardware limits
            try { return new(graphics, options, hevcWidth, hevcHeight, VideoFormatGuids.Hevc); }
            catch (Exception ex) when (ex is SharpGenException or NotSupportedException)
            {
                // No usable HEVC encoder for this size. Fall back to downscaled H.264 below.
            }
        }
        (h264Width, h264Height) = EnsureMinimumEncoderSize(h264Width, h264Height);
        return new(graphics, options, h264Width, h264Height, VideoFormatGuids.H264);
    }

    /// <summary>Scale a tiny capture up, preserving its aspect ratio, so a hardware encoder accepts it.</summary>
    private static (int Width, int Height) EnsureMinimumEncoderSize(int width, int height)
    {
        if (width >= MinimumEncoderWidth && height >= MinimumEncoderHeight)
        {
            return (width, height);
        }

        double scale = Math.Max((double)MinimumEncoderWidth / width, (double)MinimumEncoderHeight / height);
        long scaledWidth = (long)Math.Ceiling(width * scale);
        long scaledHeight = (long)Math.Ceiling(height * scale);

        if (scaledWidth > MaximumFrameSide || scaledHeight > MaximumFrameSide || scaledWidth * scaledHeight > MaximumFramePixels)
        {
            throw new NotSupportedException(
                $"The recording area {width} x {height} has an aspect ratio that the video encoder cannot scale to its minimum frame size. Select a recording area with less extreme proportions.");
        }

        return ((int)((scaledWidth + 1) & ~1), (int)((scaledHeight + 1) & ~1));
    }

    private MediaFoundationWriter(GraphicsDevice graphics, RecordingOptions options, int width, int height, Guid codec)
    {
        Width = width;
        Height = height;
        try
        {
            deviceManager = MediaFactory.MFCreateDXGIDeviceManager();
            deviceManager.ResetDevice(graphics.Device).CheckError();
            using IMFAttributes attributes = MediaFactory.MFCreateAttributes(5);
            attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u).CheckError();
            attributes.Set(SinkWriterAttributeKeys.LowLatency, 1u).CheckError();
            // The fixed-size GPU pool bounds in-flight samples. Do not make WriteSample wait for presentation time.
            attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u).CheckError();
            attributes.Set(TranscodeAttributeKeys.TranscodeContainertype, TranscodeContainerTypeGuids.Mpeg4).CheckError();
            attributes.Set(SinkWriterAttributeKeys.D3DManager, deviceManager).CheckError();
            writer = MediaFactory.MFCreateSinkWriterFromURL(options.OutputPath, null!, attributes);
            using IMFMediaType videoOut = CreateVideoType(codec, width, height, options.FramesPerSecond);
            videoOut.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)options.VideoBitrate).CheckError();
            videoOut.Set(MediaTypeAttributeKeys.Mpeg2Profile, codec == VideoFormatGuids.Hevc ? 1u : 77u).CheckError(); // HEVC Main / H.264 Main
            videoStream = writer.AddStream(videoOut);
            using IMFMediaType videoIn = CreateVideoType(VideoFormatGuids.NV12, width, height, options.FramesPerSecond);
            writer.SetInputMediaType(videoStream, videoIn, null!);
            if (options.HasAudio) AddAudio(options.AudioBitrate);
            Encoder = InspectVideoEncoder();
            // Windows can silently fall back to its software encoders when no hardware encoder accepts the
            // frame. The DX12 fallback also reports hardware acceleration, so reject it by name explicitly.
            bool softwareFallback = Encoder.Name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);
            if (options.RequireHardwareEncoder && (softwareFallback || !Encoder.IsHardwareAccelerated || !Encoder.IsD3D11Aware))
                throw new NotSupportedException($"Windows selected '{Encoder.Name}', which is not a usable hardware video encoder for a {width} x {height} recording. Select a larger recording area, or disable RequireHardwareEncoder to allow Windows software encoding.");
            writer.BeginWriting();
            started = true;
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Downscale to the encoder's frame limits, keeping the aspect ratio. Encoders reject larger frames.</summary>
    private static (int Width, int Height) FitSize(int width, int height, int maxSide, int maxPixels)
    {
        double scale = Math.Min(1, Math.Min((double)maxSide / Math.Max(width, height), Math.Sqrt((double)maxPixels / ((long)width * height))));
        if (scale >= 1) return (width, height);
        return (Math.Max(2, (int)(width * scale) & ~1), Math.Max(2, (int)(height * scale) & ~1));
    }

    private static IMFMediaType CreateType(Guid major, Guid subtype)
    {
        IMFMediaType type = MediaFactory.MFCreateMediaType();
        try
        {
            type.Set(MediaTypeAttributeKeys.MajorType, major).CheckError();
            type.Set(MediaTypeAttributeKeys.Subtype, subtype).CheckError();
            return type;
        }
        catch { type.Dispose(); throw; }
    }

    private static IMFMediaType CreateVideoType(Guid subtype, int width, int height, int fps)
    {
        IMFMediaType type = CreateType(MediaTypeGuids.Video, subtype);
        try
        {
            type.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive).CheckError();
            SetRatio(type, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height);
            SetRatio(type, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1);
            SetRatio(type, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1);
            type.Set(MediaTypeAttributeKeys.VideoPrimaries, 2u).CheckError(); // BT.709
            type.Set(MediaTypeAttributeKeys.TransferFunction, 5u).CheckError(); // BT.709
            type.Set(MediaTypeAttributeKeys.YuvMatrix, 1u).CheckError(); // BT.709
            type.Set(MediaTypeAttributeKeys.VideoNominalRange, 2u).CheckError(); // 16–235
            return type;
        }
        catch { type.Dispose(); throw; }
    }

    private void AddAudio(int bitrate)
    {
        using IMFMediaType output = CreateType(MediaTypeGuids.Audio, AudioFormatGuids.Aac);
        output.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u).CheckError();
        output.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, 48_000u).CheckError();
        output.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u).CheckError();
        output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(bitrate / 8)).CheckError();
        output.Set(MediaTypeAttributeKeys.AacPayloadType, 0u).CheckError();
        output.Set(MediaTypeAttributeKeys.AacAudioProfileLevelIndication, 0x29u).CheckError();
        audioStream = writer.AddStream(output);
        using IMFMediaType input = CreateType(MediaTypeGuids.Audio, AudioFormatGuids.Pcm);
        input.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u).CheckError();
        input.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, 48_000u).CheckError();
        input.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u).CheckError();
        input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 4u).CheckError();
        input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, 192_000u).CheckError();
        writer.SetInputMediaType(audioStream, input, null!);
    }

    private VideoEncoderInfo InspectVideoEncoder()
    {
        using IMFSinkWriterEx extended = writer.QueryInterface<IMFSinkWriterEx>();
        for (int i = 0; i < 8; i++)
        {
            Guid category;
            IMFTransform transform;
            try { extended.GetTransformForStream(videoStream, i, out category, out transform); }
            catch (SharpGenException) { break; }
            using (transform)
            {
                if (category != TransformCategoryGuids.VideoEncoder) continue;
                ConfigureLowLatency(transform);
                using IMFAttributes attributes = transform.Attributes;
                bool hardware = !string.IsNullOrEmpty(GetString(attributes, TransformAttributeKeys.MftEnumHardwareUrlAttribute));
                bool d3d11 = attributes.GetUInt32(TransformAttributeKeys.D3D11Aware, out uint aware).Success && aware != 0;
                string name = GetString(attributes, TransformAttributeKeys.MftFriendlyNameAttribute) ?? (hardware ? "Windows hardware video encoder" : "Windows video encoder");
                try
                {
                    using IMFAttributes inputAttributes = transform.GetInputStreamAttributes(0);
                    if (inputAttributes.GetUInt32(TransformAttributeKeys.D3D11Bindflags, out uint flags).Success)
                        EncoderBindFlags = (BindFlags)flags;
                }
                catch (SharpGenException) { } // Optional driver-specific texture requirements.
                return new(name, hardware, d3d11);
            }
        }
        throw new NotSupportedException("Media Foundation did not expose the selected video encoder.");
    }

    private static void ConfigureLowLatency(IMFTransform transform)
    {
        // Vortice does not wrap ICodecAPI. Keep only these optional driver hints as native declarations.
        if (transform.QueryInterface(typeof(ICodecAPI).GUID, out nint rawCodec).Failure) return;
        using ComPtr<ICodecAPI> codec = new((ICodecAPI*)rawCodec);
        Guid key = NativeMethods.CODECAPI_AVEncCommonLowLatency;
        VARIANT value = new() { vt = VARENUM.VT_BOOL, boolVal = -1 };
        if (codec.Pointer->IsSupported(&key).Succeeded) codec.Pointer->SetValue(&key, &value);
        key = NativeMethods.CODECAPI_AVEncMPVDefaultBPictureCount;
        value = new() { vt = VARENUM.VT_UI4, ulVal = 0 };
        if (codec.Pointer->IsSupported(&key).Succeeded) codec.Pointer->SetValue(&key, &value);
    }

    private static string? GetString(IMFAttributes attributes, Guid key)
    {
        try { return attributes.GetString(key); }
        catch (SharpGenException) { return null; }
    }

    private static void SetRatio(IMFAttributes attributes, Guid key, uint first, uint second) =>
        attributes.Set(key, ((ulong)first << 32) | second).CheckError();

    public void WriteVideo(IMFSample sample, long timestamp, long duration, bool discontinuity)
    {
        sample.SampleTime = timestamp;
        sample.SampleDuration = duration;
        if (discontinuity) sample.Set(SampleAttributeKeys.Discontinuity, 1u).CheckError();

        try
        {
            writer.WriteSample(videoStream, sample);
        }
        catch (SharpGenException ex)
        {
            throw new InvalidOperationException(
                $"The video encoder '{Encoder.Name}' failed while writing a {Width} x {Height} frame ({ex.Message}). " +
                "This usually means the recording area is too small for this encoder or the GPU encoder stopped responding. " +
                "Select a larger recording area, or disable 'Require hardware encoder'.", ex);
        }
    }

    public void WriteAudio(ReadOnlySpan<short> pcm, long frameOffset)
    {
        using IMFSample sample = MediaFactory.MFCreateSample();
        using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(pcm.Length * sizeof(short));
        buffer.Lock(out nint destination, out _, out _);
        try { pcm.CopyTo(new Span<short>((void*)destination, pcm.Length)); }
        finally { buffer.Unlock(); }
        buffer.CurrentLength = pcm.Length * sizeof(short);
        sample.AddBuffer(buffer);
        sample.SampleTime = frameOffset * TimeSpan.TicksPerSecond / 48_000;
        sample.SampleDuration = (frameOffset + pcm.Length / 2) * TimeSpan.TicksPerSecond / 48_000 - sample.SampleTime;
        writer.WriteSample(audioStream, sample);
    }

    public void Finish()
    {
        if (started && !finalized)
        {
            writer.NotifyEndOfSegment(videoStream);
            writer.Finalize();
            finalized = true;
        }
    }

    public void Dispose()
    {
        // Finalization is explicit: failures must reach the caller, never be hidden during disposal.
        writer?.Dispose(); deviceManager?.Dispose();
    }
}
