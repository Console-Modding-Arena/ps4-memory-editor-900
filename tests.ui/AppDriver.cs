using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using PS4_Elf_Loader.Core;

// Launches the real exe pointed at a fake console and drives it through UI Automation.
// Every wait polls with a timeout; failures save a screenshot so CI shows what was on screen.
public sealed class AppDriver : IDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    readonly Application app;
    readonly UIA3Automation automation = new UIA3Automation();
    readonly string scenario;
    int shot;
    public Window Main { get; private set; }
    public string BackupsDir { get; }

    public AppDriver(string scenario, int debugPort, int binLoaderPort)
    {
        this.scenario = scenario;
        BackupsDir = Path.Combine(Path.GetTempPath(), "ps4me-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(BackupsDir);
        string exe = ExePath();
        EnsureDummyPayload(exe);
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
        psi.Environment[EnvOverrides.DebugPortVar] = debugPort.ToString();
        psi.Environment[EnvOverrides.BinLoaderPortVar] = binLoaderPort.ToString();
        psi.Environment[EnvOverrides.BackupsDirVar] = BackupsDir;
        app = Application.Launch(psi);
        Main = app.GetMainWindow(automation, Timeout) ?? throw new InvalidOperationException("App window did not appear");
    }

    // ---------------- locating the app ----------------

    public static string ExePath()
    {
        string fromEnv = Environment.GetEnvironmentVariable("APP_EXE");
        if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "PS4MemoryEditor", "bin", "Release", "net48", "PS4 Memory Editor 900.exe");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Build PS4MemoryEditor in Release first (or set APP_EXE).");
    }

    // The fake BinLoader accepts any bytes; never overwrite a real ps4debug.bin.
    static void EnsureDummyPayload(string exe)
    {
        string path = Path.Combine(Path.GetDirectoryName(exe), "9.00", "ps4debug.bin");
        if (File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray());
    }

    // ---------------- finding things ----------------

    public AutomationElement Find(string automationId, AutomationElement root = null) =>
        Retry.WhileNull(() => (root ?? Main).FindFirstDescendant(cf => cf.ByAutomationId(automationId)),
            Timeout, TimeSpan.FromMilliseconds(200), throwOnTimeout: false, ignoreException: true).Result
        ?? Fail<AutomationElement>($"control '{automationId}' not found");

    public AutomationElement FindByName(string name, AutomationElement root = null) =>
        Retry.WhileNull(() => (root ?? Main).FindFirstDescendant(cf => cf.ByName(name)),
            Timeout, TimeSpan.FromMilliseconds(200), throwOnTimeout: false, ignoreException: true).Result
        ?? Fail<AutomationElement>($"'{name}' not found");

    public string Text(string automationId) => Find(automationId).Name ?? "";

    public void WaitFor(Func<bool> condition, string what)
    {
        bool ok = Retry.WhileFalse(() => { try { return condition(); } catch { return false; } },
            Timeout, TimeSpan.FromMilliseconds(250), throwOnTimeout: false).Result;
        if (!ok) Fail<bool>("timed out waiting for " + what);
    }

    public void WaitText(string automationId, string contains) =>
        WaitFor(() => Text(automationId).IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0,
            $"'{automationId}' to contain '{contains}' (now: '{SafeText(automationId)}')");

    string SafeText(string id) { try { return Main.FindFirstDescendant(cf => cf.ByAutomationId(id))?.Name; } catch { return "?"; } }

    public void WaitEnabled(string automationId) => WaitFor(() => Find(automationId).IsEnabled, $"'{automationId}' to be enabled");

    // ---------------- acting ----------------

    // Click like a user. UI Automation's Invoke would run the click inside the automation call, and a modal dialog
    // opened by that click keeps the call open, blocking every later automation request. So: native BM_CLICK for
    // buttons (posted, returns at once), a real mouse click for anything else (links, rows).
    public void Press(AutomationElement element)
    {
        IntPtr h = IntPtr.Zero;
        try { h = element.Properties.NativeWindowHandle.ValueOrDefault; } catch { }
        if (h != IntPtr.Zero && element.ControlType == ControlType.Button)
            PostMessage(h, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
        else
            element.Click(moveMouse: true);
    }

    const uint BM_CLICK = 0x00F5;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetSystemMetrics(int index); // 0/1 = screen width/height

    // Window bounds without Windows 10/11's invisible resize border (DWM extended frame bounds).
    static System.Drawing.Rectangle VisibleBounds(Window w)
    {
        try
        {
            IntPtr h = w.Properties.NativeWindowHandle.ValueOrDefault;
            if (h != IntPtr.Zero && DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT r, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) == 0)
                return System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            return w.BoundingRectangle;
        }
        catch { return System.Drawing.Rectangle.Empty; }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public void Press(string automationId) { WaitEnabled(automationId); Press(Find(automationId)); }

    public void PressLink(string automationId)
    {
        var host = Find(automationId);
        var link = host.FindFirstDescendant(cf => cf.ByControlType(ControlType.Hyperlink)) ?? host;
        Press(link);
    }

    public void Type(string automationId, string text)
    {
        var box = Find(automationId).AsTextBox();
        box.Text = text;
    }

    public void SelectSlot(int slot)
    {
        Type("search", slot.ToString());
        WaitFor(() => Rows().Any(r => FirstCell(r) == slot.ToString()), $"slot {slot} in the list");
        var row = Rows().First(r => FirstCell(r) == slot.ToString());
        row.Patterns.SelectionItem.Pattern.Select();
        WaitEnabled("btnPofo");
    }

    public List<AutomationElement> Rows() =>
        Find("slots").FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem).Or(cf.ByControlType(ControlType.DataItem))).ToList();

    static string FirstCell(AutomationElement row) => row.Name;

    public string RowText(int slot)
    {
        var row = Rows().FirstOrDefault(r => FirstCell(r) == slot.ToString());
        return row == null ? "" : string.Join(" | ", new[] { row.Name }.Concat(row.FindAllDescendants().Select(c => c.Name)));
    }

    // ---------------- dialogs ----------------

    // Message boxes, file and folder dialogs: Win32 dialog class #32770 belonging to the app process.
    public Window WaitDialog(string titleContains = null)
    {
        Window found = null;
        WaitFor(() =>
        {
            found = Dialogs().FirstOrDefault(w => titleContains == null || (w.Title ?? "").IndexOf(titleContains, StringComparison.OrdinalIgnoreCase) >= 0);
            return found != null;
        }, "a dialog" + (titleContains == null ? "" : $" titled '{titleContains}'"));
        return found;
    }

    public IEnumerable<Window> Dialogs() => AppWindows().Where(w => SafeClass(w) == "#32770").ToList();

    // Every visible top-level window of the app process (main, dialogs, advanced editor, batch builder, message boxes),
    // found with EnumWindows so other programs' windows are never queried through UI Automation.
    public List<Window> AppWindows()
    {
        var handles = new List<IntPtr>();
        uint pid = (uint)app.ProcessId;
        EnumWindows((h, l) =>
        {
            GetWindowThreadProcessId(h, out uint owner);
            if (owner == pid && IsWindowVisible(h)) handles.Add(h);
            return true;
        }, IntPtr.Zero);
        var result = new List<Window>();
        foreach (var h in handles)
        {
            try { result.Add(automation.FromHandle(h).AsWindow()); } catch { /* closing */ }
        }
        return result;
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);

    static string SafeClass(Window w) { try { return w.ClassName; } catch { return null; } }
    static string SafeTitle(Window w) { try { return w.Title; } catch { return null; } }
    static IEnumerable<Window> SafeModal(Window w) { try { return w.ModalWindows.ToList(); } catch { return Enumerable.Empty<Window>(); } }

    public static string DialogText(Window dialog) =>
        string.Join("\n", dialog.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(t => t.Name).Where(n => !string.IsNullOrEmpty(n)));

    // Reads the message box, presses a button, returns the text.
    public string Answer(string button, string titleContains = null)
    {
        var d = WaitDialog(titleContains);
        string text = DialogText(d);
        Screenshot("dialog-" + (d.Title ?? "untitled"));
        var b = d.FindFirstDescendant(cf => cf.ByName(button).And(cf.ByControlType(ControlType.Button)))
                ?? Fail<AutomationElement>($"button '{button}' not in dialog '{d.Title}': {text}");
        Press(b);
        IntPtr handle = d.Properties.NativeWindowHandle.ValueOrDefault;
        WaitFor(() => !Dialogs().Any(x => x.Properties.NativeWindowHandle.ValueOrDefault == handle), "dialog to close");
        return text;
    }

    // Standard Windows open dialog: type the path into "File name" (id 1148) and press Open (id 1).
    public void OpenFile(string path, string titleContains)
    {
        var d = WaitDialog(titleContains);
        var name = Retry.WhileNull(() => d.FindFirstDescendant(cf => cf.ByAutomationId("1148").And(cf.ByControlType(ControlType.Edit))),
            Timeout, TimeSpan.FromMilliseconds(200), throwOnTimeout: false, ignoreException: true).Result
            ?? Fail<AutomationElement>("file name box not found");
        name.AsTextBox().Text = path;
        Screenshot("file-dialog");
        Press(d.FindFirstDescendant(cf => cf.ByAutomationId("1").And(cf.ByControlType(ControlType.Button))));
        WaitFor(() => !Dialogs().Any(x => (SafeTitle(x) ?? "").IndexOf(titleContains, StringComparison.OrdinalIgnoreCase) >= 0), "file dialog to close");
    }

    // Other top-level app windows (advanced editor, batch builder) by title.
    public Window WaitWindow(string titleContains)
    {
        Window w = null;
        WaitFor(() =>
        {
            w = AppWindows().FirstOrDefault(x => (SafeTitle(x) ?? "").IndexOf(titleContains, StringComparison.OrdinalIgnoreCase) >= 0 && SafeClass(x) != "#32770");
            return w != null;
        }, $"window '{titleContains}'");
        return w;
    }

    public void TypeKeys(string text) { Keyboard.Type(text); }
    public void Enter() { Keyboard.Press(VirtualKeyShort.ENTER); Keyboard.Release(VirtualKeyShort.ENTER); }

    // ---------------- evidence ----------------

    public static string ScreenshotDir()
    {
        string dir = Environment.GetEnvironmentVariable("SCREENSHOTS_DIR");
        if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Path.GetTempPath(), "ps4me-ui-screens");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public void Screenshot(string step)
    {
        try
        {
            string safe = new string(step.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
            string file = Path.Combine(ScreenshotDir(), $"{scenario}-{++shot:00}-{safe}.png");
            // just the app's windows (main + dialogs on top), not the whole desktop; whole screen as a fallback
            var area = AppWindows().Select(VisibleBounds)
                .Where(r => r.Width > 0 && r.Height > 0)
                .Aggregate(System.Drawing.Rectangle.Empty, (a, r) => a.IsEmpty ? r : System.Drawing.Rectangle.Union(a, r));
            area = System.Drawing.Rectangle.Intersect(area, new System.Drawing.Rectangle(0, 0, GetSystemMetrics(0), GetSystemMetrics(1)));
            if (area.Width > 50 && area.Height > 50) Capture.Rectangle(area).ToFile(file);
            else Capture.Screen().ToFile(file);
        }
        catch { /* evidence only */ }
    }

    T Fail<T>(string message)
    {
        Screenshot("FAILED");
        string open = "";
        try { open = string.Join(" || ", AppWindows().Select(d => SafeTitle(d) + (SafeClass(d) == "#32770" ? ": " + DialogText(d) : ""))); } catch { }
        try { open += CrashDetails(); } catch { }
        throw new Xunit.Sdk.XunitException(message + (open.Length > 0 ? $"\nOpen dialogs: {open}" : ""));
    }

    // WinForms' "Unhandled exception" dialog: expand Details and return the stack trace.
    string CrashDetails()
    {
        foreach (var w in AppWindows())
        {
            var details = w.FindFirstDescendant(cf => cf.ByName("Details").And(cf.ByControlType(ControlType.Button)));
            if (details == null) continue;
            Press(details);
            System.Threading.Thread.Sleep(500);
            var text = string.Join("\n", w.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit).Or(cf.ByControlType(ControlType.Document)))
                .Select(e => { try { return e.Patterns.Value.IsSupported ? e.Patterns.Value.Pattern.Value.Value : e.Name; } catch { return e.Name; } }));
            Screenshot("crash-details");
            return "\nCRASH DETAILS:\n" + text;
        }
        return "";
    }

    public void Dispose()
    {
        try { if (!app.HasExited) app.Kill(); } catch { }
        try { app.Dispose(); } catch { }
        automation.Dispose();
        try { Directory.Delete(BackupsDir, true); } catch { }
    }
}
