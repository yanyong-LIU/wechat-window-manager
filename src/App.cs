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

public class WinInfo
{
    public IntPtr Hwnd;
    public int Pid;
    public string Title = "";
    public DateTime Started = DateTime.MinValue;
    public Bitmap Raw;
    public int W, H;
    public bool Minimized;   // 最小化到任务栏（还能安全还原）
    public bool InTray;      // 收进托盘：内容已被微信卸载，外部唤起只会得到白屏
}

public class Card : Panel
{
    public IntPtr Hwnd;
    public int Pid;
    public PictureBox Pic;
    public Label Num, Sub, Tip;

    public Card()
    {
        Size = new Size(214, 264);
        Margin = new Padding(8);
        BackColor = Color.White;
        BorderStyle = BorderStyle.FixedSingle;

        Num = new Label();
        Num.Text = "微信";
        Num.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
        Num.ForeColor = Color.FromArgb(32, 32, 32);
        Num.Location = new Point(8, 8);
        Num.Size = new Size(120, 22);
        Num.BackColor = Color.White;

        Tip = new Label();
        Tip.Text = "点击切换";
        Tip.Font = new Font("Microsoft YaHei UI", 8f);
        Tip.ForeColor = Color.FromArgb(7, 193, 96);
        Tip.Location = new Point(122, 9);
        Tip.Size = new Size(80, 20);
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

        Controls.Add(Num);
        Controls.Add(Tip);
        Controls.Add(Pic);
        Controls.Add(Sub);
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
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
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

    // ---------- UI ----------
    FlowLayoutPanel flow;
    Label lblCount, lblHint;
    Button btnRefresh, btnNew;
    NotifyIcon tray;
    Dictionary<IntPtr, Card> cards = new Dictionary<IntPtr, Card>();
    List<WinInfo> lastInfos = new List<WinInfo>();
    static Dictionary<int, IntPtr> lastHwnd = new Dictionary<int, IntPtr>();
    static Dictionary<IntPtr, Size> lastSize = new Dictionary<IntPtr, Size>();  // 每个窗口最后一次的正常尺寸
    // 面板抢到焦点之前，谁是前台窗口。点卡片时用它判断"这次点击是切换还是收起"
    static volatile IntPtr prevFore = IntPtr.Zero;
    static IntPtr lastSampleFg = IntPtr.Zero;
    static IntPtr lastShown = IntPtr.Zero;   // 最近一次被本工具切到前面的窗口
    volatile bool wantRefresh = true;
    volatile bool closingAll = false;
    string wechatPath;
    static string dumpPath;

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
        btnNew.Text = "新开一个微信";
        btnNew.Size = new Size(112, 30);
        btnNew.FlatStyle = FlatStyle.Flat;
        btnNew.Click += delegate { OnNewInstance(); };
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
            btnNew.Location = new Point(top.Width - 200, 12);
        };
        btnRefresh.Location = new Point(622, 12);
        btnNew.Location = new Point(500, 12);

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
        Controls.Add(top);   // 最后添加，保证上下工具条先占位，填充区只吃剩余空间

        lblHint = new Label();
        lblHint.Text = "点卡片：切到那个微信；再点一次：把它收进任务栏。快捷键 Ctrl+Alt+1~9 同理。";
        lblHint.ForeColor = Color.Gray;
        lblHint.Location = new Point(14, 8);
        lblHint.AutoSize = true;
        bottom.Controls.Add(lblHint);

