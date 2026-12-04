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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ShareX.AvaloniaUI.Theming;
using System.ComponentModel;

namespace ShareX.Tools;

/// <summary>
/// Filmstrip with the trim selection, the playhead, and one lane for annotation time ranges.
/// Annotation bars can be clicked to select, dragged to move, and dragged by their edges to retime.
/// </summary>
public sealed class VideoTrimmerTimeline : Control
{
    public static readonly StyledProperty<IBrush?> AccentProperty =
        AvaloniaProperty.Register<VideoTrimmerTimeline, IBrush?>(nameof(Accent), Brushes.DodgerBlue);
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    public static readonly StyledProperty<IBrush?> TrackBackgroundProperty =
        AvaloniaProperty.Register<VideoTrimmerTimeline, IBrush?>(nameof(TrackBackground), Brushes.Transparent);
    public IBrush? TrackBackground { get => GetValue(TrackBackgroundProperty); set => SetValue(TrackBackgroundProperty, value); }

    private const double Inset = 14;
    private const double TrackTop = 8;
    private const double TrackHeight = 40;
    private const double TrackBottom = TrackTop + TrackHeight;
    private const double LaneTop = 54;
    private const double LaneHeight = 16;
    private const double LaneBottom = LaneTop + LaneHeight;
    private const double LaneHandleWidth = 7;
    private const double MinimumAnnotationDuration = 0.1;

    private static readonly IBrush TextAnnotationBrush = new SolidColorBrush(Color.FromArgb(220, 10, 132, 255));
    private static readonly IBrush BoxAnnotationBrush = new SolidColorBrush(Color.FromArgb(220, 255, 214, 10));

    private enum DragTarget
    {
        None,
        Playhead,
        TrimStart,
        TrimEnd,
        AnnotationStart,
        AnnotationEnd,
        AnnotationMove
    }

    private VideoTrimmerViewModel? _model;
    private DragTarget _drag = DragTarget.None;
    private VideoAnnotation? _dragAnnotation;
    private double _dragGrabOffset;

    private double TrackWidth => Math.Max(1, Bounds.Width - Inset * 2);
    private double X(double value) => Inset + value / Math.Max(0.001, _model?.Duration ?? 0) * TrackWidth;
    private double TimeAt(double x) => Math.Clamp((x - Inset) / TrackWidth, 0, 1) * (_model?.Duration ?? 0);

    static VideoTrimmerTimeline()
    {
        AffectsRender<VideoTrimmerTimeline>(AccentProperty, TrackBackgroundProperty);
    }

    public VideoTrimmerTimeline()
    {
        Focusable = true;
        ClipToBounds = true;
        DataContextChanged += (_, _) => Subscribe();
        AttachedToVisualTree += (_, _) => Subscribe();
        DetachedFromVisualTree += (_, _) =>
        {
            if (_model != null) _model.PropertyChanged -= ModelChanged;
            _model = null;
        };
    }

