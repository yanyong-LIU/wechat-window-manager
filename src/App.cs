using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// ============ 应用定义：微信 / 企业微信 / 飞书 ============
public class AppDef
{
    public string Key;          // wechat / wecom / feishu
    public string Display;      // 微信 / 企业微信 / 飞书
    public string[] Procs;      // 进程名
    public string[] Classes;    // 主窗口类名（等于或包含）
    public string[] Titles;     // 标题白名单，null 表示不校验
    public Color Color;
    public string Exe;          // 可执行文件路径（运行时解析）
    public string[] ExeNames;   // 候选 exe 文件名
    public string[] RegWords;   // 注册表 DisplayName 关键字
}

public class WinInfo
{
    public IntPtr Hwnd;
    public int Pid;
    public string AppKey = "";
    public string AppDisplay = "";
    public string AccountKey = "";
    public string AutoName = "";
    public string Title = "";
    public DateTime Started = DateTime.MinValue;
    public Bitmap Raw;
    public int W, H;
    public bool Minimized;   // 最小化到任务栏（还能安全还原）
    public bool InTray;      // 收进托盘：内容已被卸载，外部唤起只会得到白屏
    public int Unread = -1;  // 左侧竖栏上红色未读标记的像素量（-1 = 没抓到画面）
    public string AccountDir = "";
    public long DbStamp;     // 该账号 session.db 的写入时间戳（有新消息就会变）
}

public class Card : Panel
{
    public IntPtr Hwnd;
    public int Pid;
    public string AccountKey = "";
    public Image Avatar;
    public int Unread = -1;
    public DateTime FlashUntil = DateTime.MinValue;
    public bool FlashOn = false;
    public long DbStamp;
    public PictureBox AvatarBox, Pic;
    public Label Num, Sub, Tip;

    public Card()
    {
        Size = new Size(214, 264);
        Margin = new Padding(8);
        BackColor = Color.White;
        BorderStyle = BorderStyle.FixedSingle;

        AvatarBox = new PictureBox();
        AvatarBox.Location = new Point(12, 158);
        AvatarBox.Size = new Size(38, 38);
        AvatarBox.BackColor = Color.Transparent;
        AvatarBox.Visible = false;

        Num = new Label();
        Num.Text = "微信";
        Num.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        Num.ForeColor = Color.FromArgb(32, 32, 32);
        Num.Location = new Point(8, 8);
        Num.Size = new Size(122, 22);
        Num.BackColor = Color.White;
        Num.AutoEllipsis = true;

        Tip = new Label();
        Tip.Text = "点击切换";
        Tip.Font = new Font("Microsoft YaHei UI", 7.5f);
        Tip.ForeColor = Color.FromArgb(7, 193, 96);
        Tip.Location = new Point(132, 9);
        Tip.Size = new Size(74, 20);
        Tip.TextAlign = ContentAlignment.MiddleRight;
        Tip.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        Tip.BackColor = Color.White;

        Pic = new PictureBox();
        Pic.Location = new Point(8, 36);
        Pic.Size = new Size(196, 168);
        Pic.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        Pic.BackColor = Color.FromArgb(240, 240, 242);
        Pic.SizeMode = PictureBoxSizeMode.Zoom;

        Sub = new Label();
        Sub.Text = "";
        Sub.Font = new Font("Microsoft YaHei UI", 8.5f);
        Sub.ForeColor = Color.FromArgb(90, 90, 90);
        Sub.Location = new Point(9, 210);
        Sub.Size = new Size(194, 46);
        Sub.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        Sub.BackColor = Color.White;

        Controls.Add(AvatarBox);
        Controls.Add(Num);
        Controls.Add(Tip);
        Controls.Add(Pic);
        Controls.Add(Sub);
    }
}

// ============ 自定义名称持久化 ============
public static class Names
{
    static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "微信窗口管家");
    static string File1 = Path.Combine(Dir, "names.txt");
    static Dictionary<string, string> map;

    static void Ensure()
    {
        if (map != null) return;
        map = new Dictionary<string, string>();
        try
        {
            if (File.Exists(File1))
                foreach (string line in File.ReadAllLines(File1, Encoding.UTF8))
                {
                    if (line.Length == 0) continue;
                    int t = line.IndexOf('\t');
                    if (t <= 0) continue;
                    map[line.Substring(0, t)] = line.Substring(t + 1);
                }
        }
        catch { }
    }

    public static string Get(string key)
    {
        Ensure();
        string v;
        return map.TryGetValue(key, out v) ? v : null;
    }

    public static void Set(string key, string name)
    {
        Ensure();
        if (string.IsNullOrEmpty(name)) map.Remove(key);
        else map[key] = name.Trim();
        try
        {
            Directory.CreateDirectory(Dir);
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in map) sb.AppendLine(kv.Key + "\t" + kv.Value);
            File.WriteAllText(File1, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }
}

// ============ RestartManager：查"这个文件被哪个进程占着" ============
public static class RM
{
    [StructLayout(LayoutKind.Sequential)]
    struct RM_UNIQUE_PROCESS { public int dwProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint pSessionHandle);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, [In] RM_UNIQUE_PROCESS[] rgApplications, uint nServices, string[] rgsServiceNames);
    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[] rgAffectedApps, ref uint lpdwRebootReasons);

    public static List<int> Who(string file)
    {
        List<int> res = new List<int>();
        uint session = 0;
        try
        {
            StringBuilder key = new StringBuilder(512);
            if (RmStartSession(out session, 0, key) != 0) return res;
            if (RmRegisterResources(session, 1, new string[] { file }, 0, null, 0, null) != 0) return res;
            uint needed = 0, count = 0, reasons = 0;
            int r = RmGetList(session, out needed, ref count, null, ref reasons);
            if (r == 234 || needed > 0)
            {
                count = needed;
                RM_PROCESS_INFO[] arr = new RM_PROCESS_INFO[count];
                r = RmGetList(session, out needed, ref count, arr, ref reasons);
                if (r == 0)
                    for (int i = 0; i < count; i++) res.Add(arr[i].Process.dwProcessId);
            }
        }
        catch { }
        finally { if (session != 0) try { RmEndSession(session); } catch { } }
        return res;
    }
}

