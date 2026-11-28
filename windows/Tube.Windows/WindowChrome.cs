using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Core;

namespace Tube.Windows;

/// <summary>
/// Frameless window (Zen-style): no native title bar, the page draws its own caption buttons
/// (transit-ui WindowControls) while the window keeps the DWM shadow, the rounded Win11 corners,
/// the resize borders, Aero Snap and the Snap Layouts flyout of the maximize button.
///
/// How (shared by Terminal, Tube and Line; documented in each CLAUDE.md, "Frameless window"):
/// - WM_NCCALCSIZE drops only the caption: the left/right/bottom frame stays non-client (native
///   resize there, invisible on Win11), the client starts at the window's top edge. Maximized, the
///   top is inset by the frame thickness so nothing is cut off screen.
/// - The WebView2 is a child HWND (owned by another process) covering the whole client, so the
///   form never sees WM_NCHITTEST over the page. A transparent child window (the overlay:
///   WS_EX_LAYERED | WS_EX_NOREDIRECTIONBITMAP, nothing painted, the technique Windows Terminal
///   uses for its drag bar) sits above the WebView2, clipped by a window region to exactly the
///   rects the page reports plus a top resize strip. It answers WM_NCHITTEST itself (HTCAPTION,
///   HTMINBUTTON, HTMAXBUTTON, HTCLOSE, HTTOP*) and forwards the non-client mouse messages to the
///   form, so DefWindowProc does the dragging, Aero Snap, double-click maximize and the system
///   menu. Snap Layouts: the forwarded WM_NCMOUSEMOVE with HTMAXBUTTON makes the form's
///   DefWindowProc start the flyout; the WM_NCMOUSELEAVE it then gets at once (the mouse is over
///   the overlay) is swallowed while the overlay still has the mouse. Measured on Windows 11:
///   DwmExtendFrameIntoClientArea must NOT be used, it stops the flyout (the kept frames already
///   give the shadow and border). The button clicks themselves never reach DefWindowProc (it would
///   draw the classic buttons): the overlay sends SC_MINIMIZE / SC_MAXIMIZE / SC_RESTORE / SC_CLOSE.
///   (WebView2's own `app-region: drag` support only covers dragging, not the caption buttons.)
/// - The page posts {type:'chrome', drag:[[x,y,w,h]...], min, max, close} in physical pixels
///   relative to the WebView2 (= the form's client), and 'window:min|max|close'. The host posts
///   'window-state:normal|max|fullscreen', 'window-active:1|0' and, because the overlay takes the
///   mouse over the buttons, 'window-hover:min|max|close|' and 'window-press:...|' for their looks.
/// </summary>
public sealed class WindowChrome
{
    /// <summary>The form's base WndProc (base.WndProc), for the default handling first.</summary>
    public delegate void BaseWndProc(ref Message m);

    readonly Form form;
    readonly Func<CoreWebView2?> core;
    Overlay? overlay;
    Rectangle[] drag = [];
    Rectangle min, max, close;
    string hover = "", press = "", sentState = "";
    bool fullscreen;

    public WindowChrome(Form form, Func<CoreWebView2?> core)
    {
        this.form = form;
        this.core = core;
    }

    /// <summary>The window covers the screen (F11, player / reader fullscreen): no overlay, the page hides its controls.</summary>
    public bool Fullscreen
    {
        get => fullscreen;
        set
        {
            fullscreen = value;
            UpdateOverlay();
            SendState(true);
        }
    }

    // ---- form side --------------------------------------------------------------------------

