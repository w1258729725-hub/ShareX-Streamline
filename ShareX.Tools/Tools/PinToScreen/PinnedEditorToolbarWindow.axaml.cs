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
using ShareX.ImageEditor.Presentation.Controls;
using ShareX.ImageEditor.Presentation.ViewModels;

namespace ShareX.Tools;

/// <summary>
/// The floating toolbar of a pinned editor. It lives in its own window so it never widens the captured image window,
/// which would otherwise leave an empty area next to small captures.
/// </summary>
public partial class PinnedEditorToolbarWindow : Window
{
    private readonly PinnedEditorWindow _owner;
    private readonly AnnotationToolbar _annotationToolbar;
    private bool _rightClickPending;

    public PinnedEditorToolbarWindow() : this(null!, null!)
    {
    }

    internal PinnedEditorToolbarWindow(PinnedEditorWindow owner, MainViewModel viewModel)
    {
        AvaloniaXamlLoader.Load(this);

        _owner = owner;
        _annotationToolbar = this.FindControl<AnnotationToolbar>("AnnotationToolbarControl")!;

        if (viewModel != null)
        {
            _annotationToolbar.DataContext = viewModel.ToolbarAdapter;
            DataContext = viewModel;
        }

        _annotationToolbar.ShowToolOptions = false;
        _annotationToolbar.IsCompact = true;
        _annotationToolbar.MainToolbarCornerRadius = new CornerRadius(4);

        LayoutUpdated += (_, _) => _owner.PlaceToolbarWindow(this);
        Opened += (_, _) => _owner.PlaceToolbarWindow(this);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(PointerCaptureLostEvent, OnWindowPointerCaptureLost, RoutingStrategies.Tunnel);
    }

    internal AnnotationToolbar Toolbar => _annotationToolbar;

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Right click anywhere on the toolbar closes the editor, like Snipaste. The press is swallowed and the
        // editor closes on release, so the release cannot fall through to the window below the toolbar.
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            _rightClickPending = true;
            e.Pointer.Capture(this);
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
        _owner.RequestRightClickExit();
    }

    private void OnWindowPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _rightClickPending = false;
    }

    private void OnPinClick(object? sender, RoutedEventArgs e) => _owner.PinCurrentImage();

    private void OnSaveClick(object? sender, RoutedEventArgs e) => _owner.SaveCurrentImage();

    private void OnCopyClick(object? sender, RoutedEventArgs e) => _owner.CopyCurrentImage();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => _owner.CloseAll();

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        _owner.HandleEscape();
    }
}
