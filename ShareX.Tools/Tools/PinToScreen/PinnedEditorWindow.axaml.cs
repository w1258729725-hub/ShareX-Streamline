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
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ShareX.ImageEditor.Core.Annotations;
using ShareX.ImageEditor.Integration;
using ShareX.ImageEditor.Presentation.ViewModels;
using ShareX.ImageEditor.Presentation.Views;
using ShareX.Tools.Integration;
using ShareX.Tools.Localization;
using SkiaSharp;

namespace ShareX.Tools;

/// <summary>
/// Shows a fresh capture in place for Snipaste-like annotation. The window is exactly the size of the capture so the
/// image stays where it was taken, and the floating toolbar lives in its own small window next to it.
/// </summary>
public partial class PinnedEditorWindow : Window
{
    private static readonly HashSet<EditorTool> VisibleTools =
    [
        EditorTool.Select,
        EditorTool.Rectangle,
        EditorTool.Ellipse,
        EditorTool.Arrow,
        EditorTool.Freehand,
        EditorTool.Highlight,
        EditorTool.Text,
        EditorTool.Pixelate,
        EditorTool.SmartEraser
    ];

    private readonly SKBitmap _image;
    private readonly System.Drawing.Point _location;
    private readonly PinToScreenOptions _pinOptions;
    private readonly string? _saveFolder;
    private readonly string? _saveFileName;
    private readonly MainViewModel _viewModel;
    private readonly EditorView _editorWorkspace;
    private readonly PinnedEditorToolbarWindow _toolbarWindow;
    private readonly TextBlock _sizeText;
    private bool _closing;
    private bool _placingToolbar;
    private bool _rightClickPending;

    public PinnedEditorWindow() : this(new SKBitmap(1, 1))
    {
    }

