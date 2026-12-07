namespace Tube.Windows;

static class Program
{
    public static string DataDir { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tube");

    /// <summary>
    /// Deprecated: the app was called Station (until 0.1.0) and Tunebox before that. On first run move
    /// %LOCALAPPDATA%\Station (or \Tunebox) to %LOCALAPPDATA%\Tube so the WebView2 profile (saved server
    /// address, volume) and window.json carry over. Remove after a few releases.
    /// </summary>
    static void MigrateOldDataDir()
    {
        foreach (var name in new[] { "Station", "Tunebox" })
        {
            try
            {
                var old = Path.Combine(Path.GetDirectoryName(DataDir)!, name);
                if (!Directory.Exists(DataDir) && Directory.Exists(old)) Directory.Move(old, DataDir);
            }
            catch { /* not fatal: starts with a fresh profile */ }
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        // Development: `--data-dir <folder>` runs a separate instance (own WebView2 profile and
        // window.json, own single-instance lock) next to an installed one.
        var custom = Array.IndexOf(args, "--data-dir") is var i and >= 0 && i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : null;
        if (custom is not null) DataDir = custom;
        // One window: a second launch brings the first one forward.
        var lockName = "Tube.Windows.SingleInstance" + (custom is null ? "" : "." + custom.ToLowerInvariant().Replace('\\', '/'));
        using var mutex = new Mutex(true, lockName, out var first);
        if (!first)
        {
            NativeMethods.ShowExisting(lockName + ".Show");
            return;
        }
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, lockName + ".Show");

        if (custom is null) MigrateOldDataDir();
        Directory.CreateDirectory(DataDir);
        ApplicationConfiguration.Initialize();
        var settings = Settings.Load();
        Application.Run(new MainForm(settings, new ServerClient(settings), showSignal));
    }
}

static class NativeMethods
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr FindWindow(string? className, string windowName);

    /// <summary>Signals the first instance's event (it shows and re-places its window); falls back to finding the window by title.</summary>
    public static void ShowExisting(string eventName)
    {
        if (EventWaitHandle.TryOpenExisting(eventName, out var ev))
        {
            using (ev) { ev.Set(); return; }
        }
        var h = FindWindow(null, MainForm.WindowTitle);
        if (h == IntPtr.Zero) return;
        ShowWindow(h, 9); // SW_RESTORE
        SetForegroundWindow(h);
    }
}