        // tray
        tray = new NotifyIcon();
        try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch { tray.Icon = SystemIcons.Application; }
        tray.Text = "微信窗口管家";
        tray.Visible = true;
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add("显示面板", null, delegate { ShowMe(); });
        menu.Items.Add("新开一个微信", null, delegate { OnNewInstance(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, delegate { realExit = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { ShowMe(); };

        wechatPath = FindWechat();
        for (int i = 0; i < 9; i++) RegisterHotKey(Handle, 100 + i, MOD_CONTROL | MOD_ALT, (uint)('1' + i));

        Thread th = new Thread(ScanLoop);
        th.IsBackground = true;
        th.Start();

        // 记录"面板抢焦点之前是谁在前台"，用于卡片点击的切换/收起判断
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

    // 点卡片：目标窗口本来就在最前 → 收起它；否则切过去
    void ToggleWindow(IntPtr hwnd)
    {
        if (!IsWindow(hwnd)) { wantRefresh = true; return; }

        bool visible = IsWindowVisible(hwnd);
        bool iconic = IsIconic(hwnd);

        // 最小化到任务栏的窗口、或者正被我们面板挡住前台的窗口，都算"已展示"→ 收起
        if (visible && !iconic && (hwnd == prevFore || (hwnd == lastShown && prevFore == Handle)))
        {
            MinimizeWindow(hwnd);
            return;
        }
        ActivateWindow(hwnd);
        lastShown = hwnd;
        prevFore = hwnd;
    }

    static bool IconicForegroundOf(IntPtr hwnd) { return GetForegroundWindow() == hwnd; }

    void MinimizeWindow(IntPtr hwnd)
    {
        PostMessage(hwnd, WM_SYSCOMMAND, (IntPtr)SC_MINIMIZE, IntPtr.Zero);
        ShowWindow(hwnd, SW_MINIMIZE);
        if (lastShown == hwnd) lastShown = IntPtr.Zero;
        lblHint.Text = "已收起这个微信窗口（再点一次卡片就会拉回来）。";
        lblHint.ForeColor = Color.FromArgb(90, 90, 90);
        wantRefresh = true;
    }

    bool realExit = false;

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
        UnregisterHotKey(Handle, 0);
        for (int i = 0; i < 9; i++) UnregisterHotKey(Handle, 100 + i);
        base.OnFormClosing(e);
    }

    void ShowMe()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    // ---------- window enumeration ----------
    // 按窗口类名识别微信主窗口：最小化到托盘时窗口仍在，只是被挪到 -32000 且尺寸变 160x28，
    // 所以绝不能用"可见 + 大于 200x200"来筛，否则最小化后整张卡片就消失。
    static string ClassNameOf(IntPtr h)
    {
        StringBuilder sb = new StringBuilder(256);
        GetClassName(h, sb, 256);
        return sb.ToString();
    }

    static bool IsWechatMain(IntPtr h)
    {
        string c = ClassNameOf(h);
        return c.Contains("QWindowIcon") || c == "WeChatMainWndForPC" || c == "WeChatMainWndForPC2";
    }

    static List<IntPtr> WindowsOf(int pid)
    {
        List<IntPtr> list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint p;
            GetWindowThreadProcessId(h, out p);
            if ((int)p != pid) return true;
            if (!IsWechatMain(h)) return true;
            list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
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
        if (IsFlat(b)) { b.Dispose(); return null; }   // 抓成纯黑/纯白说明这张图没内容，别覆盖上一张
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
        string[] names = new string[] { "Weixin", "WeChat" };
        HashSet<int> pids = new HashSet<int>();
        foreach (string nm in names)
        {
            foreach (Process p in Process.GetProcessesByName(nm))
            {
                try
                {
                    DateTime started = DateTime.MinValue;
                    try { started = p.StartTime; } catch { }
                    IntPtr best = IntPtr.Zero;
                    int bestArea = -1;
                    List<IntPtr> wins = WindowsOf(p.Id);

                    // 优先沿用上一次识别到的窗口句柄，避免最小化/还原时在候选窗口间来回跳
                    IntPtr last = lastHwnd.ContainsKey(p.Id) ? lastHwnd[p.Id] : IntPtr.Zero;
                    if (last != IntPtr.Zero && wins.Contains(last)) best = last;

                    if (best == IntPtr.Zero)
                    {
                        foreach (IntPtr h in wins)
                        {
                            RECT r;
                            if (!GetWindowRect(h, out r)) continue;
                            int w = r.R - r.L, hh = r.B - r.T;
                            int area = w * hh;
                            if (area > bestArea) { bestArea = area; best = h; }
                        }
                    }
                    if (best == IntPtr.Zero) continue;
                    lastHwnd[p.Id] = best;
                    pids.Add(p.Id);

                    // 记录正常尺寸，供从托盘还原时兜底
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
                    StringBuilder sb = new StringBuilder(256);
                    GetWindowText(best, sb, 256);
                    wi.Title = sb.ToString();
                    wi.Minimized = IsIconic(best);
                    wi.InTray = !IsWindowVisible(best);
                    int cw, ch;
                    wi.Raw = GrabWindow(best, out cw, out ch);
                    wi.W = cw; wi.H = ch;
                    infos.Add(wi);
                }
                catch { }
            }
        }
        infos.Sort(delegate(WinInfo a, WinInfo b) { return a.Started.CompareTo(b.Started); });

        if (closingAll) return;
        try { BeginInvoke(new Action(delegate { Apply(infos); })); }
        catch { }
    }

    // ---------- UI update ----------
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
            c.Dispose();
        }

        int idx = 0;
        foreach (WinInfo i in infos)
        {
            idx++;
            Card c;
            if (!cards.ContainsKey(i.Hwnd))
            {
                c = new Card();
                c.Hwnd = i.Hwnd;
                c.Pid = i.Pid;
                c.Num.Text = "微信 " + idx;
                IntPtr hw = i.Hwnd;
                c.Click += delegate { ToggleWindow(hw); };
                c.Pic.Click += delegate { ToggleWindow(hw); };
                c.Num.Click += delegate { ToggleWindow(hw); };
                c.Sub.Click += delegate { ToggleWindow(hw); };
                c.Tip.Click += delegate { ToggleWindow(hw); };
                c.MouseEnter += delegate { c.BackColor = Color.FromArgb(250, 250, 251); };
                c.MouseLeave += delegate { c.BackColor = Color.White; };
                ContextMenuStrip cm = new ContextMenuStrip();
                cm.Items.Add("切换到该窗口 / 收起该窗口", null, delegate { ToggleWindow(hw); });
                cm.Items.Add("收回任务栏", null, delegate { MinimizeWindow(hw); });
                cm.Items.Add("关闭该窗口", null, delegate { CloseOne(hw); });
                c.ContextMenuStrip = cm;
                c.Pic.ContextMenuStrip = cm;
                // 没有画面时（最小化/托盘/还没抓过图）在缩略图区给个提示
                c.Pic.Paint += delegate(object s, PaintEventArgs e)
                {
                    if (c.Pic.Image != null) return;
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(150, 155, 165)))
                    using (Font f = new Font("Microsoft YaHei UI", 9f))
                    {
                        StringFormat sf = new StringFormat();
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        e.Graphics.DrawString("暂无画面\n点一下切过去就有了", f, br,
                            new RectangleF(0, 0, c.Pic.Width, c.Pic.Height), sf);
                    }
                };
                cards[i.Hwnd] = c;
                flow.Controls.Add(c);
            }
            else
            {
                c = cards[i.Hwnd];
                c.Num.Text = "微信 " + idx;
            }

            c.Pid = i.Pid;
            string sub = i.Title;
            if (sub.Length == 0) sub = "登录窗口（未进入微信）";
            if (i.InTray) sub += " · 在托盘（双击托盘图标打开）";
            else if (i.Minimized) sub += " · 已收起（点击拉回来）";
            c.Sub.Text = sub + "\r\nPID " + i.Pid;

            // 右上角提示跟着状态走：能收起就写"点击最小化"，否则写"点击切换"
            if (i.InTray)
            {
                c.Tip.Text = "在托盘";
                c.Tip.ForeColor = Color.FromArgb(150, 150, 155);
            }
            else if (i.Minimized)
            {
                c.Tip.Text = "点击拉回来";
                c.Tip.ForeColor = Color.FromArgb(7, 193, 96);
            }
            else
            {
                c.Tip.Text = "点击最小化";
                c.Tip.ForeColor = Color.FromArgb(240, 130, 30);
            }

            if (i.Raw != null)
            {
                Bitmap scaled = FitImage(i.Raw, c.Pic.Width, c.Pic.Height);
                Image old = c.Pic.Image;
                c.Pic.Image = scaled;
                if (old != null) old.Dispose();
                i.Raw.Dispose();
            }

            if (flow.Controls.GetChildIndex(c) != idx - 1)
                flow.Controls.SetChildIndex(c, idx - 1);
        }

