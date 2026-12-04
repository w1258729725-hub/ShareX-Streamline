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

using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShareX.Tools.Localization;
using SkiaSharp;
using System.Collections.ObjectModel;

namespace ShareX.Tools;

public sealed record VideoTrimmerThumbnail(double Position, Bitmap Image);

/// <summary>One entry of the annotation colour dropdown: the hex value plus a brush to preview it.</summary>
public sealed record AnnotationPaletteColor(string Hex, IBrush Brush);

/// <summary>Fill presets: nothing, the neutral dark plate, or the annotation's own colour.</summary>
public enum AnnotationFillMode
{
    Default,
    Color,
    None
}

/// <summary>One entry of the fill dropdown.</summary>
public sealed record AnnotationFillOption(string Name, AnnotationFillMode Mode);

public sealed partial class VideoTrimmerViewModel : ViewModelBase, IDisposable
{
    private readonly VideoTrimmerService _service;
    private readonly WindowsMediaPlayer _player;
    private readonly Func<string?>? _resolveFFmpegPath;
    private readonly Action? _playNotificationSound;
    private readonly string? _sourceToDeleteOnClose;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<VideoTrimmerThumbnail> _thumbnails = [];
    // Files that only exist to be put on the clipboard; they are removed when the window closes.
    private readonly List<string> _temporaryOutputs = [];
    // Paths the user explicitly exported to; these are never deleted.
    private readonly List<string> _explicitOutputs = [];
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _exportCancellation;
    private bool _disposed;
    private bool _updatingPlaybackPosition;
    private bool _annotateAfterPlayback;

    [ObservableProperty] private string _inputFilePath = string.Empty;
    [ObservableProperty] private double _duration;
    [ObservableProperty] private double _position;
    [ObservableProperty] private double _start;
    [ObservableProperty] private double _end;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private string _statusText = Strings.VideoTrimmer_ChooseVideo;
    [ObservableProperty] private string _outputFilePath = string.Empty;
    [ObservableProperty] private bool _precise;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isExporting;
    [ObservableProperty] private double _progress;

    private readonly ObservableCollection<VideoAnnotation> _annotations = [];

    private const float DefaultAnnotationFontSize = 48;
    private const string DefaultAnnotationFontFamily = "Microsoft YaHei UI";
    private const double DefaultAnnotationDuration = 3;
    private const float DefaultAnnotationStrokeWidth = 6;
    private const float MaxAnnotationStrokeWidth = 10;

    [ObservableProperty] private VideoAnnotationTool _activeAnnotationTool = VideoAnnotationTool.Select;
    [ObservableProperty] private VideoAnnotation? _selectedAnnotation;
    [ObservableProperty] private int _annotationRevision;
    [ObservableProperty] private int _videoWidth = 1920;
    [ObservableProperty] private int _videoHeight = 1080;

    /// <summary>
    /// True while the user edits annotations on a captured still frame. The native video preview always
    /// paints above Avalonia visuals, so it is hidden and replaced by <see cref="AnnotationFrame"/>.
    /// </summary>
    [ObservableProperty] private bool _isAnnotating;
    [ObservableProperty] private Bitmap? _annotationFrame;
    private CancellationTokenSource? _frameCancellation;

    public bool ShowVideo => HasVideo && !IsAnnotating;

    /// <summary>Annotations burned into the export, in insertion order.</summary>
    public ObservableCollection<VideoAnnotation> Annotations => _annotations;

    public bool HasAnnotations => _annotations.Count > 0;
    public bool HasSelectedAnnotation => SelectedAnnotation != null;
    public bool SelectedAnnotationIsText => SelectedAnnotation?.Kind == VideoAnnotationKind.Text;

    public bool IsSelectTool
    {
        get => ActiveAnnotationTool == VideoAnnotationTool.Select;
        set { if (value) ActiveAnnotationTool = VideoAnnotationTool.Select; }
    }

    public bool IsTextTool
    {
        get => ActiveAnnotationTool == VideoAnnotationTool.Text;
        set { if (value) ActiveAnnotationTool = VideoAnnotationTool.Text; }
    }

    public bool IsRectangleTool
    {
        get => ActiveAnnotationTool == VideoAnnotationTool.Rectangle;
        set { if (value) ActiveAnnotationTool = VideoAnnotationTool.Rectangle; }
    }

    public IReadOnlyList<AnnotationPaletteColor> AnnotationPalette { get; } =
    [
        new("#FF3B30", new SolidColorBrush(Color.Parse("#FF3B30"))),
        new("#FFD60A", new SolidColorBrush(Color.Parse("#FFD60A"))),
        new("#34C759", new SolidColorBrush(Color.Parse("#34C759"))),
        new("#0A84FF", new SolidColorBrush(Color.Parse("#0A84FF"))),
        new("#FFFFFF", new SolidColorBrush(Colors.White))
    ];

    /// <summary>Dropdown selection; keeps the colour preview and the stored hex in sync.</summary>
    public AnnotationPaletteColor? SelectedPaletteColor
    {
        get => AnnotationPalette.FirstOrDefault(color =>
            string.Equals(color.Hex, SelectedAnnotationColor, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value == null) return;
            SelectedAnnotationColor = value.Hex;
            OnPropertyChanged(nameof(SelectedPaletteColor));
        }
    }

