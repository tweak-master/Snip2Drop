using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Snip2Drop
{
    internal static class Program
    {
        private const string AppVersion = "1.2.0";
        private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Snip2Drop";
        private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        private const int WM_DESTROY = 0x0002;
        private const int WM_COMMAND = 0x0111;
        private const int WM_TIMER = 0x0113;
        private const int WM_CTLCOLORSTATIC = 0x0138;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_CLIPBOARDUPDATE = 0x031D;
        private const int WM_TRAYICON = 0x8001;
        private const int WM_APP_START_QUEUE = 0x8002;
        private const int WM_SETFONT = 0x0030;

        private const uint NIF_MESSAGE = 0x01;
        private const uint NIF_ICON = 0x02;
        private const uint NIF_TIP = 0x04;
        private const uint NIF_INFO = 0x10;
        private const uint NIM_ADD = 0x00;
        private const uint NIM_MODIFY = 0x01;
        private const uint NIM_DELETE = 0x02;
        private const uint NIIF_INFO = 0x01;
        private const uint NIIF_ERROR = 0x03;

        private const uint MF_STRING = 0x0000;
        private const uint MF_SEPARATOR = 0x0800;
        private const uint MF_CHECKED = 0x0008;
        private const uint MF_UNCHECKED = 0x0000;
        private const uint TPM_RIGHTBUTTON = 0x0002;
        private const uint TPM_BOTTOMALIGN = 0x0020;

        private const uint WS_OVERLAPPED = 0x00000000;
        private const uint WS_CAPTION = 0x00C00000;
        private const uint WS_SYSMENU = 0x00080000;
        private const uint WS_VISIBLE = 0x10000000;
        private const uint WS_CHILD = 0x40000000;
        private const uint WS_TABSTOP = 0x00010000;
        private const uint WS_BORDER = 0x00800000;
        private const uint WS_EX_CLIENTEDGE = 0x00000200;

        private const uint BS_PUSHBUTTON = 0x00000000;
        private const uint BS_DEFPUSHBUTTON = 0x00000001;
        private const uint BS_AUTOCHECKBOX = 0x00000003;
        private const uint BS_GROUPBOX = 0x00000007;
        private const uint BS_AUTORADIOBUTTON = 0x00000009;
        private const uint SS_NOPREFIX = 0x00000080;
        private const uint ES_AUTOHSCROLL = 0x0080;
        private const int BM_GETCHECK = 0x00F0;
        private const int BM_SETCHECK = 0x00F1;
        private const int BST_CHECKED = 1;

        private const uint MB_YESNO = 0x00000004;
        private const uint MB_OK = 0x00000000;
        private const uint MB_ICONINFORMATION = 0x00000040;
        private const uint MB_ICONQUESTION = 0x00000020;
        private const int IDYES = 6;

        private const uint CF_BITMAP = 2;
        private const uint CF_DIB = 8;
        private const uint CF_HDROP = 15;
        private const uint CF_DIBV5 = 17;
        private const uint GHND = 0x0042;

        private const int IDM_ENABLED = 1001;
        private const int IDM_STARTUP = 1002;
        private const int IDM_NOTIFY_STARTUP = 1003;
        private const int IDM_NOTIFY_SILENT = 1004;
        private const int IDM_NOTIFY_ALL = 1005;
        private const int IDM_CLIP_FILEONLY = 1006;
        private const int IDM_CLIP_FILEANDIMAGE = 1007;
        private const int IDM_FILTER_SMART = 1008;
        private const int IDM_FILTER_ALL = 1009;
        private const int IDM_OPEN_FOLDER = 1010;
        private const int IDM_SET_FOLDER = 1011;
        private const int IDM_RESET_FOLDER = 1012;
        private const int IDM_DIAG_LOG = 1013;
        private const int IDM_OPEN_LOG = 1014;
        private const int IDM_UNINSTALL = 1015;
        private const int IDM_EXIT = 1016;

        private const int IDC_PATH_EDIT = 2001;
        private const int IDC_BROWSE_BTN = 2002;
        private const int IDC_RADIO_INSTALL = 2003;
        private const int IDC_RADIO_PORTABLE = 2004;
        private const int IDC_CHK_STARTUP = 2005;
        private const int IDC_BTN_ACTION = 2006;
        private const int IDC_BTN_CANCEL = 2007;

        private static readonly IntPtr TIMER_QUEUE = (IntPtr)1;
        private static readonly IntPtr TIMER_TRIM = (IntPtr)2;

        private static Mutex _singleInstanceMutex;
        private static IntPtr _hwnd = IntPtr.Zero;
        private static IntPtr _hIcon = IntPtr.Zero;
        private static WndProcDelegate _wndProcDelegate;

        private static IntPtr _setupHwnd = IntPtr.Zero;
        private static IntPtr _hPathEdit = IntPtr.Zero;
        private static IntPtr _hRadioInstall = IntPtr.Zero;
        private static IntPtr _hRadioPortable = IntPtr.Zero;
        private static IntPtr _hChkStartup = IntPtr.Zero;
        private static IntPtr _hFont = IntPtr.Zero;
        private static IntPtr _hTitleFont = IntPtr.Zero;
        private static WndProcDelegate _setupProcDelegate;
        private static int _setupResult = 0; // 0 = cancel, 1 = installed & launched, 2 = run portable

        private static string _exePath;
        private static string _exeDir;
        private static string _defaultInstallDir;
        private static string _configFile;
        private static string _logDir;
        private static string _logFile;
        private static string _startupLnk;
        private static string _targetFolder;

        private static bool _isEnabled = true;
        private static string _notifyMode = "StartupOnly";
        private static string _clipboardMode = "FileOnly";
        private static string _filterMode = "Smart";
        private static bool _diagnosticLog = false;

        private static DateTime _startTimeUtc = DateTime.UtcNow;
        private static FileSystemWatcher _watcher;
        private static readonly object _sync = new object();
        private static readonly Dictionary<string, PendingItem> _pending = new Dictionary<string, PendingItem>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ProcessedItem> _processed = new Dictionary<string, ProcessedItem>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> _cancelled = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        private static long _lastImageClipTick = 0;
        private static long _lastSelfClipTick = 0;
        private static long _lastHandledTick = 0;
        private static List<string> _lastHandledFiles = new List<string>();
        private static bool _queueTimerRunning = false;

        private sealed class PendingItem
        {
            public long FirstTick;
            public long LastSize;
            public int StableCount;
            public string Sig;
        }

        private sealed class ProcessedItem
        {
            public string Sig;
            public long SeenTick;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            bool portableFlag = false;
            bool silentFlag = false;
            bool uninstallFlag = false;
            bool setupFlag = false;

            foreach (var a in args)
            {
                if (string.Equals(a, "--portable", StringComparison.OrdinalIgnoreCase)) portableFlag = true;
                if (string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase)) silentFlag = true;
                if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)) uninstallFlag = true;
                if (string.Equals(a, "--setup", StringComparison.OrdinalIgnoreCase)) setupFlag = true;
            }

            _exePath = Process.GetCurrentProcess().MainModule.FileName;
            _exeDir = Path.GetDirectoryName(_exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
            _defaultInstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Snip2Drop");
            _logDir = _defaultInstallDir;
            _logFile = Path.Combine(_logDir, "snip2drop.log");
            _startupLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Snip2Drop.lnk");

            if (uninstallFlag)
            {
                PerformUninstall(silentFlag);
                return 0;
            }

            bool createdNew;
            _singleInstanceMutex = new Mutex(true, @"Local\Snip2Drop_Native_Instance", out createdNew);
            if (!createdNew)
            {
                if (!silentFlag)
                {
                    MessageBox(IntPtr.Zero,
                        "Snip2Drop is already running in the background.\n\nLook for its icon in the system tray (click ^ near the clock) to configure or uninstall.",
                        "Snip2Drop", MB_OK | MB_ICONINFORMATION);
                }
                return 0;
            }

            string localIni = Path.Combine(_exeDir, "Snip2Drop.ini");
            bool isInstalledLocation = IsCurrentExeInstalled();
            if (setupFlag || (!portableFlag && !silentFlag && !isInstalledLocation && !File.Exists(localIni)))
            {
                int res = RunSetupWizard();
                if (res != 2) // 0 = cancelled, 1 = installed & launched externally
                    return 0;
            }

            _configFile = ResolveConfigPath();
            LoadSettings();
            _targetFolder = ResolveScreenshotsFolder();
            try { Directory.CreateDirectory(_targetFolder); } catch { }

            Log("Started native Snip2Drop | Target=" + _targetFolder + " | ClipboardMode=" + _clipboardMode + " | FilterMode=" + _filterMode);

            if (!CreateMessageWindow())
                return 1;

            AddTrayIcon();
            AddClipboardFormatListener(_hwnd);

            if (_isEnabled)
                StartWatcher();

            if (!silentFlag && _notifyMode != "Silent")
                ShowBalloon("Snip2Drop is active in the system tray.", false, false);

            SetTimer(_hwnd, TIMER_TRIM, 2000, IntPtr.Zero);

            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            Cleanup();
            return 0;
        }

        private static bool IsCurrentExeInstalled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(UninstallRegPath, false))
                {
                    if (key != null)
                    {
                        var loc = key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc) && string.Equals(_exeDir.TrimEnd('\\'), loc.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            catch { }
            return string.Equals(_exeDir.TrimEnd('\\'), _defaultInstallDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        private static int RunSetupWizard()
        {
            _setupResult = 0;
            _setupProcDelegate = SetupWndProc;
            IntPtr hInst = GetModuleHandle(null);
            _hIcon = LoadIcon(IntPtr.Zero, (IntPtr)32512);
            _hFont = CreateFont(-12, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
            _hTitleFont = CreateFont(-16, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

            string cls = "Snip2Drop_SetupWizard";
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                lpfnWndProc = _setupProcDelegate,
                hInstance = hInst,
                hIcon = _hIcon,
                hbrBackground = (IntPtr)6, // COLOR_WINDOW + 1
                lpszClassName = cls
            };
            RegisterClassEx(ref wc);

            int w = 520, h = 400;
            int sx = GetSystemMetrics(0);
            int sy = GetSystemMetrics(1);
            int x = (sx - w) / 2;
            int y = (sy - h) / 2;

            _setupHwnd = CreateWindowEx(0, cls, "Snip2Drop Setup (v" + AppVersion + ")",
                WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_VISIBLE,
                x, y, w, h, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

            if (_setupHwnd == IntPtr.Zero)
                return 0;

            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (!IsDialogMessage(_setupHwnd, ref msg))
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }

            if (_hFont != IntPtr.Zero) { DeleteObject(_hFont); _hFont = IntPtr.Zero; }
            if (_hTitleFont != IntPtr.Zero) { DeleteObject(_hTitleFont); _hTitleFont = IntPtr.Zero; }
            return _setupResult;
        }

        private static IntPtr SetupWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case 0x0001: // WM_CREATE
                    BuildSetupControls(hwnd);
                    return IntPtr.Zero;

                case WM_CTLCOLORSTATIC:
                    SetBkMode(wParam, 1); // TRANSPARENT
                    return GetSysColorBrush(5); // COLOR_WINDOW

                case WM_COMMAND:
                    int id = wParam.ToInt32() & 0xFFFF;
                    if (id == IDC_BROWSE_BTN)
                    {
                        string picked = BrowseFolder(hwnd, "Choose installation folder", GetControlText(_hPathEdit));
                        if (!string.IsNullOrEmpty(picked))
                            SetWindowText(_hPathEdit, picked);
                    }
                    else if (id == IDC_RADIO_INSTALL || id == IDC_RADIO_PORTABLE)
                    {
                        bool installMode = SendMessage(_hRadioInstall, BM_GETCHECK, IntPtr.Zero, IntPtr.Zero).ToInt32() == BST_CHECKED;
                        EnableWindow(_hPathEdit, installMode);
                        EnableWindow(GetDlgItem(hwnd, IDC_BROWSE_BTN), installMode);
                        EnableWindow(_hChkStartup, installMode);
                        SetWindowText(GetDlgItem(hwnd, IDC_BTN_ACTION), installMode ? "Install && Launch" : "Run Portable");
                    }
                    else if (id == IDC_BTN_ACTION)
                    {
                        bool installMode = SendMessage(_hRadioInstall, BM_GETCHECK, IntPtr.Zero, IntPtr.Zero).ToInt32() == BST_CHECKED;
                        if (!installMode)
                        {
                            _setupResult = 2;
                            DestroyWindow(hwnd);
                        }
                        else
                        {
                            string destDir = GetControlText(_hPathEdit).Trim().TrimEnd('\\');
                            bool runAtStartup = SendMessage(_hChkStartup, BM_GETCHECK, IntPtr.Zero, IntPtr.Zero).ToInt32() == BST_CHECKED;
                            if (InstallToDirectory(hwnd, destDir, runAtStartup))
                            {
                                _setupResult = 1;
                                DestroyWindow(hwnd);
                            }
                        }
                    }
                    else if (id == IDC_BTN_CANCEL)
                    {
                        _setupResult = 0;
                        DestroyWindow(hwnd);
                    }
                    return IntPtr.Zero;

                case WM_DESTROY:
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static void BuildSetupControls(IntPtr parent)
        {
            IntPtr hInst = GetModuleHandle(null);
            string detectedSs = ResolveScreenshotsFolder();

            IntPtr hTitle = CreateWindowEx(0, "STATIC", "Snip2Drop Setup", WS_CHILD | WS_VISIBLE | SS_NOPREFIX,
                22, 16, 460, 24, parent, IntPtr.Zero, hInst, IntPtr.Zero);
            if (_hTitleFont != IntPtr.Zero) SendMessage(hTitle, WM_SETFONT, _hTitleFont, (IntPtr)1);
            AddLabel(parent, hInst, "Paste Windows 11 screenshots as PNG files anywhere (Ctrl+V).", 22, 42, 460, 20);

            CreateControl("BUTTON", "Permissions & Privacy", WS_CHILD | WS_VISIBLE | BS_GROUPBOX,
                22, 70, 460, 82, parent, IntPtr.Zero, hInst);
            AddLabel(parent, hInst,
                "• Runs as Standard User (no Administrator rights needed)\r\n" +
                "• Watches: " + detectedSs + "\r\n" +
                "• Local clipboard & folder access only — zero network or telemetry",
                36, 92, 434, 54);

            CreateControl("BUTTON", "Installation", WS_CHILD | WS_VISIBLE | BS_GROUPBOX,
                22, 162, 460, 140, parent, IntPtr.Zero, hInst);

            _hRadioInstall = CreateControl("BUTTON", "Install to PC (shows in Windows Apps & BCUninstaller)",
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTORADIOBUTTON, 36, 186, 430, 22, parent, (IntPtr)IDC_RADIO_INSTALL, hInst);
            SendMessage(_hRadioInstall, BM_SETCHECK, (IntPtr)BST_CHECKED, IntPtr.Zero);

            AddLabel(parent, hInst, "Folder:", 54, 216, 52, 20);
            _hPathEdit = CreateWindowEx(WS_EX_CLIENTEDGE, "EDIT", _defaultInstallDir,
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL, 108, 213, 276, 24, parent, (IntPtr)IDC_PATH_EDIT, hInst, IntPtr.Zero);
            SendMessage(_hPathEdit, WM_SETFONT, _hFont, (IntPtr)1);

            CreateControl("BUTTON", "Browse...", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
                392, 212, 76, 25, parent, (IntPtr)IDC_BROWSE_BTN, hInst);

            _hChkStartup = CreateControl("BUTTON", "Launch automatically at Windows Startup",
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX, 54, 244, 410, 22, parent, (IntPtr)IDC_CHK_STARTUP, hInst);
            SendMessage(_hChkStartup, BM_SETCHECK, (IntPtr)BST_CHECKED, IntPtr.Zero);

            _hRadioPortable = CreateControl("BUTTON", "Run Portable (this session only, no installation)",
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTORADIOBUTTON, 36, 272, 430, 22, parent, (IntPtr)IDC_RADIO_PORTABLE, hInst);

            CreateControl("BUTTON", "Install && Launch", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON,
                268, 318, 128, 30, parent, (IntPtr)IDC_BTN_ACTION, hInst);
            CreateControl("BUTTON", "Cancel", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
                404, 318, 78, 30, parent, (IntPtr)IDC_BTN_CANCEL, hInst);
        }

        private static IntPtr AddLabel(IntPtr parent, IntPtr hInst, string text, int x, int y, int w, int h)
        {
            return CreateControl("STATIC", text, WS_CHILD | WS_VISIBLE | SS_NOPREFIX, x, y, w, h, parent, IntPtr.Zero, hInst);
        }

        private static IntPtr CreateControl(string cls, string text, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr id, IntPtr hInst)
        {
            IntPtr ctrl = CreateWindowEx(0, cls, text, style, x, y, w, h, parent, id, hInst, IntPtr.Zero);
            if (_hFont != IntPtr.Zero)
                SendMessage(ctrl, WM_SETFONT, _hFont, (IntPtr)1);
            return ctrl;
        }

        private static bool InstallToDirectory(IntPtr ownerHwnd, string destDir, bool runAtStartup)
        {
            if (string.IsNullOrEmpty(destDir))
            {
                MessageBox(ownerHwnd, "Please choose a valid installation folder.", "Snip2Drop Setup", MB_OK | MB_ICONINFORMATION);
                return false;
            }

            try
            {
                Directory.CreateDirectory(destDir);
                string destExe = Path.Combine(destDir, "Snip2Drop.exe");
                if (!string.Equals(_exePath, destExe, StringComparison.OrdinalIgnoreCase))
                    File.Copy(_exePath, destExe, true);

                string iniPath = Path.Combine(destDir, "Snip2Drop.ini");
                if (!File.Exists(iniPath))
                {
                    File.WriteAllText(iniPath,
                        "[Settings]\r\nEnabled=1\r\nNotifications=StartupOnly\r\nClipboardMode=FileOnly\r\nFilterMode=Smart\r\nDiagnosticLog=0\r\n");
                }

                using (var uKey = Registry.CurrentUser.CreateSubKey(UninstallRegPath))
                {
                    if (uKey != null)
                    {
                        uKey.SetValue("DisplayName", "Snip2Drop");
                        uKey.SetValue("DisplayVersion", AppVersion);
                        uKey.SetValue("Publisher", "Tweak Master");
                        uKey.SetValue("URLInfoAbout", "https://github.com/tweak-master/Snip2Drop");
                        uKey.SetValue("InstallLocation", destDir);
                        uKey.SetValue("DisplayIcon", destExe + ",0");
                        uKey.SetValue("UninstallString", "\"" + destExe + "\" --uninstall");
                        uKey.SetValue("QuietUninstallString", "\"" + destExe + "\" --uninstall --silent");
                        uKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
                        uKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                        uKey.SetValue("EstimatedSize", 35, RegistryValueKind.DWord);
                    }
                }

                using (var rKey = Registry.CurrentUser.CreateSubKey(RunRegPath))
                {
                    if (rKey != null)
                    {
                        if (runAtStartup)
                            rKey.SetValue("Snip2Drop", "\"" + destExe + "\" --silent");
                        else
                            rKey.DeleteValue("Snip2Drop", false);
                    }
                }

                ReleaseMutexSafe();
                Process.Start(new ProcessStartInfo(destExe) { WorkingDirectory = destDir });
                return true;
            }
            catch (Exception ex)
            {
                MessageBox(ownerHwnd, "Installation failed: " + ex.Message, "Snip2Drop Setup", MB_OK | MB_ICONINFORMATION);
                return false;
            }
        }

        private static void PerformUninstall(bool silent)
        {
            if (!silent)
            {
                int ans = MessageBox(IntPtr.Zero,
                    "Uninstall Snip2Drop and remove its Startup and Windows Apps entries?",
                    "Uninstall Snip2Drop", MB_YESNO | MB_ICONQUESTION);
                if (ans != IDYES)
                    return;
            }

            string installDir = _exeDir;
            try
            {
                using (var uKey = Registry.CurrentUser.OpenSubKey(UninstallRegPath, false))
                {
                    if (uKey != null)
                    {
                        var loc = uKey.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc))
                            installDir = loc;
                    }
                }
            }
            catch { }

            int selfPid = Process.GetCurrentProcess().Id;
            try
            {
                foreach (var p in Process.GetProcessesByName("Snip2Drop"))
                {
                    if (p.Id != selfPid)
                    {
                        try { p.Kill(); p.WaitForExit(2000); } catch { }
                    }
                }
            }
            catch { }

            try
            {
                using (var rKey = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
                {
                    if (rKey != null) rKey.DeleteValue("Snip2Drop", false);
                }
            }
            catch { }

            try { if (File.Exists(_startupLnk)) File.Delete(_startupLnk); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, false); } catch { }

            try
            {
                if (Directory.Exists(installDir))
                {
                    string cmd = "/c ping 127.0.0.1 -n 2 >nul & rmdir /s /q \"" + installDir.TrimEnd('\\') + "\"";
                    Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                    {
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        UseShellExecute = false
                    });
                }
            }
            catch { }

            if (!silent)
            {
                MessageBox(IntPtr.Zero, "Snip2Drop has been uninstalled cleanly.", "Uninstall Snip2Drop", MB_OK | MB_ICONINFORMATION);
            }
        }

        private static string ResolveConfigPath()
        {
            string localIni = Path.Combine(_exeDir, "Snip2Drop.ini");
            if (File.Exists(localIni))
                return localIni;

            try
            {
                string probe = Path.Combine(_exeDir, ".__s2d_write_test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return localIni;
            }
            catch
            {
                Directory.CreateDirectory(_defaultInstallDir);
                return Path.Combine(_defaultInstallDir, "Snip2Drop.ini");
            }
        }

        private static void LoadSettings()
        {
            _isEnabled = ReadIni("Settings", "Enabled", "1") != "0";

            string notif = ReadIni("Settings", "Notifications", "StartupOnly").Trim();
            if (notif == "0" || string.Equals(notif, "Silent", StringComparison.OrdinalIgnoreCase))
                _notifyMode = "Silent";
            else if (notif == "2" || string.Equals(notif, "All", StringComparison.OrdinalIgnoreCase))
                _notifyMode = "All";
            else
                _notifyMode = "StartupOnly";

            _clipboardMode = string.Equals(ReadIni("Settings", "ClipboardMode", "FileOnly"), "FileAndImage", StringComparison.OrdinalIgnoreCase)
                ? "FileAndImage" : "FileOnly";
            _filterMode = string.Equals(ReadIni("Settings", "FilterMode", "Smart"), "All", StringComparison.OrdinalIgnoreCase)
                ? "All" : "Smart";
            _diagnosticLog = ReadIni("Settings", "DiagnosticLog", "0") == "1";
        }

        private static string ResolveScreenshotsFolder()
        {
            if (!string.IsNullOrEmpty(_configFile))
            {
                string custom = ReadIni("Settings", "ScreenshotsFolder", "").Trim();
                if (!string.IsNullOrEmpty(custom) && Directory.Exists(custom))
                    return custom.TrimEnd('\\');
            }

            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                {
                    if (key != null)
                    {
                        var ss = key.GetValue("{B7BEDE81-DF94-4682-A7D8-57A52620B86F}") as string;
                        if (!string.IsNullOrEmpty(ss))
                        {
                            ss = Environment.ExpandEnvironmentVariables(ss).TrimEnd('\\');
                            if (Directory.Exists(ss))
                                return ss;
                        }

                        var pics = key.GetValue("My Pictures") as string;
                        if (!string.IsNullOrEmpty(pics))
                        {
                            pics = Path.Combine(Environment.ExpandEnvironmentVariables(pics).TrimEnd('\\'), "Screenshots");
                            if (Directory.Exists(pics))
                                return pics;
                        }
                    }
                }
            }
            catch { }

            foreach (var envName in new[] { "OneDrive", "OneDriveConsumer" })
            {
                string od = Environment.GetEnvironmentVariable(envName);
                if (!string.IsNullOrEmpty(od))
                {
                    string candidate = Path.Combine(od.TrimEnd('\\'), "Pictures", "Screenshots");
                    if (Directory.Exists(candidate))
                        return candidate;
                }
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(userProfile, "Pictures", "Screenshots");
        }

        private static bool CreateMessageWindow()
        {
            _wndProcDelegate = WndProc;
            string className = "Snip2Drop_NativeWindow";
            IntPtr hInst = GetModuleHandle(null);
            if (_hIcon == IntPtr.Zero)
                _hIcon = LoadIcon(IntPtr.Zero, (IntPtr)32512);

            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                lpfnWndProc = _wndProcDelegate,
                hInstance = hInst,
                hIcon = _hIcon,
                lpszClassName = className
            };

            if (RegisterClassEx(ref wc) == 0)
                return false;

            _hwnd = CreateWindowEx(0, className, "Snip2Drop", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
            return _hwnd != IntPtr.Zero;
        }

        private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case WM_CLIPBOARDUPDATE:
                    OnClipboardUpdate();
                    return IntPtr.Zero;

                case WM_TIMER:
                    if (wParam == TIMER_QUEUE)
                        ProcessQueueTick();
                    else if (wParam == TIMER_TRIM)
                    {
                        KillTimer(_hwnd, TIMER_TRIM);
                        TrimMemory();
                    }
                    return IntPtr.Zero;

                case WM_TRAYICON:
                    int evt = lParam.ToInt32() & 0xFFFF;
                    if (evt == WM_RBUTTONUP)
                        ShowTrayMenu();
                    else if (evt == WM_LBUTTONDBLCLK)
                        ToggleEnabled();
                    return IntPtr.Zero;

                case WM_APP_START_QUEUE:
                    if (!_queueTimerRunning && _hwnd != IntPtr.Zero)
                    {
                        _queueTimerRunning = true;
                        SetTimer(_hwnd, TIMER_QUEUE, 100, IntPtr.Zero);
                    }
                    return IntPtr.Zero;

                case WM_COMMAND:
                    HandleMenuCommand(wParam.ToInt32() & 0xFFFF);
                    return IntPtr.Zero;

                case WM_DESTROY:
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static void StartWatcher()
        {
            StopWatcher();
            try
            {
                _watcher = new FileSystemWatcher(_targetFolder, "*.png")
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite
                };
                _watcher.Created += OnFsEvent;
                _watcher.Changed += OnFsEvent;
                _watcher.Renamed += (s, e) => EnqueueCandidate(e.FullPath, false);
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                Log("ERROR starting FileSystemWatcher: " + ex.Message);
                ShowBalloon("Error watching Screenshots folder: " + ex.Message, true, true);
            }
        }

        private static void StopWatcher()
        {
            if (_watcher != null)
            {
                try
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Dispose();
                }
                catch { }
                _watcher = null;
            }
        }

        private static void OnFsEvent(object sender, FileSystemEventArgs e)
        {
            EnqueueCandidate(e.FullPath, false);
        }

        private static void OnClipboardUpdate()
        {
            if (!_isEnabled)
                return;

            long now = Environment.TickCount;
            if (unchecked(now - _lastSelfClipTick) < 600)
                return;

            if (IsClipboardFormatAvailable(CF_HDROP))
            {
                CancelPendingQueue();
                return;
            }

            bool hasImage = IsClipboardFormatAvailable(CF_BITMAP)
                || IsClipboardFormatAvailable(CF_DIB)
                || IsClipboardFormatAvailable(CF_DIBV5);

            if (!hasImage)
            {
                CancelPendingQueue();
                return;
            }

            _lastImageClipTick = now;
            Log("Image clipboard event detected");

            if (_lastHandledFiles.Count > 0 && unchecked(now - _lastHandledTick) < 1500)
            {
                var existing = new List<string>();
                foreach (var f in _lastHandledFiles)
                {
                    if (File.Exists(f))
                        existing.Add(f);
                }
                if (existing.Count > 0 && ApplyClipboardFiles(existing))
                    return;
            }

            ScanFolderCandidates(true);
        }

        private static void ScanFolderCandidates(bool fromClipboard)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(_targetFolder, "*.png", SearchOption.TopDirectoryOnly))
                    EnqueueCandidate(file, fromClipboard);
            }
            catch { }
        }

        private static void EnqueueCandidate(string path, bool fromClipboard)
        {
            if (!_isEnabled || string.IsNullOrEmpty(path))
                return;

            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists)
                    return;

                if (fi.LastWriteTimeUtc < _startTimeUtc)
                    return;

                if ((DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 30)
                    return;

                long now = Environment.TickCount;
                bool clipRecent = fromClipboard || (_lastImageClipTick != 0 && unchecked(now - _lastImageClipTick) <= 6000);
                if (_filterMode == "Smart" && !clipRecent && !IsWindowsScreenshotName(fi.Name))
                    return;

                string sig = fi.LastWriteTimeUtc.Ticks + "|" + fi.Length;

                lock (_sync)
                {
                    ProcessedItem prev;
                    if (_processed.TryGetValue(path, out prev) && prev.Sig == sig)
                        return;

                    long cancelTick;
                    if (_cancelled.TryGetValue(path, out cancelTick) && unchecked(now - cancelTick) < 15000)
                        return;

                    if (!_pending.ContainsKey(path))
                    {
                        _pending[path] = new PendingItem
                        {
                            FirstTick = now,
                            LastSize = fi.Length,
                            StableCount = 0,
                            Sig = sig
                        };
                        Log("Queued candidate: " + fi.Name + " (size=" + fi.Length + ")");
                    }
                }

                if (!_queueTimerRunning && _hwnd != IntPtr.Zero)
                    PostMessage(_hwnd, WM_APP_START_QUEUE, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        private static bool IsWindowsScreenshotName(string name)
        {
            return Regex.IsMatch(name, @"^(Screenshot[\s_\-(]|ScreenCapture|Capture[\s_\-])", RegexOptions.IgnoreCase);
        }

        private static void ProcessQueueTick()
        {
            var ready = new List<KeyValuePair<string, string>>();
            long now = Environment.TickCount;

            lock (_sync)
            {
                if (_pending.Count == 0)
                {
                    StopQueueTimer();
                    PruneProcessed(now);
                    return;
                }

                var toRemove = new List<string>();
                foreach (var kv in _pending)
                {
                    string path = kv.Key;
                    PendingItem item = kv.Value;

                    if (!File.Exists(path))
                    {
                        Log("Candidate disappeared: " + path);
                        toRemove.Add(path);
                        continue;
                    }

                    if (unchecked(now - item.FirstTick) > 30000)
                    {
                        Log("Timed out waiting for stability: " + path);
                        toRemove.Add(path);
                        continue;
                    }

                    try
                    {
                        var fi = new FileInfo(path);
                        string sig = fi.LastWriteTimeUtc.Ticks + "|" + fi.Length;
                        if (fi.Length > 0 && fi.Length == item.LastSize && CanOpenRead(path))
                        {
                            item.StableCount++;
                            item.Sig = sig;
                            if (item.StableCount >= 1)
                            {
                                ready.Add(new KeyValuePair<string, string>(path, sig));
                                toRemove.Add(path);
                            }
                        }
                        else
                        {
                            item.LastSize = fi.Length;
                            item.Sig = sig;
                            item.StableCount = 0;
                        }
                    }
                    catch { }
                }

                foreach (var r in toRemove)
                    _pending.Remove(r);

                if (ready.Count > 0)
                {
                    PruneProcessed(now);
                    foreach (var r in ready)
                        _processed[r.Key] = new ProcessedItem { Sig = r.Value, SeenTick = now };
                }

                if (_pending.Count == 0)
                {
                    StopQueueTimer();
                    PruneProcessed(now);
                }
            }

            if (ready.Count > 0)
            {
                var files = new List<string>(ready.Count);
                foreach (var r in ready)
                    files.Add(r.Key);

                if (ApplyClipboardFiles(files))
                {
                    _lastHandledFiles = files;
                    _lastHandledTick = Environment.TickCount;
                }
            }
        }

        private static void CancelPendingQueue()
        {
            long now = Environment.TickCount;
            lock (_sync)
            {
                foreach (var path in _pending.Keys)
                    _cancelled[path] = now;
                _pending.Clear();
                StopQueueTimer();
            }
            _lastHandledTick = 0;
            _lastHandledFiles.Clear();
        }

        private static void StopQueueTimer()
        {
            if (_queueTimerRunning)
            {
                KillTimer(_hwnd, TIMER_QUEUE);
                _queueTimerRunning = false;
            }
        }

        private static void PruneProcessed(long now)
        {
            if (_processed.Count > 0)
            {
                var stale = new List<string>();
                foreach (var kv in _processed)
                {
                    if (unchecked(now - kv.Value.SeenTick) > 45000)
                        stale.Add(kv.Key);
                }
                foreach (var k in stale)
                    _processed.Remove(k);
            }
            if (_cancelled.Count > 0)
            {
                var staleC = new List<string>();
                foreach (var kv in _cancelled)
                {
                    if (unchecked(now - kv.Value) > 15000)
                        staleC.Add(kv.Key);
                }
                foreach (var k in staleC)
                    _cancelled.Remove(k);
            }
        }

        private static bool CanOpenRead(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool ApplyClipboardFiles(List<string> filePaths)
        {
            var backup = CaptureClipboardBackup();
            bool keepImage = _clipboardMode == "FileAndImage";

            Dictionary<uint, byte[]> extraFormats = null;
            IntPtr extraHBitmap = IntPtr.Zero;

            if (keepImage)
            {
                extraFormats = new Dictionary<uint, byte[]>(backup);
                uint cfPng = RegisterClipboardFormat("PNG");
                if (cfPng != 0 && !extraFormats.ContainsKey(cfPng))
                {
                    try
                    {
                        byte[] pngBytes = File.ReadAllBytes(filePaths[0]);
                        if (pngBytes.Length > 0 && pngBytes.Length <= 67108864)
                            extraFormats[cfPng] = pngBytes;
                    }
                    catch { }
                }

                if (!extraFormats.ContainsKey(CF_DIB))
                    extraHBitmap = LoadPngAsHBitmap(filePaths[0]);
            }

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                if (SetClipboardFiles(filePaths, extraFormats, extraHBitmap))
                {
                    _lastSelfClipTick = Environment.TickCount;
                    if (_notifyMode == "All")
                    {
                        string msg = filePaths.Count == 1
                            ? "Screenshot ready to paste as PNG!"
                            : filePaths.Count + " screenshots ready to paste as PNG!";
                        ShowBalloon(msg, false, false);
                    }
                    Log("Clipboard updated (" + _clipboardMode + ") with " + filePaths.Count + " file(s)");
                    SetTimer(_hwnd, TIMER_TRIM, 500, IntPtr.Zero);
                    return true;
                }
                Thread.Sleep(40 * attempt);
            }

            if (extraHBitmap != IntPtr.Zero)
                DeleteObject(extraHBitmap);

            Log("ERROR: Clipboard update failed after retries; attempting recovery");
            if (backup.Count > 0)
                RestoreClipboardBackup(backup);
            ShowBalloon("Clipboard update failed (previous clipboard restored if available).", true, true);
            return false;
        }

        private static IntPtr LoadPngAsHBitmap(string pngPath)
        {
            IntPtr token = IntPtr.Zero;
            IntPtr gpBmp = IntPtr.Zero;
            try
            {
                var input = new GdiplusStartupInput { GdiplusVersion = 1 };
                if (GdiplusStartup(out token, ref input, IntPtr.Zero) != 0)
                    return IntPtr.Zero;

                if (GdipCreateBitmapFromFile(pngPath, out gpBmp) != 0 || gpBmp == IntPtr.Zero)
                    return IntPtr.Zero;

                IntPtr hBitmap;
                if (GdipCreateHBITMAPFromBitmap(gpBmp, out hBitmap, 0xFFFFFFFF) != 0)
                    return IntPtr.Zero;

                return hBitmap;
            }
            catch
            {
                return IntPtr.Zero;
            }
            finally
            {
                if (gpBmp != IntPtr.Zero) GdipDisposeImage(gpBmp);
                if (token != IntPtr.Zero) GdiplusShutdown(token);
            }
        }

        private static Dictionary<uint, byte[]> CaptureClipboardBackup()
        {
            var formats = new Dictionary<uint, byte[]>();
            uint cfPng = RegisterClipboardFormat("PNG");
            var watch = new List<uint> { CF_DIB };
            if (cfPng != 0)
                watch.Add(cfPng);

            if (!OpenClipboardWithRetry())
                return formats;

            try
            {
                foreach (uint fmt in watch)
                {
                    if (!IsClipboardFormatAvailable(fmt))
                        continue;
                    IntPtr hData = GetClipboardData(fmt);
                    if (hData == IntPtr.Zero)
                        continue;
                    ulong sz = GlobalSize(hData).ToUInt64();
                    if (sz == 0 || sz > 67108864)
                        continue;
                    IntPtr pSrc = GlobalLock(hData);
                    if (pSrc != IntPtr.Zero)
                    {
                        try
                        {
                            byte[] data = new byte[(int)sz];
                            Marshal.Copy(pSrc, data, 0, (int)sz);
                            formats[fmt] = data;
                        }
                        finally
                        {
                            GlobalUnlock(hData);
                        }
                    }
                }
            }
            finally
            {
                CloseClipboard();
            }
            return formats;
        }

        private static void RestoreClipboardBackup(Dictionary<uint, byte[]> backup)
        {
            if (backup.Count == 0 || !OpenClipboardWithRetry())
                return;

            try
            {
                EmptyClipboard();
                foreach (var kv in backup)
                {
                    IntPtr hMem = AllocGlobalFromBytes(kv.Value);
                    if (hMem != IntPtr.Zero && SetClipboardData(kv.Key, hMem) == IntPtr.Zero)
                        GlobalFree(hMem);
                }
                Log("Restored previous clipboard backup (" + backup.Count + " format(s))");
            }
            finally
            {
                CloseClipboard();
            }
        }

        private static bool SetClipboardFiles(List<string> filePaths, Dictionary<uint, byte[]> extraFormats, IntPtr extraHBitmap)
        {
            if (filePaths.Count == 0)
                return false;

            int totalChars = 1;
            foreach (var fp in filePaths)
                totalChars += fp.Length + 1;

            int bytes = 20 + totalChars * 2;
            IntPtr hDrop = GlobalAlloc(GHND, (UIntPtr)bytes);
            if (hDrop == IntPtr.Zero)
                return false;

            IntPtr pDrop = GlobalLock(hDrop);
            if (pDrop == IntPtr.Zero)
            {
                GlobalFree(hDrop);
                return false;
            }

            Marshal.WriteInt32(pDrop, 0, 20);
            Marshal.WriteInt32(pDrop, 16, 1);
            int offset = 20;
            foreach (var fp in filePaths)
            {
                byte[] utf16 = Encoding.Unicode.GetBytes(fp + "\0");
                Marshal.Copy(utf16, 0, IntPtr.Add(pDrop, offset), utf16.Length);
                offset += utf16.Length;
            }
            GlobalUnlock(hDrop);

            IntPtr hEffect = GlobalAlloc(GHND, (UIntPtr)4);
            if (hEffect != IntPtr.Zero)
            {
                IntPtr pEffect = GlobalLock(hEffect);
                if (pEffect != IntPtr.Zero)
                {
                    Marshal.WriteInt32(pEffect, 0, 1);
                    GlobalUnlock(hEffect);
                }
            }

            if (!OpenClipboardWithRetry())
            {
                GlobalFree(hDrop);
                if (hEffect != IntPtr.Zero) GlobalFree(hEffect);
                return false;
            }

            try
            {
                EmptyClipboard();
                if (SetClipboardData(CF_HDROP, hDrop) == IntPtr.Zero)
                {
                    GlobalFree(hDrop);
                    if (hEffect != IntPtr.Zero) GlobalFree(hEffect);
                    return false;
                }

                if (hEffect != IntPtr.Zero)
                {
                    uint cfEffect = RegisterClipboardFormat("Preferred DropEffect");
                    if (cfEffect == 0 || SetClipboardData(cfEffect, hEffect) == IntPtr.Zero)
                        GlobalFree(hEffect);
                }

                if (extraFormats != null)
                {
                    foreach (var kv in extraFormats)
                    {
                        IntPtr hMem = AllocGlobalFromBytes(kv.Value);
                        if (hMem != IntPtr.Zero && SetClipboardData(kv.Key, hMem) == IntPtr.Zero)
                            GlobalFree(hMem);
                    }
                }

                if (extraHBitmap != IntPtr.Zero)
                {
                    if (SetClipboardData(CF_BITMAP, extraHBitmap) == IntPtr.Zero)
                        DeleteObject(extraHBitmap);
                }

                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        private static IntPtr AllocGlobalFromBytes(byte[] data)
        {
            IntPtr hMem = GlobalAlloc(GHND, (UIntPtr)data.Length);
            if (hMem == IntPtr.Zero)
                return IntPtr.Zero;
            IntPtr pMem = GlobalLock(hMem);
            if (pMem == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return IntPtr.Zero;
            }
            Marshal.Copy(data, 0, pMem, data.Length);
            GlobalUnlock(hMem);
            return hMem;
        }

        private static bool OpenClipboardWithRetry()
        {
            for (int i = 0; i < 15; i++)
            {
                if (OpenClipboard(_hwnd))
                    return true;
                Thread.Sleep(25);
            }
            return false;
        }

        private static void ShowTrayMenu()
        {
            IntPtr menu = CreatePopupMenu();
            if (menu == IntPtr.Zero)
                return;

            AppendMenu(menu, MF_STRING | (_isEnabled ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_ENABLED, "Enabled");
            AppendMenu(menu, MF_STRING | (IsStartupEnabled() ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_STARTUP, "Launch on Windows Startup");
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenu(menu, MF_STRING | (_notifyMode == "StartupOnly" ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_NOTIFY_STARTUP, "Notifications: Startup & Critical Only");
            AppendMenu(menu, MF_STRING | (_notifyMode == "Silent" ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_NOTIFY_SILENT, "Notifications: Critical Only (Silent)");
            AppendMenu(menu, MF_STRING | (_notifyMode == "All" ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_NOTIFY_ALL, "Notifications: Every Screenshot");
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenu(menu, MF_STRING | (_clipboardMode == "FileOnly" ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_CLIP_FILEONLY, "Clipboard: File Only (CF_HDROP)");
            AppendMenu(menu, MF_STRING | (_clipboardMode == "FileAndImage" ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_CLIP_FILEANDIMAGE, "Clipboard: File + Image (Compat)");
            AppendMenu(menu, MF_STRING | (_filterMode == "Smart" ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_FILTER_SMART, "Filter: Windows Screenshots Only");
            AppendMenu(menu, MF_STRING | (_filterMode == "All" ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_FILTER_ALL, "Filter: All PNG Files");
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenu(menu, MF_STRING, (UIntPtr)IDM_OPEN_FOLDER, "Open Screenshots Folder");
            AppendMenu(menu, MF_STRING, (UIntPtr)IDM_SET_FOLDER, "Set Custom Screenshots Folder...");
            AppendMenu(menu, MF_STRING, (UIntPtr)IDM_RESET_FOLDER, "Reset to Auto-Detected Folder");
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenu(menu, MF_STRING | (_diagnosticLog ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)IDM_DIAG_LOG, "Diagnostic Logging");
            AppendMenu(menu, MF_STRING, (UIntPtr)IDM_OPEN_LOG, "Open Diagnostic Log");
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenu(menu, MF_STRING, (UIntPtr)IDM_UNINSTALL, "Uninstall Snip2Drop...");
            AppendMenu(menu, MF_STRING, (UIntPtr)IDM_EXIT, "Exit");

            POINT pt;
            GetCursorPos(out pt);
            SetForegroundWindow(_hwnd);
            TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.x, pt.y, 0, _hwnd, IntPtr.Zero);
            PostMessage(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);
            DestroyMenu(menu);
        }

        private static void HandleMenuCommand(int id)
        {
            switch (id)
            {
                case IDM_ENABLED: ToggleEnabled(); break;
                case IDM_STARTUP: ToggleStartup(); break;
                case IDM_NOTIFY_STARTUP:
                    _notifyMode = "StartupOnly";
                    WriteIni("Settings", "Notifications", _notifyMode);
                    break;
                case IDM_NOTIFY_SILENT:
                    _notifyMode = "Silent";
                    WriteIni("Settings", "Notifications", _notifyMode);
                    break;
                case IDM_NOTIFY_ALL:
                    _notifyMode = "All";
                    WriteIni("Settings", "Notifications", _notifyMode);
                    break;
                case IDM_CLIP_FILEONLY:
                    _clipboardMode = "FileOnly";
                    WriteIni("Settings", "ClipboardMode", _clipboardMode);
                    break;
                case IDM_CLIP_FILEANDIMAGE:
                    _clipboardMode = "FileAndImage";
                    WriteIni("Settings", "ClipboardMode", _clipboardMode);
                    break;
                case IDM_FILTER_SMART:
                    _filterMode = "Smart";
                    WriteIni("Settings", "FilterMode", _filterMode);
                    break;
                case IDM_FILTER_ALL:
                    _filterMode = "All";
                    WriteIni("Settings", "FilterMode", _filterMode);
                    break;
                case IDM_OPEN_FOLDER:
                    Process.Start("explorer.exe", "\"" + _targetFolder + "\"");
                    break;
                case IDM_SET_FOLDER:
                    ChooseCustomFolder();
                    break;
                case IDM_RESET_FOLDER:
                    WriteIni("Settings", "ScreenshotsFolder", null);
                    _targetFolder = ResolveScreenshotsFolder();
                    try { Directory.CreateDirectory(_targetFolder); } catch { }
                    if (_isEnabled) StartWatcher();
                    UpdateTrayTip();
                    break;
                case IDM_DIAG_LOG:
                    _diagnosticLog = !_diagnosticLog;
                    WriteIni("Settings", "DiagnosticLog", _diagnosticLog ? "1" : "0");
                    if (_diagnosticLog) Log("Diagnostic logging enabled");
                    break;
                case IDM_OPEN_LOG:
                    try
                    {
                        Directory.CreateDirectory(_logDir);
                        if (!File.Exists(_logFile))
                            File.WriteAllText(_logFile, "Snip2Drop log initialized\r\n");
                        Process.Start("notepad.exe", "\"" + _logFile + "\"");
                    }
                    catch { }
                    break;
                case IDM_UNINSTALL:
                    DestroyWindow(_hwnd);
                    Cleanup();
                    PerformUninstall(false);
                    break;
                case IDM_EXIT:
                    DestroyWindow(_hwnd);
                    break;
            }
        }

        private static void ToggleEnabled()
        {
            _isEnabled = !_isEnabled;
            WriteIni("Settings", "Enabled", _isEnabled ? "1" : "0");
            if (_isEnabled)
                StartWatcher();
            else
            {
                lock (_sync)
                {
                    _pending.Clear();
                    StopQueueTimer();
                }
                StopWatcher();
            }
            UpdateTrayTip();
            SetTimer(_hwnd, TIMER_TRIM, 500, IntPtr.Zero);
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegPath, false))
                {
                    if (key != null && key.GetValue("Snip2Drop") != null)
                        return true;
                }
            }
            catch { }
            return File.Exists(_startupLnk);
        }

        private static void ToggleStartup()
        {
            try
            {
                if (IsStartupEnabled())
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
                    {
                        if (key != null) key.DeleteValue("Snip2Drop", false);
                    }
                    if (File.Exists(_startupLnk)) File.Delete(_startupLnk);
                }
                else
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
                    {
                        if (key != null) key.SetValue("Snip2Drop", "\"" + _exePath + "\" --silent");
                    }
                }
            }
            catch (Exception ex)
            {
                Log("ERROR toggling startup: " + ex.Message);
                ShowBalloon("Failed to update Startup setting: " + ex.Message, true, true);
            }
        }

        private static void ChooseCustomFolder()
        {
            string selected = BrowseFolder(_hwnd, "Select your Screenshots folder", _targetFolder);
            if (!string.IsNullOrEmpty(selected) && Directory.Exists(selected))
            {
                WriteIni("Settings", "ScreenshotsFolder", selected);
                _targetFolder = selected;
                if (_isEnabled) StartWatcher();
                UpdateTrayTip();
            }
        }

        private static string BrowseFolder(IntPtr owner, string title, string initial)
        {
            var bi = new BROWSEINFO
            {
                hwndOwner = owner,
                lpszTitle = title,
                ulFlags = 0x0041
            };
            IntPtr pidl = SHBrowseForFolder(ref bi);
            if (pidl == IntPtr.Zero)
                return null;
            try
            {
                var sb = new StringBuilder(260);
                if (SHGetPathFromIDList(pidl, sb))
                    return sb.ToString().TrimEnd('\\');
                return null;
            }
            finally
            {
                Marshal.FreeCoTaskMem(pidl);
            }
        }

        private static string GetControlText(IntPtr hCtrl)
        {
            int len = GetWindowTextLength(hCtrl);
            var sb = new StringBuilder(len + 1);
            GetWindowText(hCtrl, sb, sb.Capacity);
            return sb.ToString();
        }

        private static void AddTrayIcon()
        {
            var nid = NewNotifyIconData();
            nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            nid.uCallbackMessage = WM_TRAYICON;
            nid.hIcon = _hIcon;
            nid.szTip = BuildTip();
            Shell_NotifyIcon(NIM_ADD, ref nid);
        }

        private static void UpdateTrayTip()
        {
            var nid = NewNotifyIconData();
            nid.uFlags = NIF_TIP;
            nid.szTip = BuildTip();
            Shell_NotifyIcon(NIM_MODIFY, ref nid);
        }

        private static void ShowBalloon(string text, bool isCritical, bool force)
        {
            if (!isCritical && !force && _notifyMode == "Silent")
                return;
            var nid = NewNotifyIconData();
            nid.uFlags = NIF_INFO;
            nid.szInfoTitle = isCritical ? "Snip2Drop Error" : "Snip2Drop";
            nid.szInfo = text.Length > 255 ? text.Substring(0, 255) : text;
            nid.dwInfoFlags = isCritical ? NIIF_ERROR : NIIF_INFO;
            Shell_NotifyIcon(NIM_MODIFY, ref nid);
        }

        private static string BuildTip()
        {
            string tip = (_isEnabled ? "Snip2Drop (Active) - " : "Snip2Drop (Paused) - ") + _targetFolder;
            return tip.Length > 127 ? tip.Substring(0, 127) : tip;
        }

        private static NOTIFYICONDATA NewNotifyIconData()
        {
            return new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                hWnd = _hwnd,
                uID = 1
            };
        }

        private static void Log(string msg)
        {
            if (!_diagnosticLog)
                return;
            try
            {
                Directory.CreateDirectory(_logDir);
                if (File.Exists(_logFile) && new FileInfo(_logFile).Length > 262144)
                {
                    string old = _logFile + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(_logFile, old);
                }
                File.AppendAllText(_logFile, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + msg + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        private static string ReadIni(string section, string key, string defaultVal)
        {
            var sb = new StringBuilder(1024);
            GetPrivateProfileString(section, key, defaultVal, sb, (uint)sb.Capacity, _configFile);
            return sb.ToString();
        }

        private static void WriteIni(string section, string key, string value)
        {
            WritePrivateProfileString(section, key, value, _configFile);
        }

        private static void TrimMemory()
        {
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1), 0);
        }

        private static void ReleaseMutexSafe()
        {
            if (_singleInstanceMutex != null)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
            }
        }

        private static void Cleanup()
        {
            StopWatcher();
            if (_hwnd != IntPtr.Zero)
            {
                RemoveClipboardFormatListener(_hwnd);
                var nid = NewNotifyIconData();
                Shell_NotifyIcon(NIM_DELETE, ref nid);
            }
            ReleaseMutexSafe();
        }

        private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public WndProcDelegate lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BROWSEINFO
        {
            public IntPtr hwndOwner;
            public IntPtr pidlRoot;
            public IntPtr pszDisplayName;
            public string lpszTitle;
            public uint ulFlags;
            public IntPtr lpfn;
            public IntPtr lParam;
            public int iImage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GdiplusStartupInput
        {
            public uint GdiplusVersion;
            public IntPtr DebugEventCallback;
            public int SuppressBackgroundThread;
            public int SuppressExternalCodecs;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSizeEx(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint Flags);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr hMem);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr hMem);
        [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr hMem);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetPrivateProfileString(string lpAppName, string lpKeyName, string lpDefault, StringBuilder lpReturnedString, uint nSize, string lpFileName);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool WritePrivateProfileString(string lpAppName, string lpKeyName, string lpString, string lpFileName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool IsDialogMessage(IntPtr hDlg, ref MSG lpMsg);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DispatchMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);
        [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr hDlg, int nIDDlgItem);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(IntPtr hWnd, string lpString);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
        [DllImport("user32.dll")] private static extern IntPtr GetSysColorBrush(int nIndex);
        [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);
        [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hWnd, IntPtr uIDEvent);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);
        [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern bool EmptyClipboard();
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint uFormat);
        [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
        [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string lpszFormat);
        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string lpNewItem);
        [DllImport("user32.dll")] private static extern bool TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFont(int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHBrowseForFolder(ref BROWSEINFO lpbi);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDList(IntPtr pidl, StringBuilder pszPath);

        [DllImport("gdiplus.dll")] private static extern int GdiplusStartup(out IntPtr token, ref GdiplusStartupInput input, IntPtr output);
        [DllImport("gdiplus.dll")] private static extern void GdiplusShutdown(IntPtr token);
        [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] private static extern int GdipCreateBitmapFromFile(string filename, out IntPtr bitmap);
        [DllImport("gdiplus.dll")] private static extern int GdipCreateHBITMAPFromBitmap(IntPtr bitmap, out IntPtr hbmReturn, uint background);
        [DllImport("gdiplus.dll")] private static extern int GdipDisposeImage(IntPtr image);
    }
}
