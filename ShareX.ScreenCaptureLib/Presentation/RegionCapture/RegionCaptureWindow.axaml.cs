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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using ShareX.AvaloniaUI.Input;
using ShareX.AvaloniaUI.Theming;
using ShareX.HelpersLib;
using ShareX.ImageEditor.Core.Annotations;
using ShareX.ImageEditor.Presentation.Controls;
using ShareX.ImageEditor.Presentation.ViewModels;
using ShareX.ImageEditor.Presentation.Views;
using SkiaSharp;
using System.IO;
using Avalonia.Platform.Storage;
using DrawingBitmap = System.Drawing.Bitmap;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using AvaloniaCanvas = Avalonia.Controls.Canvas;
using DrawingColor = System.Drawing.Color;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;

namespace ShareX.ScreenCaptureLib.Presentation.RegionCapture;

public partial class RegionCaptureWindow : Window
{
    private readonly TaskCompletionSource<AvaloniaRegionCaptureResult?> _completionSource =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private AvaloniaRegionCaptureRequest? _request;
    private AvaloniaRegionCaptureResult? _pendingResult;
    private EditorView _editorWorkspace = null!;
    private MainViewModel? _viewModel;
    private Grid _regionInputSurface = null!;
    private RegionSelectionOverlay _regionOverlay = null!;
    private AvaloniaCanvas _regionResizeNodeCanvas = null!;
    private LayoutTransformControl _regionTransform = null!;
    private Grid _captureToolbar = null!;
    private LayoutTransformControl _captureToolbarScale = null!;
    private const int ToolbarButtonSizeWheelStep = 4;
    private double _captureToolbarScaleFactor = 1;
    // See GetMonitorScaleFactor: corrects the toolbar for the scaling of the monitor it is on.
    private double _captureToolbarMonitorScale = 1;
    private double _appliedCaptureToolbarScale = 1;
    private AnnotationToolbar _annotationToolbar = null!;
    private Button _regionToolButton = null!;
    private StackPanel _magnifierPanel = null!;
    private Grid _magnifierView = null!;
    private Image _magnifierImage = null!;
    private MagnifierPixelGrid _magnifierPixelGrid = null!;
    private Border _pointerInfoPanel = null!;
    private TextBlock _pointerInfoText = null!;
    private Border _selectionInfoPanel = null!;
    private TextBlock _selectionInfoText = null!;
    private WriteableBitmap? _magnifierBitmap;
    private IReadOnlyList<SimpleWindowInfo> _windows = Array.Empty<SimpleWindowInfo>();
    private readonly Dictionary<SelectionResizeNodeKind, Border> _regionResizeNodes = [];
    // Regions already added in multi region mode. The region being drawn or edited is the overlay selection.
    private readonly List<CaptureRegion> _regions = [];
    private SimpleWindowInfo? _hoverCandidate;
    private string _hoverLabel = string.Empty;
    private System.Drawing.Rectangle _cdpRectangle;
    private string _cdpLabel = string.Empty;
    private IntPtr _cdpRoot;
    private bool _cdpBusy;
    private System.Drawing.Point _cdpQueryPoint;
    private DateTime _cdpQueryTime;
    private string _lastHoverLog = string.Empty;
    // Per capture cache of "is this root a Chromium window", so hovering does not re-read the process list.
    private readonly Dictionary<IntPtr, bool> _chromiumRootCache = [];
    private SimpleWindowInfo? _selectedCandidate;
    private RegionInteraction _interaction;
    private SelectionResizeNodeKind? _resizeNode;
    private Point _pressPoint;
    private Point _lastPointerPoint;
    private Point _lastCreationPoint;
    private CaptureRegion _interactionStartRegion;
    // The shape the region tool selects. Ellipse and freehand regions are hidden toolbar items by default.
    private RegionShape _regionShape = RegionShape.Rectangle;
    // Points of the freehand region being drawn; frozen into the selection when the button is released.
    private List<Point>? _freehandPoints;
    private readonly TranslateTransform _magnifierTransform = new();
    private readonly ScaleTransform _magnifierScale = new();
    private readonly ScaleTransform _selectionInfoScale = new();
    // Scaling of the monitor the custom cursors were last created for.
    private double _cursorScaling = 1;
    private double _captureToolbarCenterX = double.NaN;
    private double _captureToolbarTop = double.NaN;
    private Size _positionedCaptureToolbarSize;
    private Size _positionedCaptureToolbarClientSize;
    private bool _draggingCaptureToolbar;
    private Point _captureToolbarDragOffset;
    // Until the user interacts with the capture, the toolbar follows the pointer to whichever monitor it is on.
    private bool _captureToolbarFollowsPointer = true;
    // Ctrl+H hides the toolbar for the rest of this capture.
    private bool _toolbarHiddenByUser;
    private PixelRect _captureToolbarScreenBounds;
    private int _imageWidth;
    private int _imageHeight;
    private bool _regionToolActive = true;
    // Scrolling the magnifier away only hides it for this capture and never changes the saved setting.
    private bool _magnifierHiddenByWheel;
    private bool _keyboardInputEnabled;
    private bool _isMovingSelectionDuringCreation;
    private bool _wasControlHeldDuringCreation;
    private bool _suppressNextRightButtonReleaseAction;
    private bool _annotationMiddleButtonPressed;
    private bool _annotationRightButtonPressed;
    private bool _workspaceOwnsScreenshot;
    private bool _closing;
    // Set when a host (the screen recorder bar) owns completion: the overlay stays open after a selection.
    private bool _hostControlled;
    private bool _hostCommitRequested;
    private Exception? _startupException;
    private double _appliedPixelScaling;

    public RegionCaptureWindow()
    {
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();
        AvaloniaXamlLoader.Load(this);
#if !DEBUG
        Topmost = true;
#endif
        ResolveControls();
        AddHandler(PointerPressedEvent, OnCaptureHostPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnCaptureHostPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnCaptureHostPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnCaptureHostKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public RegionCaptureWindow(AvaloniaRegionCaptureRequest request) : this()
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _hostControlled = request.HostControlledCompletion;
        _imageWidth = Math.Max(1, request.ScreenBounds.Width);
        _imageHeight = Math.Max(1, request.ScreenBounds.Height);
        if (request.RegionCaptureOptions.ActiveMonitorMode)
        {
            Helpers.LockCursorToWindow(this);
        }
        InitializeCaptureWorkspace();
        Opened += OnOpened;
    }

    public Task<AvaloniaRegionCaptureResult?> CaptureAsync()
    {
        if (_request == null)
        {
            throw new InvalidOperationException("A capture request is required.");
        }

        ConfigureInitialPixelBounds();

        try
        {
            PrepareWorkspace();
        }
        catch (Exception ex)
        {
            // Close so OnClosed releases the workspace and bitmaps and completes the task with this exception.
            _startupException = ex;
            Close();
            return _completionSource.Task;
        }

        Show();
        return _completionSource.Task;
    }

    protected override void OnClosed(EventArgs e)
    {
        Exception? closeException = _startupException;

        try
        {
            _magnifierBitmap?.Dispose();
            _magnifierBitmap = null;
            _captureToolbar.LayoutUpdated -= OnCaptureToolbarLayoutUpdated;
            _editorWorkspace.DetachHostAnnotationToolbar(_annotationToolbar);

            // The dwell timer keeps a UI thread reference to this window, so it has to be stopped here.
            if (_uiaDwellTimer != null)
            {
                _uiaDwellTimer.Stop();
                _uiaDwellTimer = null;
            }

            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _viewModel.ToolSelectionRequested -= OnAnnotationToolSelected;
                _viewModel.HostToolbarItemRequested -= OnHostToolbarItemRequested;
            }

            if (_workspaceOwnsScreenshot)
            {
                _editorWorkspace.DisposeWorkspace();
            }
            else
            {
                _request?.Screenshot.Dispose();
            }

            _viewModel?.Dispose();
            _request?.CursorBitmap?.Dispose();
        }
        catch (Exception ex)
        {
            closeException ??= ex;
        }
        finally
        {
            if (closeException != null)
            {
                _completionSource.TrySetException(closeException);
            }
            else
            {
                _completionSource.TrySetResult(_pendingResult);
            }

            base.OnClosed(e);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_keyboardInputEnabled && !_closing && _request != null &&
            e.KeyModifiers == KeyModifiers.None && _viewModel?.IsModalOpen != true &&
            (e.Key == Key.Tab || (e.Key == Key.NumPad0 && !e.Handled))) // NumPad0 matches ShareX 21; a toolbar hotkey on it wins.
        {
            ActivateRegionTool();
            e.Handled = true;
            return;
        }

        if (_keyboardInputEnabled && !_closing && e.Key == Key.H && e.KeyModifiers == KeyModifiers.Control)
        {
            _toolbarHiddenByUser = !_toolbarHiddenByUser;
            UpdateCaptureToolbarVisibility();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);

        if (!_keyboardInputEnabled || _closing || _request == null)
        {
            return;
        }

        if (_regionToolActive && _interaction == RegionInteraction.Creating &&
            (e.Key is Key.LeftShift or Key.RightShift))
        {
            UpdateSelectionDuringCreation(_lastCreationPoint, e.KeyModifiers | KeyModifiers.Shift);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && HasAnyRegion() && !e.Handled &&
            _viewModel?.IsModalOpen != true && e.Source is not TextBox &&
            FocusManager?.GetFocusedElement() is not TextBox)
        {
            e.Handled = true;
            CompleteSelection();
            return;
        }

        if (_regionToolActive && e.Key == Key.Space)
        {
            e.Handled = true;
            Complete(new Rect(0, 0, _imageWidth, _imageHeight), includeWindowInfo: false);
            return;
        }

        if (_regionToolActive && e.Key == Key.OemTilde)
        {
            e.Handled = true;
            CompleteActiveMonitor();
            return;
        }

        if (_regionToolActive && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            int distance = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
                ? RegionCaptureOptions.MoveSpeedMaximum
                : RegionCaptureOptions.MoveSpeedMinimum;
            int dx = e.Key == Key.Left ? -distance : e.Key == Key.Right ? distance : 0;
            int dy = e.Key == Key.Up ? -distance : e.Key == Key.Down ? distance : 0;
            CaptureHelpers.SetCursorPosition(CaptureHelpers.GetCursorPosition().Add(dx, dy));
            e.Handled = true;
            return;
        }

        if (_regionToolActive && e.Key == Key.Delete && HasAnyRegion())
        {
            if (HasValidSelection())
            {
                ClearSelection();
            }
            else
            {
                RemoveRegion(_regions.Count - 1);
            }

            e.Handled = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);

        if ((_interaction is RegionInteraction.Creating or RegionInteraction.PendingHover) &&
            (e.Key is Key.LeftCtrl or Key.RightCtrl))
        {
            _isMovingSelectionDuringCreation = false;
            _wasControlHeldDuringCreation = false;
        }

        if (_keyboardInputEnabled && !_closing && _request != null && _regionToolActive &&
            _interaction == RegionInteraction.Creating && (e.Key is Key.LeftShift or Key.RightShift))
        {
            UpdateSelectionDuringCreation(_lastCreationPoint, e.KeyModifiers & ~KeyModifiers.Shift);
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _closing)
        {
            return;
        }

        e.Handled = true;

        if (!_regionToolActive && _editorWorkspace.CancelActiveInteractionOrSelection())
        {
            return;
        }

        CancelCapture();
    }

    private void ResolveControls()
    {
        _editorWorkspace = this.FindControl<EditorView>("EditorWorkspace")!;
        _regionInputSurface = this.FindControl<Grid>("RegionInputSurface")!;
        _regionOverlay = this.FindControl<RegionSelectionOverlay>("RegionOverlay")!;
        _regionResizeNodeCanvas = this.FindControl<AvaloniaCanvas>("RegionResizeNodeCanvas")!;
        _regionTransform = this.FindControl<LayoutTransformControl>("RegionTransform")!;
        _captureToolbar = this.FindControl<Grid>("CaptureToolbar")!;
        _captureToolbar.LayoutUpdated += OnCaptureToolbarLayoutUpdated;
        _captureToolbarScale = this.FindControl<LayoutTransformControl>("CaptureToolbarScale")!;
        _annotationToolbar = this.FindControl<AnnotationToolbar>("CaptureAnnotationToolbar")!;
        _regionToolButton = this.FindControl<Button>("RegionToolButton")!;
        _magnifierPanel = this.FindControl<StackPanel>("MagnifierPanel")!;
        _magnifierPanel.RenderTransformOrigin = RelativePoint.TopLeft;
        _magnifierPanel.RenderTransform = new TransformGroup { Children = { _magnifierScale, _magnifierTransform } };
        _magnifierView = this.FindControl<Grid>("MagnifierView")!;
        _magnifierImage = this.FindControl<Image>("MagnifierImage")!;
        _magnifierPixelGrid = this.FindControl<MagnifierPixelGrid>("MagnifierPixelGrid")!;
        _pointerInfoPanel = this.FindControl<Border>("PointerInfoPanel")!;
        _pointerInfoText = this.FindControl<TextBlock>("PointerInfoText")!;
        _selectionInfoPanel = this.FindControl<Border>("SelectionInfoPanel")!;
        _selectionInfoPanel.RenderTransformOrigin = RelativePoint.TopLeft;
        _selectionInfoPanel.RenderTransform = _selectionInfoScale;
        _selectionInfoText = this.FindControl<TextBlock>("SelectionInfoText")!;
    }

