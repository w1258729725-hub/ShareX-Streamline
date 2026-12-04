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
using Avalonia.Markup.Xaml.MarkupExtensions;
using ShareX.AvaloniaUI.Theming;
using ShareX.Tools.Localization;

namespace ShareX.Tools;

public sealed class RecordingInputOverlayOptionsWindow : Window
{
    public RecordingInputOverlayOptionsWindow(RecordingInputOverlayOptions options)
    {
        Title = "ShareX - " + Strings.RecordingInputOverlay_Settings;
        Width = 540;
        Height = 560;
        MinWidth = 440;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();
        this.Bind(BackgroundProperty, new DynamicResourceExtension("ShareX.Brush.Background.Main"));
        Content = new ScrollViewer
        {
            Content = new RecordingInputOverlaySettingsControl(options)
            {
                Margin = new Thickness(20)
            }
        };
    }
}