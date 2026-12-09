using System.Net;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Tube.Windows;

/// <summary>
/// The window: a WebView2 showing the Tube web client served by the Tube server (Docker), and a
/// tray icon with playback controls. Media keys and the Windows media overlay come from the
/// page's Media Session, which WebView2 forwards to Windows.
/// </summary>
public sealed class MainForm : Form
{
    public const string WindowTitle = "Tube";

    // transit-ui tokens (client/src/ui/transit/src/tokens.css): --bg, --text, --muted, --accent, --on-accent.
    static readonly Color Bg = Color.FromArgb(0x26, 0x1e, 0x17);
    const string BgCss = "#261e17", TextCss = "#f7f3e3", MutedCss = "#a39a8c", AccentCss = "#d66a52", OnAccentCss = "#1a0a03";

    readonly Settings settings;
    readonly ServerClient server;
    readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Bg };
    readonly NotifyIcon tray;
    readonly WindowChrome chrome;
    readonly ToolStripMenuItem playItem;
    readonly ToolStripMenuItem lowItem;
    readonly FileSystemWatcher? watcher;
    readonly System.Windows.Forms.Timer reload = new() { Interval = 300 };
    int reloadTries;
    bool low;
    bool quitting;
    readonly EventHandler displayChanged;
    readonly RegisteredWaitHandle? showWait;
    readonly DiscordPresence? discord;

    /// <param name="showSignal">Set by a second launch: bring this window back (see Program.Main).</param>
    public MainForm(Settings settings, ServerClient server, EventWaitHandle? showSignal = null)
    {
        this.settings = settings;
        this.server = server;
        displayChanged = (_, _) => { if (IsHandleCreated) BeginInvoke(EnsureOnScreen); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += displayChanged;
        if (showSignal is not null)
            showWait = ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => { if (IsHandleCreated) BeginInvoke(ShowFromTray); }, null, -1, false);
        chrome = new WindowChrome(this, () => web.CoreWebView2);
        Text = WindowTitle;
        BackColor = Bg;
        MinimumSize = new Size(640, 480);
        using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("tube.ico"))
            if (s is not null) Icon = new Icon(s);
        RestorePlacement();
        Controls.Add(web);

        var menu = new ContextMenuStrip();
        playItem = new ToolStripMenuItem("Play", null, (_, _) => Send("toggle"));
        menu.Items.Add(playItem);
        menu.Items.Add(new ToolStripMenuItem("Next", null, (_, _) => Send("next")));
        menu.Items.Add(new ToolStripMenuItem("Previous", null, (_, _) => Send("prev")));
        menu.Items.Add(new ToolStripSeparator());
        lowItem = new ToolStripMenuItem("Low consumption", null, (_, _) => SetLow(!low, true)) { Checked = settings.LowConsumption };
        menu.Items.Add(lowItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Show Tube", null, (_, _) => ShowFromTray()));
        menu.Items.Add(new ToolStripMenuItem("Quit", null, (_, _) => Quit()));
        tray = new NotifyIcon { Icon = TrayIcon() ?? Icon, Text = WindowTitle, Visible = true, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };

        if (!string.IsNullOrWhiteSpace(settings.DiscordClientId)) discord = new DiscordPresence(settings.DiscordClientId);
        low = settings.LowConsumption;
        // tube.json is watched (no polling): editing it by hand switches low consumption live.
        reload.Tick += (_, _) => ReloadSettings();
        try
        {
            watcher = new FileSystemWatcher(Settings.Dir, "tube.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
            void Changed() { if (IsHandleCreated) BeginInvoke(() => { reloadTries = 0; reload.Stop(); reload.Start(); }); }
            watcher.Changed += (_, _) => Changed();
            watcher.Created += (_, _) => Changed();
            watcher.Renamed += (_, _) => Changed();
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception) { watcher = null; /* folder not watchable: the tray toggle still works */ }

        Load += async (_, _) => await Start();
    }

    /// <summary>The tray glyph (tray.ico from transit-ui: 16/20/24/32 px), at the size the shell asks for.</summary>
    static Icon? TrayIcon()
    {
        using var s = typeof(MainForm).Assembly.GetManifestResourceStream("tray.ico");
        return s is null ? null : new Icon(s, SystemInformation.SmallIconSize);
    }

    /// <summary>Debounced: re-reads tube.json, retrying while another process is still writing it.</summary>
    void ReloadSettings()
    {
        reload.Stop();
        var fresh = Settings.TryRead();
        if (fresh is null)
        {
            if (++reloadTries <= 5) reload.Start();
            return;
        }
        SetLow(fresh.LowConsumption, false);
    }

    /// <summary>Applies low consumption. Idempotent: the same value again does nothing, so our own file write is harmless.</summary>
    void SetLow(bool on, bool write)
    {
        var changed = on != low;
        low = on;
        settings.LowConsumption = on;
        lowItem.Checked = on;
        if (write && changed && !Settings.WriteLow(on))
            tray.ShowBalloonTip(3000, WindowTitle, "Could not write tube.json; low consumption is on until Tube restarts.", ToolTipIcon.Warning);
        if (changed) SendLow();
        ApplyMemoryTarget();
    }

    void SendLow() => Send(low ? "low:on" : "low:off");

    /// <summary>
    /// Low mode and the window minimized or hidden: ask WebView2 to trim memory. Never suspended,
    /// the audio must keep playing.
    /// </summary>
    void ApplyMemoryTarget()
    {
        try
        {
            if (web.CoreWebView2 is not { } core) return;
            var hidden = !Visible || WindowState == FormWindowState.Minimized;
            core.MemoryUsageTargetLevel = low && hidden ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { /* older runtime */ }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        ApplyMemoryTarget();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ApplyMemoryTarget();
    }

    async Task Start()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.DataDir, "WebView2"));
        await web.EnsureCoreWebView2Async(env);
        chrome.BringOverlayToTop();
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = true;
        // PIN gate: this app is a trusted device, so every request to the server origin (fetch, media, images,
        // all source kinds) carries the device key from tube.json. Never sent anywhere else.
        if (settings.DeviceKey.Length > 0)
        {
            var key = settings.DeviceKey;
            core.AddWebResourceRequestedFilter(server.Url + "/*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) => e.Request.Headers.SetHeader("X-Transit-Device", key);
        }
        core.WebMessageReceived += OnMessage;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationCompleted += (_, _) => { SendLow(); ApplyMemoryTarget(); };
        // A new page reports its own caption rects; the old ones are stale.
        core.NavigationStarting += (_, _) => { chrome.Reset(); discord?.Clear(); }; // the old page's song is gone
        await Connect();
    }

    async Task Connect()
    {
        web.CoreWebView2.NavigateToString(Page("Connecting to Tube...", null));
        var error = await server.Ensure();
        if (error is null) web.CoreWebView2.Navigate(server.Url + "/");
        else web.CoreWebView2.NavigateToString(Page("Tube could not reach the server", error));
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string json;
        try { json = e.WebMessageAsJson; } catch { return; }
        if (chrome.OnWebMessage(json)) return; // window:min|max|close|hello, {type:'chrome'} (close respects closeToTray)
        if (json == "\"retry\"")
        {
            _ = Connect();
            return;
        }
        PageState? s;
        try { s = JsonSerializer.Deserialize(json, AppJson.Default.PageState); } catch (JsonException) { return; }
        if (s is null) return;
        if (s.Type == "hello") { SendLow(); return; }            // the page just started: tell it the setting
        if (s.Type == "low") { SetLow(s.Low, true); return; }    // toggled in the page: keep the file and the tray in step
        if (s.Type != "state") return;
        playItem.Text = s.Playing ? "Pause" : "Play";
        var tip = s.Title.Length > 0 ? $"{s.Title} - {s.Artist}" : WindowTitle;
        tray.Text = tip.Length > 63 ? tip[..60] + "..." : tip; // NotifyIcon text is limited to 63 characters
        Text = s.Title.Length > 0 && s.Playing ? $"{s.Title} - {WindowTitle}" : WindowTitle;
        discord?.Update(s.Playing, s.Loading, s.Title, s.Artist, s.Album, s.Thumb, s.Position, s.Duration);
    }

    void Send(string cmd)
    {
        try { web.CoreWebView2?.PostWebMessageAsString(cmd); } catch { /* page not ready */ }
    }

    void ShowFromTray()
    {
        EnsureOnScreen(); // hidden or minimized windows are not moved when a display goes away
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
            EnsureOnScreen(); // RestoreBounds are only reliable before the restore
        }
        Activate();
    }

    /// <summary>The top strip of the window (title bar area) must be reachable on some screen.</summary>
    static bool OnScreen(Rectangle r)
    {
        var strip = new Rectangle(r.X, r.Y, r.Width, 48);
        return Screen.AllScreens.Any(s => { var i = Rectangle.Intersect(s.WorkingArea, strip); return i.Width >= 120 && i.Height >= 24; });
    }

    /// <summary>A size of at most 90% of the area (never below the minimum), centred in it.</summary>
    Rectangle CenterIn(Rectangle area, Size want)
    {
        var w = Math.Max(MinimumSize.Width, Math.Min(want.Width, area.Width * 9 / 10));
        var h = Math.Max(MinimumSize.Height, Math.Min(want.Height, area.Height * 9 / 10));
        return new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    /// <summary>
    /// If the window would come back off every screen (its monitor was switched off while it was hidden,
    /// minimized or maximized), move it to the screen under the cursor.
    /// </summary>
    void EnsureOnScreen()
    {
        var state = WindowState;
        var b = state == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (OnScreen(b)) return;
        var bounds = CenterIn(Screen.FromPoint(Cursor.Position).WorkingArea, b.Size);
        if (state == FormWindowState.Maximized)
        {
            WindowState = FormWindowState.Normal;
            Bounds = bounds;
            WindowState = FormWindowState.Maximized; // maximizes on the monitor it was just moved to
        }
        else Bounds = bounds; // minimized: the caller restores it
    }

    void Quit()
    {
        quitting = true;
        Close();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        chrome.HandleCreated(); // frameless: see WindowChrome.cs
    }

    protected override void WndProc(ref Message m)
    {
        if (chrome.WndProc(ref m, base.WndProc)) return;
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (settings.CloseToTray && !quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        SavePlacement();
        tray.Visible = false;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= displayChanged;
            showWait?.Unregister(null);
            watcher?.Dispose();
            discord?.Dispose();
            reload.Dispose();
            tray.Dispose();
        }
        base.Dispose(disposing);
    }

    void RestorePlacement()
    {
        var p = Placement.Load();
        var rect = p is null ? Rectangle.Empty : new Rectangle(p.X, p.Y, p.Width, p.Height);
        if (p is null || rect.Width < 640 || rect.Height < 480 || !OnScreen(rect))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = CenterIn(Screen.FromPoint(Cursor.Position).WorkingArea, new Size(1280, 800));
            return;
        }
        StartPosition = FormStartPosition.Manual;
        Bounds = rect;
        if (p.Maximized) WindowState = FormWindowState.Maximized;
    }

    void SavePlacement()
    {
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        new Placement { X = b.X, Y = b.Y, Width = b.Width, Height = b.Height, Maximized = WindowState == FormWindowState.Maximized }.Save();
    }

    /// <summary>A small page for "starting" and errors, with a Retry button when something failed.</summary>
    static string Page(string title, string? detail)
    {
        var body = detail is null
            ? ""
            : $"<pre>{WebUtility.HtmlEncode(detail)}</pre><button onclick=\"chrome.webview.postMessage('retry')\">Retry</button>";
        return "<!doctype html><html><head><meta charset=utf-8><style>"
            + $"body{{margin:0;height:100vh;display:flex;align-items:center;justify-content:center;background:{BgCss};color:{TextCss};font:15px 'Segoe UI',sans-serif}}"
            + $"div{{max-width:640px;padding:24px}}h1{{font-size:22px;margin:0 0 12px}}pre{{white-space:pre-wrap;color:{MutedCss};font:13px Consolas,monospace;max-height:50vh;overflow:auto}}"
            + $"button{{margin-top:12px;padding:8px 20px;border:0;border-radius:18px;background:{AccentCss};color:{OnAccentCss};font:600 14px 'Segoe UI';cursor:pointer}}"
            + "</style></head><body>" + WindowChrome.PageCaption(WindowTitle, TextCss, MutedCss, "#d8452b") + $"<div><h1>{WebUtility.HtmlEncode(title)}</h1>{body}</div></body></html>";
    }
}