    private void InitializeCaptureWorkspace()
    {
        if (_request == null)
        {
            return;
        }

        _viewModel = new MainViewModel(_request.ImageEditorOptions)
        {
            ShowFileMenu = false,
            ShowTaskButtons = false,
            ShowBottomToolbar = false,
            ShowToolbars = false,
            ShowStartScreen = false,
            UseContinueWorkflow = false,
            AllowAutoExpandCanvas = false
        };
        // Use the editor's own default item set so the capture toolbar matches the toolbar the user already
        // knows from the image editor; the region specific host items are dropped.
        IReadOnlyList<ToolbarCustomizationItemViewModel> toolbarItems = [];

        if (_request.EnableAnnotations)
        {
            IReadOnlyList<ShareX.ImageEditor.Integration.ImageEditorToolbarItemOptions>? savedToolbarOptions =
                _request.RegionCaptureOptions.ToolbarItems is { Count: > 0 } saved ? saved : null;

            EditorTool[] editorTools =
            [
                EditorTool.Select, EditorTool.Rectangle, EditorTool.Ellipse, EditorTool.Line, EditorTool.Arrow,
                EditorTool.Freehand, EditorTool.Text, EditorTool.Highlight, EditorTool.Blur, EditorTool.Pixelate
            ];

            toolbarItems = RegionCaptureToolbar.CreateItems(savedToolbarOptions)
                .Where(item => item.IsVisible)
                .Where(item => (item.Tool is { } tool && Array.IndexOf(editorTools, tool) >= 0) ||
                    string.Equals(item.Id, RegionCaptureToolbar.CopyImageItemId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.Id, RegionCaptureToolbar.SaveImageItemId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.Id, RegionCaptureToolbar.PinToScreenItemId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        DebugHelper.WriteLine("[TBORDER] " + string.Join(" | ", toolbarItems.Select(item => item.Id)));
        _viewModel.SetHostToolbarItems(toolbarItems);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.ToolSelectionRequested += OnAnnotationToolSelected;
        _viewModel.HostToolbarItemRequested += OnHostToolbarItemRequested;

        _editorWorkspace.DataContext = _viewModel;
        _annotationToolbar.DataContext = _viewModel.ToolbarAdapter;
        _editorWorkspace.AttachHostAnnotationToolbar(_annotationToolbar);
        _annotationToolbar.IsVisible = _request.EnableAnnotations;
        _annotationToolbar.ShowToolOptions = false;

        if (_request.RegionCaptureOptions.CompactToolbar)
        {
            _annotationToolbar.IsCompact = true;
            _annotationToolbar.MainToolbarCornerRadius = new CornerRadius(3);
        }

        _regionInputSurface.Width = _imageWidth;
        _regionInputSurface.Height = _imageHeight;
        _regionOverlay.DimAlpha = GetDimAlpha(_request.RegionCaptureOptions);
        _regionOverlay.DimAllExceptSelection = _request.RegionCaptureOptions.DimAllExceptSelection;
        _regionOverlay.ShowCenterCrosshair = _request.RegionCaptureOptions.ShowCenterCrosshair;
        _regionOverlay.ShowCursorCrosshair = _request.RegionCaptureOptions.ShowScreenCrosshair;
        _cursorScaling = GetInitialScaling();
        _regionInputSurface.Cursor = CursorAssetLoader.GetCrosshairCursor(_cursorScaling);
        InitializeRegionResizeNodes();

        _magnifierView.IsVisible = IsMagnifierShown;
        ApplyMagnifierShape();
        _pointerInfoPanel.IsVisible = _request.RegionCaptureOptions.ShowInfo;
        _magnifierPanel.IsVisible = _magnifierView.IsVisible || _pointerInfoPanel.IsVisible;
        _regionToolButton.Classes.Set("active", true);
        _viewModel.SetHostToolbarToolsActive(false);
        // Nothing is selected yet, so the toolbar starts hidden and appears with the first selection.
        UpdateCaptureToolbarVisibility();
        Title = Localization.Strings.BaseRegionForm_InitializeComponent_Region_capture;
    }

    private void ApplyMagnifierShape()
    {
        if (_request == null)
        {
            return;
        }

        RegionCaptureOptions options = _request.RegionCaptureOptions;
        int magnifierSize = Math.Clamp(options.MagnifierSize,
            RegionCaptureOptions.MagnifierSizeMinimum,
            RegionCaptureOptions.MagnifierSizeMaximum);
        options.MagnifierSize = magnifierSize;
        double outerSize = magnifierSize + 2;

        Control circleOuter = this.FindControl<Control>("MagnifierCircleOuter")!;
        Control circleInner = this.FindControl<Control>("MagnifierCircleInner")!;
        Control squareOuter = this.FindControl<Control>("MagnifierSquareOuter")!;
        Control squareInner = this.FindControl<Control>("MagnifierSquareInner")!;
        bool useSquare = options.UseSquareMagnifier;
        circleOuter.IsVisible = !useSquare;
        circleInner.IsVisible = !useSquare;
        squareOuter.IsVisible = useSquare;
        squareInner.IsVisible = useSquare;

        _magnifierView.Width = outerSize;
        _magnifierView.Height = outerSize;
        circleOuter.Width = outerSize;
        circleOuter.Height = outerSize;
        squareOuter.Width = outerSize;
        squareOuter.Height = outerSize;
        circleInner.Width = magnifierSize;
        circleInner.Height = magnifierSize;
        squareInner.Width = magnifierSize;
        squareInner.Height = magnifierSize;

        Grid magnifierContent = this.FindControl<Grid>("MagnifierContent")!;
        magnifierContent.Width = magnifierSize;
        magnifierContent.Height = magnifierSize;
        _magnifierImage.Width = magnifierSize;
        _magnifierImage.Height = magnifierSize;
        magnifierContent.Clip = useSquare
            ? null
            : new EllipseGeometry(new Rect(0, 0, magnifierSize, magnifierSize));
    }

    private void InitializeRegionResizeNodes()
    {
        double scaling = GetInitialScaling();
        foreach (SelectionResizeNodeKind node in SelectionResizeNode.RectangleNodes)
        {
            Border control = SelectionResizeNode.Create(
                0,
                0,
                node,
                CursorAssetLoader.GetOpenHandCursor(scaling));
            _regionResizeNodeCanvas.Children.Add(control);
            _regionResizeNodes.Add(node, control);
        }
    }

    private void SetRegionResizeNodesVisible(bool visible)
    {
        _regionResizeNodeCanvas.IsVisible = visible;
        if (visible)
        {
            UpdateRegionResizeNodePositions();
        }
    }

    private void UpdateRegionResizeNodePositions()
    {
        Rect selection = _regionOverlay.SelectionRectangle;
        if (!RegionSelectionOverlay.IsValid(selection))
        {
            return;
        }

        foreach ((SelectionResizeNodeKind node, Border control) in _regionResizeNodes)
        {
            SelectionResizeNode.SetPosition(control, SelectionResizeNode.GetPosition(selection, node));
        }
    }

    /// <summary>
    /// Runs the open path on a tiny workspace without showing the window: XAML, styles, templates, view model,
    /// toolbar, icons and one layout pass. Used once at idle time so the first real capture opens as fast as later ones.
    /// </summary>
    internal void WarmUpHidden()
    {
        PrepareWorkspace();
        ApplyPixelSize();

        // A window that was never shown is invisible, so layout skips it. Measure and render its content directly.
        if (Content is Control content)
        {
            Size size = new Size(Width, Height);
            content.Measure(size);
            content.Arrange(new Rect(size));
            using RenderTargetBitmap target = new RenderTargetBitmap(
                new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width)), Math.Max(1, (int)Math.Ceiling(size.Height))));
            target.Render(content);
        }
    }

