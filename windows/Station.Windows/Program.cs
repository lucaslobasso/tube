namespace Station.Windows;

static class Program
{
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Station");

    /// <summary>
    /// The app used to be called Tunebox. On first run move %LOCALAPPDATA%\Tunebox to %LOCALAPPDATA%\Station so the
    /// WebView2 profile (saved server address, volume) and window.json carry over. Remove after a few releases.
    /// </summary>
    static void MigrateOldDataDir()
    {
        try
        {
            var old = Path.Combine(Path.GetDirectoryName(DataDir)!, "Tunebox");
            if (!Directory.Exists(DataDir) && Directory.Exists(old)) Directory.Move(old, DataDir);
        }
        catch { /* not fatal: starts with a fresh profile */ }
    }

    [STAThread]
    static void Main()
    {
        // One window: a second launch brings the first one forward.
        using var mutex = new Mutex(true, "Station.Windows.SingleInstance", out var first);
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