        lblCount.Text = "已管理 " + infos.Count + " 个微信窗口 · 列表每 2.5 秒自动刷新";
        lastInfos = infos;
        if (dumpPath != null) DumpControls();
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

    // ---------- activation ----------
    void ActivateWindow(IntPtr hwnd)
    {
        if (!IsWindow(hwnd))
        {
            wantRefresh = true;
            return;
        }
        if (!IsWindowVisible(hwnd))
        {
            // 微信"收进托盘"时会把窗口内容卸载掉，只剩一个空壳（实测：PrintWindow 抓到纯白）。
            // 外部程序 ShowWindow/SC_RESTORE 只能把这个空壳拉出来，微信之后也不会自己重绘，
            // 屏幕上就是一个大白框 —— 所以这里坚决不碰窗口，改提示用户走微信自己的托盘入口。
            ShowMe();
            lblHint.Text = "这个微信号收在托盘里：外部唤起会得到白屏（微信的限制）。请双击右下角托盘里的微信图标打开它。";
            lblHint.ForeColor = Color.FromArgb(200, 60, 40);
            tray.ShowBalloonTip(3000, "微信在托盘里",
                "该微信号已收进托盘，外部唤起只会得到白屏。请双击右下角托盘里的微信图标打开。",
                ToolTipIcon.Info);
            return;
        }
        if (IsIconic(hwnd))
        {
            // 任务栏最小化是正常最小化，走系统还原即可（和点任务栏按钮同一个动作）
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
        else ShowWindow(hwnd, 5); // SW_SHOW

        uint fgPid;
        IntPtr fg = GetForegroundWindow();
        uint fgThread = GetWindowThreadProcessId(fg, out fgPid);
        uint myThread = GetCurrentThreadId();
        uint dummy;
        uint targetThread = GetWindowThreadProcessId(hwnd, out dummy);

        AttachThreadInput(myThread, fgThread, true);
        AttachThreadInput(myThread, targetThread, true);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        AttachThreadInput(myThread, targetThread, false);
        AttachThreadInput(myThread, fgThread, false);

        if (GetForegroundWindow() != hwnd)
        {
            // fallback: 模拟一次 ALT 键解锁前台权限
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            SetForegroundWindow(hwnd);
        }
    }

    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    void CloseOne(IntPtr hwnd)
    {
        DialogResult r = MessageBox.Show("确定要关闭这个微信窗口吗？该窗口所在的微信进程会退出。",
            "关闭窗口", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (r != DialogResult.OK) return;
        PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        wantRefresh = true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312) // WM_HOTKEY
        {
            int id = m.WParam.ToInt32() - 100;
            if (id >= 0 && id < 9 && id < lastInfos.Count)
                ToggleWindow(lastInfos[id].Hwnd);
            return;
        }
        base.WndProc(ref m);
    }

    // ---------- new instance ----------
    void OnNewInstance()
    {
        if (string.IsNullOrEmpty(wechatPath) || !File.Exists(wechatPath))
        {
            wechatPath = FindWechat();
            if (string.IsNullOrEmpty(wechatPath) || !File.Exists(wechatPath))
            {
                MessageBox.Show("未能定位微信程序，请把 Weixin.exe 放到默认安装目录，或联系开发者增加手动指定。",
                    "找不到微信", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        btnNew.Enabled = false;
        btnNew.Text = "启动中…";
        Thread th = new Thread(delegate()
        {
            bool ok = false;
            try
            {
                List<int> roots = RootPids("Weixin");
                if (roots.Count == 0) roots = RootPids("WeChat");
                foreach (int pid in roots) ReleaseMutexes(pid);
                ok = StartAndWait(wechatPath);
            }
            catch { }
            BeginInvoke(new Action(delegate()
            {
                btnNew.Enabled = true;
                btnNew.Text = "新开一个微信";
                if (!ok) MessageBox.Show("启动失败，微信可能拒绝了新实例。请稍后重试。", "启动失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                wantRefresh = true;
            }));
        });
        th.IsBackground = true;
        th.Start();
    }

    static List<int> RootPids(string name)
    {
        List<int> res = new List<int>();
        foreach (Process p in Process.GetProcessesByName(name))
        {
            try { if (p.MainWindowHandle != IntPtr.Zero) res.Add(p.Id); }
            catch { }
        }
        return res;
    }

    static bool StartAndWait(string exe)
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
            if (WindowsOf(p.Id).Count > 0) return true;
        }
        return false;
    }

    // ---------- mutex release (same approach validated on WeChat 4.x) ----------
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
        return name.Contains("_Win_User_Identity_Mutex")
            || name.Contains("Multi_Process_Mutex");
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

    static string FindWechat()
    {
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
                        if (dn == null) continue;
                        if (dn.Contains("企业微信") || dn.Contains("WeCom") || dn.Contains("开发者工具")) continue;
                        if (!(dn.Contains("微信") || dn.Contains("WeChat") || dn.Contains("Weixin"))) continue;
                        string loc = sk.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc))
                        {
                            loc = loc.Trim().Trim('"');
                            cand.Add(Path.Combine(loc, "Weixin.exe"));
                            cand.Add(Path.Combine(loc, "WeChat.exe"));
                        }
                    }
                }
        }
        catch { }

        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        cand.Add(Path.Combine(pf, @"Tencent\Weixin\Weixin.exe"));
        cand.Add(Path.Combine(pf, @"Tencent\WeChat\WeChat.exe"));
        cand.Add(Path.Combine(pf86, @"Tencent\Weixin\Weixin.exe"));
        cand.Add(Path.Combine(pf86, @"Tencent\WeChat\WeChat.exe"));
        foreach (string p in cand) if (File.Exists(p)) return p;

        foreach (string nm in new string[] { "Weixin", "WeChat" })
            foreach (Process pr in Process.GetProcessesByName(nm))
            {
                try { if (File.Exists(pr.MainModule.FileName)) return pr.MainModule.FileName; }
                catch { }
            }
        return null;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--dump") dumpPath = args[1];
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        MainForm f = new MainForm();
        if (dumpPath != null)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 6000;
            t.Tick += delegate { f.realExit = true; f.Close(); };
            t.Start();
        }
        Application.Run(f);
    }
}