    /// <summary>
    /// Loads the screenshot before the window is shown, so the first layout pass and the first
    /// rendered frame already contain it. OnOpened only corrects the scale if the monitor DPI differs.
    /// </summary>
    private void PrepareWorkspace()
    {
        if (_request == null || _viewModel == null)
        {
            return;
        }

        UpdatePixelTransforms();
        _editorWorkspace.ConfigureForFullscreenWorkspace();
        _editorWorkspace.LoadWorkspaceImage(_request.Screenshot, _request.ScreenshotIsOpaque);
        _workspaceOwnsScreenshot = true;

        if (_request.CursorBitmap != null)
        {
            _editorWorkspace.InsertWorkspaceImageAnnotation(
                _request.CursorBitmap,
                new Point(_request.CursorPosition.X, _request.CursorPosition.Y));
        }
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            if (_request == null || _viewModel == null)
            {
                CancelCapture();
                return;
            }

            ApplyPixelSize();
            Helpers.EnsureWindowPosition(this, _request.ScreenBounds.X, _request.ScreenBounds.Y);
            if (GetRenderScaling() != _appliedPixelScaling)
            {
                UpdatePixelTransforms();
            }

            if (_request.CursorBitmap != null)
            {
                ActivateRegionTool();
            }

            Activate();
            Focus();
            _regionInputSurface.Focus();

            DrawingPoint cursorPosition = CaptureHelpers.GetCursorPosition();
            _lastPointerPoint = ClampPoint(new Point(
                cursorPosition.X - _request.ScreenBounds.X,
                cursorPosition.Y - _request.ScreenBounds.Y));
            UpdateToolbarPosition(new PixelPoint(cursorPosition.X, cursorPosition.Y));
            UpdateHud(_lastPointerPoint);

            _ = LoadWindowRegionsAsync();

            int inputDelay = Math.Max(0, RegionCaptureOptions.InputDelay);
            if (inputDelay > 0)
            {
                await Task.Delay(inputDelay);
            }

            if (!_closing)
            {
                _keyboardInputEnabled = true;
            }
        }
        catch (Exception ex)
        {
            _startupException = ex;
            CancelCapture();
        }
    }

    private async Task LoadWindowRegionsAsync()
    {
        if (_request == null || !_request.RegionCaptureOptions.DetectWindows)
        {
            return;
        }

        try
        {
            IntPtr ignoredHandle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            bool includeChildWindows = _request.RegionCaptureOptions.DetectControls;

            _ = Task.Run(UiaBridgeClient.Warmup);
            StartUiaDwellTimer();

            // Reuse the list from a previous capture so hovering works the moment the overlay appears.
            if (WindowRectangleCache.TryGet(TimeSpan.FromSeconds(20), includeChildWindows,
                    out List<SimpleWindowInfo> cached))
            {
                // Filtering walks every handle, so it must never run on the UI thread.
                IReadOnlyList<SimpleWindowInfo> cachedFiltered =
                    await Task.Run(() => ExcludeOwnWindows(cached, ignoredHandle));

                if (!_closing)
                {
                    _windows = cachedFiltered;
                    UpdateHover(_lastPointerPoint);
                }
            }

            if (!WindowRectangleCache.TryBeginLoad())
            {
                return;
            }

            try
            {
                WindowsRectangleList windows = new WindowsRectangleList
                {
                    IncludeChildWindows = includeChildWindows,
                    Timeout = 5000
                };

                if (ignoredHandle != IntPtr.Zero)
                {
                    windows.IgnoreHandleList.Add(ignoredHandle);
                }

                IReadOnlyList<SimpleWindowInfo> result = await Task.Run(windows.GetWindowInfoList);
                WindowRectangleCache.Store([.. result], includeChildWindows);

                IReadOnlyList<SimpleWindowInfo> filtered =
                    await Task.Run(() => ExcludeOwnWindows(result, ignoredHandle));

                if (!_closing)
                {
                    _windows = filtered;
                    UpdateHover(_lastPointerPoint);
                }
            }
            finally
            {
                WindowRectangleCache.EndLoad();
            }
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveTool))
        {
            ActivateAnnotationTool();
        }
    }

    private void OnAnnotationToolSelected(object? sender, EditorTool tool)
    {
        ActivateAnnotationTool();
    }

    private void OnRegionToolClick(object? sender, RoutedEventArgs e)
    {
        ActivateRegionTool(RegionShape.Rectangle);
        e.Handled = true;
    }


    private static bool IsToolbarActionItem(string id) =>
        string.Equals(id, RegionCaptureToolbar.CopyImageItemId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(id, RegionCaptureToolbar.SaveImageItemId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(id, RegionCaptureToolbar.PinToScreenItemId, StringComparison.OrdinalIgnoreCase);
    private void OnHostToolbarItemRequested(object? sender, string id)
    {
        if (RegionCaptureToolbar.GetRegionShape(id) is RegionShape shape)
        {
            ActivateRegionTool(shape);
            return;
        }

        if (string.Equals(id, RegionCaptureToolbar.CopyImageItemId, StringComparison.OrdinalIgnoreCase))
        {
            _ = CopySelectionToClipboardAsync();
            return;
        }

        if (string.Equals(id, RegionCaptureToolbar.SaveImageItemId, StringComparison.OrdinalIgnoreCase))
        {
            _ = SaveSelectionToFileAsync();
            return;
        }

        if (string.Equals(id, RegionCaptureToolbar.PinToScreenItemId, StringComparison.OrdinalIgnoreCase))
        {
            PinSelectionToScreen();
        }
    }

    /// <summary>Bounding box of every selected region, in workspace image coordinates.</summary>
    private bool TryGetSelectionBounds(out Rect bounds)
    {
        bounds = default;

        List<CaptureRegion> shapes = GetSelectedRegions();

        if (shapes.Count == 0) return false;

        bounds = shapes.Select(shape => shape.Bounds).Aggregate((left, right) => left.Union(right));

        return bounds.Width > 0 && bounds.Height > 0;
    }

    /// <summary>Renders the current selection, including annotations, into a bitmap.</summary>
    private SKBitmap? RenderSelectionSnapshot()
    {
        return TryGetSelectionBounds(out Rect bounds) ? _editorWorkspace.GetSnapshot(bounds) : null;
    }

    private async Task CopySelectionToClipboardAsync()
    {
        try
        {
            using SKBitmap? snapshot = RenderSelectionSnapshot();
            if (snapshot == null) return;

            HelpersLib.ClipboardHelpers.CopyImage(snapshot);

            CloseAfterToolbarAction();
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
        }
    }

    private async Task SaveSelectionToFileAsync()
    {
        try
        {
            using SKBitmap? snapshot = RenderSelectionSnapshot();
            if (snapshot == null) return;

            IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;

            if (storage == null) return;

            FilePickerFileType pngType = new("PNG image") { Patterns = ["*.png"] };
            IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = "capture.png",
                DefaultExtension = "png",
                FileTypeChoices = [pngType]
            });

            // A cancelled dialog keeps the capture open so the selection can still be adjusted.
            if (file == null) return;

            await using Stream target = await file.OpenWriteAsync();
            snapshot.Encode(SKEncodedImageFormat.Png, 100).SaveTo(target);

            CloseAfterToolbarAction();
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
        }
    }

    private void PinSelectionToScreen()
    {
        try
        {
            if (!TryGetSelectionBounds(out Rect bounds)) return;

            using SKBitmap? snapshot = _editorWorkspace.GetSnapshot(bounds);
            if (snapshot == null) return;

            // Pin exactly over the captured area, so the pinned image replaces what was just selected.
            DrawingRectangle screenRectangle = ToScreenRectangle(new DrawingRectangle(
                (int)Math.Round(bounds.X), (int)Math.Round(bounds.Y),
                (int)Math.Round(bounds.Width), (int)Math.Round(bounds.Height)));

            RegionCaptureHostActions.PinToScreen?.Invoke(snapshot, screenRectangle.Location);

            CloseAfterToolbarAction();
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
        }
    }

    /// <summary>
    /// Closes the overlay right after a toolbar action ran, the same way a double click ends the capture.
    /// No result is handed back, because the action already produced the clipboard image, the saved file or the
    /// pinned window, so the after capture tasks must not run a second time.
    /// </summary>
    private void CloseAfterToolbarAction()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        _pendingResult = null;
        Close();
    }

    /// <summary>Switches to the region tool, selecting <paramref name="shape"/> or else the last used shape.</summary>
    private void ActivateRegionTool(RegionShape? shape = null)
    {
        if (shape.HasValue && shape.Value != _regionShape &&
            _interaction is RegionInteraction.Creating or RegionInteraction.PendingHover)
        {
            ClearSelection();
        }

        _regionShape = shape ?? _regionShape;
        _regionOverlay.HoverShape = _regionShape == RegionShape.Ellipse ? RegionShape.Ellipse : RegionShape.Rectangle;
        _regionToolActive = true;
        _regionInputSurface.IsVisible = true;
        _regionInputSurface.IsHitTestVisible = true;
        _regionInputSurface.Background = Brushes.Transparent;
        _regionOverlay.IsVisible = true;
        _regionOverlay.ShowCursorCrosshair = _request?.RegionCaptureOptions.ShowScreenCrosshair == true;
        SetRegionResizeNodesVisible(!IsQuickCapture && CanResizeSelection());
        _regionToolButton.Classes.Set("active", _regionShape == RegionShape.Rectangle);
        _viewModel?.SetHostToolbarToolsActive(false);
        _viewModel?.SetActiveHostToolbarItem(RegionCaptureToolbar.GetItemId(_regionShape));
        _annotationToolbar.ShowToolOptions = false;
        _editorWorkspace.CancelActiveInteractionOrSelection();
        _regionInputSurface.Cursor = CursorAssetLoader.GetCrosshairCursor(_cursorScaling);
        bool showMagnifier = IsMagnifierShown;
        bool showInfo = _request?.RegionCaptureOptions.ShowInfo == true;
        _magnifierView.IsVisible = showMagnifier;
        _pointerInfoPanel.IsVisible = showInfo;
        _magnifierPanel.IsVisible = showMagnifier || showInfo;
        UpdateHover(_lastPointerPoint);
        UpdateHud(_lastPointerPoint);
        _regionInputSurface.Focus();
    }

    private void ActivateAnnotationTool()
    {
        if (_request?.EnableAnnotations != true)
        {
            return;
        }

        _regionToolActive = false;
        SetInteraction(RegionInteraction.None);
        bool showSelection = !IsQuickCapture && HasAnyRegion();
        _regionInputSurface.IsVisible = showSelection;

        // Keep the surface interactive but transparent so empty areas fall through to the editor, while the
        // selection handles stay grabbable and the region can still be adjusted after confirming it.
        _regionInputSurface.IsHitTestVisible = true;
        _regionInputSurface.Background = null;
        _regionOverlay.IsVisible = showSelection;
        _regionOverlay.ShowCursorCrosshair = false;
        SetRegionResizeNodesVisible(CanResizeSelection());
        _regionOverlay.HoverRectangle = default;
        _hoverCandidate = null;
        _regionToolButton.Classes.Set("active", false);
        _viewModel?.SetActiveHostToolbarItem(null);
        _viewModel?.SetHostToolbarToolsActive(true);
        _annotationToolbar.ShowToolOptions = true;
        _magnifierPanel.IsVisible = false;
        _selectionInfoPanel.IsVisible = false;
        _editorWorkspace.Focus();
    }

    private void OnRegionPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_closing || _request == null)
        {
            return;
        }

        // Handles stay grabbable even while an annotation tool is active, so the region is always adjustable.
        if (SelectionResizeNode.TryGetKind((e.Source as Control)?.Tag, out SelectionResizeNodeKind handleKind) &&
            CanResizeSelection())
        {
            _resizeNode = handleKind;
            _pressPoint = ClampPoint(e.GetPosition(_regionInputSurface));
            _interactionStartRegion = _regionOverlay.Selection;
            SetInteraction(RegionInteraction.Resizing);
            e.Pointer.Capture(_regionInputSurface);
            e.Handled = true;
            return;
        }

        if (!_regionToolActive)
        {
            return;
        }

        Point point = ClampPoint(e.GetPosition(_regionInputSurface));
        _lastPointerPoint = point;
        PointerPointProperties properties = e.GetCurrentPoint(_regionInputSurface).Properties;

        if (TryCancelRegionCreation(e, point))
        {
            return;
        }

        if (properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            e.Handled = true;
            return;
        }

        if (properties.IsMiddleButtonPressed)
        {
            RunCaptureAction(_request.RegionCaptureOptions.RegionCaptureActionMiddleClick);
            e.Handled = true;
            return;
        }

        if (properties.IsXButton1Pressed)
        {
            RunCaptureAction(_request.RegionCaptureOptions.RegionCaptureActionX1Click);
            e.Handled = true;
            return;
        }

        if (properties.IsXButton2Pressed)
        {
            RunCaptureAction(_request.RegionCaptureOptions.RegionCaptureActionX2Click);
            e.Handled = true;
            return;
        }

        if (properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
        {
            return;
        }

        if (e.ClickCount >= 2 && IsPointInAnyRegion(point))
        {
            if (_hostControlled)
            {
                // A host such as the screen recorder bar owns completion, so a double click asks it to commit.
                CommitRequested?.Invoke();
            }
            else
            {
                CompleteSelection();
            }

            e.Handled = true;
            return;
        }

        _pressPoint = point;
        _interactionStartRegion = _regionOverlay.Selection;
        _resizeNode = SelectionResizeNode.TryGetKind((e.Source as Control)?.Tag, out SelectionResizeNodeKind resizeNode)
            ? resizeNode
            : HitTestSelectionBorder(point);

        if (_resizeNode.HasValue)
        {
            SetInteraction(RegionInteraction.Resizing);
        }
        else if (HasValidSelection() && _regionOverlay.Selection.Contains(point))
        {
            SetInteraction(RegionInteraction.Moving);
        }
        else if (FindRegionAt(point) is int regionIndex and >= 0)
        {
            // Multi region mode: pressing an added region makes it the one being edited.
            CaptureRegion region = _regions[regionIndex];
            _regions.RemoveAt(regionIndex);
            AddSelectionToRegions();
            _regionOverlay.Regions = [.. _regions];
            SetSelection(region, null);
            _interactionStartRegion = region;
            SetInteraction(RegionInteraction.Moving);
        }
        else if (RegionSelectionOverlay.IsValid(_regionOverlay.HoverRectangle))
        {
            AddSelectionToRegions();
            SetSelection(new CaptureRegion(_regionOverlay.HoverShape, _regionOverlay.HoverRectangle), _hoverCandidate);
            _interactionStartRegion = _regionOverlay.Selection;
            SetInteraction(RegionInteraction.PendingHover);
        }
        else
        {
            AddSelectionToRegions();

            if (_regionShape == RegionShape.Freehand)
            {
                _freehandPoints = [point];
                SetSelection(new CaptureRegion(RegionShape.Freehand, default, _freehandPoints), null);
            }
            else
            {
                SetSelection(new CaptureRegion(_regionShape, default), null);
            }

            SetInteraction(RegionInteraction.Creating);
        }

        if (_interaction is RegionInteraction.Creating or RegionInteraction.PendingHover)
        {
            _lastCreationPoint = point;
            _isMovingSelectionDuringCreation = false;
            _wasControlHeldDuringCreation = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        }

        SetRegionResizeNodesVisible(false);
        if (_interaction is RegionInteraction.Moving or RegionInteraction.Resizing)
        {
            _regionInputSurface.Cursor = CursorAssetLoader.GetClosedHandCursor(_cursorScaling);
        }
        e.Pointer.Capture(_regionInputSurface);
        e.Handled = true;
    }

    private void OnRegionPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_closing || _request == null)
        {
            return;
        }

        if (_interaction == RegionInteraction.Resizing)
        {
            ResizeSelection(ClampPoint(e.GetPosition(_regionInputSurface)));
            e.Handled = true;
            return;
        }

        if (!_regionToolActive)
        {
            return;
        }

        Point point = ClampPoint(e.GetPosition(_regionInputSurface));
        _lastPointerPoint = point;

        if (TryCancelRegionCreation(e, point))
        {
            return;
        }

        if (TryHandleRightButtonRelease(e))
        {
            return;
        }

        UpdateHud(point);

        switch (_interaction)
        {
            case RegionInteraction.None:
                UpdateHover(point);
                break;
            case RegionInteraction.PendingHover:
                if (Distance(_pressPoint, point) >= 4)
                {
                    SetInteraction(RegionInteraction.Creating);
                    _selectedCandidate = null;
                    SetSelection(new CaptureRegion(_regionOverlay.HoverShape, default), null);
                    UpdateSelectionDuringCreation(point, e.KeyModifiers);
                }
                break;
            case RegionInteraction.Creating when _freehandPoints != null:
                AddFreehandPoint(point);
                break;
            case RegionInteraction.Creating:
                UpdateSelectionDuringCreation(point, e.KeyModifiers);
                break;
            case RegionInteraction.Moving:
                MoveSelection(point.X - _pressPoint.X, point.Y - _pressPoint.Y, _interactionStartRegion);
                break;
            case RegionInteraction.Resizing:
                ResizeSelection(point);
                break;
        }

        e.Handled = true;
    }

    private void OnRegionPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_closing || _request == null || !_regionToolActive)
        {
            return;
        }

        Point point = ClampPoint(e.GetPosition(_regionInputSurface));
        _lastPointerPoint = point;

        if (TryCancelRegionCreation(e, point))
        {
            return;
        }

        PointerPointProperties properties = e.GetCurrentPoint(_regionInputSurface).Properties;
        PointerUpdateKind updateKind = properties.PointerUpdateKind;
        if (TryHandleRightButtonRelease(e))
        {
            return;
        }

        if (_interaction == RegionInteraction.None)
        {
            if (updateKind == PointerUpdateKind.LeftButtonReleased && !properties.IsRightButtonPressed)
            {
                _suppressNextRightButtonReleaseAction = false;
            }

            return;
        }

        if (updateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }

        e.Pointer.Capture(null);
        SetInteraction(RegionInteraction.None);
        _resizeNode = null;
        _regionInputSurface.Cursor = CursorAssetLoader.GetCrosshairCursor(_cursorScaling);
        ResetCreationModifiers();

        if (_freehandPoints != null)
        {
            SetSelection(_regionOverlay.Selection with { Points = _freehandPoints.ToArray() }, null);
            _freehandPoints = null;
        }

        if (!HasValidSelection())
        {
            if (RegionSelectionOverlay.IsValid(_regionOverlay.HoverRectangle))
            {
                SetSelection(new CaptureRegion(_regionOverlay.HoverShape, _regionOverlay.HoverRectangle), _hoverCandidate);
            }
            else
            {
                ClearSelection();
            }
        }

        if (HasValidSelection() && IsQuickCapture)
        {
            Complete([_regionOverlay.Selection]);
        }
        else
        {
            SetRegionResizeNodesVisible(CanResizeSelection());
            UpdateHover(_lastPointerPoint);
            UpdateHud(_lastPointerPoint);
        }

        e.Handled = true;
    }

    private bool TryCancelRegionCreation(PointerEventArgs e, Point point)
    {
        PointerUpdateKind updateKind = e.GetCurrentPoint(_regionInputSurface).Properties.PointerUpdateKind;
        if (updateKind is not PointerUpdateKind.RightButtonPressed and not PointerUpdateKind.RightButtonReleased ||
            _interaction is not (RegionInteraction.Creating or RegionInteraction.PendingHover))
        {
            return false;
        }

        _suppressNextRightButtonReleaseAction = updateKind == PointerUpdateKind.RightButtonPressed;
        e.Pointer.Capture(null);
        ClearSelection();
        UpdateHud(point);
        e.Handled = true;
        return true;
    }

    private bool TryHandleRightButtonRelease(PointerEventArgs e)
    {
        if (e.GetCurrentPoint(_regionInputSurface).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonReleased)
        {
            return false;
        }

        if (_suppressNextRightButtonReleaseAction)
        {
            _suppressNextRightButtonReleaseAction = false;
        }
        else if (_request != null)
        {
            RunCaptureAction(_request.RegionCaptureOptions.RegionCaptureActionRightClick);
        }

        e.Handled = true;
        return true;
    }

    private bool IsMagnifierShown => _request?.RegionCaptureOptions.ShowMagnifier == true && !_magnifierHiddenByWheel;

    private void OnRegionPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_request == null || !_regionToolActive)
        {
            return;
        }

        e.Handled = true;

        // Horizontal-only wheel events have no vertical direction.
        int direction = Math.Sign(e.Delta.Y);
        if (direction == 0)
        {
            return;
        }

        RegionCaptureOptions options = _request.RegionCaptureOptions;
        bool scrollUp = direction > 0;

        // A magnifier turned off in task settings stays off.
        if (!options.ShowMagnifier)
        {
            return;
        }

        if (_magnifierHiddenByWheel)
        {
            // A magnifier scrolled away comes back on scroll up, at the zoom and size it had before it was hidden.
            if (scrollUp)
            {
                _magnifierHiddenByWheel = false;
                RecreateMagnifierBitmap();
                UpdateHud(_lastPointerPoint);
            }

            return;
        }

        RegionCaptureMagnifierScrollAction action = options.MagnifierScrollAction;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            action = action == RegionCaptureMagnifierScrollAction.Zoom
                ? RegionCaptureMagnifierScrollAction.Resize
                : RegionCaptureMagnifierScrollAction.Zoom;
        }

        if (action == RegionCaptureMagnifierScrollAction.Resize)
        {
            ResizeMagnifier(scrollUp);
        }
        else
        {
            ZoomMagnifier(scrollUp);
        }

        UpdateHud(_lastPointerPoint);
    }

    // Keeps the magnifier the same size and changes how many pixels it shows.
    private void ZoomMagnifier(bool zoomIn)
    {
        RegionCaptureOptions options = _request!.RegionCaptureOptions;
        options.MagnifierPixelCount = NormalizeMagnifierPixelCount(
            NormalizeMagnifierPixelCount(options.MagnifierPixelCount) + (zoomIn ? -2 : 2));
        RecreateMagnifierBitmap();
    }

    // Keeps each magnified pixel the same size and grows or shrinks the magnifier around more or fewer pixels.
    // Shrinking past the smallest size hides the magnifier.
    private void ResizeMagnifier(bool grow)
    {
        RegionCaptureOptions options = _request!.RegionCaptureOptions;
        int currentSize = Math.Clamp(options.MagnifierSize,
            RegionCaptureOptions.MagnifierSizeMinimum,
            RegionCaptureOptions.MagnifierSizeMaximum);
        int currentCount = NormalizeMagnifierPixelCount(options.MagnifierPixelCount);
        int count = currentCount + (grow ? 2 : -2);
        int size = (int)Math.Round((double)currentSize / currentCount * count);

        if (size < RegionCaptureOptions.MagnifierSizeMinimum && currentSize == RegionCaptureOptions.MagnifierSizeMinimum)
        {
            _magnifierHiddenByWheel = true;
            return;
        }

        size = Math.Clamp(size, RegionCaptureOptions.MagnifierSizeMinimum, RegionCaptureOptions.MagnifierSizeMaximum);
        if (size == currentSize)
        {
            return;
        }

        // Past the pixel count limits the frame still resizes, and the pixels scale with it.
        options.MagnifierSize = size;
        options.MagnifierPixelCount = Math.Clamp(count,
            RegionCaptureOptions.MagnifierPixelCountMinimum,
            RegionCaptureOptions.MagnifierPixelCountMaximum);
        ApplyMagnifierShape();
        RecreateMagnifierBitmap();
        _magnifierPanel.UpdateLayout();
    }

    private void UpdateToolbarPosition(PixelPoint desktopPoint)
    {
        if (_request == null)
        {
            return;
        }

        double scale = GetToolbarScale();
        DrawingPoint saved = _request.RegionCaptureOptions.ToolbarPosition;
        if (!saved.IsEmpty)
        {
            PixelPoint savedPoint = new(saved.X, saved.Y);
            if (Screens.All.Any(screen => screen.Bounds.Contains(savedPoint)))
            {
                SetCaptureToolbarAnchor(
                    (saved.X - _request.ScreenBounds.X) / scale,
                    (saved.Y - _request.ScreenBounds.Y) / scale);
                return;
            }
        }

        Screen? screen = Screens.ScreenFromPoint(desktopPoint);
        if (screen == null)
        {
            return;
        }

        _captureToolbarScreenBounds = screen.Bounds;
        double monitorCenterX = screen.Bounds.X - _request.ScreenBounds.X + screen.Bounds.Width / 2d;
        double monitorTop = screen.Bounds.Y - _request.ScreenBounds.Y;

        // Park the toolbar at the bottom of the monitor, like Snipaste, unless the user saved a position.
        double toolbarHeight = _captureToolbar.Bounds.Height > 0 ? _captureToolbar.Bounds.Height : 44;
        double monitorBottom = screen.Bounds.Bottom - _request.ScreenBounds.Y;
        double bottomTop = Math.Max(monitorTop, (monitorBottom / scale) - toolbarHeight - 12);

        SetCaptureToolbarAnchor(monitorCenterX / scale, bottomTop);
    }

    private double GetToolbarScale()
    {
        return GetWindowScaling();
    }

    private double GetWindowScaling()
    {
        return double.IsFinite(RenderScaling) && RenderScaling > 0 ? RenderScaling : 1;
    }

    /// <summary>Scaling of the monitor at the given desktop point, or of the window when the point is not on a monitor.</summary>
    private double GetMonitorScaling(PixelPoint desktopPoint)
    {
        double scaling = Screens.ScreenFromPoint(desktopPoint)?.Scaling ?? 0;
        return double.IsFinite(scaling) && scaling > 0 ? scaling : GetWindowScaling();
    }

    private double GetMonitorScaling(Point imagePoint)
    {
        return _request == null
            ? GetWindowScaling()
            : GetMonitorScaling(new PixelPoint(
                _request.ScreenBounds.X + (int)Math.Floor(imagePoint.X),
                _request.ScreenBounds.Y + (int)Math.Floor(imagePoint.Y)));
    }

    /// <summary>
    /// The overlay is one window across all monitors, so Windows gives it a single scaling, from the monitor at
    /// the desktop origin (see ConfigureInitialPixelBounds). The toolbar, magnifier and info labels are scaled by
    /// this factor so they match the scaling of the monitor they are shown on in mixed DPI setups.
    /// </summary>
    private double GetMonitorScaleFactor(PixelPoint desktopPoint)
    {
        return GetMonitorScaling(desktopPoint) / GetWindowScaling();
    }

    private double GetMonitorScaleFactor(Point imagePoint)
    {
        return GetMonitorScaling(imagePoint) / GetWindowScaling();
    }

    /// <summary>Recreates the custom cursors when the pointer moves to a monitor with different scaling, so they keep their size.</summary>
    private void UpdateCursorScaling(Point imagePoint)
    {
        double scaling = GetMonitorScaling(imagePoint);
        if (Math.Abs(scaling - _cursorScaling) < 0.001)
        {
            return;
        }

        _cursorScaling = scaling;
        _regionInputSurface.Cursor = _interaction is RegionInteraction.Moving or RegionInteraction.Resizing
            ? CursorAssetLoader.GetClosedHandCursor(scaling)
            : CursorAssetLoader.GetCrosshairCursor(scaling);
        foreach (Border node in _regionResizeNodes.Values)
        {
            node.Cursor = CursorAssetLoader.GetOpenHandCursor(scaling);
        }
    }

    /// <summary>The toolbar is anchored by its top centre so it stays put when the options row changes its width.</summary>
    private void SetCaptureToolbarAnchor(double centerX, double top)
    {
        _captureToolbarCenterX = centerX;
        _captureToolbarTop = top;
        _positionedCaptureToolbarSize = default;

        if (_request != null)
        {
            double scaling = GetWindowScaling();
            _captureToolbarMonitorScale = GetMonitorScaleFactor(new PixelPoint(
                _request.ScreenBounds.X + (int)Math.Floor(centerX * scaling),
                _request.ScreenBounds.Y + (int)Math.Floor(top * scaling)));
            ApplyCaptureToolbarScale();
        }

        PositionCaptureToolbar();
    }

    private void OnCaptureToolbarLayoutUpdated(object? sender, EventArgs e)
    {
        UpdateCaptureToolbarScale();
        PositionCaptureToolbar();
    }

    /// <summary>
    /// Scales the whole toolbar so its buttons are the custom button size tall. The button is measured
    /// inside the scale transform, so its height stays unscaled and the scale settles after one pass.
    /// </summary>
    private void UpdateCaptureToolbarScale()
    {
        if (_request == null || !_request.RegionCaptureOptions.UseCustomToolbarButtonSize)
        {
            return;
        }

        double buttonHeight = _regionToolButton.Bounds.Height;
        if (!double.IsFinite(buttonHeight) || buttonHeight <= 0)
        {
            return;
        }

        int buttonSize = Math.Clamp(_request.RegionCaptureOptions.ToolbarButtonSize,
            RegionCaptureOptions.ToolbarButtonSizeMinimum, RegionCaptureOptions.ToolbarButtonSizeMaximum);
        _captureToolbarScaleFactor = buttonSize / buttonHeight;
        ApplyCaptureToolbarScale();
    }

    /// <summary>
    /// Ctrl + mouse wheel over the toolbar makes it bigger or smaller. It changes the toolbar button size
    /// option from task settings, so the size is kept for the next capture.
    /// </summary>
    private void OnCaptureToolbarPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_request == null || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0)
        {
            return;
        }

        RegionCaptureOptions options = _request.RegionCaptureOptions;
        int currentSize = options.UseCustomToolbarButtonSize
            ? options.ToolbarButtonSize
            : (int)Math.Round(_regionToolButton.Bounds.Height);
        int newSize = Math.Clamp(currentSize + (e.Delta.Y > 0 ? ToolbarButtonSizeWheelStep : -ToolbarButtonSizeWheelStep),
            RegionCaptureOptions.ToolbarButtonSizeMinimum, RegionCaptureOptions.ToolbarButtonSizeMaximum);

        options.UseCustomToolbarButtonSize = true;
        options.ToolbarButtonSize = newSize;
        UpdateCaptureToolbarScale();
        e.Handled = true;
    }

    /// <summary>Applies the custom button size together with the correction for the toolbar's monitor.</summary>
    private void ApplyCaptureToolbarScale()
    {
        double scale = _captureToolbarScaleFactor * _captureToolbarMonitorScale;
        if (Math.Abs(scale - _appliedCaptureToolbarScale) < 0.001)
        {
            return;
        }

        _appliedCaptureToolbarScale = scale;
        _captureToolbarScale.LayoutTransform = new ScaleTransform(scale, scale);
    }

    private void PositionCaptureToolbar()
    {
        if (!double.IsFinite(_captureToolbarCenterX) || !double.IsFinite(_captureToolbarTop))
        {
            return;
        }

        double toolbarWidth = _captureToolbar.Bounds.Width > 0
            ? _captureToolbar.Bounds.Width
            : _captureToolbar.DesiredSize.Width;
        double toolbarHeight = _captureToolbar.Bounds.Height > 0
            ? _captureToolbar.Bounds.Height
            : _captureToolbar.DesiredSize.Height;
        // The window can still be resizing right after it opens: with mixed DPI monitors Windows can change its
        // scaling after the first size was set. So also place the toolbar again when the window size changes,
        // otherwise it stays clamped to the old, smaller size, between two monitors.
        Size clientSize = ClientSize;
        if (!double.IsFinite(toolbarWidth) || toolbarWidth <= 0 ||
            (Math.Abs(toolbarWidth - _positionedCaptureToolbarSize.Width) < 0.01 &&
             Math.Abs(toolbarHeight - _positionedCaptureToolbarSize.Height) < 0.01 &&
             clientSize == _positionedCaptureToolbarClientSize))
        {
            return;
        }

        _positionedCaptureToolbarSize = new Size(toolbarWidth, toolbarHeight);
        _positionedCaptureToolbarClientSize = clientSize;
        double maxLeft = Math.Max(0, ClientSize.Width - toolbarWidth);
        double maxTop = Math.Max(0, ClientSize.Height - toolbarHeight);
        AvaloniaCanvas.SetLeft(_captureToolbar, Math.Clamp(_captureToolbarCenterX - toolbarWidth / 2d, 0, maxLeft));
        AvaloniaCanvas.SetTop(_captureToolbar, Math.Clamp(_captureToolbarTop, 0, maxTop));
    }

    private void OnToolbarDragHandlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control handle || _request == null ||
            !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            return;
        }

        e.Handled = true;

        if (e.ClickCount >= 2)
        {
            _draggingCaptureToolbar = false;
            _request.RegionCaptureOptions.ToolbarPosition = DrawingPoint.Empty;
            DrawingPoint cursorPosition = CaptureHelpers.GetCursorPosition();
            UpdateToolbarPosition(new PixelPoint(cursorPosition.X, cursorPosition.Y));
            return;
        }

        // Start from where the toolbar is drawn, which may be clamped inside the window.
        double left = AvaloniaCanvas.GetLeft(_captureToolbar);
        double top = AvaloniaCanvas.GetTop(_captureToolbar);
        if (!double.IsFinite(left) || !double.IsFinite(top))
        {
            return;
        }

        _captureToolbarCenterX = left + _captureToolbar.Bounds.Width / 2d;
        _captureToolbarTop = top;

        Point pointer = e.GetPosition(this);
        _captureToolbarDragOffset = new Point(pointer.X - _captureToolbarCenterX, pointer.Y - _captureToolbarTop);
        _draggingCaptureToolbar = true;
        e.Pointer.Capture(handle);
    }

    private void OnToolbarDragHandlePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_draggingCaptureToolbar)
        {
            return;
        }

        Point pointer = e.GetPosition(this);
        SetCaptureToolbarAnchor(pointer.X - _captureToolbarDragOffset.X, pointer.Y - _captureToolbarDragOffset.Y);
        e.Handled = true;
    }

    private void OnToolbarDragHandlePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_draggingCaptureToolbar)
        {
            return;
        }

        e.Pointer.Capture(null);
        EndToolbarDrag();
        e.Handled = true;
    }

    private void OnToolbarDragHandlePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        EndToolbarDrag();
    }

    private void EndToolbarDrag()
    {
        if (!_draggingCaptureToolbar || _request == null)
        {
            return;
        }

        _draggingCaptureToolbar = false;

        // Save where the toolbar ended up after clamping, not where the pointer was released.
        double scale = GetToolbarScale();
        double centerX = AvaloniaCanvas.GetLeft(_captureToolbar) + _captureToolbar.Bounds.Width / 2d;
        double top = AvaloniaCanvas.GetTop(_captureToolbar);
        _captureToolbarCenterX = centerX;
        _captureToolbarTop = top;
        _request.RegionCaptureOptions.ToolbarPosition = new DrawingPoint(
            _request.ScreenBounds.X + (int)Math.Round(centerX * scale),
            _request.ScreenBounds.Y + (int)Math.Round(top * scale));
    }

    private void OnCaptureHostKeyDown(object? sender, KeyEventArgs e)
    {
        // Modifier keys alone are not an interaction, e.g. holding Shift while moving to another monitor.
        if (_keyboardInputEnabled && e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or
            Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin))
        {
            _captureToolbarFollowsPointer = false;
        }
    }

    private void FollowPointerWithCaptureToolbar(PointerEventArgs e)
    {
        // A position the user saved by dragging the toolbar always wins.
        if (!_captureToolbarFollowsPointer || _draggingCaptureToolbar || _request == null ||
            !_request.RegionCaptureOptions.ToolbarPosition.IsEmpty)
        {
            return;
        }

        double scale = GetToolbarScale();
        Point pointer = e.GetPosition(this);
        PixelPoint desktopPoint = new(
            _request.ScreenBounds.X + (int)Math.Round(pointer.X * scale),
            _request.ScreenBounds.Y + (int)Math.Round(pointer.Y * scale));
        if (!_captureToolbarScreenBounds.Contains(desktopPoint))
        {
            UpdateToolbarPosition(desktopPoint);
        }
    }

    private void OnCaptureHostPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _captureToolbarFollowsPointer = false;

        if (_regionToolActive || _closing || _request == null || !IsEditorWorkspaceSource(e.Source))
        {
            return;
        }

        PointerUpdateKind updateKind = e.GetCurrentPoint(_editorWorkspace).Properties.PointerUpdateKind;
        if (updateKind == PointerUpdateKind.MiddleButtonPressed)
        {
            if (_viewModel?.IsModalOpen == true || IsEditorNotificationSource(e.Source))
            {
                _annotationMiddleButtonPressed = false;
                return;
            }

            _annotationMiddleButtonPressed = true;
            e.Handled = true;
            RunAnnotationCaptureAction(
                _request.RegionCaptureOptions.RegionCaptureActionMiddleClick,
                e.GetPosition(_editorWorkspace));
            return;
        }

        if (updateKind == PointerUpdateKind.RightButtonPressed)
        {
            if (_viewModel?.IsModalOpen == true || IsEditorNotificationSource(e.Source))
            {
                _annotationRightButtonPressed = false;
                return;
            }

            _annotationRightButtonPressed = true;
            e.Handled = true;
        }
    }

    private void OnCaptureHostPointerMoved(object? sender, PointerEventArgs e)
    {
        FollowPointerWithCaptureToolbar(e);

        if (!_annotationMiddleButtonPressed)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            _annotationMiddleButtonPressed = false;
            return;
        }

        e.Handled = true;
    }

    private void OnCaptureHostPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_annotationMiddleButtonPressed &&
            e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonReleased)
        {
            _annotationMiddleButtonPressed = false;
            e.Handled = true;
            return;
        }

        if (!_annotationRightButtonPressed || _regionToolActive || _closing || _request == null)
        {
            return;
        }

        if (e.GetCurrentPoint(_editorWorkspace).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonReleased)
        {
            return;
        }

        _annotationRightButtonPressed = false;
        RunAnnotationCaptureAction(
            _request.RegionCaptureOptions.RegionCaptureActionRightClick,
            e.GetPosition(_editorWorkspace));
        e.Handled = true;
    }

    private bool IsEditorWorkspaceSource(object? source)
    {
        Visual? visual = source as Visual;
        while (visual != null)
        {
            if (ReferenceEquals(visual, _editorWorkspace))
            {
                return true;
            }

            visual = visual.GetVisualParent();
        }

        return false;
    }

    private static bool IsEditorNotificationSource(object? source)
    {
        Visual? visual = source as Visual;
        while (visual != null)
        {
            if (visual is Control { Name: "EditorNotificationHost" })
            {
                return true;
            }

            visual = visual.GetVisualParent();
        }

        return false;
    }

    private void RunAnnotationCaptureAction(RegionCaptureAction action, Point workspacePoint)
    {
        if (_request == null)
        {
            return;
        }

        if (action == RegionCaptureAction.RemoveShapeCancelCapture)
        {
            if (!_editorWorkspace.DeleteWorkspaceAnnotationAt(workspacePoint))
            {
                CancelCapture();
            }
        }
        else if (action == RegionCaptureAction.RemoveShape)
        {
            _editorWorkspace.DeleteWorkspaceAnnotationAt(workspacePoint);
        }
        else
        {
            RunCaptureAction(action);
        }
    }

    private void UpdateHover(Point imagePoint)
    {
        UpdateHoverRectangle(imagePoint);

        // The size label also covers the hovered window, so refresh it whenever the hover changes.
        UpdateSelectionInfo();
    }

    private void UpdateHoverRectangle(Point imagePoint)
    {
        bool hoverBlocked = IsMultiRegionMode ? IsPointInAnyRegion(imagePoint) : HasValidSelection();
        if (_request == null || hoverBlocked || _interaction != RegionInteraction.None ||
            _regionShape == RegionShape.Freehand)
        {
            _regionOverlay.HoverRectangle = default;
            _hoverCandidate = null;
            _hoverLabel = string.Empty;
            return;
        }

        double screenX = _request.ScreenBounds.X + Math.Round(imagePoint.X);
        double screenY = _request.ScreenBounds.Y + Math.Round(imagePoint.Y);

        // Win32 fallback: pick the smallest window/control rectangle under the cursor, so a full screen
        // container does not shadow the button the user is pointing at.
        // The hovered window is the first window in z-order that contains the cursor. A screen sized window
        // (our own overlay, the desktop host, IME/HUD windows) only acts as a fallback: it must never shadow
        // the real application window the user is pointing at.
        List<SimpleWindowInfo> matches = _windows
            .Where(window => ContainsPoint(window.Rectangle, screenX, screenY))
            .ToList();

        SimpleWindowInfo? candidate = matches.FirstOrDefault(window => !IsScreenSized(window.Rectangle)) ??
            matches.FirstOrDefault();

        if (candidate == null)
        {
            // The window list may still be loading on the first capture: resolve the window directly so
            // hovering works from the very first frame.
            IntPtr immediateRoot = DeepestWindowFinder.GetTopLevelWindowAt((int)screenX, (int)screenY);

            if (immediateRoot != IntPtr.Zero)
            {
                NativeMethods.GetWindowThreadProcessId(immediateRoot, out uint immediatePid);
                System.Drawing.Rectangle immediateRectangle = DeepestWindowFinder.GetWindowRectangle(immediateRoot);

                if (immediatePid != (uint)Environment.ProcessId && immediateRectangle.Width > 4 &&
                    !IsScreenSized(immediateRectangle))
                {
                    candidate = new SimpleWindowInfo(immediateRoot, immediateRectangle);
                }
            }

            if (candidate == null)
            {
                _hoverCandidate = null;
                _hoverLabel = string.Empty;
                _regionOverlay.HoverRectangle = default;
                return;
            }
        }

        // Refine only inside the hovered window: descend its own HWND tree. Never cross into another
        // top-level window, so nothing under the pointed window can be selected.
        IntPtr candidateRoot = DeepestWindowFinder.GetRootWindow(candidate.Handle);
        SimpleWindowInfo? deepest = DeepestWindowFinder.Find((int)screenX, (int)screenY, (uint)Environment.ProcessId);

        if (deepest != null && candidateRoot != IntPtr.Zero &&
            DeepestWindowFinder.GetRootWindow(deepest.Handle) == candidateRoot &&
            (long)deepest.Rectangle.Width * deepest.Rectangle.Height <
            (long)candidate.Rectangle.Width * candidate.Rectangle.Height)
        {
            candidate = deepest;
        }


        // UI Automation through the .NET Framework helper: the only way to reach controls that have no HWND
        // of their own (WPF, WinUI, and page content in Chromium) on this platform. The helper answers
        // asynchronously and the last element box is reused, so hovering stays smooth.
        bool uiaHit = false;
        string uiaLabel = string.Empty;

        // Only a fine element may be reused: a coarse box (whole pane) must be re-queried, otherwise the cursor
        // could never refine into its children once it landed on the coarse one.
        long uiaCachedArea = (long)_uiaRectangle.Width * _uiaRectangle.Height;
        long uiaWindowArea = (long)candidate.Rectangle.Width * candidate.Rectangle.Height;

        bool uiaCacheUsable = candidateRoot != IntPtr.Zero && _uiaRoot == candidateRoot &&
            _uiaRectangle.Width > 1 && _uiaRectangle.Height > 1 &&
            screenX >= _uiaRectangle.Left && screenX < _uiaRectangle.Right &&
            screenY >= _uiaRectangle.Top && screenY < _uiaRectangle.Bottom &&
            uiaCachedArea < uiaWindowArea * 3 / 10;

        if (uiaCacheUsable)
        {
            candidate = new SimpleWindowInfo(candidate.Handle, _uiaRectangle);
            uiaLabel = _uiaLabel;
            uiaHit = true;
        }
        else
        {
            QueueUiaQuery(candidateRoot, (int)screenX, (int)screenY);
        }
        // Chromium / Electron targets expose their own element tree over the DevTools protocol: exact and
        // stable element rectangles without touching UI Automation. Only used when the target was started
        // with --remote-debugging-port.
        bool cdpHit = false;
        string cdpLabel = string.Empty;

        if (candidateRoot != IntPtr.Zero && IsChromiumRoot(candidateRoot))
        {
            if (TryGetCdpCandidate(candidateRoot, screenX, screenY, out System.Drawing.Rectangle cdpRectangle,
                    out cdpLabel) &&
                (long)cdpRectangle.Width * cdpRectangle.Height <
                (long)candidate.Rectangle.Width * candidate.Rectangle.Height)
            {
                candidate = new SimpleWindowInfo(candidate.Handle, cdpRectangle);
                cdpHit = true;
            }
            else
            {
                QueueCdpQuery(candidateRoot, (int)screenX, (int)screenY);
            }
        }

        if (candidate == null)
        {
            _hoverCandidate = null;
            _hoverLabel = string.Empty;
            _regionOverlay.HoverRectangle = default;
            return;
        }

        DrawingRectangle candidateRectangle = candidate.Rectangle;
        Rect hover = ToImageRectangle(new System.Drawing.Rectangle(
            (int)candidateRectangle.X, (int)candidateRectangle.Y,
            (int)candidateRectangle.Width, (int)candidateRectangle.Height));

        _currentHoverRoot = candidateRoot;

        if (Math.Abs(imagePoint.X - _lastDwellPoint.X) > 0.5 || Math.Abs(imagePoint.Y - _lastDwellPoint.Y) > 0.5)
        {
            _lastDwellPoint = imagePoint;
            _lastPointerMoveUtc = DateTime.UtcNow;
        }
        _hoverCandidate = RegionSelectionOverlay.IsValid(hover) ? candidate : null;
        _hoverLabel = uiaHit ? uiaLabel : cdpHit ? cdpLabel : DescribeWindow(candidate);
        LogHover(_hoverLabel, new System.Drawing.Rectangle((int)candidateRectangle.X, (int)candidateRectangle.Y, (int)candidateRectangle.Width, (int)candidateRectangle.Height));
        _regionOverlay.HoverRectangle = hover;
    }



    private bool IsChromiumRoot(IntPtr root)
    {
        if (root == IntPtr.Zero) return false;

        if (_chromiumRootCache.TryGetValue(root, out bool cached)) return cached;

        bool isChromium;

        try
        {
            // Cached process/class lookups: reading them from WindowInfo walks the whole process table.
            isChromium = ChromiumElementFinder.IsChromiumWindow(
                WindowProcessCache.GetClassName(root),
                WindowProcessCache.GetProcessName(root));
        }
        catch
        {
            isChromium = false;
        }

        _chromiumRootCache[root] = isChromium;
        return isChromium;
    }

    private bool TryGetCdpCandidate(IntPtr root, double screenX, double screenY,
        out System.Drawing.Rectangle rectangle, out string label)
    {
        rectangle = _cdpRectangle;
        label = _cdpLabel;

        if (_cdpRoot != root || rectangle.Width <= 0 || rectangle.Height <= 0) return false;

        return screenX >= rectangle.Left && screenX < rectangle.Right &&
               screenY >= rectangle.Top && screenY < rectangle.Bottom;
    }

    private void QueueCdpQuery(IntPtr root, int screenX, int screenY)
    {
        if (_cdpBusy || root == IntPtr.Zero) return;

        if (_cdpQueryTime != default &&
            Math.Abs(screenX - _cdpQueryPoint.X) < 6 && Math.Abs(screenY - _cdpQueryPoint.Y) < 6 &&
            DateTime.UtcNow - _cdpQueryTime < TimeSpan.FromMilliseconds(200))
        {
            return;
        }

        _cdpBusy = true;
        _cdpQueryPoint = new System.Drawing.Point(screenX, screenY);
        _cdpQueryTime = DateTime.UtcNow;

        // Everything below touches window text, the window rectangle and the DevTools endpoint, so it runs off
        // the UI thread: the first call also pays for the static HttpClient setup.
        _ = Task.Run(async () =>
        {
            (System.Drawing.Rectangle Rect, string Label)? hit = null;

            try
            {
                System.Drawing.Rectangle windowRectangle = DeepestWindowFinder.GetWindowRectangle(root);
                uint pid = WindowProcessCache.GetProcessId(root);
                string windowTitle = new WindowInfo(root).Text ?? string.Empty;

                hit = await ChromiumElementFinder
                    .TryGetElementAsync((int)pid, windowRectangle, windowTitle, screenX, screenY, default)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DebugHelper.WriteException(ex);
            }

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _cdpBusy = false;

                if (_closing) return;

                _cdpRoot = hit.HasValue ? root : IntPtr.Zero;
                _cdpRectangle = hit?.Rect ?? System.Drawing.Rectangle.Empty;
                _cdpLabel = hit?.Label ?? string.Empty;

                UpdateHover(_lastPointerPoint);
            });
        });
    }


    private System.Drawing.Rectangle _uiaRectangle;
    private string _uiaLabel = string.Empty;
    private IntPtr _uiaRoot;
    private bool _uiaBusy;
    private IntPtr _currentHoverRoot;
    private DateTime _lastPointerMoveUtc;
    private Point _lastDwellPoint;
    private Avalonia.Threading.DispatcherTimer? _uiaDwellTimer;
    private System.Drawing.Point _uiaQueryPoint;
    private DateTime _uiaQueryTime;
    // Last point the helper answered for, so a resting pointer does not re-query the same coordinate forever.
    private System.Drawing.Point _uiaAnsweredPoint;
    private IntPtr _uiaAnsweredRoot;
    private DateTime _uiaAnsweredTime;


    /// <summary>While the pointer rests, re-query so the highlight converges on the exact element.</summary>
    private void StartUiaDwellTimer()
    {
        if (_uiaDwellTimer != null)
        {
            _uiaDwellTimer.Start();
            return;
        }

        _uiaDwellTimer = new Avalonia.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };

        _uiaDwellTimer.Tick += (_, _) =>
        {
            if (_closing || _request == null || _uiaBusy || _currentHoverRoot == IntPtr.Zero) return;
            if ((DateTime.UtcNow - _lastPointerMoveUtc).TotalMilliseconds < 50) return;

            Point point = _lastPointerPoint;
            int screenX = (int)(_request.ScreenBounds.X + Math.Round(point.X));
            int screenY = (int)(_request.ScreenBounds.Y + Math.Round(point.Y));

            // A resting pointer must not keep asking the helper about a point it already answered for.
            if (_uiaAnsweredRoot == _currentHoverRoot &&
                Math.Abs(screenX - _uiaAnsweredPoint.X) < 4 &&
                Math.Abs(screenY - _uiaAnsweredPoint.Y) < 4 &&
                DateTime.UtcNow - _uiaAnsweredTime < TimeSpan.FromMilliseconds(500))
            {
                return;
            }

            QueueUiaQuery(_currentHoverRoot, screenX, screenY);
        };

        _uiaDwellTimer.Start();
    }

    /// <summary>Runs the helper query off the UI thread and applies the newest answer.</summary>
    private void QueueUiaQuery(IntPtr root, int screenX, int screenY)
    {
        if (_uiaBusy || root == IntPtr.Zero) return;

        int interval = 60;

        if (_uiaQueryTime != default &&
            Math.Abs(screenX - _uiaQueryPoint.X) < 4 && Math.Abs(screenY - _uiaQueryPoint.Y) < 4 &&
            DateTime.UtcNow - _uiaQueryTime < TimeSpan.FromMilliseconds(interval))
        {
            return;
        }

        Point lastPoint = _lastPointerPoint;
        _uiaBusy = true;
        _uiaQueryPoint = new System.Drawing.Point(screenX, screenY);
        _uiaQueryTime = DateTime.UtcNow;

        _ = Task.Run(() =>
        {
            bool found = UiaBridgeClient.TryQuery(screenX, screenY, Environment.ProcessId, root,
                out System.Drawing.Rectangle rectangle, out string label);

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _uiaBusy = false;
                if (_closing) return;

                _uiaRoot = found ? root : IntPtr.Zero;
                _uiaRectangle = found ? rectangle : System.Drawing.Rectangle.Empty;
                _uiaLabel = found ? label : string.Empty;

                // Remember what the helper answered for this point, hit or miss, so the dwell timer stops
                // re-querying an unchanged pointer position.
                _uiaAnsweredRoot = root;
                _uiaAnsweredPoint = new System.Drawing.Point(screenX, screenY);
                _uiaAnsweredTime = DateTime.UtcNow;

                if (found) UpdateHover(_lastPointerPoint);
            });
        });
    }

    /// <summary>Clips a screen rectangle into the workspace image coordinate space.</summary>
    private Rect ToImageRectangle(System.Drawing.Rectangle rectangle)
    {
        double left = Math.Max(0, rectangle.X - _request!.ScreenBounds.X);
        double top = Math.Max(0, rectangle.Y - _request!.ScreenBounds.Y);
        double right = Math.Min(_imageWidth, rectangle.Right - _request!.ScreenBounds.X);
        double bottom = Math.Min(_imageHeight, rectangle.Bottom - _request!.ScreenBounds.Y);

        return right > left && bottom > top
            ? new Rect(left, top, right - left, bottom - top)
            : default;
    }

    /// <summary>True when the rectangle covers the whole capture area, within a couple of pixels of rounding.</summary>
    private bool IsScreenSized(DrawingRectangle rectangle)
    {
        if (_request == null) return false;

        DrawingRectangle screen = _request.ScreenBounds;
        return rectangle.Width >= screen.Width - 2 && rectangle.Height >= screen.Height - 2;
    }

    /// <summary>Drops our own capture window (and stale entries from it) so a full screen rect cannot win.</summary>
    private static IReadOnlyList<SimpleWindowInfo> ExcludeOwnWindows(IEnumerable<SimpleWindowInfo> items, IntPtr ignoredHandle)
    {
        uint ownPid = (uint)Environment.ProcessId;
        List<SimpleWindowInfo> filtered = [];

        foreach (SimpleWindowInfo item in items)
        {
            if (item.Handle == ignoredHandle) continue;

            // Cached process lookups: a per handle Process.GetProcessById froze the UI thread for seconds.
            uint pid = WindowProcessCache.GetProcessId(item.Handle);
            if (pid == ownPid) continue;
            if (IsIgnoredOverlayWindow(item.Handle)) continue;
            filtered.Add(item);
        }

        return filtered;
    }

    /// <summary>
    /// Known full screen overlays that must never be captured. The security agent's watermark window is a
    /// topmost screen sized window covering every monitor, so it wins any z-order based hit test.
    /// </summary>
    private static bool IsIgnoredOverlayWindow(IntPtr handle)
    {
        try
        {
            string className = WindowProcessCache.GetClassName(handle);
            string process = WindowProcessCache.GetProcessName(handle);

            return className.Equals("WATERMARK_OVERLAY", StringComparison.OrdinalIgnoreCase) ||
                process.Equals("UserModePro", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void LogHover(string label, System.Drawing.Rectangle rectangle)
    {
        string line = $"rect={rectangle} label='{label}'";
        if (line == _lastHoverLog) return;
        _lastHoverLog = line;
        DebugHelper.WriteLine("[HOVER] " + line);
    }

    private static string DescribeWindow(SimpleWindowInfo candidate)
    {
        try
        {
            string process = WindowProcessCache.GetProcessName(candidate.Handle);
            string className = WindowProcessCache.GetClassName(candidate.Handle);
            string size = $"{candidate.Rectangle.Width}x{candidate.Rectangle.Height}";
            return string.IsNullOrWhiteSpace(process) ? $"{size}  {className}" : $"{size}  {process} - {className}";
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool ContainsPoint(DrawingRectangle rectangle, double x, double y)
    {
        return rectangle.Width > 0 && rectangle.Height > 0 &&
            x >= rectangle.X && y >= rectangle.Y &&
            x < (double)rectangle.X + rectangle.Width &&
            y < (double)rectangle.Y + rectangle.Height;
    }

    /// <summary>Sets the bounds of the rectangle or ellipse selection.</summary>
    private void SetSelection(Rect rectangle, SimpleWindowInfo? candidate)
    {
        SetSelection(_regionOverlay.Selection with { Bounds = rectangle }, candidate);
    }

    private void SetSelection(CaptureRegion region, SimpleWindowInfo? candidate)
    {
        _regionOverlay.Selection = region with
        {
            Bounds = RegionSelectionOverlay.Intersect(
                region.Bounds,
                new Rect(0, 0, GetImageSize().Width, GetImageSize().Height))
        };
        _selectedCandidate = candidate;
        if (_regionResizeNodeCanvas.IsVisible)
        {
            UpdateRegionResizeNodePositions();
        }
        UpdateSelectionInfo();
        PositionToolbarAroundSelection();
        RaiseSelectionChanged();
    }

    /// <summary>Keeps the toolbar next to the selection, below it when possible and above it otherwise.</summary>
    private void PositionToolbarAroundSelection()
    {
        if (_request == null) return;

        Rect selection = _regionOverlay.SelectionRectangle;

        if (!RegionSelectionOverlay.IsValid(selection)) return;

        double scale = GetToolbarScale();
        double toolbarHeight = _captureToolbar.Bounds.Height > 0 ? _captureToolbar.Bounds.Height : 44;
        double clientHeight = ClientSize.Height > 0 ? ClientSize.Height : Height;

        double centerX = (selection.Left + (selection.Width / 2)) / scale;
        double below = (selection.Bottom / scale) + 10;
        double above = (selection.Top / scale) - toolbarHeight - 10;

        double top = below + toolbarHeight <= clientHeight
            ? below
            : Math.Max(6, above);

        SetCaptureToolbarAnchor(centerX, top);
    }

    private void SetInteraction(RegionInteraction interaction)
    {
        _interaction = interaction;
        _regionOverlay.IsSelectionPending = interaction == RegionInteraction.PendingHover;
        _regionOverlay.ShowHoverWithSelection = interaction == RegionInteraction.None && IsMultiRegionMode;
        RaiseSelectionChanged();
    }

    private void ClearSelection()
    {
        SetInteraction(RegionInteraction.None);
        ResetCreationModifiers();
        _selectedCandidate = null;
        _freehandPoints = null;
        _regionOverlay.Selection = default;
        SetRegionResizeNodesVisible(false);
        _selectionInfoPanel.IsVisible = false;
        UpdateHover(_lastPointerPoint);
        RaiseSelectionChanged();
    }

    /// <summary>
    /// Raised on every selection and interaction change, so a host bar can follow the region without polling.
    /// </summary>
    public event Action? SelectionChanged;

    /// <summary>
    /// Raised when the user double clicks inside the selection while a host owns completion, so the host can
    /// commit it. The screen recorder uses this to start recording.
    /// </summary>
    public event Action? CommitRequested;

    private void RaiseSelectionChanged()
    {
        if (_closing)
        {
            return;
        }

        UpdateCaptureToolbarVisibility();
        SelectionChanged?.Invoke();
    }

    /// <summary>
    /// The toolbar stays hidden while nothing is selected or being drawn, and appears as soon as the user picks a
    /// region or starts drawing one. Ctrl+H still hides it for the rest of the capture.
    /// </summary>
    private void UpdateCaptureToolbarVisibility()
    {
        if (_captureToolbar == null)
        {
            return;
        }

        bool visible = !_toolbarHiddenByUser && IsSelecting;

        if (visible)
        {
            _captureToolbar.Classes.Remove("hidden");
        }
        else
        {
            _captureToolbar.Classes.Set("hidden", true);
        }
    }

    /// <summary>
    /// True while the user has a region or is drawing, moving or resizing one. A host bar uses this to stay
    /// hidden until the selection actually starts.
    /// </summary>
    public bool IsSelecting =>
        !_closing &&
        (HasAnyRegion() ||
            _interaction is RegionInteraction.Creating or RegionInteraction.Moving or RegionInteraction.Resizing
                or RegionInteraction.PendingHover);

    private void MoveSelection(double dx, double dy, CaptureRegion source)
    {
        Size bounds = GetImageSize();
        Rect rectangle = source.Bounds;
        double x = Math.Clamp(rectangle.X + dx, 0, Math.Max(0, bounds.Width - rectangle.Width));
        double y = Math.Clamp(rectangle.Y + dy, 0, Math.Max(0, bounds.Height - rectangle.Height));
        SetSelection(source.Offset(x - rectangle.X, y - rectangle.Y), null);
    }

    private void AddFreehandPoint(Point point)
    {
        if (_freehandPoints == null || (_freehandPoints.Count > 0 && _freehandPoints[^1] == point))
        {
            return;
        }

        _freehandPoints.Add(point);
        SetSelection(new CaptureRegion(RegionShape.Freehand, CaptureRegion.GetBounds(_freehandPoints), _freehandPoints), null);
    }

    private void UpdateSelectionDuringCreation(Point point, KeyModifiers modifiers)
    {
        if (_freehandPoints != null)
        {
            return;
        }

        bool controlHeld = modifiers.HasFlag(KeyModifiers.Control);
        if (!controlHeld)
        {
            _isMovingSelectionDuringCreation = false;
        }
        else if (RegionSelectionOverlay.IsValid(_regionOverlay.SelectionRectangle) &&
            (_isMovingSelectionDuringCreation || !_wasControlHeldDuringCreation))
        {
            MoveSelectionDuringCreation(point);
            _isMovingSelectionDuringCreation = true;
            _lastCreationPoint = point;
            _wasControlHeldDuringCreation = true;
            return;
        }

        bool constrainToSquare = modifiers.HasFlag(KeyModifiers.Shift);
        SetSelection(CreateSelectionRectangle(_pressPoint, point, GetImageSize(), constrainToSquare), null);
        _lastCreationPoint = point;
        _wasControlHeldDuringCreation = controlHeld;
    }

    private void MoveSelectionDuringCreation(Point point)
    {
        Rect before = _regionOverlay.SelectionRectangle;
        MoveSelection(point.X - _lastCreationPoint.X, point.Y - _lastCreationPoint.Y, _regionOverlay.Selection);
        Rect after = _regionOverlay.SelectionRectangle;
        _pressPoint = ClampPoint(new Point(
            _pressPoint.X + after.X - before.X,
            _pressPoint.Y + after.Y - before.Y));
    }

    private static Rect CreateSelectionRectangle(Point first, Point second, Size bounds, bool constrainToSquare)
    {
        if (!constrainToSquare)
        {
            return RegionSelectionOverlay.CreatePixelRectangle(first, second, bounds);
        }

        double deltaX = second.X - first.X;
        double deltaY = second.Y - first.Y;
        double side = Math.Max(Math.Abs(deltaX), Math.Abs(deltaY));
        double availableWidth = deltaX < 0 ? first.X : bounds.Width - 1 - first.X;
        double availableHeight = deltaY < 0 ? first.Y : bounds.Height - 1 - first.Y;
        side = Math.Max(0, Math.Min(side, Math.Min(availableWidth, availableHeight)));

        Point constrained = new(
            first.X + (deltaX < 0 ? -side : side),
            first.Y + (deltaY < 0 ? -side : side));
        return RegionSelectionOverlay.CreatePixelRectangle(first, constrained, bounds);
    }

    private void ResetCreationModifiers()
    {
        _isMovingSelectionDuringCreation = false;
        _wasControlHeldDuringCreation = false;
    }

    private void ResizeSelection(Point point)
    {
        if (!_resizeNode.HasValue)
        {
            return;
        }

        Vector delta = point - _pressPoint;
        Rect resized = SelectionResizeNode.Resize(_regionOverlay.SelectionRectangle, _resizeNode.Value, delta);
        SetSelection(resized, null);
        _pressPoint = point;
    }

    private void UpdateHud(Point imagePoint)
    {
        if (_request == null)
        {
            return;
        }

        _regionOverlay.CursorPosition = imagePoint;
        UpdateCursorScaling(imagePoint);

        bool showMagnifier = IsMagnifierShown;
        bool showInfo = _request.RegionCaptureOptions.ShowInfo || !string.IsNullOrEmpty(_hoverLabel);

        if (showMagnifier || showInfo)
        {
            if (showMagnifier)
            {
                UpdateMagnifier(imagePoint);
            }

            _magnifierView.IsVisible = showMagnifier;
            _pointerInfoPanel.IsVisible = showInfo;
            _magnifierPanel.IsVisible = true;
            _pointerInfoText.Text = GetPointerInfoText(imagePoint);

            double scale = Math.Max(1, RenderScaling);
            Point pointer = new Point(imagePoint.X / scale, imagePoint.Y / scale);
            double monitorScale = GetMonitorScaleFactor(imagePoint);
            _magnifierScale.ScaleX = monitorScale;
            _magnifierScale.ScaleY = monitorScale;
            PositionPanelNearPointer(_magnifierPanel, pointer, 18, GetMonitorBounds(imagePoint), monitorScale);
            _magnifierPanel.InvalidateVisual();
        }
        else
        {
            _magnifierPanel.IsVisible = false;
        }

        UpdateSelectionInfo();
    }

    private string GetPointerInfoText(Point imagePoint)
    {
        if (_request == null)
        {
            return string.Empty;
        }

        int imageX = Math.Clamp((int)Math.Round(imagePoint.X), 0, _imageWidth - 1);
        int imageY = Math.Clamp((int)Math.Round(imagePoint.Y), 0, _imageHeight - 1);
        DrawingPoint screenPosition = new(
            _request.ScreenBounds.X + imageX,
            _request.ScreenBounds.Y + imageY);

        RegionCaptureOptions options = _request.RegionCaptureOptions;
        string text;

        if (options.UseCustomInfoText)
        {
            SKColor pixel = _editorWorkspace.GetWorkspacePixel(imageX, imageY);
            DrawingColor color = DrawingColor.FromArgb(pixel.Alpha, pixel.Red, pixel.Green, pixel.Blue);

            text = !string.IsNullOrEmpty(options.CustomInfoText)
                ? CodeMenuEntryPixelInfo.Parse(options.CustomInfoText, color, screenPosition)
                : $"RGB: {color.R}, {color.G}, {color.B}{Environment.NewLine}" +
                  $"Hex: {ColorHelpers.ColorToHex(color)}{Environment.NewLine}" +
                  $"X: {screenPosition.X} Y: {screenPosition.Y}";
        }
        else
        {
            text = $"X: {screenPosition.X} Y: {screenPosition.Y}";
        }

        // Hovered window/control under the cursor: size, process and class, or the UIA element name.
        if (!string.IsNullOrEmpty(_hoverLabel))
        {
            text += $"{Environment.NewLine}{_hoverLabel}";
        }

        return text;
    }

    private unsafe void UpdateMagnifier(Point imagePoint)
    {
        if (_request == null)
        {
            return;
        }

        EnsureMagnifierBitmap();
        if (_magnifierBitmap == null)
        {
            return;
        }

        int count = _magnifierBitmap.PixelSize.Width;
        int radius = count / 2;
        int centerX = (int)Math.Round(imagePoint.X);
        int centerY = (int)Math.Round(imagePoint.Y);

        using ILockedFramebuffer framebuffer = _magnifierBitmap.Lock();
        byte* destination = (byte*)framebuffer.Address;

        for (int y = 0; y < count; y++)
        {
            byte* row = destination + y * framebuffer.RowBytes;
            int sourceY = Math.Clamp(centerY + y - radius, 0, _imageHeight - 1);

            for (int x = 0; x < count; x++)
            {
                int sourceX = Math.Clamp(centerX + x - radius, 0, _imageWidth - 1);
                SKColor color = _editorWorkspace.GetWorkspacePixel(sourceX, sourceY);
                int offset = x * 4;
                row[offset] = color.Blue;
                row[offset + 1] = color.Green;
                row[offset + 2] = color.Red;
                row[offset + 3] = color.Alpha;
            }
        }
    }

    private void EnsureMagnifierBitmap()
    {
        if (_request == null)
        {
            return;
        }

        int count = NormalizeMagnifierPixelCount(_request.RegionCaptureOptions.MagnifierPixelCount);

        if (_magnifierBitmap?.PixelSize == new PixelSize(count, count))
        {
            return;
        }

        RecreateMagnifierBitmap(count);
    }

    private void RecreateMagnifierBitmap(int? requestedCount = null)
    {
        if (_request == null)
        {
            return;
        }

        int count = NormalizeMagnifierPixelCount(requestedCount ?? _request.RegionCaptureOptions.MagnifierPixelCount);
        _request.RegionCaptureOptions.MagnifierPixelCount = count;

        if (_magnifierBitmap?.PixelSize == new PixelSize(count, count))
        {
            _magnifierPixelGrid.PixelCount = count;
            return;
        }

        _magnifierBitmap?.Dispose();
        _magnifierBitmap = new WriteableBitmap(
            new PixelSize(count, count),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        _magnifierImage.Source = _magnifierBitmap;
        _magnifierPixelGrid.PixelCount = count;
    }

    private int NormalizeMagnifierPixelCount(int requestedCount)
    {
        double scale = double.IsFinite(RenderScaling) && RenderScaling > 0 ? RenderScaling : 1;
        int magnifierSize = Math.Clamp(_request?.RegionCaptureOptions.MagnifierSize ?? RegionCaptureOptions.MagnifierSizeMinimum,
            RegionCaptureOptions.MagnifierSizeMinimum,
            RegionCaptureOptions.MagnifierSizeMaximum);
        int sizeLimitedMaximum = (int)Math.Floor(
            magnifierSize * scale / RegionCaptureOptions.MagnifierPixelSizeMinimum);
        int maximum = Math.Clamp(
            sizeLimitedMaximum,
            RegionCaptureOptions.MagnifierPixelCountMinimum,
            RegionCaptureOptions.MagnifierPixelCountMaximum);

        if ((maximum & 1) == 0)
        {
            maximum--;
        }

        int count = Math.Clamp(requestedCount, RegionCaptureOptions.MagnifierPixelCountMinimum, maximum);
        if ((count & 1) == 0)
        {
            count = count < maximum ? count + 1 : count - 1;
        }

        return count;
    }

    private void UpdateSelectionInfo()
    {
        if (_request?.RegionCaptureOptions.ShowInfo != true)
        {
            _selectionInfoPanel.IsVisible = false;
            return;
        }

        // Show the size of the selection, or of the hovered window when nothing is selected yet.
        Rect selection = _regionOverlay.ActiveRectangle;
        if (!RegionSelectionOverlay.IsValid(selection))
        {
            _selectionInfoPanel.IsVisible = false;
            return;
        }

        int width = Math.Max(1, (int)Math.Round(selection.Width));
        int height = Math.Max(1, (int)Math.Round(selection.Height));
        // Same format as ShareX 21. X and Y are screen coordinates, matching the cursor info label.
        int screenX = _request.ScreenBounds.X + (int)Math.Round(selection.X);
        int screenY = _request.ScreenBounds.Y + (int)Math.Round(selection.Y);
        _selectionInfoText.Text = $"X: {screenX} Y: {screenY} W: {width} H: {height}";
        _selectionInfoPanel.IsVisible = true;

        double scale = Math.Max(1, RenderScaling);
        double baseWidth = _selectionInfoPanel.Bounds.Width > 0 ? _selectionInfoPanel.Bounds.Width : 100;
        double baseHeight = _selectionInfoPanel.Bounds.Height > 0 ? _selectionInfoPanel.Bounds.Height : 36;
        double left = selection.Left / scale;

        // Prefer below the selection, on the monitor containing its bottom-left corner.
        Point anchor = new Point(selection.Left, Math.Max(selection.Top, selection.Bottom - 1));
        Rect area = GetMonitorBounds(anchor);
        double panelScale = GetMonitorScaleFactor(anchor);
        double panelWidth = baseWidth * panelScale;
        double panelHeight = baseHeight * panelScale;
        double y = selection.Bottom / scale + 8 * panelScale;
        if (y + panelHeight > area.Bottom)
        {
            // Otherwise place it above the selection, on the monitor containing its top-left corner.
            anchor = new Point(selection.Left, selection.Top);
            area = GetMonitorBounds(anchor);
            panelScale = GetMonitorScaleFactor(anchor);
            panelWidth = baseWidth * panelScale;
            panelHeight = baseHeight * panelScale;
            y = selection.Top / scale - panelHeight;
        }

        double x = Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - panelWidth));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - panelHeight));

        _selectionInfoScale.ScaleX = panelScale;
        _selectionInfoScale.ScaleY = panelScale;
        AvaloniaCanvas.SetLeft(_selectionInfoPanel, x);
        AvaloniaCanvas.SetTop(_selectionInfoPanel, y);
    }

    /// <summary>
    /// Returns the bounds, in window coordinates (DIPs), of the monitor containing the given image point.
    /// Falls back to the whole window when the point is not on any monitor.
    /// </summary>
    private Rect GetMonitorBounds(Point imagePoint)
    {
        Rect windowBounds = new Rect(Bounds.Size);
        if (_request == null)
        {
            return windowBounds;
        }

        PixelPoint desktopPoint = new PixelPoint(
            _request.ScreenBounds.X + (int)Math.Floor(imagePoint.X),
            _request.ScreenBounds.Y + (int)Math.Floor(imagePoint.Y));
        Screen? screen = Screens.ScreenFromPoint(desktopPoint);
        if (screen == null)
        {
            return windowBounds;
        }

        double scale = Math.Max(1, RenderScaling);
        Rect monitorBounds = new Rect(
            (screen.Bounds.X - _request.ScreenBounds.X) / scale,
            (screen.Bounds.Y - _request.ScreenBounds.Y) / scale,
            screen.Bounds.Width / scale,
            screen.Bounds.Height / scale).Intersect(windowBounds);
        return monitorBounds.Width > 0 && monitorBounds.Height > 0 ? monitorBounds : windowBounds;
    }

    /// <param name="panelScale">Scale applied to the panel by its render transform, see GetMonitorScaleFactor.</param>
    private void PositionPanelNearPointer(Control panel, Point pointer, double offset, Rect area, double panelScale = 1)
    {
        bool isMagnifierPanel = ReferenceEquals(panel, _magnifierPanel);
        double fallbackWidth = isMagnifierPanel ? _magnifierView.Width : 170;
        double fallbackHeight = isMagnifierPanel ? _magnifierView.Height + 53 : 205;
        double width = (panel.Bounds.Width > 0 ? panel.Bounds.Width : fallbackWidth) * panelScale;
        double height = (panel.Bounds.Height > 0 ? panel.Bounds.Height : fallbackHeight) * panelScale;
        offset *= panelScale;
        double x = pointer.X + offset;
        double y = pointer.Y + offset;

        if (x + width > area.Right)
        {
            x = pointer.X - width - offset;
        }

        if (y + height > area.Bottom)
        {
            y = pointer.Y - height - offset;
        }

        double targetX = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width));
        double targetY = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height));

        if (isMagnifierPanel)
        {
            double scale = Math.Max(1, RenderScaling);
            targetX = Math.Round(targetX * scale) / scale;
            targetY = Math.Round(targetY * scale) / scale;
            _magnifierTransform.X = targetX;
            _magnifierTransform.Y = targetY;
            _magnifierPixelGrid.InvalidateVisual();
        }
        else
        {
            AvaloniaCanvas.SetLeft(panel, targetX);
            AvaloniaCanvas.SetTop(panel, targetY);
        }
    }

    private void RunCaptureAction(RegionCaptureAction action)
    {
        if (_request == null)
        {
            return;
        }

        switch (action)
        {
            case RegionCaptureAction.None:
                break;
            case RegionCaptureAction.CancelCapture:
                CancelCapture();
                break;
            case RegionCaptureAction.RemoveShapeCancelCapture:
                if (!TryRemoveRegionAt(_lastPointerPoint))
                {
                    CancelCapture();
                }
                break;
            case RegionCaptureAction.RemoveShape:
                TryRemoveRegionAt(_lastPointerPoint);
                break;
            case RegionCaptureAction.SwapToolType:
                if (_regionToolActive)
                {
                    ActivateAnnotationTool();
                }
                else
                {
                    ActivateRegionTool();
                }
                break;
            case RegionCaptureAction.CaptureFullscreen:
                Complete(new Rect(0, 0, _imageWidth, _imageHeight), includeWindowInfo: false);
                break;
            case RegionCaptureAction.CaptureActiveMonitor:
                CompleteActiveMonitor();
                break;
            case RegionCaptureAction.CaptureLastRegion:
                CompleteLastRegion();
                break;
        }
    }

    private void CompleteLastRegion()
    {
        if (_request == null || RegionCaptureIntegration.LastRegionRectangle.IsEmpty)
        {
            return;
        }

        IReadOnlyList<DrawingRectangle> lastRegions = RegionCaptureIntegration.LastRegionRectangles.Count > 0
            ? RegionCaptureIntegration.LastRegionRectangles
            : [RegionCaptureIntegration.LastRegionRectangle];
        List<Rect> regions = [];

        foreach (DrawingRectangle lastRegion in lastRegions)
        {
            DrawingRectangle screenRectangle = DrawingRectangle.Intersect(lastRegion, _request.ScreenBounds);
            if (!screenRectangle.IsEmpty)
            {
                regions.Add(new Rect(
                    screenRectangle.X - _request.ScreenBounds.X,
                    screenRectangle.Y - _request.ScreenBounds.Y,
                    screenRectangle.Width,
                    screenRectangle.Height));
            }
        }

        Complete(regions, includeWindowInfo: false);
    }

    private void CompleteActiveMonitor()
    {
        if (_request == null)
        {
            return;
        }

        PixelPoint desktopPoint = new PixelPoint(
            _request.ScreenBounds.X + (int)Math.Round(_lastPointerPoint.X),
            _request.ScreenBounds.Y + (int)Math.Round(_lastPointerPoint.Y));
        Screen? screen = Screens.ScreenFromPoint(desktopPoint);
        if (screen == null)
        {
            return;
        }

        Rect relative = new Rect(
            screen.Bounds.X - _request.ScreenBounds.X,
            screen.Bounds.Y - _request.ScreenBounds.Y,
            screen.Bounds.Width,
            screen.Bounds.Height);
        Complete(RegionSelectionOverlay.Intersect(relative,
            new Rect(0, 0, _imageWidth, _imageHeight)),
            includeWindowInfo: false);
    }

    private void CompleteSelection()
    {
        Complete(GetSelectedRegions());
    }

    /// <summary>
    /// The current selection in desktop pixels, or false when nothing is selected. Used by a host that owns
    /// completion, such as the screen recorder setup bar.
    /// </summary>
    public bool TryGetSelectionScreenRectangle(out DrawingRectangle rectangle)
    {
        rectangle = DrawingRectangle.Empty;

        if (_closing || _request == null)
        {
            return false;
        }

        Rect selection = _regionOverlay.SelectionRectangle;

        if (!RegionSelectionOverlay.IsValid(selection))
        {
            return false;
        }

        rectangle = ToScreenRectangle(new DrawingRectangle(
            (int)Math.Floor(selection.X), (int)Math.Floor(selection.Y),
            (int)Math.Ceiling(selection.Width), (int)Math.Ceiling(selection.Height)));

        return rectangle.Width > 0 && rectangle.Height > 0;
    }

    /// <summary>Commits the current selection on behalf of a host that owns completion.</summary>
    public void CompleteSelectionFromHost()
    {
        if (_closing || _request == null)
        {
            return;
        }

        _hostCommitRequested = true;
        CompleteSelection();
    }

    /// <summary>Cancels the capture on behalf of a host that owns completion.</summary>
    public void CancelFromHost() => CancelCapture();

    private void Complete(Rect selection, bool includeWindowInfo = true)
    {
        Complete([CaptureRegion.FromRectangle(selection)], includeWindowInfo);
    }

    private void Complete(IReadOnlyList<Rect> selections, bool includeWindowInfo)
    {
        Complete(selections.Select(CaptureRegion.FromRectangle).ToList(), includeWindowInfo);
    }

    /// <summary>
    /// Captures the bounds of <paramref name="selections"/>. With more than one region, or an ellipse or freehand
    /// region, pixels outside every region are transparent, matching the classic region capture.
    /// </summary>
    private void Complete(IReadOnlyList<CaptureRegion> selections, bool includeWindowInfo = true)
    {
        if (_closing || _request == null)
        {
            return;
        }

        // A host controlled overlay stays open until that host commits it, so double click, Enter and the
        // capture actions cannot finish the capture on their own.
        if (_hostControlled && !_hostCommitRequested)
        {
            return;
        }

        List<DrawingRectangle> regions = [];
        List<CaptureRegion> shapes = [];

        foreach (CaptureRegion region in selections)
        {
            Rect selection = region.Bounds;
            if (!RegionSelectionOverlay.IsValid(selection))
            {
                continue;
            }

            int left = Math.Clamp((int)Math.Floor(selection.Left), 0, _imageWidth - 1);
            int top = Math.Clamp((int)Math.Floor(selection.Top), 0, _imageHeight - 1);
            int right = Math.Clamp((int)Math.Ceiling(selection.Right), left + 1, _imageWidth);
            int bottom = Math.Clamp((int)Math.Ceiling(selection.Bottom), top + 1, _imageHeight);
            regions.Add(new DrawingRectangle(left, top, right - left, bottom - top));
            shapes.Add(region);
        }

        if (regions.Count == 0)
        {
            return;
        }

        DrawingRectangle bounds = regions.Aggregate(DrawingRectangle.Union);
        SKBitmap? output = _editorWorkspace.GetSnapshot(new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        if (output == null)
        {
            CancelCapture();
            return;
        }

        if (shapes.Any(shape => !shape.IsRectangle))
        {
            List<SKPath> paths = shapes.Select(shape => shape.CreatePath(-bounds.X, -bounds.Y)).ToList();
            try
            {
                SKBitmap masked = RegionCaptureTasks.ApplyRegionMask(output, paths);
                output.Dispose();
                output = masked;
            }
            finally
            {
                paths.ForEach(path => path.Dispose());
            }
        }
        else if (regions.Count > 1)
        {
            List<DrawingRectangle> localRegions = regions
                .Select(region => new DrawingRectangle(region.X - bounds.X, region.Y - bounds.Y, region.Width, region.Height))
                .ToList();
            SKBitmap masked = RegionCaptureTasks.ApplyRegionMask(output, localRegions);
            output.Dispose();
            output = masked;
        }

        DrawingRectangle screenRectangle = ToScreenRectangle(bounds);
        WindowInfo? windowInfo = includeWindowInfo ? FindTopLevelWindowInfo(screenRectangle) : null;

        _pendingResult = new AvaloniaRegionCaptureResult(
            output,
            screenRectangle,
            windowInfo,
            _viewModel?.IsDirty == true);
        RegionCaptureIntegration.SetLastRegion(screenRectangle, regions.Select(ToScreenRectangle).ToArray());
        _closing = true;
        Close();
    }

    private DrawingRectangle ToScreenRectangle(DrawingRectangle imageRectangle)
    {
        return new DrawingRectangle(
            _request!.ScreenBounds.X + imageRectangle.X,
            _request.ScreenBounds.Y + imageRectangle.Y,
            imageRectangle.Width,
            imageRectangle.Height);
    }

    private WindowInfo? FindTopLevelWindowInfo(DrawingRectangle selectedRectangle)
    {
        if (_selectedCandidate is { IsWindow: true })
        {
            return _selectedCandidate.WindowInfo;
        }

        // Prefer the window under the cursor (the clicked window), because the selection center can be covered by another window.
        DrawingPoint point = new DrawingPoint(
            _request!.ScreenBounds.X + (int)_lastPointerPoint.X,
            _request.ScreenBounds.Y + (int)_lastPointerPoint.Y);

        if (!selectedRectangle.Contains(point))
        {
            point = new DrawingPoint(
                selectedRectangle.Left + selectedRectangle.Width / 2,
                selectedRectangle.Top + selectedRectangle.Height / 2);
        }

        return _windows.FirstOrDefault(window => window.IsWindow && window.Rectangle.Contains(point))?.WindowInfo;
    }

    private void CancelCapture()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        _pendingResult = null;
        Close();
    }

    private bool HasValidSelection()
    {
        if (_request == null)
        {
            return false;
        }

        CaptureRegion selection = _regionOverlay.Selection;
        return selection.Bounds.Width >= RegionCaptureOptions.MinimumSize &&
            selection.Bounds.Height >= RegionCaptureOptions.MinimumSize &&
            (selection.Shape != RegionShape.Freehand || selection.Points is { Count: >= 3 });
    }

    // A freehand region can be moved but has no resize nodes.
