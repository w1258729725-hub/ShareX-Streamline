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

using Avalonia.Threading;
using System.Diagnostics;
using System.Drawing;

namespace ShareX.Tools;

/// <summary>Collects low-level input events and renders them into the recording area's bottom-left corner.</summary>
internal sealed class RecordingInputOverlayService : IDisposable
{
    private const double HoldMilliseconds = 650;
    private const double FadeMilliseconds = 300;
    private const double WheelHoldMilliseconds = 320;
    private const int MaxChips = 10;
    private const int MaxEventsPerTick = 64;

    private sealed class Chip
    {
        public required string Text { get; init; }
        public double Started { get; init; }
        public double? Released { get; set; }
        public double? AutoReleaseAt { get; set; }
    }

    private readonly RecordingInputBuffer _input = new();
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer;
    private readonly HashSet<int> _downKeys = new();
    private readonly Dictionary<string, int> _heldNames = new();
    private readonly HashSet<RecordingInputMouseButton> _downButtons = new();
    private readonly List<Chip> _pressed = new();
    private readonly List<Chip> _recent = new();
    private readonly Dictionary<string, Chip> _wheelChips = new();
    private RecordingInputHook? _hook;
    private RecordingInputOverlayWindow? _window;
    private readonly double _holdMilliseconds;
    private readonly int _maxChips;
    private bool _disposed;