    public string AnnotationRangeText => SelectedAnnotation is { } annotation
        ? $"{FormatTime(annotation.Start)} - {FormatTime(annotation.End)}"
        : string.Empty;

    public string SelectedAnnotationText
    {
        get => SelectedAnnotation?.Text ?? string.Empty;
        set
        {
            if (SelectedAnnotation is not { } annotation || annotation.Text == value) return;
            annotation.Text = value;
            GrowTextBounds(annotation);
            NotifyAnnotationsChanged();
            OnPropertyChanged(nameof(SelectedAnnotationText));
        }
    }

    /// <summary>
    /// Keeps the text box large enough for its content. The box only ever grows, so a size the user
    /// dragged manually is preserved when the text gets shorter.
    /// </summary>
    private void GrowTextBounds(VideoAnnotation annotation)
    {
        if (annotation.Kind != VideoAnnotationKind.Text) return;

        SKSize measured = VideoAnnotationRenderer.MeasureText(annotation.Text, annotation.FontSize,
            annotation.FontFamily, annotation.Padding);

        if (measured.Width <= annotation.Bounds.Width && measured.Height <= annotation.Bounds.Height) return;

        float width = Math.Max(annotation.Bounds.Width, measured.Width);
        float height = Math.Max(annotation.Bounds.Height, measured.Height);
        annotation.Bounds = ClampToVideo(new SKRect(annotation.Bounds.Left, annotation.Bounds.Top,
            annotation.Bounds.Left + width, annotation.Bounds.Top + height));
    }

    public double SelectedAnnotationFontSize
    {
        get => SelectedAnnotation?.FontSize ?? DefaultAnnotationFontSize;
        set
        {
            if (SelectedAnnotation is not { } annotation) return;
            float clamped = (float)Math.Clamp(value, 8, 240);
            if (Math.Abs(annotation.FontSize - clamped) < 0.01) return;
            annotation.FontSize = clamped;
            GrowTextBounds(annotation);
            NotifyAnnotationsChanged();
            OnPropertyChanged(nameof(SelectedAnnotationFontSize));
            OnPropertyChanged(nameof(SelectedAnnotationFontSizeText));
        }
    }

    /// <summary>
    /// Border thickness of the selected box annotation, in whole video pixels. Only values above zero are kept,
    /// so a box never loses its outline.
    /// </summary>
    public double SelectedAnnotationStrokeWidth
    {
        get => SelectedAnnotation?.StrokeWidth ?? DefaultAnnotationStrokeWidth;
        set
        {
            if (SelectedAnnotation is not { } annotation) return;
            float clamped = (float)Math.Clamp(Math.Round(value), 1, MaxAnnotationStrokeWidth);
            if (Math.Abs(annotation.StrokeWidth - clamped) < 0.01) return;
            annotation.StrokeWidth = clamped;
            NotifyAnnotationsChanged();
            OnPropertyChanged(nameof(SelectedAnnotationStrokeWidth));
            OnPropertyChanged(nameof(SelectedAnnotationStrokeWidthOption));
        }
    }

    public string? SelectedAnnotationColor
    {
        get => SelectedAnnotation is { Kind: VideoAnnotationKind.Text } annotation ? annotation.TextColor : SelectedAnnotation?.StrokeColor;
        set
        {
            if (SelectedAnnotation is not { } annotation || string.IsNullOrWhiteSpace(value)) return;

            if (annotation.Kind == VideoAnnotationKind.Text)
            {
                annotation.TextColor = value;
            }
            else
            {
                annotation.StrokeColor = value;
            }

            // A colour-based fill follows the annotation colour; the neutral plate and "no fill" stay untouched.
            if (SKColor.TryParse(annotation.FillColor, out SKColor fill) && fill.Alpha > 0 && !IsNeutralDark(fill) &&
                SKColor.TryParse(value, out SKColor newColor))
            {
                annotation.FillColor = newColor.WithAlpha(fill.Alpha).ToString();
            }

            NotifyAnnotationsChanged();
            OnPropertyChanged(nameof(SelectedAnnotationColor));
            OnPropertyChanged(nameof(SelectedPaletteColor));
        }
    }

    private static bool IsNeutralDark(SKColor color)
    {
        int spread = Math.Max(color.Red, Math.Max(color.Green, color.Blue)) -
                     Math.Min(color.Red, Math.Min(color.Green, color.Blue));
        return color.Red < 48 && color.Green < 48 && color.Blue < 48 && spread < 12;
    }

    /// <summary>
    /// Fill presets: the neutral dark plate (<c>Default</c>), the annotation's own colour (<c>Color</c>),
    /// or no overlay at all (<c>None</c>).
    /// </summary>
    public IReadOnlyList<AnnotationFillOption> FillOptions { get; } =
    [
        new(Strings.VideoTrimmer_AnnotationFillDefault, AnnotationFillMode.Default),
        new(Strings.VideoTrimmer_AnnotationFillColor, AnnotationFillMode.Color),
        new(Strings.VideoTrimmer_AnnotationFillNone, AnnotationFillMode.None)
    ];

    private const string DefaultFillColor = "#B3000000";
    private const byte ColorFillAlpha = 60;