public class MainForm : Form
{
    // ---------- P/Invoke ----------
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool repaint);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool f);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr info, int len, out int ret);
    [DllImport("ntdll.dll")] static extern int NtQueryObject(IntPtr handle, int cls, IntPtr info, int len, out int rl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint a, bool i, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DuplicateHandle(IntPtr sp, IntPtr sh, IntPtr tp, out IntPtr th, uint a, bool i, uint o);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    const int SW_RESTORE = 9;
    const int SW_MINIMIZE = 6;
    const uint WM_SYSCOMMAND = 0x0112;
    const int SC_RESTORE = 0xF120;
    const int SC_MINIMIZE = 0xF020;
    const uint WM_CLOSE = 0x0010;
    const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002;
    const uint PROCESS_DUP_HANDLE = 0x0040;
    const uint DUPLICATE_CLOSE_SOURCE = 0x0001, DUPLICATE_SAME_ACCESS = 0x0002;

    // ---------- 应用表 ----------
    static List<AppDef> Apps = new List<AppDef>();

    static MainForm()
    {
        Apps.Add(new AppDef
        {
            Key = "wechat", Display = "微信",
            Procs = new string[] { "Weixin", "WeChat" },
            Classes = new string[] { "QWindowIcon", "WeChatMainWndForPC", "WeChatMainWndForPC2" },
            Titles = null,
            Color = Color.FromArgb(7, 193, 96),
            ExeNames = new string[] { "Weixin.exe", "WeChat.exe" },
            RegWords = new string[] { "微信", "Weixin", "WeChat" }
        });
        Apps.Add(new AppDef
        {
            Key = "wecom", Display = "企业微信",
            Procs = new string[] { "WXWork" },
            Classes = new string[] { "WeWorkWindow" },
            Titles = null,
            Color = Color.FromArgb(43, 110, 230),
            ExeNames = new string[] { "WXWork.exe" },
            RegWords = new string[] { "企业微信", "WeCom", "WXWork" }
        });
        Apps.Add(new AppDef
        {
            Key = "feishu", Display = "飞书",
            Procs = new string[] { "Feishu" },
            Classes = new string[] { "Chrome_WidgetWin_1" },
            Titles = new string[] { "飞书", "Lark", "Feishu" },
            Color = Color.FromArgb(51, 112, 255),
            ExeNames = new string[] { "Feishu.exe", "Lark.exe" },
            RegWords = new string[] { "飞书", "Feishu", "Lark" }
        });
    }

    // ---------- UI ----------
    FlowLayoutPanel flow;
    Label lblCount, lblHint;
    Button btnRefresh, btnNew;
    NotifyIcon tray;
    Dictionary<IntPtr, Card> cards = new Dictionary<IntPtr, Card>();
    List<WinInfo> lastInfos = new List<WinInfo>();
    static Dictionary<int, IntPtr> lastHwnd = new Dictionary<int, IntPtr>();
    static Dictionary<IntPtr, Size> lastSize = new Dictionary<IntPtr, Size>();
    static volatile IntPtr prevFore = IntPtr.Zero;
    static IntPtr lastSampleFg = IntPtr.Zero;
    static IntPtr lastShown = IntPtr.Zero;
    volatile bool wantRefresh = true;
    volatile bool closingAll = false;
    string dumpPath;
    bool realExit = false;

    // 微信 pid -> 账号数据目录名，缓存 4 秒
    static Dictionary<int, string> acctCache = new Dictionary<int, string>();
    static DateTime acctAt = DateTime.MinValue;

    public MainForm()
    {
        Text = "微信窗口管家";
        ClientSize = new Size(700, 500);
        MinimumSize = new Size(560, 420);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9f);
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(247, 247, 249);

        Panel top = new Panel();
        top.Dock = DockStyle.Top;
        top.Height = 54;
        top.BackColor = Color.White;

        Label ltitle = new Label();
        ltitle.Text = "微信窗口管家";
        ltitle.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
        ltitle.Location = new Point(14, 8);
        ltitle.AutoSize = true;
        top.Controls.Add(ltitle);

        lblCount = new Label();
        lblCount.Text = "正在扫描…";
        lblCount.ForeColor = Color.Gray;
        lblCount.Location = new Point(16, 31);
        lblCount.AutoSize = true;
        top.Controls.Add(lblCount);

        btnNew = new Button();
        btnNew.Text = "新开 / 打开 ▾";
        btnNew.Size = new Size(104, 30);
        btnNew.FlatStyle = FlatStyle.Flat;
        btnNew.Click += delegate { ShowLaunchMenu(btnNew); };
        top.Controls.Add(btnNew);

        btnRefresh = new Button();
        btnRefresh.Text = "刷新";
        btnRefresh.Size = new Size(64, 30);
        btnRefresh.FlatStyle = FlatStyle.Flat;
        btnRefresh.Click += delegate { wantRefresh = true; };
        top.Controls.Add(btnRefresh);

        top.Resize += delegate
        {
            btnRefresh.Location = new Point(top.Width - 78, 12);
            btnNew.Location = new Point(top.Width - 196, 12);
        };
        btnRefresh.Location = new Point(622, 12);
        btnNew.Location = new Point(504, 12);

        flow = new FlowLayoutPanel();
        flow.Dock = DockStyle.Fill;
        flow.AutoScroll = true;
        flow.Padding = new Padding(6);
        flow.BackColor = Color.FromArgb(247, 247, 249);
        Controls.Add(flow);

        Panel bottom = new Panel();
        bottom.Dock = DockStyle.Bottom;
        bottom.Height = 34;
        bottom.BackColor = Color.White;
        Controls.Add(bottom);
        Controls.Add(top);

        lblHint = new Label();
        lblHint.Text = "点卡片切过去，再点一次收起。快捷键 Ctrl+Alt+1~9。微信 / 企业微信 / 飞书 统一管理。";
        lblHint.ForeColor = Color.Gray;
        lblHint.Location = new Point(14, 8);
        lblHint.AutoSize = true;
        bottom.Controls.Add(lblHint);

        tray = new NotifyIcon();
        try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch { tray.Icon = SystemIcons.Application; }
        tray.Text = "微信窗口管家";
        tray.Visible = true;
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add("显示面板", null, delegate { ShowMe(); });
        menu.Items.Add("新开一个微信", null, delegate { Launch(Apps[0], true); });
        menu.Items.Add("打开企业微信", null, delegate { Launch(Apps[1], false); });
        menu.Items.Add("打开飞书", null, delegate { Launch(Apps[2], false); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, delegate { realExit = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { ShowMe(); };

        for (int i = 0; i < 9; i++) RegisterHotKey(Handle, 100 + i, MOD_CONTROL | MOD_ALT, (uint)('1' + i));

        Thread th = new Thread(ScanLoop);
        th.IsBackground = true;
        th.Start();

        // 有新消息时卡片背景闪烁
        System.Windows.Forms.Timer flash = new System.Windows.Forms.Timer();
        flash.Interval = 420;
        flash.Tick += delegate { FlashTick(); };
        flash.Start();

        Activated += delegate { SampleForeground(); };
        Thread fg = new Thread(ForegroundLoop);
        fg.IsBackground = true;
        fg.Start();
    }

    static void SampleForeground()
    {
        IntPtr f = GetForegroundWindow();
        if (f != lastSampleFg)
        {
            prevFore = lastSampleFg;
            lastSampleFg = f;
        }
    }

    void ForegroundLoop()
    {
        while (!closingAll)
        {
            try { SampleForeground(); } catch { }
            Thread.Sleep(180);
        }
    }

    // ---------- 卡片点击：切过去 / 再点收起 ----------
    // 未读提示：卡片底色在浅橙 / 白之间闪，点开卡片即停
    void FlashTick()
    {
        if (IsDisposed) return;
        DateTime now = DateTime.Now;
        foreach (KeyValuePair<IntPtr, Card> kv in cards)
        {
            Card c = kv.Value;
            bool live = now < c.FlashUntil;
            if (!live)
            {
                if (c.FlashOn) { c.FlashOn = false; c.BackColor = Color.White; c.Tip.Text = "点击切换"; }
                continue;
            }
            c.FlashOn = !c.FlashOn;
            c.BackColor = c.FlashOn ? Color.FromArgb(255, 238, 214) : Color.White;
            c.Tip.Text = c.FlashOn ? "● 新消息" : "○ 新消息";
            c.Tip.ForeColor = Color.FromArgb(226, 54, 54);
            c.Tip.Invalidate();
        }
    }

    void ClearFlash(IntPtr hwnd)
    {
        Card c;
        if (cards.TryGetValue(hwnd, out c))
        {
            c.FlashUntil = DateTime.MinValue;
            c.FlashOn = false;
            c.BackColor = Color.White;
        }
    }

    void ToggleWindow(IntPtr hwnd)
    {
        ClearFlash(hwnd);
        if (!IsWindow(hwnd)) { wantRefresh = true; return; }
        bool visible = IsWindowVisible(hwnd);
        bool iconic = IsIconic(hwnd);
        if (visible && !iconic && (hwnd == prevFore || (hwnd == lastShown && prevFore == Handle)))
        {
            MinimizeWindow(hwnd);
            return;
        }
        ActivateWindow(hwnd);
        lastShown = hwnd;
        prevFore = hwnd;
    }

    void MinimizeWindow(IntPtr hwnd)
    {
        PostMessage(hwnd, WM_SYSCOMMAND, (IntPtr)SC_MINIMIZE, IntPtr.Zero);
        ShowWindow(hwnd, SW_MINIMIZE);
        if (lastShown == hwnd) lastShown = IntPtr.Zero;
        lblHint.Text = "已收起这个窗口（再点一次卡片就会拉回来）。";
        lblHint.ForeColor = Color.FromArgb(90, 90, 90);
        wantRefresh = true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!realExit)
        {
            e.Cancel = true;
            Hide();
            tray.ShowBalloonTip(1500, "微信窗口管家", "已最小化到托盘，仍在后台管理窗口。", ToolTipIcon.Info);
            return;
        }
        tray.Visible = false;
        for (int i = 0; i < 9; i++) UnregisterHotKey(Handle, 100 + i);
        base.OnFormClosing(e);
    }

    void ShowMe()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    // ---------- 窗口识别 ----------
    static string ClassNameOf(IntPtr h)
    {
        StringBuilder sb = new StringBuilder(256);
        GetClassName(h, sb, 256);
        return sb.ToString();
    }

    static bool ClassMatches(AppDef app, string cls)
    {
        foreach (string c in app.Classes)
        {
            if (c == "QWindowIcon") { if (cls.Contains("QWindowIcon")) return true; }
            else if (cls == c) return true;
        }
        return false;
    }

    static bool IsAppMain(AppDef app, IntPtr h, string title)
    {
        if (!ClassMatches(app, ClassNameOf(h))) return false;
        if (app.Titles == null) return true;
        foreach (string t in app.Titles) if (title == t) return true;
        return false;
    }

    static List<IntPtr> WindowsOf(int pid, AppDef app)
    {
        List<IntPtr> list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint p;
            GetWindowThreadProcessId(h, out p);
            if ((int)p != pid) return true;
            StringBuilder sb = new StringBuilder(256);
            GetWindowText(h, sb, 256);
            if (!IsAppMain(app, h, sb.ToString())) return true;
            list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // 被收进托盘：窗口被挪到屏幕外或被压成小条（此时内容已被卸载，不能外部唤起）
    static bool IsParked(IntPtr h)
    {
        if (IsIconic(h)) return false;
        RECT r;
        if (!GetWindowRect(h, out r)) return false;
        int w = r.R - r.L, hh = r.B - r.T;
        return r.L <= -30000 || r.T <= -30000 || w <= 200 || hh <= 60;
    }

    static Bitmap GrabWindow(IntPtr h, out int w, out int hh)
    {
        w = 0; hh = 0;
        if (IsIconic(h)) return null;
        RECT r;
        if (!GetWindowRect(h, out r)) return null;
        w = r.R - r.L; hh = r.B - r.T;
        if (w < 80 || hh < 80 || w > 4000 || hh > 4000) return null;
        Bitmap b = new Bitmap(w, hh);
        try
        {
            using (Graphics g = Graphics.FromImage(b))
            {
                IntPtr dc = g.GetHdc();
                PrintWindow(h, dc, 2);
                g.ReleaseHdc(dc);
            }
        }
        catch { b.Dispose(); return null; }
        if (IsFlat(b)) { b.Dispose(); return null; }
        return b;
    }

    static bool IsFlat(Bitmap b)
    {
        int sx = Math.Max(1, b.Width / 12), sy = Math.Max(1, b.Height / 12);
        Color first = b.GetPixel(b.Width / 2, b.Height / 2);
        int same = 0, total = 0;
        for (int y = sy / 2; y < b.Height; y += sy)
            for (int x = sx / 2; x < b.Width; x += sx)
            {
                total++;
                Color c = b.GetPixel(x, y);
                if (Math.Abs(c.R - first.R) + Math.Abs(c.G - first.G) + Math.Abs(c.B - first.B) < 12) same++;
            }
        return total > 0 && same * 100 / total > 88;
    }

    // 微信：pid -> xwechat_files 下的账号目录（用 RestartManager 查谁占着 login_configv2）
    static Dictionary<int, string> WechatAccounts()
    {
        if (acctCache.Count > 0 && (DateTime.Now - acctAt).TotalSeconds < 4) return acctCache;
        Dictionary<int, string> map = new Dictionary<int, string>();
        try
        {
            string baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "xwechat_files");
            if (Directory.Exists(baseDir))
            {
                string[] probeRel = new string[] { @"config\login_configv2", @"config\login_config", @"db_storage\session\session.db" };
                foreach (string dir in Directory.GetDirectories(baseDir))
                {
                    string name = Path.GetFileName(dir);
                    if (string.Equals(name, "all_users", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(name, "Backup", StringComparison.OrdinalIgnoreCase)) continue;
                    string probe = null;
                    foreach (string rel in probeRel)
                    {
                        string p = Path.Combine(dir, rel);
                        if (File.Exists(p)) { probe = p; break; }
                    }
                    if (probe == null) continue;
                    foreach (int pid in RM.Who(probe)) map[pid] = name;
                }
            }
        }
        catch { }
        acctCache = map;
        acctAt = DateTime.Now;
        return map;
    }

    // liuyanyong0914_951f -> liuyanyong0914 ；wxid_xxx_0fc4 -> 未设微信号
    static string AliasOf(string dir)
    {
        string s = dir;
        int u = s.LastIndexOf('_');
        if (u > 0 && s.Length - u - 1 == 4) s = s.Substring(0, u);
        if (s.StartsWith("wxid_", StringComparison.OrdinalIgnoreCase)) return "未设微信号";
        return s;
    }

    void ScanLoop()
    {
        while (!closingAll)
        {
            for (int i = 0; i < 25; i++)
            {
                if (wantRefresh) break;
                if (closingAll) return;
                Thread.Sleep(100);
            }
            wantRefresh = false;
            try { ScanOnce(); }
            catch { }
        }
    }

    void ScanOnce()
    {
        List<WinInfo> infos = new List<WinInfo>();
        Dictionary<int, string> acct = WechatAccounts();

        foreach (AppDef app in Apps)
        {
            foreach (string nm in app.Procs)
            {
                Process[] ps;
                try { ps = Process.GetProcessesByName(nm); } catch { continue; }
                foreach (Process p in ps)
                {
                    try
                    {
                        DateTime started = DateTime.MinValue;
                        try { started = p.StartTime; } catch { }
                        IntPtr best = IntPtr.Zero;
                        int bestArea = -1;
                        List<IntPtr> wins = WindowsOf(p.Id, app);
                        if (wins.Count == 0) continue;

                        IntPtr last = lastHwnd.ContainsKey(p.Id) ? lastHwnd[p.Id] : IntPtr.Zero;
                        if (last != IntPtr.Zero && wins.Contains(last)) best = last;

                        if (best == IntPtr.Zero)
                        {
                            foreach (IntPtr h in wins)
                            {
                                RECT r;
                                if (!GetWindowRect(h, out r)) continue;
                                int area = (r.R - r.L) * (r.B - r.T);
                                if (area > bestArea) { bestArea = area; best = h; }
                            }
                        }
                        if (best == IntPtr.Zero) continue;
                        lastHwnd[p.Id] = best;

                        RECT gb;
                        if (GetWindowRect(best, out gb))
                        {
                            int bw = gb.R - gb.L, bh = gb.B - gb.T;
                            if (!IsIconic(best) && IsWindowVisible(best) && bw >= 400 && bh >= 300 && gb.L > -30000)
                                lastSize[best] = new Size(bw, bh);
                        }

                        WinInfo wi = new WinInfo();
                        wi.Hwnd = best;
                        wi.Pid = p.Id;
                        wi.Started = started;
                        wi.AppKey = app.Key;
                        wi.AppDisplay = app.Display;
                        StringBuilder sb = new StringBuilder(256);
                        GetWindowText(best, sb, 256);
                        wi.Title = sb.ToString();
                        wi.Minimized = IsIconic(best);
                        wi.InTray = (!IsWindowVisible(best)) || IsParked(best);

                        if (app.Key == "wechat")
                        {
                            string dir;
                            if (acct.TryGetValue(p.Id, out dir))
                            {
                                wi.AccountKey = "wechat|" + dir;
                                wi.AccountDir = dir;
                                wi.AutoName = AliasOf(dir);
                                wi.DbStamp = DbStampOf(dir);
                            }
                            else { wi.AccountKey = "wechat|pid" + p.Id; wi.AutoName = "微信"; }
                        }
                        else if (app.Key == "wecom") { wi.AccountKey = "wecom|pid" + p.Id; wi.AutoName = "企业微信"; }
                        else { wi.AccountKey = "feishu|pid" + p.Id; wi.AutoName = "飞书"; }

                        int cw, ch;
                        wi.Raw = GrabWindow(best, out cw, out ch);
                        wi.W = cw; wi.H = ch;
                        if (wi.Raw != null && app.Key == "wechat") wi.Unread = CountUnreadRed(wi.Raw);
                        infos.Add(wi);
                    }
                    catch { }
                }
            }
        }

        // 同一应用内按启动时间排序，卡片顺序稳定
        infos.Sort(delegate(WinInfo a, WinInfo b)
        {
            int k = string.Compare(a.AppKey, b.AppKey);
            if (k != 0) return k;
            return a.Started.CompareTo(b.Started);
        });

        if (closingAll) return;
        try { BeginInvoke(new Action(delegate { Apply(infos); })); }
        catch { }
    }

    // ---------- UI 刷新 ----------
    void Apply(List<WinInfo> infos)
    {
        if (IsDisposed) return;

        HashSet<IntPtr> alive = new HashSet<IntPtr>();
        foreach (WinInfo i in infos) alive.Add(i.Hwnd);
        List<IntPtr> dead = new List<IntPtr>();
        foreach (KeyValuePair<IntPtr, Card> kv in cards)
            if (!alive.Contains(kv.Key)) dead.Add(kv.Key);
        foreach (IntPtr h in dead)
        {
            Card c = cards[h];
            cards.Remove(h);
            flow.Controls.Remove(c);
            if (c.Pic.Image != null) { Image im = c.Pic.Image; c.Pic.Image = null; im.Dispose(); }
            if (c.Avatar != null) { c.Avatar.Dispose(); c.Avatar = null; }
            c.Dispose();
        }

        // 先算好每张卡显示的标题（自定义 > 自动），同名时加序号
        List<string> titles = new List<string>();
        foreach (WinInfo i in infos)
        {
            string custom = Names.Get(i.AccountKey);
            titles.Add(string.IsNullOrEmpty(custom) ? i.AutoName : custom);
        }
        for (int a = 0; a < titles.Count; a++)
        {
            int same = 0, total = 0;
            for (int b = 0; b < titles.Count; b++)
            {
                if (titles[b] != titles[a]) continue;
                total++;
                if (b <= a) same++;
            }
            if (total > 1) titles[a] = titles[a] + " " + same;
        }

        int idx = 0;
        foreach (WinInfo i in infos)
        {
            string title = titles[idx];
            idx++;
            Card c;
            if (!cards.ContainsKey(i.Hwnd))
            {
                c = new Card();
                c.Hwnd = i.Hwnd;
                c.Pid = i.Pid;
                c.AccountKey = i.AccountKey;
                c.Num.Text = title;
                IntPtr hw = i.Hwnd;
                Card cc = c;
                c.Click += delegate { ToggleWindow(hw); };
                c.Pic.Click += delegate { ToggleWindow(hw); };
                c.Num.Click += delegate { ToggleWindow(hw); };
                c.Sub.Click += delegate { ToggleWindow(hw); };
                c.Tip.Click += delegate { ToggleWindow(hw); };
                c.MouseEnter += delegate { cc.BackColor = Color.FromArgb(250, 250, 251); };
                c.MouseLeave += delegate { cc.BackColor = Color.White; };

                ContextMenuStrip cm = new ContextMenuStrip();
                cm.Items.Add("切换到该窗口 / 收起该窗口", null, delegate { ToggleWindow(hw); });
                cm.Items.Add("重命名这张卡片…", null, delegate { RenameCard(cc); });
                cm.Items.Add("收回任务栏", null, delegate { MinimizeWindow(hw); });
                cm.Items.Add(new ToolStripSeparator());
                cm.Items.Add("关闭该窗口", null, delegate { CloseOne(hw); });
                c.ContextMenuStrip = cm;
                c.Pic.ContextMenuStrip = cm;

                // 头像角标
                c.AvatarBox.Paint += delegate(object s, PaintEventArgs e)
                {
                    if (cc.Avatar == null) return;
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    DrawAvatar(e.Graphics, cc.Avatar, new Rectangle(0, 0, cc.AvatarBox.Width, cc.AvatarBox.Height));
                };
                c.AvatarBox.Click += delegate { ToggleWindow(hw); };

                c.Pic.Paint += delegate(object s, PaintEventArgs e)
                {
                    if (cc.Pic.Image == null)
                    {
                        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        using (SolidBrush br = new SolidBrush(Color.FromArgb(150, 155, 165)))
                        using (Font f = new Font("Microsoft YaHei UI", 9f))
                        {
                            StringFormat sf = new StringFormat();
                            sf.Alignment = StringAlignment.Center;
                            sf.LineAlignment = StringAlignment.Center;
                            e.Graphics.DrawString("暂无画面\n点一下切过去就有了", f, br,
                                new RectangleF(0, 0, cc.Pic.Width, cc.Pic.Height), sf);
                        }
                    }
                    // 账号头像在左上角 Badge 里画（见 AvatarBox.Paint）
                };
                cards[i.Hwnd] = c;
                flow.Controls.Add(c);
            }
            else c = cards[i.Hwnd];

            c.Pid = i.Pid;
            c.AccountKey = i.AccountKey;
            c.Num.Text = title;
            Color appColor = Color.FromArgb(32, 32, 32);
            foreach (AppDef app in Apps) if (app.Key == i.AppKey) appColor = app.Color;
            c.Num.ForeColor = appColor;

            string sub = i.AppDisplay;
            if (i.Title.Length == 0) sub += " · 登录窗口";
            if (i.InTray) sub += " · 在托盘";
            else if (i.Minimized) sub += " · 已收起（点卡片拉回来）";
            else sub += " · 显示中";
            c.Sub.Text = sub + "\r\n" + "PID " + i.Pid;

            if (i.InTray)
            {
                c.Tip.Text = "在托盘";
                c.Tip.ForeColor = Color.FromArgb(150, 150, 155);
            }
            else if (i.Minimized)
            {
                c.Tip.Text = "点卡片拉回";
                c.Tip.ForeColor = Color.FromArgb(7, 193, 96);
            }
            else
            {
                c.Tip.Text = "点击最小化";
                c.Tip.ForeColor = Color.FromArgb(240, 130, 30);
            }

            // 判定"有新消息"：红点变多 或 该账号 session.db 刚被写过
            bool newMsg = false;
            if (i.Unread >= 0)
            {
                if (c.Unread >= 0 && i.Unread > c.Unread + 12) newMsg = true;
                c.Unread = i.Unread;
            }
            if (i.DbStamp != 0)
            {
                if (c.DbStamp != 0 && i.DbStamp != c.DbStamp) newMsg = true;
                c.DbStamp = i.DbStamp;
            }
            // 正在看这个窗口就不闪，免得吵
            if (newMsg && GetForegroundWindow() != i.Hwnd) c.FlashUntil = DateTime.Now.AddSeconds(15);
            // 闪烁期间右上角让位给"新消息"
            if (DateTime.Now < c.FlashUntil)
            {
                c.Tip.Text = c.FlashOn ? "● 新消息" : "○ 新消息";
                c.Tip.ForeColor = Color.FromArgb(226, 54, 54);
            }

            if (i.Raw != null)
            {
                if (i.AppKey == "wechat")
                {
                    Bitmap av = CropAvatar(i.Raw);
                    if (av != null)
                    {
                        if (c.Avatar != null) c.Avatar.Dispose();
                        c.Avatar = av;
                        c.AvatarBox.Visible = true;
                        c.AvatarBox.BringToFront();
                        c.AvatarBox.Invalidate();
                    }
                }
                Bitmap scaled = FitImage(i.Raw, c.Pic.Width, c.Pic.Height);
                Image old = c.Pic.Image;
                c.Pic.Image = scaled;
                if (old != null) old.Dispose();
                i.Raw.Dispose();
            }

            if (flow.Controls.GetChildIndex(c) != idx - 1)
                flow.Controls.SetChildIndex(c, idx - 1);
        }

        lblCount.Text = "已管理 " + infos.Count + " 个窗口（微信 / 企业微信 / 飞书）· 每 2.5 秒自动刷新";
        lastInfos = infos;
        if (dumpPath != null) DumpControls();
    }

    void RenameCard(Card c)
    {
        string cur = c.Num.Text;
        using (RenameDialog d = new RenameDialog(cur, c.AccountKey))
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            Names.Set(c.AccountKey, d.Value);
        }
        wantRefresh = true;
    }

    void DumpControls()
    {
        StringBuilder sb = new StringBuilder();
        string dpi;
        using (Graphics gg = CreateGraphics()) dpi = gg.DpiX.ToString();
        sb.AppendLine("client=" + ClientSize.Width + "x" + ClientSize.Height
            + " autoscale=" + AutoScaleMode + " dpi=" + dpi);
        sb.AppendLine("flow=" + flow.Bounds + " pad=" + flow.Padding);
        foreach (Control c in flow.Controls)
        {
            sb.AppendLine("card=" + c.Bounds + " visible=" + c.Visible + " size=" + c.Size);
            foreach (Control ch in c.Controls)
                sb.AppendLine("   " + ch.GetType().Name + " " + ch.Bounds + " vis=" + ch.Visible
                    + " text='" + ch.Text.Replace("\r\n", " | ") + "'");
        }
        try { File.WriteAllText(dumpPath, sb.ToString(), Encoding.UTF8); }
        catch { }
    }

    // 账号 session.db 的写入指纹：来新消息/会话更新时它会变（窗口最小化、收托盘也照样在写）
    static long DbStampOf(string accountDir)
    {
        try
        {
            string p = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "xwechat_files"),
                accountDir, @"db_storage\session\session.db");
            if (!File.Exists(p)) return 0;
            FileInfo fi = new FileInfo(p);
            return fi.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerSecond + fi.Length;
        }
        catch { return 0; }
    }

    // 数一数左侧竖栏里的红色未读标记（微信红 #FA5151）
    static int CountUnreadRed(Bitmap b)
    {
        int xmax = (int)(b.Width * 0.08);
        int ystart = (int)(b.Height * 0.04);
        int cnt = 0;
        for (int y = ystart; y < b.Height; y += 2)
            for (int x = 0; x < xmax; x += 2)
            {
                Color c = b.GetPixel(x, y);
                if (c.R > 190 && c.G < 110 && c.B < 110 && (c.R - c.G) > 90) cnt++;
            }
        return cnt;
    }

    // 从微信窗口画面左上角裁出账号头像（按比例取，适配不同 DPI/窗口尺寸）
    static Bitmap CropAvatar(Bitmap raw)
    {
        try
        {
            int w = raw.Width, h = raw.Height;
            // 实测基准：1019x720 的微信 4.x 窗口里，头像在 (20,40)、边长 34；其它尺寸按比例缩放
            double k = w / 1019.0;
            int ax = (int)(20 * k);
            int ay = (int)(40 * k);
            int asz = (int)(34 * k);
            if (asz < 14) return null;
            Rectangle r = new Rectangle(ax, ay, asz, asz);
            if (r.Right > w || r.Bottom > h) return null;
            return raw.Clone(r, raw.PixelFormat);
        }
        catch { return null; }
    }

    static void DrawAvatar(Graphics g, Image img, Rectangle r)
    {
        int d = Math.Max(4, Math.Min(r.Width, r.Height) / 4);
        using (GraphicsPath gp = new GraphicsPath())
        {
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            using (SolidBrush bg = new SolidBrush(Color.White)) g.FillPath(bg, gp);
            Rectangle inner = new Rectangle(r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4);
            Region old = g.Clip;
            g.SetClip(gp);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(img, inner);
            g.Clip = old;
            using (Pen pen = new Pen(Color.White, 2f)) g.DrawPath(pen, gp);
        }
    }

    Bitmap FitImage(Bitmap src, int bw, int bh)
    {
        Bitmap dst = new Bitmap(bw, bh);
        using (Graphics g = Graphics.FromImage(dst))
        {
            g.Clear(Color.FromArgb(240, 240, 242));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            double s = Math.Min((double)bw / src.Width, (double)bh / src.Height);
            int w = (int)(src.Width * s), h = (int)(src.Height * s);
            g.DrawImage(src, (bw - w) / 2, (bh - h) / 2, w, h);
        }
        return dst;
    }

    // ---------- 唤起 ----------
    void ActivateWindow(IntPtr hwnd)
    {
        if (!IsWindow(hwnd)) { wantRefresh = true; return; }
        if (!IsWindowVisible(hwnd) || IsParked(hwnd))
        {
            // 收进托盘的窗口内容已被卸载，外部 ShowWindow 只能拉出空壳（实测纯白且不会重绘）
            ShowMe();
            lblHint.Text = "这个窗口收在托盘里：外部唤起会得到白屏（软件本身的限制）。请点右下角托盘里的图标打开它。";
            lblHint.ForeColor = Color.FromArgb(200, 60, 40);
            tray.ShowBalloonTip(3000, "窗口在托盘里",
                "该窗口已收进托盘，外部唤起只会得到白屏。请点右下角托盘里的图标打开。",
                ToolTipIcon.Info);
            return;
        }
        if (IsIconic(hwnd))
        {
            PostMessage(hwnd, WM_SYSCOMMAND, (IntPtr)SC_RESTORE, IntPtr.Zero);
            ShowWindow(hwnd, SW_RESTORE);
            Thread.Sleep(120);

            RECT rr;
            if (GetWindowRect(hwnd, out rr))
            {
                int w = rr.R - rr.L, h = rr.B - rr.T;
                if (w < 400 || h < 300 || rr.L <= -30000)
                {
                    Size s;
                    if (!lastSize.TryGetValue(hwnd, out s) || s.Width < 400 || s.Height < 300)
                        s = new Size(1000, 720);
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    if (s.Width > wa.Width) s.Width = wa.Width - 80;
                    if (s.Height > wa.Height) s.Height = wa.Height - 80;
                    MoveWindow(hwnd, wa.Left + (wa.Width - s.Width) / 2,
                        wa.Top + (wa.Height - s.Height) / 2, s.Width, s.Height, true);
                    Thread.Sleep(150);
                }
            }
        }
        else ShowWindow(hwnd, 5);

        IntPtr fg = GetForegroundWindow();
        uint fgPid, dummy;
        uint fgThread = GetWindowThreadProcessId(fg, out fgPid);
        uint myThread = GetCurrentThreadId();
        uint targetThread = GetWindowThreadProcessId(hwnd, out dummy);

        AttachThreadInput(myThread, fgThread, true);
        AttachThreadInput(myThread, targetThread, true);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        AttachThreadInput(myThread, targetThread, false);
        AttachThreadInput(myThread, fgThread, false);

        if (GetForegroundWindow() != hwnd)
        {
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            SetForegroundWindow(hwnd);
        }
    }

    void CloseOne(IntPtr hwnd)
    {
        DialogResult r = MessageBox.Show("确定要关闭这个窗口吗？该窗口所在的程序进程会退出。",
            "关闭窗口", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (r != DialogResult.OK) return;
        PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        wantRefresh = true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312)
        {
            int id = m.WParam.ToInt32() - 100;
            if (id >= 0 && id < 9 && id < lastInfos.Count)
                ToggleWindow(lastInfos[id].Hwnd);
            return;
        }
        base.WndProc(ref m);
    }

    // ---------- 启动 / 多开 ----------
    void ShowLaunchMenu(Control anchor)
    {
        ContextMenuStrip m = new ContextMenuStrip();
        m.Items.Add("新开一个微信（多开）", null, delegate { Launch(Apps[0], true); });
        m.Items.Add("打开企业微信", null, delegate { Launch(Apps[1], false); });
        m.Items.Add("打开飞书", null, delegate { Launch(Apps[2], false); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("刷新列表", null, delegate { wantRefresh = true; });
        m.Show(anchor, new Point(0, anchor.Height + 2));
    }

    void Launch(AppDef app, bool multi)
    {
        string exe = ResolveExe(app);
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
        {
            MessageBox.Show("没有找到 " + app.Display + " 的程序位置。请先手动启动一次 " + app.Display + "，或用说明里的方法手动指定。",
                "找不到程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!multi)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe);
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { MessageBox.Show("启动 " + app.Display + " 失败。", "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            wantRefresh = true;
            return;
        }

        btnNew.Enabled = false;
        btnNew.Text = "启动中…";
        Thread th = new Thread(delegate()
        {
            bool ok = false;
            try
            {
                List<int> roots = new List<int>();
                foreach (string nm in app.Procs)
                    foreach (Process p in Process.GetProcessesByName(nm))
                    {
                        try { if (p.MainWindowHandle != IntPtr.Zero) roots.Add(p.Id); } catch { }
                    }
                foreach (int pid in roots) ReleaseMutexes(pid);
                ok = StartAndWait(exe, app);
            }
            catch { }
            BeginInvoke(new Action(delegate()
            {
                btnNew.Enabled = true;
                btnNew.Text = "新开 / 打开 ▾";
                if (!ok) MessageBox.Show("启动失败，" + app.Display + " 可能拒绝了新实例。请稍后重试。", "启动失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                wantRefresh = true;
            }));
        });
        th.IsBackground = true;
        th.Start();
    }

    static bool StartAndWait(string exe, AppDef app)
    {
        ProcessStartInfo psi = new ProcessStartInfo(exe);
        psi.WorkingDirectory = Path.GetDirectoryName(exe);
        psi.UseShellExecute = false;
        Process p = Process.Start(psi);
        if (p == null) return false;
        for (int i = 0; i < 40; i++)
        {
            Thread.Sleep(400);
            try { if (p.HasExited) return false; } catch { return false; }
            if (WindowsOf(p.Id, app).Count > 0) return true;
        }
        return false;
    }

    // ---------- 互斥体释放（微信 4.x 多开）----------
    static string ReadUniStr(IntPtr p)
    {
        int bytes = Marshal.ReadInt16(p, 0);
        if (bytes <= 0) return "";
        IntPtr sp = Marshal.ReadIntPtr(p, 8);
        return sp == IntPtr.Zero ? "" : Marshal.PtrToStringUni(sp, bytes / 2);
    }

    static string SafeQuery(IntPtr h, int cls)
    {
        string res = null;
        Thread t = new Thread(delegate()
        {
            IntPtr buf = Marshal.AllocHGlobal(8192);
            try { int rl; if (NtQueryObject(h, cls, buf, 8192, out rl) == 0) res = ReadUniStr(buf); }
            catch { }
            finally { Marshal.FreeHGlobal(buf); }
        });
        t.IsBackground = true;
        t.Start();
        if (!t.Join(400)) return null;
        return res;
    }

    static bool IsSingleInstanceMutex(string name)
    {
        if (name == null) return false;
        return name.Contains("_Win_User_Identity_Mutex") || name.Contains("Multi_Process_Mutex");
    }

    static int ReleaseMutexes(int pid)
    {
        IntPtr proc = OpenProcess(PROCESS_DUP_HANDLE, false, pid);
        if (proc == IntPtr.Zero) return -1;
        int len = 1 << 20, needed = 0, status = -1;
        IntPtr buf = IntPtr.Zero;
        for (int i = 0; i < 30; i++)
        {
            buf = Marshal.AllocHGlobal(len);
            status = NtQuerySystemInformation(64, buf, len, out needed);
            if (status == 0) break;
            Marshal.FreeHGlobal(buf); buf = IntPtr.Zero;
            len = needed + 65536;
        }
        if (status != 0) { CloseHandle(proc); return -1; }

        int acc = 0;
        long count = Marshal.ReadIntPtr(buf).ToInt64();
        IntPtr entry = IntPtr.Add(buf, 16);
        for (long i = 0; i < count; i++)
        {
            IntPtr e = IntPtr.Add(entry, (int)(i * 40));
            if (Marshal.ReadIntPtr(e, 8).ToInt64() != (long)pid) continue;
            IntPtr hval = Marshal.ReadIntPtr(e, 16);
            IntPtr dup;
            if (!DuplicateHandle(proc, hval, GetCurrentProcess(), out dup, 0, false, DUPLICATE_SAME_ACCESS)) continue;
            string type = SafeQuery(dup, 2);
            string name = type == "Mutant" ? SafeQuery(dup, 1) : null;
            CloseHandle(dup);
            if (IsSingleInstanceMutex(name))
            {
                IntPtr dummy;
                if (DuplicateHandle(proc, hval, proc, out dummy, 0, false, DUPLICATE_CLOSE_SOURCE)) acc++;
            }
        }
        Marshal.FreeHGlobal(buf);
        CloseHandle(proc);
        return acc;
    }

    // ---------- 定位程序 ----------
    static string ResolveExe(AppDef app)
    {
        if (!string.IsNullOrEmpty(app.Exe) && File.Exists(app.Exe)) return app.Exe;

        // 1) 正在运行的进程直接拿路径（最可靠）
        foreach (string nm in app.Procs)
            foreach (Process pr in Process.GetProcessesByName(nm))
            {
                try
                {
                    string pth = pr.MainModule.FileName;
                    if (!string.IsNullOrEmpty(pth) && File.Exists(pth)) { app.Exe = pth; return pth; }
                }
                catch { }
            }

        // 2) 注册表：InstallLocation / DisplayIcon
        List<string> cand = new List<string>();
        try
        {
            RegistryKey[] roots = new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser };
            string[] subs = new string[] {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" };
            foreach (RegistryKey rk in roots)
                foreach (string sub in subs)
                {
                    RegistryKey k = rk.OpenSubKey(sub);
                    if (k == null) continue;
                    foreach (string sn in k.GetSubKeyNames())
                    {
                        RegistryKey sk = k.OpenSubKey(sn);
                        if (sk == null) continue;
                        string dn = sk.GetValue("DisplayName") as string;
                        if (string.IsNullOrEmpty(dn)) continue;
                        bool hit = false;
                        foreach (string w in app.RegWords) if (dn.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
                        if (!hit) continue;
                        if (dn.Contains("开发者工具") || dn.Contains("文档转换")) continue;
                        string loc = sk.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc))
                        {
                            loc = loc.Trim().Trim('"');
                            foreach (string ex in app.ExeNames) cand.Add(Path.Combine(loc, ex));
                        }
                        string icon = sk.GetValue("DisplayIcon") as string;
                        if (!string.IsNullOrEmpty(icon))
                        {
                            icon = icon.Trim();
                            int comma = icon.LastIndexOf(',');
                            if (comma > 0) icon = icon.Substring(0, comma);
                            icon = icon.Trim().Trim('"');
                            if (icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) cand.Add(icon);
                        }
                    }
                }
        }
        catch { }

        // 3) 常见安装位置
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] rootsAll = new string[] { pf, pf86, "D:\\Program Files", "D:\\Program Files (x86)", lad, Path.Combine(lad, "Programs") };
        foreach (string r in rootsAll)
        {
            if (string.IsNullOrEmpty(r)) continue;
            foreach (string ex in app.ExeNames)
            {
                cand.Add(Path.Combine(r, Path.GetFileNameWithoutExtension(ex) + "\\" + ex));
                cand.Add(Path.Combine(r, "Tencent\\" + Path.GetFileNameWithoutExtension(ex) + "\\" + ex));
                cand.Add(Path.Combine(r, Path.GetFileNameWithoutExtension(ex) + "\\app\\" + ex));
            }
        }

        foreach (string p in cand) if (File.Exists(p)) { app.Exe = p; return p; }
        return null;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--dump") { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        MainForm f = new MainForm();
        if (args.Length >= 2 && args[0] == "--dump")
        {
            f.dumpPath = args[1];
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 6000;
            t.Tick += delegate { f.realExit = true; f.Close(); };
            t.Start();
        }
        Application.Run(f);
    }
}

// 重命名对话框
public class RenameDialog : Form
{
    TextBox box;
    public string Value { get { return box.Text.Trim(); } }

    public RenameDialog(string current, string key)
    {
        Text = "重命名卡片";
        ClientSize = new Size(360, 150);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = new Font("Microsoft YaHei UI", 9f);
        ShowInTaskbar = false;

        Label l = new Label();
        l.Text = "给这张卡片起个名字（留空则恢复自动名称）\r\n账号标识：" + key;
        l.ForeColor = Color.Gray;
        l.Location = new Point(16, 12);
        l.Size = new Size(330, 40);
        Controls.Add(l);

        box = new TextBox();
        box.Text = current;
        box.Location = new Point(16, 56);
        box.Size = new Size(328, 26);
        box.SelectAll();
        Controls.Add(box);

        Button ok = new Button();
        ok.Text = "确定";
        ok.DialogResult = DialogResult.OK;
        ok.Location = new Point(176, 100);
        ok.Size = new Size(80, 30);
        Controls.Add(ok);

        Button cancel = new Button();
        cancel.Text = "取消";
        cancel.DialogResult = DialogResult.Cancel;
        cancel.Location = new Point(264, 100);
        cancel.Size = new Size(80, 30);
        Controls.Add(cancel);

        AcceptButton = ok;
        CancelButton = cancel;
    }
}