    /// <summary>Call from OnHandleCreated: corners, dark border, the frame change and the overlay.</summary>
    public void HandleCreated()
    {
        var h = form.Handle;
        int round = Native.DWMWCP_ROUND, dark = 1;
        Native.DwmSetWindowAttribute(h, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        Native.DwmSetWindowAttribute(h, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        // No DwmExtendFrameIntoClientArea: the kept side and bottom frames already give the DWM
        // shadow and border, and an extended frame stops Windows 11 from showing Snap Layouts on
        // our HTMAXBUTTON (measured).
        overlay?.DestroyHandle();
        overlay = new Overlay(this);
        try { overlay.Create(h); }
        catch (Win32Exception) { overlay = null; /* no overlay: the window still resizes on its sides and closes from the page */ }
        // Recompute the non-client area with the WM_NCCALCSIZE below.
        Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_FRAMECHANGED | Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        UpdateOverlay();
    }

    /// <summary>Puts the overlay above the WebView2 again (call once the WebView2 exists).</summary>
    public void BringOverlayToTop() => UpdateOverlay();

    /// <summary>Call first in the form's WndProc; true when the message was handled.</summary>
    public bool WndProc(ref Message m, BaseWndProc callBase)
    {
        switch (m.Msg)
        {
            case Native.WM_NCCALCSIZE when m.WParam != IntPtr.Zero && !fullscreen && form.FormBorderStyle != FormBorderStyle.None:
            {
                var p = Marshal.PtrToStructure<Native.NCCALCSIZE_PARAMS>(m.LParam);
                var top = p.rgrc0.top;
                callBase(ref m); // the default client rect, with caption and frame
                p = Marshal.PtrToStructure<Native.NCCALCSIZE_PARAMS>(m.LParam);
                // No caption, no top frame. Maximized, the window hangs past the screen edge by the frame.
                p.rgrc0.top = top + (Native.IsZoomed(form.Handle) ? ResizeHandle() : 0);
                Marshal.StructureToPtr(p, m.LParam, false);
                m.Result = IntPtr.Zero;
                return true;
            }
            case Native.WM_NCHITTEST when !fullscreen:
            {
                // Over the form itself (the page is not up yet, or the top pixel row): the top resize edge.
                callBase(ref m);
                if ((int)m.Result == Native.HTCLIENT)
                {
                    var pt = form.PointToClient(ScreenPoint(m.LParam));
                    var hit = HitTest(pt);
                    if (hit != Native.HTNOWHERE) m.Result = hit;
                }
                return true;
            }
            case Native.WM_NCMOUSELEAVE when hover.Length > 0:
                // The overlay forwards its non-client mouse moves (HTMAXBUTTON included: that is what
                // starts Snap Layouts) to the form's DefWindowProc, which tracks the hover for the form
                // and gets a leave at once, as the mouse is over the overlay. Swallowed while the overlay
                // still has the mouse, so the hover survives; the overlay forwards the real leave.
                m.Result = IntPtr.Zero;
                return true;
            case Native.WM_ACTIVATE:
                Post("window-active:" + (((long)m.WParam & 0xFFFF) != 0 ? "1" : "0"));
                return false;
            case Native.WM_SIZE:
                UpdateOverlay();
                SendState(false);
                return false;
            case Native.WM_DPICHANGED:
                UpdateOverlay(); // the page reports new rects after its own resize
                return false;
        }
        return false;
    }

    /// <summary>
    /// A message from the page. Handles 'window:*' and {type:'chrome'}; returns false for anything
    /// else so the caller's own handling runs.
    /// </summary>
    public bool OnWebMessage(string json)
    {
        switch (json)
        {
            case "\"window:min\"": SysCommand(Native.SC_MINIMIZE); return true;
            case "\"window:max\"": SysCommand(Native.IsZoomed(form.Handle) ? Native.SC_RESTORE : Native.SC_MAXIMIZE); return true;
            case "\"window:close\"": SysCommand(Native.SC_CLOSE); return true;
            case "\"window:hello\"":
                // The page just mounted its controls: tell it everything.
                SendState(true);
                Post("window-active:" + (Form.ActiveForm == form ? "1" : "0"));
                return true;
        }
        if (!json.StartsWith('{') || !json.Contains("\"chrome\"", StringComparison.Ordinal)) return false;
        ChromeRects? r;
        try { r = JsonSerializer.Deserialize(json, ChromeJson.Default.ChromeRects); }
        catch (JsonException) { return true; }
        if (r is null || r.Type != "chrome") return false;
        drag = (r.Drag ?? []).Select(ToRect).Where(x => !x.IsEmpty).ToArray();
        min = ToRect(r.Min);
        max = ToRect(r.Max);
        close = ToRect(r.Close);
        UpdateOverlay();
        return true;
    }

    /// <summary>The page went away (navigation): its rects are stale until the next one reports.</summary>
    public void Reset()
    {
        drag = [];
        min = max = close = Rectangle.Empty;
        hover = press = "";
        UpdateOverlay();
    }

    static Rectangle ToRect(int[]? a) => a is { Length: 4 } && a[2] > 0 && a[3] > 0 ? new Rectangle(a[0], a[1], a[2], a[3]) : Rectangle.Empty;

    void SysCommand(int sc) => Native.PostMessage(form.Handle, Native.WM_SYSCOMMAND, sc, IntPtr.Zero);

    void SendState(bool force)
    {
        var s = fullscreen ? "fullscreen" : form.WindowState == FormWindowState.Maximized ? "max" : "normal";
        if (!force && s == sentState) return;
        sentState = s;
        Post("window-state:" + s);
    }

    void Post(string msg)
    {
        try { core()?.PostWebMessageAsString(msg); } catch { /* page not ready */ }
    }

    /// <summary>The resize border thickness at the window's DPI (the frame plus its padding).</summary>
    int ResizeHandle()
    {
        var dpi = Native.GetDpiForWindow(form.Handle);
        if (dpi == 0) dpi = 96;
        return Native.GetSystemMetricsForDpi(Native.SM_CYSIZEFRAME, dpi) + Native.GetSystemMetricsForDpi(Native.SM_CXPADDEDBORDER, dpi);
    }

    static Point ScreenPoint(IntPtr lParam)
    {
        var v = (long)lParam;
        return new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    /// <summary>What a client point (physical px) is: a caption button, the top resize edge, the drag region, or HTNOWHERE.</summary>
    int HitTest(Point p)
    {
        if (fullscreen) return Native.HTNOWHERE;
        var maximized = Native.IsZoomed(form.Handle);
        var edge = ResizeHandle();
        if (!maximized && p.Y >= 0 && p.Y < edge)
        {
            var w = form.ClientSize.Width;
            if (p.X < edge * 2) return Native.HTTOPLEFT;
            if (p.X >= w - edge * 2) return Native.HTTOPRIGHT;
            return Native.HTTOP;
        }
        if (close.Contains(p)) return Native.HTCLOSE;
        if (max.Contains(p)) return Native.HTMAXBUTTON;
        if (min.Contains(p)) return Native.HTMINBUTTON;
        foreach (var r in drag) if (r.Contains(p)) return Native.HTCAPTION;
        return Native.HTNOWHERE;
    }

    /// <summary>Sizes the overlay to the client, clips it to the reported rects (+ the top resize strip) and keeps it on top.</summary>
    void UpdateOverlay()
    {
        if (overlay is null || overlay.Handle == IntPtr.Zero || !form.IsHandleCreated) return;
        var size = form.ClientSize;
        var rects = new List<Rectangle>();
        if (!fullscreen)
        {
            if (!Native.IsZoomed(form.Handle)) rects.Add(new Rectangle(0, 0, size.Width, ResizeHandle()));
            rects.AddRange(drag);
            foreach (var b in new[] { min, max, close }) if (!b.IsEmpty) rects.Add(b);
        }
        var rgn = Native.CreateRectRgn(0, 0, 0, 0);
        foreach (var r in rects)
        {
            var part = Native.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
            Native.CombineRgn(rgn, rgn, part, Native.RGN_OR);
            Native.DeleteObject(part);
        }
        // The system owns the region from here on (SetWindowRgn).
        if (Native.SetWindowRgn(overlay.Handle, rgn, false) == 0) Native.DeleteObject(rgn);
        var flags = Native.SWP_NOACTIVATE | (rects.Count > 0 ? Native.SWP_SHOWWINDOW : Native.SWP_HIDEWINDOW);
        Native.SetWindowPos(overlay.Handle, Native.HWND_TOP, 0, 0, size.Width, size.Height, flags);
    }

    /// <summary>
    /// The caption for the host's own pages (connecting, the retry page): a draggable top bar with
    /// the app name and the same min / max / close buttons and messages as transit-ui's
    /// WindowControls, so a frameless window without a server is still movable and closable.
    /// Insert it at the start of the page's body.
    /// </summary>
    public static string PageCaption(string title, string text, string muted, string danger) => """
        <style>
        #wc{position:fixed;top:0;left:0;right:0;height:36px;display:flex;align-items:center;justify-content:space-between;font:600 13px 'Segoe UI',sans-serif;color:MUTED;user-select:none}
        #wc,#wcg{max-width:none;padding:0}#wc>span{padding-left:14px}
        #wcg{display:flex;height:100%}
        #wcg button{width:46px;height:100%;border:0;margin:0;padding:0;background:transparent;color:TEXT;cursor:default;display:flex;align-items:center;justify-content:center}
        #wcg button.h{background:rgba(255,255,255,.1)}#wcg button.p{background:rgba(255,255,255,.18)}
        #wcg button.wc-close.h,#wcg button.wc-close.p{background:DANGER;color:#fff}
        html.inactive #wcg button{opacity:.5}
        #wcg svg{width:10px;height:10px;fill:none;stroke:currentColor;stroke-width:1}
        </style>
        <div id="wc"><span>TITLE</span><div id="wcg">
        <button class="wc-min" aria-label="Minimize" onclick="chrome.webview.postMessage('window:min')"><svg viewBox="0 0 10 10"><path d="M0 5.5h10"/></svg></button>
        <button class="wc-max" aria-label="Maximize" onclick="chrome.webview.postMessage('window:max')"><svg viewBox="0 0 10 10"><path id="wcmax" d="M.5 .5h9v9h-9z"/></svg></button>
        <button class="wc-close" aria-label="Close" onclick="chrome.webview.postMessage('window:close')"><svg viewBox="0 0 10 10"><path d="M0 0l10 10M10 0L0 10"/></svg></button>
        </div></div>
        <script>
        (function(){var w=window.chrome&&chrome.webview;if(!w)return;var g=document.getElementById('wcg'),bar=document.getElementById('wc');
        function px(v){return Math.round(v*devicePixelRatio)}
        function R(e){var r=e.getBoundingClientRect(),x=px(r.left),y=px(r.top);return[x,y,px(r.right)-x,px(r.bottom)-y]}
        function send(){var r=g.getBoundingClientRect();w.postMessage({type:'chrome',drag:[[0,0,px(r.left),px(bar.offsetHeight)]],min:R(g.children[0]),max:R(g.children[1]),close:R(g.children[2])})}
        function mark(c,n){for(var i=0;i<3;i++){var b=g.children[i];b.classList.toggle(c,!!n&&b.className.indexOf('wc-'+n)>=0)}}
        w.addEventListener('message',function(e){var m=String(e.data),v=m.slice(m.indexOf(':')+1);
        if(m.indexOf('window-hover:')==0)mark('h',v);else if(m.indexOf('window-press:')==0)mark('p',v);
        else if(m.indexOf('window-active:')==0)document.documentElement.classList.toggle('inactive',v=='0');
        else if(m.indexOf('window-state:')==0){document.getElementById('wcmax').setAttribute('d',v=='max'?'M2.5 .5h7v7M.5 2.5h7v7h-7z':'M.5 .5h9v9h-9z');g.children[1].setAttribute('aria-label',v=='max'?'Restore':'Maximize')}});
        addEventListener('resize',send);send();w.postMessage('window:hello')})();
        </script>
        """.Replace("TITLE", System.Net.WebUtility.HtmlEncode(title)).Replace("TEXT", text).Replace("MUTED", muted).Replace("DANGER", danger);

    // ---- overlay side -----------------------------------------------------------------------

    static string ButtonName(int hit) => hit switch
    {
        Native.HTMINBUTTON => "min",
        Native.HTMAXBUTTON => "max",
        Native.HTCLOSE => "close",
        _ => "",
    };

    void SetHover(string h)
    {
        if (h == hover) return;
        hover = h;
        if (h.Length == 0 && press.Length > 0) { press = ""; Post("window-press:"); }
        Post("window-hover:" + h);
    }

    void SetPress(string p)
    {
        if (p == press) return;
        press = p;
        Post("window-press:" + p);
    }

    IntPtr Forward(ref Message m) => Native.SendMessage(form.Handle, m.Msg, m.WParam, m.LParam);

    /// <summary>The overlay's messages: hit testing and the non-client mouse, forwarded to the form.</summary>
    bool OverlayMessage(ref Message m)
    {
        switch (m.Msg)
        {
            case Native.WM_NCHITTEST:
            {
                var hit = HitTest(form.PointToClient(ScreenPoint(m.LParam)));
                m.Result = hit == Native.HTNOWHERE ? Native.HTTRANSPARENT : hit;
                return true;
            }
            case Native.WM_NCMOUSEMOVE:
            {
                var tme = new Native.TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<Native.TRACKMOUSEEVENT>(), dwFlags = Native.TME_LEAVE | Native.TME_NONCLIENT, hwndTrack = m.HWnd };
                Native.TrackMouseEvent(ref tme);
                var name = ButtonName((int)m.WParam);
                SetHover(name);
                if (name.Length > 0 && press.Length > 0 && press != name) SetPress("");
                // Over a caption button: not to DefWindowProc (it would hot-track the classic buttons).
                // The Snap Layouts flyout comes from the HTMAXBUTTON hit test alone.
                m.Result = Forward(ref m);
                return true;
            }
            case Native.WM_NCMOUSELEAVE:
                SetHover("");
                m.Result = Forward(ref m);
                return true;
            case Native.WM_NCLBUTTONDOWN:
            case Native.WM_NCLBUTTONDBLCLK:
            {
                var name = ButtonName((int)m.WParam);
                if (name.Length > 0)
                {
                    // Never to DefWindowProc: it would draw and track the classic caption buttons.
                    SetPress(name);
                    m.Result = IntPtr.Zero;
                    return true;
                }
                m.Result = Forward(ref m); // HTCAPTION: move loop, Aero Snap, double-click maximize; HTTOP*: resize
                return true;
            }
            case Native.WM_NCLBUTTONUP:
            {
                var name = ButtonName((int)m.WParam);
                if (name.Length > 0)
                {
                    var was = press;
                    SetPress("");
                    if (was == name)
                    {
                        SetHover("");
                        SysCommand(name == "min" ? Native.SC_MINIMIZE : name == "close" ? Native.SC_CLOSE : Native.IsZoomed(form.Handle) ? Native.SC_RESTORE : Native.SC_MAXIMIZE);
                    }
                    m.Result = IntPtr.Zero;
                    return true;
                }
                m.Result = Forward(ref m);
                return true;
            }
            case Native.WM_NCRBUTTONDOWN:
            case Native.WM_NCRBUTTONUP:
            case Native.WM_NCMBUTTONDOWN:
            case Native.WM_NCMBUTTONUP:
                m.Result = Forward(ref m); // right-click on the caption: the system menu
                return true;
            case Native.WM_MOUSEACTIVATE:
                m.Result = Native.MA_NOACTIVATE; // the form activates itself through the forwarded messages
                return true;
        }
        return false;
    }

    sealed class Overlay(WindowChrome owner) : NativeWindow
    {
        public void Create(IntPtr parent)
        {
            CreateHandle(new CreateParams
            {
                Caption = "",
                Parent = parent,
                Style = Native.WS_CHILD | Native.WS_CLIPSIBLINGS,
                // Layered without a redirection bitmap: never painted, still hit-tested inside its region.
                ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_NOREDIRECTIONBITMAP | Native.WS_EX_NOACTIVATE,
            });
            // A layered window takes part in hit testing only once its layering is set.
            Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LWA_ALPHA);
        }

        protected override void WndProc(ref Message m)
        {
            if (!owner.OverlayMessage(ref m)) base.WndProc(ref m);
        }
    }
}

/// <summary>{type:'chrome', drag:[[x,y,w,h]...], min:[x,y,w,h], max, close} from the page (physical px).</summary>
public sealed class ChromeRects
{
    public string Type { get; set; } = "";
    public int[][]? Drag { get; set; }
    public int[]? Min { get; set; }
    public int[]? Max { get; set; }
    public int[]? Close { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ChromeRects))]