    public AnnotationFillOption? SelectedFillOption
    {
        get
        {
            if (SelectedAnnotation is not { } annotation) return null;
            if (!SKColor.TryParse(annotation.FillColor, out SKColor fill) || fill.Alpha == 0)
            {
                return FillOptions.First(option => option.Mode == AnnotationFillMode.None);
            }

            // A neutral dark plate is the "Default" preset; anything else is the annotation colour.
            bool neutralDark = IsNeutralDark(fill);

            return FillOptions.First(option =>
                option.Mode == (neutralDark ? AnnotationFillMode.Default : AnnotationFillMode.Color));
        }
        set
        {
            if (SelectedAnnotation is not { } annotation || value == null) return;

            annotation.FillColor = value.Mode switch
            {
                AnnotationFillMode.None => "#00000000",
                AnnotationFillMode.Color => FillColorFromAnnotationColor(annotation, ColorFillAlpha),
                _ => DefaultFillColor
            };

            NotifyAnnotationsChanged();
            OnPropertyChanged(nameof(SelectedFillOption));
        }
    }

    private string FillColorFromAnnotationColor(VideoAnnotation annotation, byte alpha)
    {
        string? source = annotation.Kind == VideoAnnotationKind.Text ? annotation.TextColor : annotation.StrokeColor;
        SKColor color = SKColor.TryParse(source ?? SelectedAnnotationColor, out SKColor parsed)
            ? parsed
            : new SKColor(0xFF, 0x3B, 0x30);
        return color.WithAlpha(alpha).ToString();
    }