private const double SelectionBorderTolerance = 10;

    /// <summary>
    /// Lets the user grab the selection border anywhere within a few pixels, like Snipaste does, instead of
    /// having to hit the small handle dots exactly. Corners win over edges.
    /// </summary>
    private SelectionResizeNodeKind? HitTestSelectionBorder(Point point)
    {
        if (!CanResizeSelection()) return null;

        Rect selection = _regionOverlay.SelectionRectangle;

        if (!RegionSelectionOverlay.IsValid(selection)) return null;

        bool withinX = point.X >= selection.Left - SelectionBorderTolerance &&
                       point.X <= selection.Right + SelectionBorderTolerance;
        bool withinY = point.Y >= selection.Top - SelectionBorderTolerance &&
                       point.Y <= selection.Bottom + SelectionBorderTolerance;

        if (!withinX || !withinY) return null;

        bool nearLeft = Math.Abs(point.X - selection.Left) <= SelectionBorderTolerance;
        bool nearRight = Math.Abs(point.X - selection.Right) <= SelectionBorderTolerance;
        bool nearTop = Math.Abs(point.Y - selection.Top) <= SelectionBorderTolerance;
        bool nearBottom = Math.Abs(point.Y - selection.Bottom) <= SelectionBorderTolerance;

        if (nearLeft && nearTop) return SelectionResizeNodeKind.TopLeft;
        if (nearRight && nearTop) return SelectionResizeNodeKind.TopRight;
        if (nearLeft && nearBottom) return SelectionResizeNodeKind.BottomLeft;
        if (nearRight && nearBottom) return SelectionResizeNodeKind.BottomRight;

        if (nearTop) return SelectionResizeNodeKind.TopCenter;
        if (nearBottom) return SelectionResizeNodeKind.BottomCenter;
        if (nearLeft) return SelectionResizeNodeKind.LeftCenter;
        if (nearRight) return SelectionResizeNodeKind.RightCenter;

        return null;
    }

    private bool CanResizeSelection() => HasValidSelection() && _regionOverlay.Selection.Shape != RegionShape.Freehand;

    private bool IsMultiRegionMode => _request is { AllowMultipleRegions: true, RegionCaptureOptions.MultiRegionMode: true };

    private bool IsQuickCapture => _request?.RegionCaptureOptions.QuickCapture == true && !IsMultiRegionMode;

    private bool HasAnyRegion() => HasValidSelection() || _regions.Count > 0;

    private List<CaptureRegion> GetSelectedRegions()
    {
        List<CaptureRegion> regions = [.. _regions];
        if (HasValidSelection())
        {
            regions.Add(_regionOverlay.Selection);
        }

        return regions;
    }

    /// <summary>Returns the index of the topmost added region containing the point, or -1.</summary>
    private int FindRegionAt(Point point)
    {
        for (int i = _regions.Count - 1; i >= 0; i--)
        {
            if (_regions[i].Contains(point))
            {
                return i;
            }
        }

        return -1;
    }

    private bool IsPointInAnyRegion(Point point)
    {
        return (HasValidSelection() && _regionOverlay.Selection.Contains(point)) || FindRegionAt(point) >= 0;
    }

    /// <summary>In multi region mode, keeps the current selection as an added region before another one starts.</summary>
    private void AddSelectionToRegions()
    {
        if (IsMultiRegionMode && HasValidSelection())
        {
            _regions.Add(_regionOverlay.Selection);
            _regionOverlay.Regions = [.. _regions];
        }
    }

    private void RemoveRegion(int index)
    {
        if (index < 0 || index >= _regions.Count)
        {
            return;
        }

        _regions.RemoveAt(index);
        _regionOverlay.Regions = [.. _regions];
        UpdateHover(_lastPointerPoint);
    }

    private bool TryRemoveRegionAt(Point point)
    {
        if (HasValidSelection() && _regionOverlay.Selection.Contains(point))
        {
            ClearSelection();
            return true;
        }

        int index = FindRegionAt(point);
        if (index >= 0)
        {
            RemoveRegion(index);
            return true;
        }

        return false;
    }

    private Point ClampPoint(Point point)
    {
        Size size = GetImageSize();
        return new Point(
            Math.Clamp(point.X, 0, size.Width),
            Math.Clamp(point.Y, 0, size.Height));
    }

    private Size GetImageSize()
    {
        return _request == null
            ? default
            : new Size(_imageWidth, _imageHeight);
    }

    private void ConfigureInitialPixelBounds()
    {
        if (_request == null)
        {
            return;
        }

        // Set Position exactly once, while the HWND still has its small initial size, so
        // Win32 selects the DPI of the monitor at the virtual desktop origin. Reassigning
        // Position after the window spans multiple monitors can make MonitorFromWindow
        // select a different monitor and silently change Avalonia's internal scale.
        Position = new PixelPoint(_request.ScreenBounds.X, _request.ScreenBounds.Y);
        ApplyPixelSize();
    }

    private void ApplyPixelSize()
    {
        if (_request == null)
        {
            return;
        }

        double scaling = double.IsFinite(RenderScaling) && RenderScaling > 0 ? RenderScaling : 1;
        Width = _request.ScreenBounds.Width / scaling;
        Height = _request.ScreenBounds.Height / scaling;
    }

    private double GetRenderScaling() => double.IsFinite(RenderScaling) && RenderScaling > 0 ? RenderScaling : 1;

    private void UpdatePixelTransforms()
    {
        double scaling = GetRenderScaling();
        _appliedPixelScaling = scaling;
        _regionTransform.LayoutTransform = new ScaleTransform(1 / scaling, 1 / scaling);
        if (_viewModel != null)
        {
            _viewModel.DpiScale = scaling;
            _viewModel.Zoom = 1;
        }
        // UpdateHud switches the cursors to the scaling of the monitor under the pointer.
        _cursorScaling = scaling;
        _regionInputSurface.Cursor = CursorAssetLoader.GetCrosshairCursor(scaling);
        foreach (Border node in _regionResizeNodes.Values)
        {
            node.Cursor = CursorAssetLoader.GetOpenHandCursor(scaling);
        }
    }

    private double GetInitialScaling()
    {
        if (_request == null)
        {
            return 1;
        }

        PixelPoint topLeft = new PixelPoint(_request.ScreenBounds.X, _request.ScreenBounds.Y);
        return Screens.ScreenFromPoint(topLeft)?.Scaling ?? Screens.Primary?.Scaling ?? 1;
    }

    private static byte GetDimAlpha(RegionCaptureOptions options)
    {
        if (options.BackgroundDimStrength <= 0)
        {
            return 0;
        }

        return (byte)Math.Clamp((int)Math.Round(options.BackgroundDimStrength / 100d * 255), 0, 255);
    }

    private static double Distance(Point first, Point second)
    {
        double dx = second.X - first.X;
        double dy = second.Y - first.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private enum RegionInteraction
    {
        None,
        PendingHover,
        Creating,
        Moving,
        Resizing
    }
}
