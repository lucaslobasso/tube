namespace Tube.Windows;

static class Program
{
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tube");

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
    static void Main()
    {
        // One window: a second launch brings the first one forward.
        using var mutex = new Mutex(true, "Tube.Windows.SingleInstance", out var first);
        if (!first)
        {
            NativeMethods.ShowExisting();
            return;
        }

        MigrateOldDataDir();
        Directory.CreateDirectory(DataDir);
        ApplicationConfiguration.Initialize();
        var settings = Settings.Load();
        using var server = new ServerHost(settings);
        Application.Run(new MainForm(settings, server));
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

    public static void ShowExisting()
    {
        var h = FindWindow(null, MainForm.WindowTitle);
        if (h == IntPtr.Zero) return;
        ShowWindow(h, 9); // SW_RESTORE
        SetForegroundWindow(h);
    }
}