    /// <summary>Text form of <see cref="SelectedAnnotationFontSize"/>; keeps the text box tolerant of partial input.</summary>
    public string SelectedAnnotationFontSizeText
    {
        get => (SelectedAnnotation?.FontSize ?? DefaultAnnotationFontSize)
            .ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double size))
            {
                SelectedAnnotationFontSize = size;
            }
        }
    }

    /// <summary>Border thickness choices offered by the width dropdown: whole pixels from 1 to 10.</summary>
    public IReadOnlyList<int> StrokeWidthOptions { get; } = Enumerable.Range(1, (int)MaxAnnotationStrokeWidth).ToArray();

    /// <summary>
    /// Selected entry of the width dropdown. A stored thickness outside the offered range is shown clamped, so
    /// older annotations keep a valid selection.
    /// </summary>
    public int SelectedAnnotationStrokeWidthOption
    {
        get => (int)Math.Clamp(Math.Round(SelectedAnnotation?.StrokeWidth ?? DefaultAnnotationStrokeWidth),
            1, MaxAnnotationStrokeWidth);
        set => SelectedAnnotationStrokeWidth = value;
    }

    public VideoTrimmerViewModel(string ffmpegPath, WindowsMediaPlayer player, Action? playNotificationSound = null,
        Func<string?>? resolveFFmpegPath = null, string? sourceToDeleteOnClose = null)
    {
        _service = new(ffmpegPath);
        _player = player;
        _resolveFFmpegPath = resolveFFmpegPath;
        _playNotificationSound = playNotificationSound;
        _sourceToDeleteOnClose = sourceToDeleteOnClose;
        _player.PositionChanged += UpdatePlaybackPosition;
        _player.IsPlayingChanged += UpdatePlaybackState;
        _player.PlaybackFailed += HandlePlaybackFailure;
    }

    public Func<Task<string?>>? SelectInputRequested { get; set; }
    public Func<string, Task<string?>>? SelectOutputRequested { get; set; }
    public Action<string>? ShowErrorRequested { get; set; }
    public IReadOnlyList<VideoTrimmerThumbnail> Thumbnails => _thumbnails;
    public bool HasVideo => Duration > 0;
    public bool HasStatus => !string.IsNullOrEmpty(StatusText);
    public string PlayActionText => IsPlaying ? Strings.AnimatedGifTrimmer_Pause : Strings.AnimatedGifTrimmer_Play;
    public bool CanEdit => HasVideo && !IsExporting;
    public bool CanTrim => CanEdit && (Start >= 0.001 || End <= Duration - 0.001);
    public bool CanBrowse => !IsExporting;
    public bool IsWorking => IsLoading || IsExporting;
    public bool CanUsePrimaryAction => IsExporting || HasVideo;
    public bool CanCopy => HasVideo && !IsExporting;
    public bool CanExportGif => HasVideo && !IsExporting;
    public bool HasOutput => !string.IsNullOrEmpty(OutputFilePath);
    public System.Windows.Input.ICommand PrimaryActionCommand => IsExporting ? CancelCommand : ExportCommand;
    public string PrimaryActionText => IsExporting ? Strings.VideoTrimmer_Cancel : Strings.VideoTrimmer_Export;
    public bool Lossless
    {
        get => !Precise;
        set { if (value) Precise = false; }
    }
    public string PositionText => FormatTime(Position);
    public string DurationText => FormatTime(Duration);
    public string StartTimeText => FormatTime(Start);
    public string EndTimeText => FormatTime(End);
    public string SelectionDurationText => FormatTime(End - Start);
    public string SelectionText => string.Format(Strings.VideoTrimmer_Selection, FormatTime(End - Start));
    public string InputDisplay => string.IsNullOrEmpty(InputFilePath) ? Strings.VideoTrimmer_ChooseVideo : InputFilePath;

    public static string FormatTime(double seconds)
    {
        TimeSpan time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
    }

    public void SetStartTime(string? text)
    {
        if (TryParseTime(text, out double seconds)) Start = seconds;
        OnPropertyChanged(nameof(StartTimeText));
    }

    public void SetEndTime(string? text)
    {
        if (TryParseTime(text, out double seconds)) End = seconds;
        OnPropertyChanged(nameof(EndTimeText));
    }

    internal static bool TryParseTime(string? text, out double seconds)
    {
        seconds = 0;
        string[] parts = text?.Trim().Split(':') ?? [];
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int hours) ||
            !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int minutes) ||
            !double.TryParse(parts[2], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out double secondsPart) ||
            hours < 0 || minutes is < 0 or > 59 || secondsPart is < 0 or >= 60)
        {
            return false;
        }

        seconds = hours * 3600d + minutes * 60d + secondsPart;
        return double.IsFinite(seconds);
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (!CanBrowse || SelectInputRequested == null) return;
        try
        {
            string? file = await SelectInputRequested();
            if (file != null && !_disposed) await LoadInputAsync(file);
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    public async Task LoadInputAsync(string file)
    {
        if (!CanBrowse || _disposed) return;
        _loadCancellation?.Cancel();
        if (IsAnnotating) IsAnnotating = false;
        _player.Unload();
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _loadCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        Duration = 0;
        Position = Start = End = 0;
        _annotations.Clear();
        SelectedAnnotation = null;
        NotifyAnnotationsChanged();
        ClearThumbnails();
        InputFilePath = file;
        OutputFilePath = string.Empty;
        IsLoading = true;
        StatusText = Strings.VideoTrimmer_Loading;
        try
        {
            if (!File.Exists(file)) throw new FileNotFoundException(Strings.VideoTrimmer_InvalidVideo);
            VideoPlaybackInfo info = await _player.LoadAsync(file, token);
            token.ThrowIfCancellationRequested();
            _updatingPlaybackPosition = true;
            try
            {
                Duration = info.Duration;
                End = info.Duration;
                Position = 0;
                VideoWidth = info.Width > 1 ? info.Width : 1920;
                VideoHeight = info.Height > 1 ? info.Height : 1080;
            }
            finally { _updatingPlaybackPosition = false; }
            // The filmstrip has its own persistent decoder. Building it cannot move the playback cursor.
            // Thumbnail failures are nonfatal; native playback may support formats the reader cannot convert.
            try
            {
                var thumbnails = await NativeVideoThumbnails.CreateAsync(file, info.Duration, token);
                if (token.IsCancellationRequested || _disposed)
                {
                    foreach (var thumbnail in thumbnails) thumbnail.Image.Dispose();
                    token.ThrowIfCancellationRequested();
                    return;
                }
                _thumbnails.AddRange(thumbnails);
                OnPropertyChanged(nameof(Thumbnails));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                token.ThrowIfCancellationRequested();
                System.Diagnostics.Debug.WriteLine(ex);
            }

            StatusText = string.Empty;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                StatusText = string.Format(Strings.VideoTrimmer_PlaybackError, ex.Message);
                ShowErrorRequested?.Invoke(StatusText);
            }
        }
        finally
        {
            if (_loadCancellation == cancellation)
            {
                _loadCancellation = null;
                IsLoading = false;
            }
        }
    }

    partial void OnPositionChanged(double value)
    {
        if (!double.IsFinite(value) || value < 0 || value > Duration)
        {
            Position = double.IsFinite(value) ? Math.Clamp(value, 0, Duration) : 0;
            return;
        }

        OnPropertyChanged(nameof(PositionText));
        if (HasVideo && !_disposed && !_updatingPlaybackPosition) _player.Seek(value);
        if (IsAnnotating && !_disposed && !_updatingPlaybackPosition) _ = RefreshAnnotationFrameAsync();
        else if (IsPlaying && !_disposed) RefreshVideoOverlay();
    }

    private void UpdatePlaybackPosition(double position)
    {
        if (_disposed || !HasVideo) return;
        bool reachedEnd = IsPlaying && position >= End;
        if (reachedEnd) _player.Pause();
        _updatingPlaybackPosition = true;
        try
        {
            Position = reachedEnd ? End : position;
        }
        finally { _updatingPlaybackPosition = false; }
        if (reachedEnd) _player.Seek(End);
    }

    private void UpdatePlaybackState(bool playing)
    {
        IsPlaying = playing;
        RefreshVideoOverlay();

        // Playback paused: bring the annotation still frame back so text and boxes are visible again.
        if (!playing && _annotateAfterPlayback && !_disposed && HasVideo)
        {
            _annotateAfterPlayback = false;
            _ = EnterAnnotationModeAsync();
        }
    }

    private void HandlePlaybackFailure(Exception error)
    {
        if (_disposed) return;
        _loadCancellation?.Cancel();
        Duration = 0;
        ClearThumbnails();
        StatusText = string.Format(Strings.VideoTrimmer_PlaybackError, error.Message);
        ShowErrorRequested?.Invoke(StatusText);
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (!CanEdit) return;

        // Playback uses the smooth native video, so the annotation overlay has to step aside. Remember that we
        // were annotating and restore the still frame as soon as playback pauses again.
        if (IsAnnotating)
        {
            _annotateAfterPlayback = true;
            ActiveAnnotationTool = VideoAnnotationTool.Select;
            IsAnnotating = false;
        }

        if (IsPlaying) _player.Pause();
        else
        {
            if (Position < Start || Position >= End - 0.001) Position = Start;
            _player.Play();
        }
    }

    [RelayCommand] private void StepBackward() { if (CanEdit) _player.StepFrame(false); }
    [RelayCommand] private void StepForward() { if (CanEdit) _player.StepFrame(true); }
    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayActionText));
    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnStartChanged(double value)
    {
        double clamped = double.IsFinite(value) ? Math.Clamp(value, 0, Math.Max(0, End - MinimumSelection)) : 0;
        if (value != clamped) { Start = clamped; return; }
        OnPropertyChanged(nameof(StartTimeText));
        OnPropertyChanged(nameof(SelectionDurationText));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(CanTrim));
        OnPropertyChanged(nameof(CanUsePrimaryAction));
        if (HasVideo) Position = Start;
    }

    partial void OnEndChanged(double value)
    {
        double clamped = double.IsFinite(value) ? Math.Clamp(value, Math.Min(Duration, Start + MinimumSelection), Duration) : Duration;
        if (value != clamped) { End = clamped; return; }
        OnPropertyChanged(nameof(EndTimeText));
        OnPropertyChanged(nameof(SelectionDurationText));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(CanTrim));
        OnPropertyChanged(nameof(CanUsePrimaryAction));
        if (HasVideo) Position = End;
    }

    private double MinimumSelection => Math.Min(0.001, Duration);
    partial void OnDurationChanged(double value)
    {
        OnPropertyChanged(nameof(HasVideo));
        OnPropertyChanged(nameof(ShowVideo));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanTrim));
        OnPropertyChanged(nameof(CanUsePrimaryAction));
        OnPropertyChanged(nameof(CanCopy));
        OnPropertyChanged(nameof(CanExportGif));
        OnPropertyChanged(nameof(DurationText));
    }
    partial void OnInputFilePathChanged(string value) => OnPropertyChanged(nameof(InputDisplay));
    partial void OnOutputFilePathChanged(string value) => OnPropertyChanged(nameof(HasOutput));
    partial void OnPreciseChanged(bool value)
    {
        OnPropertyChanged(nameof(Lossless));
    }
    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsWorking));
    partial void OnIsExportingChanged(bool value)
    {
        if (value) _player.Pause();
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanTrim));
        OnPropertyChanged(nameof(CanBrowse));
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(CanUsePrimaryAction));
        OnPropertyChanged(nameof(CanCopy));
        OnPropertyChanged(nameof(CanExportGif));
        OnPropertyChanged(nameof(PrimaryActionCommand));
        OnPropertyChanged(nameof(PrimaryActionText));
    }

    [RelayCommand] private void SetStart() { if (CanEdit) Start = Position; }
    [RelayCommand] private void SetEnd() { if (CanEdit) End = Position; }
    [RelayCommand] private void Reset() { if (CanEdit) { Start = 0; End = Duration; Position = 0; } }
    [RelayCommand] private void OpenOutput() { if (HasOutput) ShareX.HelpersLib.FileHelpers.OpenFolderWithFile(OutputFilePath); }
    [RelayCommand]
    private void Cancel()
    {
        _loadCancellation?.Cancel();
        _exportCancellation?.Cancel();
        if (!IsExporting) StatusText = Strings.VideoTrimmer_Cancelled;
    }

    [RelayCommand]
    private Task ExportAsync() => SaveAsync(copyToClipboard: false);

    [RelayCommand]
    private Task CopyToClipboardAsync() => SaveAsync(copyToClipboard: true);

    private async Task SaveAsync(bool copyToClipboard)
    {
        if (!HasVideo || IsExporting || _disposed) return;

        // A selection that covers the whole video does not need a re-encode: save a copy of the source file or
        // put the source file itself on the clipboard. Annotations always require an FFmpeg pass.
        bool hasAnnotations = _annotations.Count > 0;
        bool trim = CanTrim || hasAnnotations;
        bool reencode = Precise || hasAnnotations;
        string extension = trim && reencode ? ".mp4" : Path.GetExtension(InputFilePath);

        if (trim && _resolveFFmpegPath != null)
        {
            // Playback can open without FFmpeg installed. Resolve/download the configured executable only for export.
            string? ffmpegPath = _resolveFFmpegPath();
            if (string.IsNullOrEmpty(ffmpegPath)) return;
            _service.FFmpegPath = ffmpegPath;
        }

        string? output;

        if (copyToClipboard)
        {
            // The clipboard copy must not leave a file behind, so a trimmed clip is rendered to a temporary file.
            output = trim
                ? ShareX.HelpersLib.FileHelpers.GetUniqueFilePath(Path.Combine(
                    GetTemporaryExportFolder(),
                    Path.GetFileNameWithoutExtension(InputFilePath) + "-trimmed" + extension))
                : InputFilePath;

            if (trim)
            {
                _temporaryOutputs.Add(output);
            }
        }
        else
        {
            if (SelectOutputRequested == null) return;
            string suggestedName = Path.GetFileNameWithoutExtension(InputFilePath) + (trim ? "-trimmed" : string.Empty) + extension;
            output = await SelectOutputRequested(suggestedName);
            if (output == null) return;

            _explicitOutputs.Add(output);
        }

        if (!trim)
        {
            try
            {
                if (!copyToClipboard && !string.Equals(Path.GetFullPath(output), Path.GetFullPath(InputFilePath), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(InputFilePath, output, true);
                }

                CompleteSave(output, copyToClipboard);
            }
            catch (Exception ex)
            {
                StatusText = ex.Message;
                ShowErrorRequested?.Invoke(ex.Message);
            }

            return;
        }

        IsExporting = true;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _exportCancellation = cancellation;
        string? errorMessage = null;
        try
        {
            _loadCancellation?.Cancel();
            Progress = 0;
            StatusText = Strings.VideoTrimmer_Exporting;
            await _service.TrimAsync(InputFilePath, output, Start, End, Duration, reencode,
                new Progress<double>(value => { if (!cancellation.IsCancellationRequested && !_disposed) Progress = value; }), cancellation.Token,
                _annotations, VideoWidth, VideoHeight);
            Progress = 100;
            CompleteSave(output, copyToClipboard);
        }
        catch (OperationCanceledException)
        {
            Progress = 0;
            StatusText = Strings.VideoTrimmer_Cancelled;
        }
        catch (Exception ex)
        {
            Progress = 0;
            StatusText = ex.Message;
            if (!cancellation.IsCancellationRequested) errorMessage = ex.Message;
        }
        finally
        {
            _exportCancellation = null;
            IsExporting = false;
        }

        if (errorMessage != null && !_disposed) ShowErrorRequested?.Invoke(errorMessage);
    }

    private void CompleteSave(string output, bool copyToClipboard)
    {
        OutputFilePath = output;

        if (copyToClipboard)
        {
            if (ShareX.HelpersLib.ClipboardHelpers.CopyFile(output))
            {
                StatusText = Strings.VideoTrimmer_CopiedToClipboard;
                _playNotificationSound?.Invoke();
            }
            else
            {
                StatusText = Strings.VideoTrimmer_CopyToClipboardFailed;
                ShowErrorRequested?.Invoke(StatusText);
            }
        }
        else
        {
            StatusText = string.Format(Strings.VideoTrimmer_Saved, output);
            _playNotificationSound?.Invoke();
        }
    }

    #region Annotations

    partial void OnSelectedAnnotationChanged(VideoAnnotation? value)
    {
        OnPropertyChanged(nameof(HasSelectedAnnotation));
        OnPropertyChanged(nameof(SelectedAnnotationIsText));
        OnPropertyChanged(nameof(SelectedAnnotationText));
        OnPropertyChanged(nameof(SelectedAnnotationFontSize));
        OnPropertyChanged(nameof(SelectedAnnotationFontSizeText));
        OnPropertyChanged(nameof(SelectedAnnotationStrokeWidth));
        OnPropertyChanged(nameof(SelectedAnnotationStrokeWidthOption));
        OnPropertyChanged(nameof(SelectedAnnotationColor));
        OnPropertyChanged(nameof(SelectedPaletteColor));
        OnPropertyChanged(nameof(SelectedFillOption));
        OnPropertyChanged(nameof(AnnotationRangeText));
        NotifyAnnotationsChanged();
    }

    partial void OnActiveAnnotationToolChanged(VideoAnnotationTool value)
    {
        OnPropertyChanged(nameof(IsSelectTool));
        OnPropertyChanged(nameof(IsTextTool));
        OnPropertyChanged(nameof(IsRectangleTool));

        // Placing a text or box needs a still frame: the native video window would swallow both the
        // pointer input and the overlay rendering.
        if (value != VideoAnnotationTool.Select && HasVideo && !IsAnnotating)
        {
            _ = EnterAnnotationModeAsync();
        }
    }

    partial void OnIsAnnotatingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowVideo));
        _player.SetPreviewVisible(!value);

        if (!value)
        {
            ClearAnnotationFrame();
        }
    }

    /// <summary>Switches the preview to the still frame the annotations are drawn on.</summary>
    public async Task EnterAnnotationModeAsync()
    {
        if (!HasVideo || IsAnnotating)
        {
            return;
        }

        IsAnnotating = true;
        await RefreshAnnotationFrameAsync();
    }

    private async Task RefreshAnnotationFrameAsync()
    {
        if (!HasVideo || _disposed)
        {
            return;
        }

        _frameCancellation?.Cancel();
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _frameCancellation = cancellation;

        try
        {
            _player.Pause();
            Bitmap? frame = await NativeVideoThumbnails.CreateFrameAsync(InputFilePath, Position, cancellation.Token);

            if (cancellation.IsCancellationRequested || _disposed)
            {
                frame?.Dispose();
                return;
            }

            Bitmap? previous = AnnotationFrame;
            AnnotationFrame = frame;
            previous?.Dispose();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                StatusText = string.Format(Strings.VideoTrimmer_PlaybackError, ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_frameCancellation, cancellation))
            {
                _frameCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void ClearAnnotationFrame()
    {
        _frameCancellation?.Cancel();
        Bitmap? previous = AnnotationFrame;
        AnnotationFrame = null;
        previous?.Dispose();
    }

    [RelayCommand]
    private void ExitAnnotationMode()
    {
        ActiveAnnotationTool = VideoAnnotationTool.Select;
        IsAnnotating = false;
    }

    /// <summary>Raises <see cref="AnnotationRevision"/> so the preview overlay and the export pick up edits.</summary>
    public void NotifyAnnotationEdited()
    {
        NotifyAnnotationsChanged();
    }

    /// <summary>
    /// Pushes the annotations for the current time onto the layered window above the native video, so they
    /// stay visible during smooth playback. Passing null hides that window.
    /// </summary>
    private void RefreshVideoOverlay()
    {
        if (_disposed || !HasVideo || IsAnnotating || !IsPlaying)
        {
            _player.UpdateVideoOverlay(null);
            return;
        }

        (int width, int height) = _player.VideoClientSize;

        if (width <= 1 || height <= 1 || !VideoAnnotationRenderer.HasVisibleAnnotations(Annotations, Position))
        {
            _player.UpdateVideoOverlay(null);
            return;
        }

        SKBitmap bitmap = new(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            using (SKCanvas canvas = new(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Scale(width / (float)Math.Max(1, VideoWidth), height / (float)Math.Max(1, VideoHeight));
                VideoAnnotationRenderer.Draw(canvas, Annotations, Position);
            }

            _player.UpdateVideoOverlay(bitmap);
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    private void NotifyAnnotationsChanged()
    {
        AnnotationRevision++;
        OnPropertyChanged(nameof(HasAnnotations));
        OnPropertyChanged(nameof(HasSelectedAnnotation));
        OnPropertyChanged(nameof(AnnotationRangeText));
        RefreshVideoOverlay();
    }

    public VideoAnnotation? FindAnnotationAt(SKPoint point)
    {
        for (int i = _annotations.Count - 1; i >= 0; i--)
        {
            if (_annotations[i].IsVisibleAt(Position) && _annotations[i].HitTest(point))
            {
                return _annotations[i];
            }
        }

        return null;
    }

    public VideoAnnotation AddTextAnnotation(SKPoint point)
    {
        SKSize size = VideoAnnotationRenderer.MeasureText("Text", DefaultAnnotationFontSize, DefaultAnnotationFontFamily, 16);
        (double start, double end) = GetDefaultAnnotationRange();

        SKRect bounds = ClampToVideo(new SKRect(
            point.X - size.Width / 2, point.Y - size.Height / 2,
            point.X + size.Width / 2, point.Y + size.Height / 2));

        VideoAnnotation annotation = new()
        {
            Kind = VideoAnnotationKind.Text,
            Start = start,
            End = end,
            Bounds = bounds,
            Text = "Text",
            FontSize = DefaultAnnotationFontSize,
            FontFamily = DefaultAnnotationFontFamily,
            TextColor = "#FFFFFF",
            FillColor = "#B3000000",
            StrokeColor = "#00000000",
            StrokeWidth = 0,
            CornerRadius = 10,
            Padding = 16
        };

        _annotations.Add(annotation);
        SelectedAnnotation = annotation;
        OnPropertyChanged(nameof(HasAnnotations));
        return annotation;
    }

    public VideoAnnotation AddRectangleAnnotation(SKRect bounds)
    {
        (double start, double end) = GetDefaultAnnotationRange();

        VideoAnnotation annotation = new()
        {
            Kind = VideoAnnotationKind.Rectangle,
            Start = start,
            End = end,
            Bounds = ClampToVideo(bounds),
            StrokeColor = "#FF3B30",
            FillColor = "#00000000",
            StrokeWidth = DefaultAnnotationStrokeWidth,
            CornerRadius = 8,
            Shadow = true
        };

        annotation.NormalizeBounds();
        _annotations.Add(annotation);
        SelectedAnnotation = annotation;
        OnPropertyChanged(nameof(HasAnnotations));
        return annotation;
    }

    public SKRect ClampToVideo(SKRect bounds)
    {
        float width = Math.Clamp(bounds.Width, VideoAnnotation.MinimumSize, Math.Max(VideoAnnotation.MinimumSize, VideoWidth));
        float height = Math.Clamp(bounds.Height, VideoAnnotation.MinimumSize, Math.Max(VideoAnnotation.MinimumSize, VideoHeight));
        float left = Math.Clamp(bounds.Left, 0, Math.Max(0, VideoWidth - width));
        float top = Math.Clamp(bounds.Top, 0, Math.Max(0, VideoHeight - height));
        return new SKRect(left, top, left + width, top + height);
    }

    private (double Start, double End) GetDefaultAnnotationRange()
    {
        double start = Math.Clamp(Position, 0, Math.Max(0, Duration));
        double end = Math.Min(Duration, start + DefaultAnnotationDuration);

        if (end - start < 0.2)
        {
            start = Math.Max(0, Duration - DefaultAnnotationDuration);
            end = Duration;
        }

        return (start, Math.Max(start + 0.2, end));
    }

    public void SelectAnnotation(VideoAnnotation? annotation)
    {
        if (ReferenceEquals(SelectedAnnotation, annotation))
        {
            return;
        }

        SelectedAnnotation = annotation;
    }

    [RelayCommand]
    private void DeleteAnnotation()
    {
        if (SelectedAnnotation is not { } annotation) return;
        _annotations.Remove(annotation);
        SelectedAnnotation = null;
        OnPropertyChanged(nameof(HasAnnotations));
    }

    [RelayCommand]
    private void ClearAnnotations()
    {
        if (_annotations.Count == 0) return;
        _annotations.Clear();
        SelectedAnnotation = null;
        OnPropertyChanged(nameof(HasAnnotations));
    }

    [RelayCommand]
    private void SetAnnotationStart()
    {
        if (SelectedAnnotation is not { } annotation || !HasVideo) return;
        annotation.Start = Math.Clamp(Position, 0, Math.Max(0, annotation.End - 0.05));
        NotifyAnnotationsChanged();
        OnPropertyChanged(nameof(AnnotationRangeText));
    }

    [RelayCommand]
    private void SetAnnotationEnd()
    {
        if (SelectedAnnotation is not { } annotation || !HasVideo) return;
        annotation.End = Math.Clamp(Position, annotation.Start + 0.05, Math.Max(annotation.Start + 0.05, Duration));
        NotifyAnnotationsChanged();
        OnPropertyChanged(nameof(AnnotationRangeText));
    }

    #endregion

    [RelayCommand]
    private async Task ExportGifAsync()
    {
        if (!HasVideo || IsExporting || _disposed) return;

        // GIF export always re-encodes, so FFmpeg is required even for a full-length selection.
        if (_resolveFFmpegPath != null)
        {
            string? ffmpegPath = _resolveFFmpegPath();
            if (string.IsNullOrEmpty(ffmpegPath)) return;
            _service.FFmpegPath = ffmpegPath;
        }

        double start = CanTrim ? Start : 0;
        double end = CanTrim ? End : Duration;
        // The GIF is only rendered to be copied to the clipboard, so it goes to a temporary file as well.
        string output = ShareX.HelpersLib.FileHelpers.GetUniqueFilePath(Path.Combine(
            GetTemporaryExportFolder(),
            Path.GetFileNameWithoutExtension(InputFilePath) + "-clip.gif"));
        _temporaryOutputs.Add(output);

        IsExporting = true;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _exportCancellation = cancellation;
        string? errorMessage = null;
        try
        {
            _loadCancellation?.Cancel();
            Progress = 0;
            StatusText = Strings.VideoTrimmer_Exporting;
            await _service.ExportGifAsync(InputFilePath, output, start, end, Duration,
                new Progress<double>(value => { if (!cancellation.IsCancellationRequested && !_disposed) Progress = value; }), cancellation.Token,
                _annotations, VideoWidth, VideoHeight);
            Progress = 100;
            OutputFilePath = output;

            if (ShareX.HelpersLib.ClipboardHelpers.CopyFile(output))
            {
                StatusText = string.Format(Strings.VideoTrimmer_GifCopied, output);
                _playNotificationSound?.Invoke();
            }
            else
            {
                StatusText = Strings.VideoTrimmer_CopyToClipboardFailed;
                errorMessage = StatusText;
            }
        }
        catch (OperationCanceledException)
        {
            Progress = 0;
            StatusText = Strings.VideoTrimmer_Cancelled;
        }
        catch (Exception ex)
        {
            Progress = 0;
            StatusText = ex.Message;
            if (!cancellation.IsCancellationRequested) errorMessage = ex.Message;
        }
        finally
        {
            _exportCancellation = null;
            IsExporting = false;
        }

        if (errorMessage != null && !_disposed) ShowErrorRequested?.Invoke(errorMessage);
    }

    /// <summary>
    /// Removes the temporary files this window owns: the recording it was opened with and the intermediate files
    /// that only existed to be copied to the clipboard. Files the user explicitly exported to are left alone.
    /// </summary>
    public void DeleteSourceOnClose()
    {
        try
        {
            if (!string.IsNullOrEmpty(_sourceToDeleteOnClose) &&
                string.Equals(Path.GetFullPath(InputFilePath), Path.GetFullPath(_sourceToDeleteOnClose), StringComparison.OrdinalIgnoreCase) &&
                !_explicitOutputs.Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(_sourceToDeleteOnClose), StringComparison.OrdinalIgnoreCase)) &&
                File.Exists(_sourceToDeleteOnClose))
            {
                File.Delete(_sourceToDeleteOnClose);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        foreach (string temporary in _temporaryOutputs)
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        _temporaryOutputs.Clear();
    }

    /// <summary>Folder for files that only exist to be put on the clipboard.</summary>
    private static string GetTemporaryExportFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ShareX", "VideoTrimmer");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private void ClearThumbnails()
    {
        foreach (var thumbnail in _thumbnails) thumbnail.Image.Dispose();
        _thumbnails.Clear();
        OnPropertyChanged(nameof(Thumbnails));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _frameCancellation?.Cancel();
        ClearAnnotationFrame();
        _lifetime.Dispose();
        _player.PositionChanged -= UpdatePlaybackPosition;
        _player.IsPlayingChanged -= UpdatePlaybackState;
        _player.PlaybackFailed -= HandlePlaybackFailure;
        _player.Dispose();
        ClearThumbnails();
    }
}
