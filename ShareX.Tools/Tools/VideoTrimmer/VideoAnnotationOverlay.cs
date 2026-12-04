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
using Avalonia.Media.Imaging;
using ShareX.AvaloniaUI.Imaging;
using SkiaSharp;
using System.ComponentModel;

namespace ShareX.Tools;

/// <summary>
/// Transparent layer above the video preview. Draws the annotations of the current frame with the same
/// SkiaSharp renderer used for the export and lets the user place, move and resize them.
/// </summary>
public sealed class VideoAnnotationOverlay : Control
{
    private const double HandleSize = 9;
    private const double EdgeHandleSize = 7;
    private const double ResizeTolerance = 14;

    private enum DragMode
    {
        None,
        Move,
        Resize,
        Create
    }

    private enum ResizeHandle
    {
        None,
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left
    }

    private VideoTrimmerViewModel? _model;
    private Bitmap? _cache;
    private int _cacheRevision = -1;
    private int _cacheVisibilityKey = -1;
    private int _cacheWidth;
    private int _cacheHeight;

    private DragMode _dragMode;
    private ResizeHandle _resizeHandle;
    private VideoAnnotation? _dragAnnotation;
    private SKPoint _dragStartPoint;
    private SKRect _dragStartBounds;

    public VideoAnnotationOverlay()
    {
        ClipToBounds = true;
        DataContextChanged += (_, _) => Subscribe();
        AttachedToVisualTree += (_, _) => Subscribe();
        DetachedFromVisualTree += (_, _) =>
        {
            if (_model != null)
            {
                _model.PropertyChanged -= ModelChanged;
            }

            _model = null;
            ReleaseCache();
        };
    }

    private void Subscribe()
    {
        if (_model != null)
        {
            _model.PropertyChanged -= ModelChanged;
        }

        _model = DataContext as VideoTrimmerViewModel;

        if (_model != null)
        {
            _model.PropertyChanged += ModelChanged;
        }

        _cacheRevision = -1;
        InvalidateVisual();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (_model is not { HasVideo: true } model)
        {
            return;
        }

        // Avalonia hit-tests against rendered geometry. Without this transparent fill the overlay would
        // draw nothing while no annotation exists, so every click would fall through to the element below.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        Rect videoRect = ComputeVideoRect(model);
        UpdateCache(model);

        if (_cache != null)
        {
            context.DrawImage(_cache, new Rect(0, 0, _cache.Size.Width, _cache.Size.Height), videoRect);
        }

        if (model.SelectedAnnotation is { } selected && selected.IsVisibleAt(model.Position))
        {
            DrawSelection(context, ToControlRect(selected.Bounds, videoRect, model));
        }
    }

    private void DrawSelection(DrawingContext context, Rect annotationBounds)
    {
        IBrush halo = new SolidColorBrush(Color.FromArgb(210, 0, 0, 0));
        IPen framePen = new Pen(halo, 3);
        IPen dashPen = new Pen(Brushes.White, 1.5, new DashStyle([4, 4], 0));

        context.DrawRectangle(null, framePen, annotationBounds);
        context.DrawRectangle(null, dashPen, annotationBounds);

        foreach ((Point point, bool corner) in HandlePoints(annotationBounds))
        {
            double size = corner ? HandleSize : EdgeHandleSize;
            context.DrawRectangle(Brushes.White, new Pen(Brushes.Black, 1),
                new Rect(point.X - size / 2, point.Y - size / 2, size, size), 2, 2);
        }
    }

    /// <summary>Corners first, then edge midpoints, so resizing can be grabbed anywhere along the frame.</summary>
    private static IEnumerable<(Point Point, bool Corner)> HandlePoints(Rect rect)
    {
        yield return (rect.TopLeft, true);
        yield return (rect.TopRight, true);
        yield return (rect.BottomLeft, true);
        yield return (rect.BottomRight, true);
        yield return (new Point(rect.Center.X, rect.Top), false);
        yield return (new Point(rect.Center.X, rect.Bottom), false);
        yield return (new Point(rect.Left, rect.Center.Y), false);
        yield return (new Point(rect.Right, rect.Center.Y), false);
    }

    /// <summary>
    /// Returns which resize handle sits under the pointer, or <see cref="ResizeHandle.None"/>. Corners win over
    /// edges, and the tolerance is generous because the handles are small on screen.
    /// </summary>
    private ResizeHandle HitTestHandle(Point point, Rect videoRect, VideoTrimmerViewModel model, VideoAnnotation annotation)
    {
        Rect rect = ToControlRect(annotation.Bounds, videoRect, model);
        double left = rect.Left, right = rect.Right, top = rect.Top, bottom = rect.Bottom;
        bool nearLeft = Math.Abs(point.X - left) <= ResizeTolerance;
        bool nearRight = Math.Abs(point.X - right) <= ResizeTolerance;
        bool nearTop = Math.Abs(point.Y - top) <= ResizeTolerance;
        bool nearBottom = Math.Abs(point.Y - bottom) <= ResizeTolerance;
        bool insideX = point.X >= left - ResizeTolerance && point.X <= right + ResizeTolerance;
        bool insideY = point.Y >= top - ResizeTolerance && point.Y <= bottom + ResizeTolerance;

        if (!insideX || !insideY) return ResizeHandle.None;

        if (nearLeft && nearTop) return ResizeHandle.TopLeft;
        if (nearRight && nearTop) return ResizeHandle.TopRight;
        if (nearLeft && nearBottom) return ResizeHandle.BottomLeft;
        if (nearRight && nearBottom) return ResizeHandle.BottomRight;
        if (nearTop) return ResizeHandle.Top;
        if (nearBottom) return ResizeHandle.Bottom;
        if (nearLeft) return ResizeHandle.Left;
        if (nearRight) return ResizeHandle.Right;

        return ResizeHandle.None;
    }