    private void Subscribe()
    {
        if (_model != null) _model.PropertyChanged -= ModelChanged;
        _model = DataContext as VideoTrimmerViewModel;
        if (_model != null) _model.PropertyChanged += ModelChanged;
        InvalidateVisual();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        // Avalonia hit-tests rendered geometry: without a fill the timeline would not receive clicks.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        Rect track = new(Inset, TrackTop, TrackWidth, TrackHeight);
        context.DrawRectangle(TrackBackground, null, track, 4, 4);

        if (_model is not { HasVideo: true } model) return;

        using (context.PushClip(new RoundedRect(track, 4)))
        {
            double cellWidth = TrackWidth / 12;
            for (int i = 0; i < model.Thumbnails.Count; i++)
            {
                var bitmap = model.Thumbnails[i].Image;
                double cropWidth = Math.Min(bitmap.Size.Width, bitmap.Size.Height * cellWidth / TrackHeight);
                double cropHeight = Math.Min(bitmap.Size.Height, bitmap.Size.Width * TrackHeight / cellWidth);
                Rect source = new((bitmap.Size.Width - cropWidth) / 2, (bitmap.Size.Height - cropHeight) / 2, cropWidth, cropHeight);
                context.DrawImage(bitmap, source, new Rect(X(model.Thumbnails[i].Position), TrackTop, cellWidth, TrackHeight));
            }

            IBrush shade = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0));
            context.DrawRectangle(shade, null, new Rect(Inset, TrackTop, X(model.Start) - Inset, TrackHeight));
            context.DrawRectangle(shade, null, new Rect(X(model.End), TrackTop, X(model.Duration) - X(model.End), TrackHeight));
        }

        // The frame and handles sit on the thumbnails, so outline them with the accent's halo color to keep them
        // visible over any frame content, and draw the grip in the readable color on the accent.
        Color accentColor = AccentPalette.GetBrushColor(Accent) ?? Colors.DodgerBlue;
        IBrush halo = new SolidColorBrush(AccentPalette.GetHaloColor(accentColor));
        IPen gripPen = new Pen(new SolidColorBrush(AccentPalette.GetTextColorOn(accentColor)), 2);
        double left = X(model.Start);
        double right = X(model.End);
        Rect frame = new(left, TrackTop - 1, right - left, TrackHeight + 2);
        context.DrawRectangle(null, new Pen(halo, 4), frame, 4, 4);
        context.DrawRectangle(null, new Pen(Accent, 2), frame, 4, 4);
        foreach (double x in new[] { left, right })
        {
            context.DrawRectangle(Accent, new Pen(halo, 1), new Rect(x - 5, TrackTop - 3, 10, TrackHeight + 6), 3, 3);
            context.DrawLine(gripPen, new Point(x, TrackTop + 14), new Point(x, TrackBottom - 14));
        }

        DrawAnnotations(context, model, accentColor);

        double playhead = X(model.Position);
        context.DrawLine(new Pen(Brushes.Black, 4), new Point(playhead, 2), new Point(playhead, LaneBottom + 4));
        context.DrawLine(new Pen(Brushes.White, 2), new Point(playhead, 2), new Point(playhead, LaneBottom + 4));
        context.DrawEllipse(Brushes.White, null, new Point(playhead, 3), 4, 4);
    }

    private void DrawAnnotations(DrawingContext context, VideoTrimmerViewModel model, Color accentColor)
    {
        if (model.Annotations.Count == 0) return;

        // Draw the selected bar last so it stays on top of overlapping annotations, matching hit testing.
        foreach (VideoAnnotation annotation in model.Annotations)
        {
            if (!ReferenceEquals(model.SelectedAnnotation, annotation))
            {
                DrawAnnotationBar(context, annotation, selected: false, accentColor);
            }
        }

        if (model.SelectedAnnotation is { } selected && model.Annotations.Contains(selected))
        {
            DrawAnnotationBar(context, selected, selected: true, accentColor);
        }
    }

    private void DrawAnnotationBar(DrawingContext context, VideoAnnotation annotation, bool selected, Color accentColor)
    {
        double start = X(annotation.Start);
        double end = X(annotation.End);
        double width = Math.Max(6, end - start);
        Rect bar = new(start, LaneTop, width, LaneHeight);

        IBrush fill = annotation.Kind == VideoAnnotationKind.Text ? TextAnnotationBrush : BoxAnnotationBrush;
        context.DrawRectangle(fill, null, bar, 3, 3);

        if (!selected) return;

        IBrush halo = new SolidColorBrush(AccentPalette.GetHaloColor(accentColor));
        context.DrawRectangle(null, new Pen(halo, 3), bar, 3, 3);
        context.DrawRectangle(null, new Pen(Brushes.White, 1.5), bar, 3, 3);

        IBrush handleFill = new SolidColorBrush(AccentPalette.GetTextColorOn(accentColor));
        context.DrawRectangle(handleFill, new Pen(Brushes.Black, 1),
            new Rect(start, LaneTop, LaneHandleWidth, LaneHeight), 2, 2);
        context.DrawRectangle(handleFill, new Pen(Brushes.Black, 1),
            new Rect(end - LaneHandleWidth, LaneTop, LaneHandleWidth, LaneHeight), 2, 2);
    }

    private VideoAnnotation? HitTestAnnotation(double x)
    {
        if (_model == null) return null;

        // The selected annotation keeps priority so its edge handles stay reachable when bars overlap.
        if (_model.SelectedAnnotation is { } selected && ContainsAnnotation(selected, x))
        {
            return selected;
        }

        for (int i = _model.Annotations.Count - 1; i >= 0; i--)
        {
            VideoAnnotation annotation = _model.Annotations[i];
            if (ContainsAnnotation(annotation, x)) return annotation;
        }

        return null;
    }

    private bool ContainsAnnotation(VideoAnnotation annotation, double x)
    {
        double start = X(annotation.Start);
        double end = Math.Max(start + 6, X(annotation.End));
        return x >= start && x <= end;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_model is not { CanEdit: true } model || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        Focus();
        Point point = e.GetPosition(this);

        if (point.Y >= LaneTop - 3 && point.Y <= LaneBottom + 3)
        {
            VideoAnnotation? hit = HitTestAnnotation(point.X);
            if (hit == null) return;

            model.SelectAnnotation(hit);
            model.ActiveAnnotationTool = VideoAnnotationTool.Select;
            _dragAnnotation = hit;

            double start = X(hit.Start);
            double end = Math.Max(start + 6, X(hit.End));

            if (Math.Abs(point.X - start) <= LaneHandleWidth + 1)
            {
                _drag = DragTarget.AnnotationStart;
            }
            else if (Math.Abs(point.X - end) <= LaneHandleWidth + 1)
            {
                _drag = DragTarget.AnnotationEnd;
            }
            else
            {
                _drag = DragTarget.AnnotationMove;
                _dragGrabOffset = TimeAt(point.X) - hit.Start;
            }

            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (point.Y < TrackTop - 3 || point.Y > TrackBottom + 3) return;

        double startDistance = Math.Abs(point.X - X(model.Start));
        double endDistance = Math.Abs(point.X - X(model.End));
        _drag = Math.Min(startDistance, endDistance) <= 12
            ? (startDistance < endDistance ? DragTarget.TrimStart : DragTarget.TrimEnd)
            : DragTarget.Playhead;
        e.Pointer.Capture(this);
        UpdatePosition(point.X);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag == DragTarget.None) return;

        double x = e.GetPosition(this).X;

        if (_drag is DragTarget.AnnotationStart or DragTarget.AnnotationEnd or DragTarget.AnnotationMove)
        {
            UpdateAnnotation(x);
            return;
        }

        UpdatePosition(x);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == DragTarget.None) return;
        _drag = DragTarget.None;
        _dragAnnotation = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _drag = DragTarget.None;
        _dragAnnotation = null;
        base.OnPointerCaptureLost(e);
    }

    private void UpdatePosition(double x)
    {
        if (_model is not { CanEdit: true } model) return;
        double value = TimeAt(x);
        if (_drag == DragTarget.TrimStart) model.Start = value;
        else if (_drag == DragTarget.TrimEnd) model.End = value;
        else model.Position = value;
    }

    private void UpdateAnnotation(double x)
    {
        if (_model is not { CanEdit: true } model || _dragAnnotation is not { } annotation) return;

        double time = TimeAt(x);
        double duration = model.Duration;
        double annotationDuration = Math.Max(MinimumAnnotationDuration, annotation.End - annotation.Start);

        switch (_drag)
        {
            case DragTarget.AnnotationStart:
                annotation.Start = Math.Clamp(time, 0, Math.Max(0, annotation.End - MinimumAnnotationDuration));
                break;

            case DragTarget.AnnotationEnd:
                annotation.End = Math.Clamp(time, annotation.Start + MinimumAnnotationDuration,
                    Math.Max(annotation.Start + MinimumAnnotationDuration, duration));
                break;

            case DragTarget.AnnotationMove:
                double newStart = Math.Clamp(time - _dragGrabOffset, 0, Math.Max(0, duration - annotationDuration));
                annotation.Start = newStart;
                annotation.End = newStart + annotationDuration;
                break;
        }

        model.NotifyAnnotationEdited();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_model is not { CanEdit: true } model) return;
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1 : 0.1;
        switch (e.Key)
        {
            case Key.Left: model.Position = Math.Max(0, model.Position - step); break;
            case Key.Right: model.Position = Math.Min(model.Duration, model.Position + step); break;
            case Key.Home: model.Position = model.Start; break;
            case Key.End: model.Position = model.End; break;
            case Key.I: model.SetStartCommand.Execute(null); break;
            case Key.O: model.SetEndCommand.Execute(null); break;
            case Key.Space: model.TogglePlayCommand.Execute(null); break;
            case Key.OemComma: model.StepBackwardCommand.Execute(null); break;
            case Key.OemPeriod: model.StepForwardCommand.Execute(null); break;
            default: return;
        }
        e.Handled = true;
    }
}