    public PinnedEditorWindow(SKBitmap image, ImageEditorOptions? editorOptions = null,
        PinToScreenOptions? pinOptions = null, System.Drawing.Point? location = null, bool topMost = true,
        string? saveFolder = null, string? saveFileName = null)
    {
        AvaloniaXamlLoader.Load(this);

        _image = image;
        _pinOptions = pinOptions ?? new PinToScreenOptions();
        _saveFolder = saveFolder;
        _saveFileName = saveFileName;
        _location = location ?? new System.Drawing.Point(0, 0);
        _editorWorkspace = this.FindControl<EditorView>("EditorWorkspace")!;
        _sizeText = this.FindControl<TextBlock>("SizeText")!;
        _sizeText.Text = $"{image.Width} × {image.Height} px";

        _viewModel = new MainViewModel(editorOptions)
        {
            ShowFileMenu = false,
            ShowTaskButtons = false,
            ShowBottomToolbar = false,
            ShowStartScreen = false,
            UseContinueWorkflow = false,
            AllowAutoExpandCanvas = false
        };
        DataContext = _viewModel;

        _viewModel.SetHostToolbarItems(CreateToolbarItems(editorOptions));
        _toolbarWindow = new PinnedEditorToolbarWindow(this, _viewModel);
        _viewModel.ToolSelectionRequested += (_, _) => _toolbarWindow.Toolbar.ShowToolOptions = true;
        _viewModel.CloseRequested += (_, _) => CloseAll();

        _editorWorkspace.DataContext = _viewModel;
        _editorWorkspace.AttachHostAnnotationToolbar(_toolbarWindow.Toolbar);

        double scaling = GetScaling();
        _viewModel.DpiScale = scaling;
        _viewModel.Zoom = 1;

        _editorWorkspace.ConfigureForFullscreenWorkspace();
        _editorWorkspace.LoadWorkspaceImage(image, isOpaque: true);

        Topmost = topMost;
        Opened += OnOpened;
        PositionChanged += (_, _) => PlaceToolbarWindow(_toolbarWindow);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(PointerCaptureLostEvent, OnWindowPointerCaptureLost, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Keeps a compact Snipaste-like tool set. Crop, canvas size, background and effect tools are omitted because
    /// they change the canvas while this window is sized to the captured image.
    /// </summary>
    private static IReadOnlyList<ToolbarCustomizationItemViewModel> CreateToolbarItems(ImageEditorOptions? editorOptions)
    {
        return ToolbarCustomizationItemViewModel.CreateFromOptions(editorOptions?.ToolbarItems)
            .Where(item => item.Tool.HasValue && VisibleTools.Contains(item.Tool.Value))
            .ToList();
    }

    private double GetScaling()
    {
        Screen? screen = Screens.ScreenFromPoint(new PixelPoint(_location.X, _location.Y)) ?? Screens.Primary;
        double scaling = screen?.Scaling ?? 1;
        return double.IsFinite(scaling) && scaling > 0 ? scaling : 1;
    }

    private Screen? GetScreen() => Screens.ScreenFromPoint(new PixelPoint(_location.X, _location.Y)) ?? Screens.Primary;

    private void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            double scaling = GetScaling();

            if (Math.Abs(scaling - _viewModel.DpiScale) > 0.001)
            {
                _viewModel.DpiScale = scaling;
                _viewModel.Zoom = 1;
            }

            // The window is exactly the capture size, so the image can never be pushed away by the toolbar.
            Width = _image.Width / scaling;
            Height = _image.Height / scaling;
            Position = new PixelPoint(_location.X, _location.Y);

            // The toolbar is owned by the image window, so it is always drawn above the captured image.
            _toolbarWindow.Show(this);
            PlaceToolbarWindow(_toolbarWindow);
            _editorWorkspace.Focus();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Places the floating toolbar under the captured image, or above it when there is no room below. The toolbar is
    /// in its own window so it can be wider than small captures without leaving an empty area beside the image.
    /// </summary>
    internal void PlaceToolbarWindow(PinnedEditorToolbarWindow toolbarWindow)
    {
        if (_placingToolbar || _closing || !IsVisible || toolbarWindow == null || !toolbarWindow.IsVisible)
        {
            return;
        }

        _placingToolbar = true;

        try
        {
            double scaling = GetScaling();
            double toolbarWidth = toolbarWindow.Bounds.Width > 0 ? toolbarWindow.Bounds.Width : toolbarWindow.DesiredSize.Width;
            double toolbarHeight = toolbarWindow.Bounds.Height > 0 ? toolbarWindow.Bounds.Height : toolbarWindow.DesiredSize.Height;

            if (toolbarWidth <= 0 || toolbarHeight <= 0)
            {
                return;
            }

            int physicalWidth = (int)Math.Round(toolbarWidth * scaling);
            int physicalHeight = (int)Math.Round(toolbarHeight * scaling);
            int gap = (int)Math.Round(4 * scaling);
            int insideGap = (int)Math.Round(8 * scaling);
            int imageTop = Position.Y;
            int imageBottom = Position.Y + _image.Height;
            int x = Position.X;
            int y = imageBottom + gap;

            Screen? screen = GetScreen();

            if (screen != null)
            {
                PixelRect work = screen.WorkingArea;

                if (y + physicalHeight > work.Y + work.Height)
                {
                    int aboveY = imageTop - physicalHeight - gap;

                    if (aboveY >= work.Y)
                    {
                        // No room below, but there is room above the image.
                        y = aboveY;
                    }
                    else
                    {
                        // Full-height captures have no room outside the image: overlap the bottom edge of the image,
                        // like Snipaste does, and keep the toolbar above the image.
                        y = imageBottom - physicalHeight - insideGap;
                    }
                }

                x = Math.Max(work.X, Math.Min(x, work.X + work.Width - physicalWidth));
                y = Math.Max(work.Y, Math.Min(y, work.Y + work.Height - physicalHeight));
            }

            PixelPoint position = new(x, y);
            if (toolbarWindow.Position != position)
            {
                toolbarWindow.Position = position;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            _placingToolbar = false;
        }
    }

    private SKBitmap? GetSnapshot()
    {
        // Image-pixel rectangle: the workspace renders annotations into the output at native resolution.
        return _editorWorkspace.GetSnapshot(new Rect(0, 0, _image.Width, _image.Height));
    }

    internal void PinCurrentImage()
    {
        using SKBitmap? snapshot = GetSnapshot();
        if (snapshot == null) return;

        using SKData data = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        ToolsIntegration.PinToScreen(data.ToArray(), _pinOptions, CopyPinnedImage, _location);
        CloseAll();
    }

    internal void CopyCurrentImage()
    {
        using SKBitmap? snapshot = GetSnapshot();
        if (snapshot == null) return;

        if (ShareX.HelpersLib.ClipboardHelpers.CopyImage(snapshot))
        {
            CloseAll();
        }
        else
        {
            ShowError(Strings.VideoTrimmer_CopyToClipboardFailed);
        }
    }

    internal async void SaveCurrentImage()
    {
        using SKBitmap? snapshot = GetSnapshot();
        if (snapshot == null) return;

        try
        {
            // A capture is only written to disk here, when the user saves after editing. The configured screenshots
            // folder and file name pattern are used, so no save dialog is needed.
            if (!string.IsNullOrEmpty(_saveFolder))
            {
                Directory.CreateDirectory(_saveFolder);
                string fileName = string.IsNullOrEmpty(_saveFileName)
                    ? $"ShareX_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png"
                    : Path.ChangeExtension(_saveFileName, ".png");
                string path = ShareX.HelpersLib.FileHelpers.GetUniqueFilePath(Path.Combine(_saveFolder, fileName));

                using SKData imageData = snapshot.Encode(SKEncodedImageFormat.Png, 100);
                await using (FileStream stream = File.Create(path))
                {
                    imageData.SaveTo(stream);
                }

                CloseAll();
                return;
            }

            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Strings.PinToScreenWindow_Save_image,
                SuggestedFileName = $"ShareX_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
                DefaultExtension = "png",
                ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }]
            });

            if (file == null) return;

            await using Stream saveStream = await file.OpenWriteAsync();
            using SKData data = snapshot.Encode(SKEncodedImageFormat.Png, 100);
            data.SaveTo(saveStream);
            CloseAll();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    internal void HandleEscape()
    {
        if (_viewModel.IsModalOpen)
        {
            return;
        }

        if (_editorWorkspace.CancelActiveInteractionOrSelection())
        {
            return;
        }

        CloseAll();
    }

    private void ShowError(string message)
    {
        ShareX.AvaloniaUI.MessageBox.Show(this, message, Strings.PinToScreenWindow_Pinned_image,
            ShareX.AvaloniaUI.MessageBoxButtons.OK, ShareX.AvaloniaUI.MessageBoxIcon.Error);
    }

    private static void CopyPinnedImage(byte[] imageData)
    {
        using SKBitmap image = SKBitmap.Decode(imageData);
        if (image != null)
        {
            ShareX.HelpersLib.ClipboardHelpers.CopyImage(image);
        }
    }

    internal void CloseAll()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;

        try
        {
            if (_toolbarWindow.IsVisible)
            {
                _toolbarWindow.Close();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        Close();
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        PointerPointProperties properties = e.GetCurrentPoint(this).Properties;

        // A right click closes the editor, like Snipaste, instead of opening the editor's context menu.
        // The press is swallowed and the editor is closed on release, so the rest of the click cannot fall through
        // to whatever window is below the editor.
        if (properties.IsRightButtonPressed)
        {
            _rightClickPending = true;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (properties.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            BeginMoveDrag(e);
            e.Handled = true;
        }
    }

    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_rightClickPending || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonReleased)
        {
            return;
        }

        _rightClickPending = false;
        e.Pointer.Capture(null);
        e.Handled = true;
        RequestRightClickExit();
    }

    private void OnWindowPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _rightClickPending = false;
    }

    /// <summary>Closes the whole editor when right clicked, unless an editor dialog is open.</summary>
    internal bool RequestRightClickExit()
    {
        if (_viewModel.IsModalOpen)
        {
            return false;
        }

        CloseAll();
        return true;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        HandleEscape();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;

        try
        {
            if (_toolbarWindow.IsVisible)
            {
                _toolbarWindow.Close();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        try
        {
            _editorWorkspace.DetachHostAnnotationToolbar(_toolbarWindow.Toolbar);
            _editorWorkspace.DisposeWorkspace();
            _viewModel.Dispose();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        base.OnClosed(e);
    }
}