    private static SKRect ResizeBounds(SKRect start, ResizeHandle handle, SKPoint pointer)
    {
        float left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;

        switch (handle)
        {
            case ResizeHandle.TopLeft: left = pointer.X; top = pointer.Y; break;
            case ResizeHandle.Top: top = pointer.Y; break;
            case ResizeHandle.TopRight: right = pointer.X; top = pointer.Y; break;
            case ResizeHandle.Right: right = pointer.X; break;
            case ResizeHandle.BottomRight: right = pointer.X; bottom = pointer.Y; break;
            case ResizeHandle.Bottom: bottom = pointer.Y; break;
            case ResizeHandle.BottomLeft: left = pointer.X; bottom = pointer.Y; break;
            case ResizeHandle.Left: left = pointer.X; break;
        }

        return new SKRect(Math.Min(left, right), Math.Min(top, bottom), Math.Max(left, right), Math.Max(top, bottom));
    }

    private static readonly Cursor DefaultCursor = new(StandardCursorType.Arrow);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor NorthSouthCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor WestEastCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor NwseCursor = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor NeswCursor = new(StandardCursorType.TopRightCorner);

    /// <summary>Shows the resize cursor whenever the pointer is close enough to grab a handle.</summary>
    private void UpdateCursor(Point point, VideoTrimmerViewModel model)
    {
        Cursor cursor = DefaultCursor;
        Rect videoRect = ComputeVideoRect(model);

        if (model.SelectedAnnotation is { } selected && videoRect.Width > 0 && videoRect.Contains(point))
        {
            cursor = HitTestHandle(point, videoRect, model, selected) switch
            {
                ResizeHandle.None => DefaultCursor,
                ResizeHandle.Top or ResizeHandle.Bottom => NorthSouthCursor,
                ResizeHandle.Left or ResizeHandle.Right => WestEastCursor,
                ResizeHandle.TopLeft or ResizeHandle.BottomRight => NwseCursor,
                ResizeHandle.TopRight or ResizeHandle.BottomLeft => NeswCursor,
                _ => DefaultCursor
            };
        }

        if (!ReferenceEquals(Cursor, cursor))
        {
            Cursor = cursor;
        }
    }

    private void UpdateCache(VideoTrimmerViewModel model)
    {
        // Keyed on the set of annotations visible at the playhead instead of the exact time, so playback
        // does not re-rasterise an unchanged overlay 30 times per second.
        int visibilityKey = ComputeVisibilityKey(model);

        if (_cacheRevision == model.AnnotationRevision && _cacheVisibilityKey == visibilityKey &&
            _cacheWidth == model.VideoWidth && _cacheHeight == model.VideoHeight)
        {
            return;
        }

        _cacheRevision = model.AnnotationRevision;
        _cacheVisibilityKey = visibilityKey;
        _cacheWidth = model.VideoWidth;
        _cacheHeight = model.VideoHeight;
        ReleaseCache();

        using SKBitmap? bitmap = VideoAnnotationRenderer.RenderToBitmap(model.Annotations, model.Position,
            model.VideoWidth, model.VideoHeight);

        if (bitmap == null)
        {
            return;
        }

        _cache = BitmapConversionHelpers.ToAvaloniBitmap(bitmap);
    }

    private static int ComputeVisibilityKey(VideoTrimmerViewModel model)
    {
        int hash = 17;

        foreach (VideoAnnotation annotation in model.Annotations)
        {
            if (annotation.IsVisibleAt(model.Position))
            {
                hash = hash * 31 + annotation.Id.GetHashCode();
            }
        }

        return hash;
    }

    private void ReleaseCache()
    {
        _cache?.Dispose();
        _cache = null;
    }

    private Rect ComputeVideoRect(VideoTrimmerViewModel model)
    {
        double areaWidth = Bounds.Width;
        double areaHeight = Bounds.Height;
        double videoWidth = Math.Max(1, model.VideoWidth);
        double videoHeight = Math.Max(1, model.VideoHeight);

        if (areaWidth <= 0 || areaHeight <= 0)
        {
            return default;
        }

        double scale = Math.Min(areaWidth / videoWidth, areaHeight / videoHeight);
        double width = videoWidth * scale;
        double height = videoHeight * scale;
        return new Rect((areaWidth - width) / 2, (areaHeight - height) / 2, width, height);
    }