    public RecordingInputOverlayService(Rectangle captureBounds, RecordingInputOverlayOptions options)
    {
        options.Validate();
        _holdMilliseconds = options.HoldDuration;
        _maxChips = options.MaxChips;
        _window = new RecordingInputOverlayWindow(captureBounds, options);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000d / 60) };
        _timer.Tick += OnTick;
        try
        {
            _hook = new RecordingInputHook(_input);
            _timer.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private double Time => _stopwatch.Elapsed.TotalMilliseconds;

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_hook?.Failure is Exception failure)
        {
            RecordingInputOverlayManager.StopOnError(this, failure);
            return;
        }

        try
        {
            ProcessInput();
            double time = Time;
            ReleaseExpiredWheelChips(time);
            _recent.RemoveAll(chip => chip.Released.HasValue &&
                time - chip.Released.Value >= _holdMilliseconds + FadeMilliseconds);
            _window?.Render(BuildChips(time));
        }
        catch (Exception ex)
        {
            RecordingInputOverlayManager.StopOnError(this, ex);
        }
    }

    private void ProcessInput()
    {
        if (_input.ConsumeOverflow())
        {
            // Lost events cannot leave a key or button shown as held forever.
            _input.DiscardPendingEvents();
            ResetState();
        }

        for (int i = 0; i < MaxEventsPerTick && _input.TryRead(out RecordingInputEvent input); i++)
        {
            switch (input.Kind)
            {
                case RecordingInputEventKind.KeyDown:
                    PressKey(input.KeyCode);
                    break;
                case RecordingInputEventKind.KeyUp:
                    ReleaseKey(input.KeyCode);
                    break;
                case RecordingInputEventKind.MouseDown:
                    PressMouse(input.Button);
                    break;
                case RecordingInputEventKind.MouseUp:
                    ReleaseMouse(input.Button);
                    break;
                case RecordingInputEventKind.WheelUp:
                    ShowWheel("Wheel ↑");
                    break;
                case RecordingInputEventKind.WheelDown:
                    ShowWheel("Wheel ↓");
                    break;
                case RecordingInputEventKind.WheelLeft:
                    ShowWheel("Wheel ←");
                    break;
                case RecordingInputEventKind.WheelRight:
                    ShowWheel("Wheel →");
                    break;
            }
        }
    }

    private void PressKey(int keyCode)
    {
        // Windows repeats WM_KEYDOWN while a key is held.
        if (!_downKeys.Add(keyCode)) return;
        string? name = RecordingInputKeyMap.GetKeyName(keyCode);
        if (name == null) return;

        _heldNames.TryGetValue(name, out int count);
        _heldNames[name] = count + 1;
        if (count == 0) AddPressed(name);
    }

    private void ReleaseKey(int keyCode)
    {
        if (!_downKeys.Remove(keyCode)) return;
        string? name = RecordingInputKeyMap.GetKeyName(keyCode);
        if (name == null || !_heldNames.TryGetValue(name, out int count)) return;

        if (count <= 1)
        {
            _heldNames.Remove(name);
            ReleaseChip(name);
        }
        else
        {
            _heldNames[name] = count - 1;
        }
    }

    private void PressMouse(RecordingInputMouseButton button)
    {
        if (!_downButtons.Add(button)) return;
        AddPressed(RecordingInputKeyMap.GetMouseButtonName(button));
    }

    private void ReleaseMouse(RecordingInputMouseButton button)
    {
        if (!_downButtons.Remove(button)) return;
        ReleaseChip(RecordingInputKeyMap.GetMouseButtonName(button));
    }

    private void ShowWheel(string text)
    {
        if (_wheelChips.TryGetValue(text, out Chip? chip))
        {
            chip.AutoReleaseAt = Time + WheelHoldMilliseconds;
            return;
        }

        chip = new Chip { Text = text, Started = Time, AutoReleaseAt = Time + WheelHoldMilliseconds };
        _wheelChips[text] = chip;
        _pressed.Add(chip);
        TrimChips();
    }

    private void AddPressed(string text)
    {
        _pressed.Add(new Chip { Text = text, Started = Time });
        TrimChips();
    }

    private void ReleaseChip(string text)
    {
        int index = _pressed.FindLastIndex(chip => chip.Text == text);
        if (index < 0) return;
        Chip chip = _pressed[index];
        _pressed.RemoveAt(index);
        chip.Released = Time;
        _recent.Add(chip);
    }

    private void ReleaseExpiredWheelChips(double time)
    {
        if (_wheelChips.Count == 0) return;
        List<string>? expired = null;
        foreach ((string text, Chip chip) in _wheelChips)
        {
            if (chip.AutoReleaseAt.HasValue && time >= chip.AutoReleaseAt.Value)
            {
                (expired ??= []).Add(text);
            }
        }

        if (expired == null) return;
        foreach (string text in expired)
        {
            _wheelChips.Remove(text);
            ReleaseChip(text);
        }
    }

    private void TrimChips()
    {
        while (_pressed.Count + _recent.Count > _maxChips)
        {
            if (_recent.Count > 0)
            {
                _recent.RemoveAt(0);
            }
            else if (_pressed.Count > 0)
            {
                _pressed.RemoveAt(0);
            }
            else
            {
                break;
            }
        }
    }

    private void ResetState()
    {
        _downKeys.Clear();
        _heldNames.Clear();
        _downButtons.Clear();
        _wheelChips.Clear();
        double time = Time;
        foreach (Chip chip in _pressed)
        {
            chip.Released = time;
            _recent.Add(chip);
        }
        _pressed.Clear();
    }

    private List<RecordingInputChip> BuildChips(double time)
    {
        List<RecordingInputChip> chips = new(_pressed.Count + _recent.Count);
        foreach (Chip chip in _pressed)
        {
            chips.Add(new RecordingInputChip(chip.Text, 1, true));
        }

        foreach (Chip chip in _recent)
        {
            double age = time - (chip.Released ?? time);
            double opacity = age <= _holdMilliseconds
                ? 1
                : Math.Clamp(1 - (age - _holdMilliseconds) / FadeMilliseconds, 0, 1);
            if (opacity > 0)
            {
                chips.Add(new RecordingInputChip(chip.Text, opacity, false));
            }
        }

        return chips;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _hook?.Dispose();
        _hook = null;
        _window?.Dispose();
        _window = null;
        _input.DiscardPendingEvents();
        _pressed.Clear();
        _recent.Clear();
        _wheelChips.Clear();
        _downKeys.Clear();
        _heldNames.Clear();
        _downButtons.Clear();
    }
}