internal partial class ChromeJson : JsonSerializerContext;

static class Native
{
    public const int WM_SIZE = 0x0005, WM_ACTIVATE = 0x0006, WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084, WM_MOUSEACTIVATE = 0x0021;
    public const int WM_NCMOUSEMOVE = 0x00A0, WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONUP = 0x00A2, WM_NCLBUTTONDBLCLK = 0x00A3;
    public const int WM_NCRBUTTONDOWN = 0x00A4, WM_NCRBUTTONUP = 0x00A5, WM_NCMBUTTONDOWN = 0x00A7, WM_NCMBUTTONUP = 0x00A8;
    public const int WM_NCMOUSEHOVER = 0x02A0, WM_NCMOUSELEAVE = 0x02A2, WM_SYSCOMMAND = 0x0112, WM_DPICHANGED = 0x02E0;
    public const int SC_MINIMIZE = 0xF020, SC_MAXIMIZE = 0xF030, SC_CLOSE = 0xF060, SC_RESTORE = 0xF120;
    public const int HTTRANSPARENT = -1, HTNOWHERE = 0, HTCLIENT = 1, HTCAPTION = 2, HTMINBUTTON = 8, HTMAXBUTTON = 9;
    public const int HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTCLOSE = 20;
    public const int MA_NOACTIVATE = 3;
    public const int WS_CHILD = 0x40000000, WS_CLIPSIBLINGS = 0x04000000;
    public const int WS_EX_LAYERED = 0x00080000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000, WS_EX_NOACTIVATE = 0x08000000;
    public const int SM_CYSIZEFRAME = 33, SM_CXPADDEDBORDER = 92;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20, SWP_SHOWWINDOW = 0x40, SWP_HIDEWINDOW = 0x80;
    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public const int RGN_OR = 2;
    public const uint LWA_ALPHA = 0x2;
    public const uint TME_HOVER = 0x1, TME_LEAVE = 0x2, TME_NONCLIENT = 0x10;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct NCCALCSIZE_PARAMS { public RECT rgrc0, rgrc1, rgrc2; public IntPtr lppos; }

    [StructLayout(LayoutKind.Sequential)]
    public struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hwnd, IntPtr rgn, bool redraw);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, int msg, int wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT tme);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] public static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
}