    private static SKPoint ToVideoPoint(Point point, Rect videoRect, VideoTrimmerViewModel model)
    {
        double scale = videoRect.Width / Math.Max(1, model.VideoWidth);
        return new SKPoint(
            (float)((point.X - videoRect.X) / Math.Max(0.0001, scale)),
            (float)((point.Y - videoRect.Y) / Math.Max(0.0001, scale)));
    }

    private static Rect ToControlRect(SKRect bounds, Rect videoRect, VideoTrimmerViewModel model)
    {
        double scale = videoRect.Width / Math.Max(1, model.VideoWidth);
        return new Rect(
            videoRect.X + bounds.Left * scale,
            videoRect.Y + bounds.Top * scale,
            Math.Max(0, bounds.Width) * scale,
            Math.Max(0, bounds.Height) * scale);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (_model is not { CanEdit: true } model)
        {
            return;
        }

        Rect videoRect = ComputeVideoRect(model);
        Point point = e.GetPosition(this);

        if (videoRect.Width <= 0 || !videoRect.Contains(point))
        {
            return;
        }

        SKPoint videoPoint = ToVideoPoint(point, videoRect, model);

        // Resize handles win before the annotation hit test: their tolerance sits mostly outside the bounds,
        // so testing the annotation first would classify a handle press as an empty click and deselect.
        if (model.SelectedAnnotation is { } selected && selected.IsVisibleAt(model.Position) &&
            HitTestHandle(point, videoRect, model, selected) is var handle && handle != ResizeHandle.None)
        {
            _dragAnnotation = selected;
            _dragStartPoint = videoPoint;
            _dragStartBounds = selected.Bounds;
            _resizeHandle = handle;
            _dragMode = DragMode.Resize;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // Clicking an existing annotation always selects it, whatever tool is active, and drops back to
        // Select so the next click cannot accidentally create another one.
        if (model.FindAnnotationAt(videoPoint) is { } hit)
        {
            model.SelectAnnotation(hit);
            model.ActiveAnnotationTool = VideoAnnotationTool.Select;
            _dragAnnotation = hit;
            _dragStartPoint = videoPoint;
            _dragStartBounds = hit.Bounds;
            _resizeHandle = HitTestHandle(point, videoRect, model, hit);
            _dragMode = _resizeHandle != ResizeHandle.None ? DragMode.Resize : DragMode.Move;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (model.ActiveAnnotationTool == VideoAnnotationTool.Text)
        {
            model.AddTextAnnotation(videoPoint);
            model.ActiveAnnotationTool = VideoAnnotationTool.Select;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (model.ActiveAnnotationTool == VideoAnnotationTool.Rectangle)
        {
            _dragMode = DragMode.Create;
            _dragStartPoint = videoPoint;
            _dragAnnotation = model.AddRectangleAnnotation(new SKRect(videoPoint.X, videoPoint.Y,
                videoPoint.X + VideoAnnotation.MinimumSize * 4, videoPoint.Y + VideoAnnotation.MinimumSize * 4));
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // Empty click only clears the selection; playback stays under the play button's control.
        model.SelectAnnotation(null);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_model is not { } model)
        {
            return;
        }

        if (_dragMode == DragMode.None || _dragAnnotation == null)
        {
            UpdateCursor(e.GetPosition(this), model);
            return;
        }

        Rect videoRect = ComputeVideoRect(model);
        SKPoint videoPoint = ToVideoPoint(e.GetPosition(this), videoRect, model);

        switch (_dragMode)
        {
            case DragMode.Create:
                _dragAnnotation.Bounds = model.ClampToVideo(new SKRect(
                    Math.Min(_dragStartPoint.X, videoPoint.X), Math.Min(_dragStartPoint.Y, videoPoint.Y),
                    Math.Max(_dragStartPoint.X, videoPoint.X), Math.Max(_dragStartPoint.Y, videoPoint.Y)));
                break;

            case DragMode.Resize:
                _dragAnnotation.Bounds = model.ClampToVideo(
                    ResizeBounds(_dragStartBounds, _resizeHandle, videoPoint));
                break;

            case DragMode.Move:
                float deltaX = videoPoint.X - _dragStartPoint.X;
                float deltaY = videoPoint.Y - _dragStartPoint.Y;
                _dragAnnotation.Bounds = model.ClampToVideo(new SKRect(
                    _dragStartBounds.Left + deltaX, _dragStartBounds.Top + deltaY,
                    _dragStartBounds.Right + deltaX, _dragStartBounds.Bottom + deltaY));
                break;
        }

        model.NotifyAnnotationEdited();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_dragMode == DragMode.None)
        {
            return;
        }

        _dragAnnotation?.NormalizeBounds();
        _model?.NotifyAnnotationEdited();
        _dragMode = DragMode.None;
        _resizeHandle = ResizeHandle.None;
        _dragAnnotation = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _dragMode = DragMode.None;
        _resizeHandle = ResizeHandle.None;
        _dragAnnotation = null;
        base.OnPointerCaptureLost(e);
    }
}
