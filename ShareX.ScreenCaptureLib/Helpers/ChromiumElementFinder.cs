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

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ShareX.ScreenCaptureLib;

/// <summary>
/// Resolves the DOM element under the cursor through the Chromium DevTools protocol. This needs no
/// accessibility APIs at all: the browser reports its own element tree, so the rectangle is exact and
/// stable while the pointer stays inside the same element.
/// The target has to run with <c>--remote-debugging-port=PORT</c>; otherwise no session is found.
/// </summary>
internal static class ChromiumElementFinder
{
    private const int FirstPort = 9222;
    private const int LastPort = 9250;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(600) };
    private static readonly Dictionary<int, Session> Sessions = [];
    private static readonly SemaphoreSlim Gate = new(1, 1);

    // Processes without a debug endpoint: remember that so hovering does not rescan every port each time.
    private static readonly Dictionary<int, DateTime> UnavailableUntilUtc = [];
    private static readonly TimeSpan UnavailableCooldown = TimeSpan.FromSeconds(15);

    public static bool IsChromiumWindow(string className, string processName)
    {
        if (className.Contains("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase)) return true;

        return processName.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
               processName.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
               processName.Equals("Code", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Element box under the screen point, or null when no debuggable session is available.</summary>
    public static async Task<(Rectangle Rect, string Label)?> TryGetElementAsync(int processId, Rectangle windowRectangle,
        string windowTitle, int screenX, int screenY, CancellationToken cancellationToken)
    {
        Session? session = await GetSessionAsync(processId, windowTitle, cancellationToken).ConfigureAwait(false);
        if (session == null) return null;

        try
        {
            string metrics = await session.EvaluateAsync(
                "JSON.stringify({sx:window.screenX,sy:window.screenY,ow:window.outerWidth,oh:window.outerHeight," +
                "iw:window.innerWidth,ih:window.innerHeight,dpr:window.devicePixelRatio||1})",
                cancellationToken).ConfigureAwait(false);

            using JsonDocument document = JsonDocument.Parse(Unwrap(metrics));
            JsonElement m = document.RootElement;

            double outerWidth = m.GetProperty("ow").GetDouble();
            double innerWidth = m.GetProperty("iw").GetDouble();
            double innerHeight = m.GetProperty("ih").GetDouble();

            if (outerWidth <= 0 || innerWidth <= 0 || innerHeight <= 0) return null;

            double scale = windowRectangle.Width / outerWidth;
            double leftChrome = Math.Max(0, (windowRectangle.Width - innerWidth * scale) / 2);
            double bottomBorder = leftChrome;
            double topChrome = Math.Max(0, windowRectangle.Height - innerHeight * scale - bottomBorder);

            double cssX = (screenX - windowRectangle.X - leftChrome) / scale;
            double cssY = (screenY - windowRectangle.Y - topChrome) / scale;

            string script =
                "(() => { const el = document.elementFromPoint(" + cssX.ToString("0.##") + "," + cssY.ToString("0.##") + ");" +
                " if (!el) return 'null';" +
                " const r = el.getBoundingClientRect();" +
                " const text = ((el.innerText || el.value || el.getAttribute('aria-label') || '').trim()).slice(0,32);" +
                " return JSON.stringify({x:r.left,y:r.top,w:r.width,h:r.height,tag:el.tagName,text:text}); })()";

            string raw = await session.EvaluateAsync(script, cancellationToken).ConfigureAwait(false);
            if (raw == "null") return null;

            using JsonDocument rectDocument = JsonDocument.Parse(Unwrap(raw));
            JsonElement r2 = rectDocument.RootElement;

            double width = r2.GetProperty("w").GetDouble();
            double height = r2.GetProperty("h").GetDouble();

            if (width < 2 || height < 2) return null;

            Rectangle rectangle = new(
                (int)Math.Round(windowRectangle.X + leftChrome + r2.GetProperty("x").GetDouble() * scale),
                (int)Math.Round(windowRectangle.Y + topChrome + r2.GetProperty("y").GetDouble() * scale),
                Math.Max(2, (int)Math.Round(width * scale)),
                Math.Max(2, (int)Math.Round(height * scale)));

            string tag = r2.GetProperty("tag").GetString() ?? "element";
            string text = r2.GetProperty("text").GetString() ?? string.Empty;
            string label = string.IsNullOrWhiteSpace(text) ? $"<{tag}>" : $"<{tag}> \"{text}\"";

            return (rectangle, label);
        }
        catch
        {
            Drop(processId);
            return null;
        }
    }

    private static string Unwrap(string value)
    {
        // Runtime.evaluate with returnByValue wraps strings in quotes and escapes them.
        if (value.Length >= 2 && value[0] == '"')
        {
            return JsonSerializer.Deserialize<string>(value) ?? value;
        }

        return value;
    }

    private static async Task<Session?> GetSessionAsync(int processId, string windowTitle, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (Sessions.TryGetValue(processId, out Session? existing) && existing.IsAlive)
            {
                return existing;
            }

            DateTime now = DateTime.UtcNow;

            if (UnavailableUntilUtc.TryGetValue(processId, out DateTime until))
            {
                if (now < until)
                {
                    return null;
                }

                UnavailableUntilUtc.Remove(processId);
            }

            foreach (int port in CandidatePorts())
            {
                string? webSocketUrl = await FindTargetAsync(port, windowTitle, cancellationToken).ConfigureAwait(false);
                if (webSocketUrl == null) continue;

                Session session = new(webSocketUrl);
                if (await session.ConnectAsync(cancellationToken).ConfigureAwait(false))
                {
                    Sessions[processId] = session;
                    return session;
                }

                session.Dispose();
            }

            // No debuggable endpoint: skip this process for a while instead of probing 29 ports again.
            UnavailableUntilUtc[processId] = DateTime.UtcNow.Add(UnavailableCooldown);
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static IEnumerable<int> CandidatePorts()
    {
        for (int port = FirstPort; port <= LastPort; port++) yield return port;
    }

    private static async Task<string?> FindTargetAsync(int port, string windowTitle, CancellationToken cancellationToken)
    {
        try
        {
            string json = await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list", cancellationToken)
                .ConfigureAwait(false);

            using JsonDocument document = JsonDocument.Parse(json);

            foreach (JsonElement target in document.RootElement.EnumerateArray())
            {
                if (!target.TryGetProperty("type", out JsonElement type) || type.GetString() != "page") continue;
                if (!target.TryGetProperty("webSocketDebuggerUrl", out JsonElement url)) continue;

                string? value = url.GetString();
                if (!string.IsNullOrEmpty(value)) return value;
            }
        }
        catch
        {
            // Port not open or not a Chromium debug endpoint.
        }

        return null;
    }

    private static void Drop(int processId)
    {
        if (Sessions.Remove(processId, out Session? session))
        {
            session.Dispose();
        }

        // A dropped session may be a transient failure, so let the next hover retry instead of waiting it out.
        UnavailableUntilUtc.Remove(processId);
    }

    private sealed class Session : IDisposable
    {
        private readonly ClientWebSocket _socket = new();
        private readonly SemaphoreSlim _lock = new(1, 1);
        private int _nextId;

        public Session(string url)
        {
            Url = url;
        }

        private string Url { get; }

        public bool IsAlive => _socket.State == WebSocketState.Open;

        public async Task<bool> ConnectAsync(CancellationToken cancellationToken)
        {
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(700));
                await _socket.ConnectAsync(new Uri(Url), timeout.Token).ConfigureAwait(false);
                return _socket.State == WebSocketState.Open;
            }
            catch
            {
                return false;
            }
        }

        public async Task<string> EvaluateAsync(string expression, CancellationToken cancellationToken)
        {
            await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                int id = ++_nextId;
                string payload = "{\"id\":" + id +
                    ",\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":" +
                    JsonSerializer.Serialize(expression) + ",\"returnByValue\":true}}";

                byte[] bytes = Encoding.UTF8.GetBytes(payload);
                await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);

                byte[] buffer = new byte[64 * 1024];

                while (true)
                {
                    using MemoryStream stream = new();
                    WebSocketReceiveResult result;

                    do
                    {
                        result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close) throw new IOException("closed");
                        stream.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    using JsonDocument document = JsonDocument.Parse(stream.ToArray());

                    if (!document.RootElement.TryGetProperty("id", out JsonElement responseId) ||
                        responseId.GetInt32() != id)
                    {
                        continue;
                    }

                    if (!document.RootElement.TryGetProperty("result", out JsonElement resultElement)) return "null";
                    if (!resultElement.TryGetProperty("result", out JsonElement value)) return "null";
                    if (!value.TryGetProperty("value", out JsonElement rawValue)) return "null";

                    return rawValue.ValueKind switch
                    {
                        JsonValueKind.String => rawValue.GetString() ?? "null",
                        JsonValueKind.Null => "null",
                        _ => rawValue.GetRawText()
                    };
                }
            }
            finally
            {
                _lock.Release();
            }
        }

        public void Dispose()
        {
            try
            {
                _socket.Dispose();
            }
            catch
            {
                // ignored
            }

            _lock.Dispose();
        }
    }
}