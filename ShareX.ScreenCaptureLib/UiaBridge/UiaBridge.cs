using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Threading;

internal static class Program
{
    private static readonly Dictionary<long, CacheEntry> Cache = new Dictionary<long, CacheEntry>();
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(5);

    private sealed class CacheEntry
    {
        public DateTime Stamp;
        public List<Item> Items;
    }

    private sealed class Item
    {
        public int Left, Top, Width, Height, ProcessId;
        public string Name, Type, ClassName;
    }

    [STAThread]
    private static void Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

        Thread reader = new Thread(() =>
        {
            string line;

            while ((line = Console.ReadLine()) != null)
            {
                string input = line;
                Box box = new Box();

                try
                {
                    dispatcher.Invoke(() => box.Value = Query(input));
                }
                catch (Exception ex)
                {
                    box.Value = "{\"ok\":false,\"error\":" + Json(ex.GetType().Name) + "}";
                }

                Console.WriteLine(box.Value);
                Console.Out.Flush();
            }

            dispatcher.InvokeShutdown();
        })
        {
            IsBackground = true
        };

        reader.Start();
        Dispatcher.Run();
    }

    private sealed class Box
    {
        public string Value = "{\"ok\":false}";
    }

    /// <summary>Input: "x y excludedPid [windowHandle]"</summary>
    private static string Query(string input)
    {
        string[] parts = input.Trim().Split(' ');

        if (parts.Length < 3) return "{\"ok\":false,\"error\":\"bad input\"}";

        int x = int.Parse(parts[0], CultureInfo.InvariantCulture);
        int y = int.Parse(parts[1], CultureInfo.InvariantCulture);
        int excludedPid = int.Parse(parts[2], CultureInfo.InvariantCulture);
        long hwnd = parts.Length > 3 ? long.Parse(parts[3], CultureInfo.InvariantCulture) : 0;

        try
        {
            if (hwnd == 0)
            {
                AutomationElement pointElement = AutomationElement.FromPoint(new System.Windows.Point(x, y));

                if (pointElement != null && pointElement.Current.ProcessId != excludedPid)
                {
                    return Format(pointElement);
                }

                return "{\"ok\":false,\"error\":\"no window\"}";
            }

            // Steady state: the window subtree is cached and the answer is a pure geometry test.
            List<Item> items = GetItems(hwnd, x, y);
            Item best = null;

            foreach (Item item in items)
            {
                if (x < item.Left || y < item.Top || x >= item.Left + item.Width || y >= item.Top + item.Height) continue;
                if (item.ProcessId == excludedPid) continue;

                if (best == null || (long)item.Width * item.Height < (long)best.Width * best.Height)
                {
                    best = item;
                }
            }

            if (best != null)
            {
                return "{\"ok\":true,\"l\":" + best.Left + ",\"t\":" + best.Top + ",\"w\":" + best.Width +
                       ",\"h\":" + best.Height + ",\"n\":" + Json(best.Name) + ",\"ty\":" + Json(best.Type) +
                       ",\"c\":" + Json(best.ClassName) + ",\"count\":" + items.Count + "}";
            }

            // Nothing in the cached subtree matched: refresh once through the accessibility path.
            items = GetItems(hwnd, x, y, true);
            best = null;

            foreach (Item item in items)
            {
                if (x < item.Left || y < item.Top || x >= item.Left + item.Width || y >= item.Top + item.Height) continue;
                if (item.ProcessId == excludedPid) continue;

                if (best == null || (long)item.Width * item.Height < (long)best.Width * best.Height)
                {
                    best = item;
                }
            }

            if (best == null) return "{\"ok\":false,\"error\":\"no element\"}";

            return "{\"ok\":true,\"l\":" + best.Left + ",\"t\":" + best.Top + ",\"w\":" + best.Width +
                   ",\"h\":" + best.Height + ",\"n\":" + Json(best.Name) + ",\"ty\":" + Json(best.Type) +
                   ",\"c\":" + Json(best.ClassName) + ",\"count\":" + items.Count + "}";
        }
        catch (Exception ex)
        {
            return "{\"ok\":false,\"error\":" + Json(ex.GetType().Name) + "}";
        }
    }

    private static string Format(AutomationElement element)
    {
        System.Windows.Rect bounds = element.Current.BoundingRectangle;

        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return "{\"ok\":false,\"error\":\"empty\"}";

        string type = element.Current.ControlType == null
            ? string.Empty
            : element.Current.ControlType.ProgrammaticName.Replace("ControlType.", string.Empty);

        return "{\"ok\":true,\"l\":" + (int)Math.Round(bounds.Left) +
               ",\"t\":" + (int)Math.Round(bounds.Top) +
               ",\"w\":" + (int)Math.Round(bounds.Width) +
               ",\"h\":" + (int)Math.Round(bounds.Height) +
               ",\"n\":" + Json(element.Current.Name ?? string.Empty) +
               ",\"ty\":" + Json(type) +
               ",\"c\":" + Json(element.Current.ClassName ?? string.Empty) + "}";
    }

    private static List<Item> GetItems(long hwnd, int x, int y, bool forceRefresh = false)
    {
        CacheEntry entry;

        if (!forceRefresh && Cache.TryGetValue(hwnd, out entry) && DateTime.UtcNow - entry.Stamp < CacheLifetime)
        {
            return entry.Items;
        }

        // Warm up the accessibility path once before walking the tree: this is what makes Chromium and
        // DirectUI publish a usable subtree, and it is skipped entirely while the cache is fresh.
        try
        {
            AutomationElement.FromPoint(new System.Windows.Point(x, y));
        }
        catch
        {
            // ignore: the tree walk below decides the outcome
        }

        List<Item> items = new List<Item>();
        AutomationElement window = FindWindow(new IntPtr(hwnd));

        if (window != null)
        {
            AutomationElementCollection all = window.FindAll(TreeScope.Descendants, Condition.TrueCondition);

            foreach (AutomationElement element in all)
            {
                try
                {
                    System.Windows.Rect bounds = element.Current.BoundingRectangle;

                    if (bounds.IsEmpty || bounds.Width < 2 || bounds.Height < 2) continue;

                    items.Add(new Item
                    {
                        Left = (int)bounds.Left,
                        Top = (int)bounds.Top,
                        Width = (int)bounds.Width,
                        Height = (int)bounds.Height,
                        ProcessId = element.Current.ProcessId,
                        Name = element.Current.Name ?? string.Empty,
                        Type = element.Current.ControlType == null
                            ? string.Empty
                            : element.Current.ControlType.ProgrammaticName.Replace("ControlType.", string.Empty),
                        ClassName = element.Current.ClassName ?? string.Empty
                    });
                }
                catch
                {
                    // Skip elements that refuse property access.
                }
            }
        }

        Cache[hwnd] = new CacheEntry { Stamp = DateTime.UtcNow, Items = items };
        return items;
    }

    private static AutomationElement FindWindow(IntPtr hwnd)
    {
        AutomationElementCollection windows = AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition);

        foreach (AutomationElement window in windows)
        {
            try
            {
                if (window.Current.NativeWindowHandle == hwnd.ToInt64()) return window;
            }
            catch
            {
                // ignore
            }
        }

        // Some windows report no native handle through UIA; fall back to process id plus class name.
        uint processId;
        NativeMethods.GetWindowThreadProcessId(hwnd, out processId);

        StringBuilder className = new StringBuilder(256);
        NativeMethods.GetClassName(hwnd, className, className.Capacity);
        string expected = className.ToString();

        foreach (AutomationElement window in windows)
        {
            try
            {
                if (window.Current.ProcessId == (int)processId &&
                    string.Equals(window.Current.ClassName, expected, StringComparison.OrdinalIgnoreCase))
                {
                    return window;
                }
            }
            catch
            {
                // ignore
            }
        }

        return null;
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);
    }

    private static string Json(string value)
    {
        if (value == null) return "null";

        StringBuilder builder = new StringBuilder("\"");

        foreach (char c in value)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < ' ') builder.Append("\\u").Append(((int)c).ToString("x4"));
                    else builder.Append(c);
                    break;
            }
        }

        return builder.Append('"').ToString();
    }
}