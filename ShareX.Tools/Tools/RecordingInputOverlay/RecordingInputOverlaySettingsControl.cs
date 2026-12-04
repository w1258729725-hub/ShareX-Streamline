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
using Avalonia.Layout;
using Avalonia.Media;
using ShareX.Tools.Localization;
using DrawingColor = System.Drawing.Color;

namespace ShareX.Tools;

public sealed class RecordingInputOverlaySettingsControl : UserControl
{
    public RecordingInputOverlaySettingsControl(RecordingInputOverlayOptions options, Action? settingsChanged = null)
    {
        options.Validate();

        Border preview = new()
        {
            Height = 48,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        TextBlock previewText = new()
        {
            Text = "Ctrl + S",
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeight.SemiBold
        };
        preview.Child = previewText;

        void Changed()
        {
            options.Validate();
            preview.Background = new SolidColorBrush(Color.FromArgb(options.BackgroundColor.A,
                options.BackgroundColor.R, options.BackgroundColor.G, options.BackgroundColor.B));
            preview.BorderBrush = new SolidColorBrush(Color.FromArgb(options.HighlightColor.A,
                options.HighlightColor.R, options.HighlightColor.G, options.HighlightColor.B));
            preview.BorderThickness = new Thickness(1);
            previewText.Foreground = new SolidColorBrush(Color.FromArgb(options.TextColor.A,
                options.TextColor.R, options.TextColor.G, options.TextColor.B));
            previewText.FontSize = options.FontSize;
            settingsChanged?.Invoke();
        }

        StackPanel panel = new() { Spacing = 12 };
        panel.Children.Add(preview);
        panel.Children.Add(NumberRow(Strings.RecordingInputOverlay_FontSize, options.FontSize, 8, 48, 1,
            value => { options.FontSize = (int)value; Changed(); }));
        panel.Children.Add(NumberRow(Strings.RecordingInputOverlay_HoldDuration, options.HoldDuration, 0, 10000, 50,
            value => { options.HoldDuration = (int)value; Changed(); }));
        panel.Children.Add(NumberRow(Strings.RecordingInputOverlay_MaxChips, options.MaxChips, 1, 20, 1,
            value => { options.MaxChips = (int)value; Changed(); }));
        panel.Children.Add(ColorRow(Strings.RecordingInputOverlay_BackgroundColor, options.BackgroundColor,
            color => { options.BackgroundColor = color; Changed(); }));
        panel.Children.Add(ColorRow(Strings.RecordingInputOverlay_TextColor, options.TextColor,
            color => { options.TextColor = color; Changed(); }));
        panel.Children.Add(ColorRow(Strings.RecordingInputOverlay_HighlightColor, options.HighlightColor,
            color => { options.HighlightColor = color; Changed(); }));
        panel.Children.Add(new TextBlock
        {
            Text = Strings.RecordingInputOverlay_Help,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Gray,
            FontWeight = FontWeight.Normal
        });

        Changed();
        Content = panel;
    }

    private static Control NumberRow(string label, decimal value, decimal min, decimal max, decimal increment,
        Action<decimal> changed, string format = "0")
    {
        NumericUpDown number = new() { Minimum = min, Maximum = max, Increment = increment, Value = value, FormatString = format };
        number.ValueChanged += (_, _) => { if (number.Value.HasValue) changed(number.Value.Value); };
        return Row(label, number);
    }

    private static Control ColorRow(string label, DrawingColor color, Action<DrawingColor> changed)
    {
        ColorView picker = new() { Color = Color.FromArgb(color.A, color.R, color.G, color.B), IsAlphaEnabled = true, IsAlphaVisible = true };
        Border swatch = new() { Width = 28, Height = 20, Background = new SolidColorBrush(picker.Color), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
        Button button = new() { Content = swatch, HorizontalAlignment = HorizontalAlignment.Left, Flyout = new Flyout { Content = picker } };
        picker.ColorChanged += (_, _) =>
        {
            Color selected = picker.Color;
            swatch.Background = new SolidColorBrush(selected);
            changed(DrawingColor.FromArgb(selected.A, selected.R, selected.G, selected.B));
        };
        return Row(label, button);
    }

    private static Control Row(string label, Control editor)
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,180"), ColumnSpacing = 12 };
        row.Children.Add(new TextBlock
        {
            Text = label,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeight.Normal
        });
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }
}