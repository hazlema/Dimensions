// Dimensions — right-click any window's title bar to send it to another virtual desktop.
//
// The thing Windows forgot to ship: a title-bar gesture for "move this window to
// Desktop N". This is a background tray app. It installs a global low-level mouse
// hook, watches for a right-click that lands on a window's caption (title bar),
// swallows the native caption menu, and shows our own "Move to <desktop>" menu.
//
// Virtual-desktop plumbing comes from MScholtes/VirtualDesktop (VirtualDesktop11-24H2.cs),
// whose Desktop.MoveWindow() already handles foreign-process windows.
//
// Written to compile with the in-box .NET Framework compiler (C# 5 dialect):
//   Framework64\v4.0.30319\csc.exe  — see build.ps1.

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using VirtualDesktop;

namespace Dimensions
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool createdNew;
            // Single-instance: a second launch just bows out quietly.
            using (Mutex mtx = new Mutex(true, "Dimensions.SingleInstance.4f1c2a90", out createdNew))
            {
                if (!createdNew) return;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try
                {
                    Application.Run(new DimensionsContext());
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Dimensions failed to start:\n\n" + ex,
                        "Dimensions", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                GC.KeepAlive(mtx);
            }
        }
    }

    // The whole app lives here: tray icon for exit, a hidden message window to
    // host the popup, and the global mouse hook.
    internal sealed class DimensionsContext : ApplicationContext
    {
        // --- Win32 -----------------------------------------------------------
        private const int WH_MOUSE_LL = 14;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_NCHITTEST = 0x0084;
        private const int HTCAPTION = 2;
        private const uint GA_ROOT = 2;
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT p);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        // --- State -----------------------------------------------------------
        private readonly NotifyIcon _tray;
        private readonly MenuHostWindow _host;
        private readonly LowLevelMouseProc _hookProc; // keep a strong ref; the delegate is called from native code
        private IntPtr _hookHandle = IntPtr.Zero;
        private readonly uint _ownProcessId;

        // The window armed by a right-button-down over a caption, consumed at button-up.
        private IntPtr _armedHwnd = IntPtr.Zero;
        private IntPtr _targetHwnd = IntPtr.Zero;
        private ContextMenuStrip _liveMenu;

        public DimensionsContext()
        {
            _ownProcessId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

            _host = new MenuHostWindow();
            _host.ShowMenuRequested += BuildAndShowMenu;

            _tray = new NotifyIcon();
            _tray.Icon = LoadAppIcon();
            _tray.Text = "Dimensions — right-click a title bar";
            _tray.Visible = true;

            ContextMenuStrip trayMenu = new ContextMenuStrip();
            ToolStripMenuItem about = new ToolStripMenuItem("Dimensions");
            about.Enabled = false;
            trayMenu.Items.Add(about);
            trayMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem exit = new ToolStripMenuItem("Exit");
            exit.Click += delegate { ExitThread(); };
            trayMenu.Items.Add(exit);
            _tray.ContextMenuStrip = trayMenu;

            _hookProc = HookCallback;
            _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(null), 0);
            if (_hookHandle == IntPtr.Zero)
            {
                MessageBox.Show("Dimensions couldn't install its mouse hook (error " +
                    Marshal.GetLastWin32Error() + "). The title-bar gesture won't work.",
                    "Dimensions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // Runs on the UI thread (the one pumping messages). Must stay fast and must
        // never show the menu inline — that would block the entire mouse input chain.
        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = (int)wParam;
                if (msg == WM_RBUTTONDOWN)
                {
                    MSLLHOOKSTRUCT data = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    IntPtr caption = CaptionWindowAt(data.pt);
                    if (caption != IntPtr.Zero)
                    {
                        _armedHwnd = caption;
                        return (IntPtr)1; // swallow the down so the target never enters a right-drag state
                    }
                    _armedHwnd = IntPtr.Zero;
                }
                else if (msg == WM_RBUTTONUP)
                {
                    if (_armedHwnd != IntPtr.Zero)
                    {
                        _targetHwnd = _armedHwnd;
                        _armedHwnd = IntPtr.Zero;
                        // Defer to a posted message: the native caption menu never fires
                        // (we swallowed the up), and our menu opens off the hook stack.
                        _host.RequestMenu();
                        return (IntPtr)1; // swallow the up -> suppress Windows' own caption menu
                    }
                }
            }
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        // Returns the top-level window if the point sits on its caption, else IntPtr.Zero.
        private IntPtr CaptionWindowAt(POINT pt)
        {
            IntPtr child = WindowFromPoint(pt);
            if (child == IntPtr.Zero) return IntPtr.Zero;

            IntPtr root = GetAncestor(child, GA_ROOT);
            if (root == IntPtr.Zero) return IntPtr.Zero;

            uint pid;
            GetWindowThreadProcessId(root, out pid);
            if (pid == _ownProcessId) return IntPtr.Zero; // never act on our own windows

            IntPtr result;
            IntPtr lp = (IntPtr)(((pt.y & 0xFFFF) << 16) | (pt.x & 0xFFFF));
            IntPtr ok = SendMessageTimeout(root, WM_NCHITTEST, IntPtr.Zero, lp, SMTO_ABORTIFHUNG, 60, out result);
            if (ok == IntPtr.Zero) return IntPtr.Zero; // window hung / didn't answer in time

            return ((int)result == HTCAPTION) ? root : IntPtr.Zero;
        }

        // Runs on the UI thread, off the hook stack. Safe to show a menu and call COM.
        private void BuildAndShowMenu()
        {
            IntPtr hwnd = _targetHwnd;
            if (hwnd == IntPtr.Zero) return;

            int count;
            int currentForWindow;
            try
            {
                count = Desktop.Count;
                currentForWindow = Desktop.FromDesktop(Desktop.FromWindow(hwnd));
            }
            catch (Exception ex)
            {
                Notify("Couldn't read the virtual desktops: " + ex.Message);
                return;
            }

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;

            ToolStripMenuItem header = new ToolStripMenuItem("Move “" + Ellipsize(WindowTitle(hwnd), 40) + "” to…");
            header.Enabled = false;
            menu.Items.Add(header);
            menu.Items.Add(new ToolStripSeparator());

            for (int i = 0; i < count; i++)
            {
                ToolStripMenuItem item = new ToolStripMenuItem(DesktopLabel(i));
                item.Tag = i;
                if (i == currentForWindow)
                {
                    item.Checked = true;
                    item.Enabled = false; // already here
                }
                item.Click += OnPickDesktop;
                menu.Items.Add(item);
            }

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem create = new ToolStripMenuItem("New desktop → move here");
            create.Click += OnPickNewDesktop;
            menu.Items.Add(create);

            // Dispose AFTER the close/reparent teardown finishes — disposing inside the
            // Closed handler itself leaves the framework touching a dead ContextMenuStrip.
            menu.Closed += delegate(object s, ToolStripDropDownClosedEventArgs e)
            {
                ContextMenuStrip m = (ContextMenuStrip)s;
                if (_liveMenu == m) _liveMenu = null;
                m.BeginInvoke((MethodInvoker)delegate { m.Dispose(); });
            };
            _liveMenu = menu;

            // The owning window must be foreground for the popup to dismiss on click-away.
            SetForegroundWindow(_host.Handle);
            menu.Show(Cursor.Position);
        }

        private void OnPickDesktop(object sender, EventArgs e)
        {
            int index = (int)((ToolStripMenuItem)sender).Tag;
            MoveTargetTo(delegate { return Desktop.FromIndex(index); }, DesktopLabel(index));
        }

        private void OnPickNewDesktop(object sender, EventArgs e)
        {
            MoveTargetTo(delegate { return Desktop.Create(); }, "the new desktop");
        }

        private delegate Desktop DesktopSource();

        private void MoveTargetTo(DesktopSource source, string where)
        {
            IntPtr hwnd = _targetHwnd;
            if (hwnd == IntPtr.Zero) return;
            try
            {
                source().MoveWindow(hwnd);
            }
            catch (Exception ex)
            {
                Notify("Couldn't move “" + WindowTitle(hwnd) + "” to " + where + ".\n" + ex.Message);
            }
        }

        // Reuse the executable's own embedded icon for the tray; fall back if unavailable.
        private static Icon LoadAppIcon()
        {
            try
            {
                Icon ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null) return ico;
            }
            catch { /* ignore and fall back */ }
            return SystemIcons.Application;
        }

        private static string DesktopLabel(int index)
        {
            try
            {
                if (Desktop.HasDesktopNameFromIndex(index))
                {
                    string name = Desktop.DesktopNameFromIndex(index);
                    if (!string.IsNullOrEmpty(name)) return name;
                }
            }
            catch { /* fall through to the generic label */ }
            return "Desktop " + (index + 1);
        }

        private static string WindowTitle(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, sb.Capacity);
            string t = sb.ToString();
            return string.IsNullOrEmpty(t) ? "this window" : t;
        }

        private static string Ellipsize(string s, int max)
        {
            if (s == null) return "";
            if (s.Length <= max) return s;
            return s.Substring(0, max - 1) + "…";
        }

        private void Notify(string message)
        {
            _tray.BalloonTipTitle = "Dimensions";
            _tray.BalloonTipText = message;
            _tray.ShowBalloonTip(4000);
        }

        protected override void ExitThreadCore()
        {
            if (_hookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
            if (_host != null) _host.DestroyHandle();
            base.ExitThreadCore();
        }
    }

    // A never-visible window whose only job is to receive the "show the menu now"
    // message that the hook posts, so the menu opens on the UI thread, off the hook.
    internal sealed class MenuHostWindow : NativeWindow
    {
        private const int WM_SHOWMENU = 0x0400 + 0x21; // WM_APP + 0x21

        public event Action ShowMenuRequested;

        public MenuHostWindow()
        {
            CreateParams cp = new CreateParams();
            cp.Caption = "DimensionsMenuHost";
            cp.X = -2000;
            cp.Y = -2000;
            cp.Width = 1;
            cp.Height = 1;
            cp.Style = unchecked((int)0x80000000); // WS_POPUP
            CreateHandle(cp);
        }

        public void RequestMenu()
        {
            PostMessage(Handle, WM_SHOWMENU, IntPtr.Zero, IntPtr.Zero);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SHOWMENU)
            {
                Action h = ShowMenuRequested;
                if (h != null) h();
                return;
            }
            base.WndProc(ref m);
        }

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
    }
}
