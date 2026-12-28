using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace EyeFatigueReminder
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        static Mutex mutex;

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--preview") { Preview.SavePreview(args[1]); return; }
            if (args.Length >= 2 && args[0] == "--icon") { Preview.SaveIcon(args[1]); return; }

            bool createdNew;
            mutex = new Mutex(true, "EyeFatigueReminder_SingleInstance_v1", out createdNew);
            if (!createdNew) return;

            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new EyeForm());
        }
    }

    class EyeForm : Form
    {
        // ---------- Win32 (per-pixel alpha layered window) ----------
        const int WS_EX_LAYERED = 0x80000;
        const int WS_EX_TOOLWINDOW = 0x80;
        const int WS_EX_NOACTIVATE = 0x08000000;
        const int ULW_ALPHA = 0x02;

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr hObject);
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        // ---------- 状态 ----------
        float dpiScale = 1f;
        int logicalSize = 112;
        int W;
        Bitmap bmp;
        Bitmap baseBmp;          // 缓存静态底图（球体+眼球），眨眼/疲劳/晃动叠加层时只重画动态部分
        bool baseValid;
        float baseFatigue = -1f, baseSwayRot = 0f, baseSwayDx = 0f, baseGazeX = 0f, baseGazeY = 0f;
        float baseSlimeRot = 0f, baseSlimeSx = 1f, baseSlimeSy = 1f, baseSlimeJelly = 0f;
        float baseTearWell = 0f, baseTremble = 0f, baseCollapse = 0f;
        System.Windows.Forms.Timer timer;
        int timerInterval = -1;
        Stopwatch sw = new Stopwatch();
        double lastMs;
        Random rnd = new Random();

        // 眨眼：phase 0=睁眼 1=合上 2=闭合停顿 3=睁开
        int phase = 0;
        double phaseStart, nextBlink;
        double p = 0;
        const double CloseMs = 240.0, HoldMs = 70.0, OpenMs = 310.0;
        bool paused = false;

        // 疲劳与休息：固定倒计时（不检测键鼠）
        // 0～30 分钟：疲劳每 5 分钟一级，30 分钟非常疲惫、不停眨眼并出现“开始休息”
        // 30～35 分钟：强忍酸痛、频繁眨眼；35 分钟：眼眶饱含泪水 + 眼球控制不住抖动
        // 40 分钟：到达极限，整个眼睛瘫软趴下 + 不停流泪（倒计时停在 40 分钟）
        // 点“开始休息”后休息 5 分钟：恢复条走满的同时，眼睛状态跟着恢复进度一点点变轻松
        double NominalMinuteMs = 60.0 * 1000.0;
        double RemindAtMs = 30.0 * 60.0 * 1000.0;
        double WorkLimitMs = 40.0 * 60.0 * 1000.0;
        double RestNeedMs = 5.0 * 60.0 * 1000.0;
        const int CycleWork = 0;      // 工作中：0～40 分钟倒计时
        const int CycleResting = 2;   // 休息中：5 分钟恢复条，走满后等用户点“休息好了”
        int cycleState = CycleWork;
        double workElapsedMs = 0.0;
        double restElapsedMs = 0.0;
        double fatigue = 0.0;
        double restStartFatigue = 0.0;
        Preview.EyeFx fx;            // 当前画面使用的极限疲劳特效强度
        Preview.EyeFx restStartFx;    // 开始休息瞬间的特效强度，休息时随进度恢复
        RestConfirmButton restBtn;

        // 随机左右晃动 / 歪头（增加灵动感；越累晃得越慢越沉）
        // mode: 0 待机 1 晃出去 2 短暂停留 3 晃回来
        int swayMode = 0;
        double swayStart, swayDur, swayHold, nextSwayAt;
        float swayRot = 0f, swayDx = 0f, swayFromRot = 0f, swayFromDx = 0f, swayToRot = 0f, swayToDx = 0f;

        // 偶尔随机东张西望（不跟随鼠标，只是低频小幅看四周，保持眼神灵动）
        // mode: 0 待机 1 看过去 2 停留 3 看回正前方
        float gazeX = 0f, gazeY = 0f;
        int gazeMode = 0;
        int gazeHops = 0;
        bool gazeIsMedium = false;
        int smallGlanceCount = 0;
        int smallGlanceTarget = 2;
        double gazeStart, gazeDur, gazeHold, nextGazeAt;
        float gazeFromX = 0f, gazeFromY = 0f, gazeToX = 0f, gazeToY = 0f;

        // 每隔 3～5 分钟一次的“史莱姆”大动作：整个眼睛滑动、挤压拉伸、回弹，按疲劳程度切换 3 种风格
        // style: 0 低疲劳·Q弹弹跳  1 中疲劳·软软滑行  2 高疲劳·瘫软拖行
        bool slimeActive = false;
        int slimeStyle = 0;
        double slimeStart, slimeDur, nextSlimeAt;
        float slimeMoveX = 0f, slimeMoveY = 0f, slimeRotAmt = 0f, slimeStretch = 0.1f;
        float slimeRot = 0f, slimeSx = 1f, slimeSy = 1f, slimeJelly = 0f;
        int slimeBaseLocX, slimeBaseLocY;
        double timeScale = 1.0;

        // 画面无变化时不重绘（待机时 CPU 接近 0）
        bool hasRendered;
        float lastP = -1f, lastFatigue = -1f, lastRemain = -1f, lastSwayRot = 0f, lastSwayDx = 0f, lastGazeX = 0f, lastGazeY = 0f;
        bool lastPaused, lastRest;
        double lastRenderMs = -1000.0;

        // 拖动
        bool dragging;
        Point dragCursor, dragLoc;

        ContextMenuStrip menu;
        ToolStripMenuItem miStatus, miPause, miRested, miAutoStart, miSize;
        readonly int[] sizes = { 84, 112, 144 };
        readonly string[] sizeNames = { "小", "中", "大" };

        string exePath;
        string settingsPath;

        public EyeForm()
        {
            exePath = Application.ExecutablePath;
            settingsPath = Path.Combine(Path.GetDirectoryName(exePath), "EyeFatigueReminder.ini");
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = "眼睛疲劳提醒助手";

            // 可选时间倍速（仅用于自动化测试，正常使用不设置此环境变量）
            try
            {
                string sp = Environment.GetEnvironmentVariable("EYE_FATIGUE_REMINDER_TIME_SCALE");
                double speed;
                if (!string.IsNullOrEmpty(sp) && double.TryParse(sp, out speed) && speed > 1.0)
                {
                    timeScale = speed;
                    NominalMinuteMs = 60.0 * 1000.0 / speed;
                    RemindAtMs = 30.0 * NominalMinuteMs;
                    WorkLimitMs = 40.0 * NominalMinuteMs;
                    RestNeedMs = 5.0 * NominalMinuteMs;
                }
            }
            catch { }

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                dpiScale = g.DpiX / 96f;

            int sx, sy, sz;
            LoadSettings(out sx, out sy, out sz);
            logicalSize = sz;
            W = (int)Math.Round(logicalSize * dpiScale);
            bmp = new Bitmap(W, W, PixelFormat.Format32bppPArgb);
            Size = new Size(W, W);

            if (sx == int.MinValue)
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(wa.Right - W - 56, wa.Top + (int)(wa.Height * 0.55));
            }
            else
            {
                Location = new Point(sx, sy);
                ClampToScreen();
            }

            restBtn = new RestConfirmButton(dpiScale);
            restBtn.Confirmed += delegate { OnRestButtonClick(); };

            BuildMenu();

            sw.Start();
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 120;
            timerInterval = 120;
            timer.Tick += OnTick;
            timer.Start();
            nextBlink = 1000.0 + rnd.NextDouble() * 800.0;
            nextSwayAt = 1600.0 + rnd.NextDouble() * 2600.0;
            nextGazeAt = 4500.0 + rnd.NextDouble() * 5500.0;
            smallGlanceTarget = 2 + rnd.Next(2); // 2～3 次小张望后来一次中等幅度
            nextSlimeAt = (180000.0 + rnd.NextDouble() * 120000.0) / timeScale; // 正常 3～5 分钟一次
        }

        // ---------- 绘制 ----------
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        void OnTick(object sender, EventArgs e)
        {
            if (IsDisposed || bmp == null) return;
            double now = sw.Elapsed.TotalMilliseconds;
            double rawDt = now - lastMs;
            double dt = rawDt;
            if (dt < 0 || dt > 250) dt = 16;
            lastMs = now;

            UpdateCycle(rawDt);
            UpdateBlink(now, dt);
            UpdateSway(now);
            UpdateGaze(now);
            UpdateRestButton();
            UpdateSlime(now);

            bool restVisNow = cycleState == CycleResting;
            float restFillNow = cycleState == CycleResting ? (float)(restElapsedMs / RestNeedMs) : 0f;
            if (restFillNow > 1f) restFillNow = 1f;
            float fNow = (float)fatigue;

            bool swaying = swayMode != 0;
            bool gazing = gazeMode != 0;
            bool slimeMoving = slimeActive;
            bool fxHeavyNow = fx.tearWell > 0.02f || fx.tremble > 0.02f || fx.collapse > 0.02f || fx.stream > 0.02f;
            bool fxSoftNow = fx.wince > 0.02f;
            bool fastAnim = paused ? p < 1.0 : (phase != 0 || swaying || gazing || slimeMoving || fxHeavyNow);
            bool need = !hasRendered
                || paused != lastPaused
                || restVisNow != lastRest
                || Math.Abs((float)p - lastP) > 0.0008f
                || Math.Abs(fNow - lastFatigue) > 0.0012f
                || Math.Abs(restFillNow - lastRemain) > 0.0008f
                || Math.Abs(swayRot - lastSwayRot) > 0.05f
                || Math.Abs(swayDx - lastSwayDx) > 0.05f
                || Math.Abs(gazeX - lastGazeX) > 0.04f
                || Math.Abs(gazeY - lastGazeY) > 0.04f;
            bool anim = restVisNow || fastAnim || fxSoftNow; // 休息环/恢复条/Zzz、随机晃动、眨眼、东张西望、史莱姆、极限特效需要持续小步重绘
            double interval = fastAnim ? (fxHeavyNow ? 40.0 : 30.0) : (restVisNow ? 80.0 : 120.0);
            if ((need || anim) && now - lastRenderMs >= interval)
            {
                hasRendered = true;
                lastRenderMs = now;
                lastP = (float)p;
                lastPaused = paused;
                lastFatigue = fNow;
                lastRemain = restFillNow;
                lastRest = restVisNow;
                lastSwayRot = swayRot;
                lastSwayDx = swayDx;
                lastGazeX = gazeX;
                lastGazeY = gazeY;
                Render();
            }

            // 空闲时降低定时器频率，动画期间再提速，减少无意义的后台唤醒
            int wantInterval = fastAnim ? (fxHeavyNow ? 40 : 30) : (restVisNow ? 80 : 120);
            if (wantInterval != timerInterval)
            {
                timerInterval = wantInterval;
                timer.Interval = wantInterval;
            }
        }

        void UpdateBlink(double now, double dt)
        {
            if (paused)
            {
                if (p < 1.0) p = Math.Min(1.0, p + dt / 220.0);
                return;
            }
            bool over30 = cycleState == CycleWork && workElapsedMs >= RemindAtMs;
            double closeMs, holdMs, openMs;
            if (over30)
            {
                // 30 分钟以后：眼皮又沉又酸，不停眨眼；35 分钟后含着泪、发抖，睁眼更费劲；
                // 40 分钟趴下哭时像抽泣一样急促地眨
                float w = fx.wince, tw = fx.tearWell, cr = fx.collapse;
                closeMs = 185.0 + 35.0 * w;
                holdMs = 85.0 + 90.0 * tw + 70.0 * cr;
                openMs = 300.0 + 170.0 * w + 120.0 * tw;
                if (cr > 0.5f) { closeMs = 160.0; holdMs = 110.0 + 70.0 * cr; openMs = 290.0; }
            }
            else
            {
                // 越疲劳，眨眼越慢、闭上后停顿越久、睁开越费力
                closeMs = CloseMs + 150.0 * fatigue;
                holdMs = HoldMs + 230.0 * fatigue;
                openMs = OpenMs + 300.0 * fatigue;
            }

            switch (phase)
            {
                case 0: // 睁眼等待
                    if (now >= nextBlink) { phase = 1; phaseStart = now; }
                    break;
                case 1: // 缓慢合上
                    double t = (now - phaseStart) / closeMs;
                    if (t >= 1.0) { p = 1.0; phase = 2; phaseStart = now; }
                    else p = Ease(t);
                    break;
                case 2: // 闭合停顿
                    p = 1.0;
                    if (now - phaseStart >= holdMs) { phase = 3; phaseStart = now; }
                    break;
                case 3: // 缓慢睁开
                    double u = (now - phaseStart) / openMs;
                    if (u >= 1.0)
                    {
                        p = 0.0; phase = 0;
                        if (over30)
                        {
                            double gap = 240.0 + rnd.NextDouble() * 560.0;
                            if (fx.tremble > 0.4f) gap += 80.0 + rnd.NextDouble() * 160.0;
                            if (fx.collapse > 0.4f) gap = 230.0 + rnd.NextDouble() * 420.0;
                            nextBlink = now + gap;
                        }
                        else
                        {
                            nextBlink = now + 1000.0 + rnd.NextDouble() * 2000.0;
                        }
                    }
                    else p = 1.0 - Ease(u);
                    break;
            }
        }

        // 随机左右晃动：随机间隔 2～5 秒，随机挑一个目标歪头（±2°～±4°）并配合左右平移，
        // 约 0.7 秒缓入缓出，停一下再回来；越累幅度略大、动作越慢越沉。
        void UpdateSway(double now)
        {
            if (paused || slimeActive || cycleState != CycleWork || workElapsedMs >= RemindAtMs) return;
            float f = (float)fatigue;
            if (swayMode == 0)
            {
                if (now >= nextSwayAt) StartSway(now, f);
                return;
            }
            if (swayMode == 1 || swayMode == 3)
            {
                double t = (now - swayStart) / swayDur;
                if (t >= 1.0)
                {
                    if (swayMode == 1)
                    {
                        swayRot = swayToRot; swayDx = swayToDx;
                        swayMode = 2; swayStart = now;
                    }
                    else
                    {
                        swayRot = 0f; swayDx = 0f;
                        swayMode = 0;
                        nextSwayAt = now + 2000.0 + rnd.NextDouble() * 3000.0 + 800.0 * f;
                    }
                }
                else
                {
                    double e = Ease(t);
                    if (swayMode == 1)
                    {
                        swayRot = (float)(swayFromRot + (swayToRot - swayFromRot) * e);
                        swayDx = (float)(swayFromDx + (swayToDx - swayFromDx) * e);
                    }
                    else
                    {
                        swayRot = (float)(swayToRot * (1.0 - e));
                        swayDx = (float)(swayToDx * (1.0 - e));
                    }
                }
            }
            else if (swayMode == 2)
            {
                if (now - swayStart >= swayHold)
                {
                    swayMode = 3; swayStart = now;
                    swayDur *= 0.95;
                }
            }
        }

        void StartSway(double now, float f)
        {
            float amp = (2.0f + (float)rnd.NextDouble() * 2.0f) * (0.85f + 0.35f * f);
            if (amp > 4.6f) amp = 4.6f;
            float sign = rnd.NextDouble() < 0.5 ? -1f : 1f;
            float rot = sign * amp;
            float dx = sign * (0.9f + (float)rnd.NextDouble() * 1.2f) * (0.85f + 0.25f * f);
            if (dx > 2.6f) dx = 2.6f;
            if (dx < -2.6f) dx = -2.6f;
            swayFromRot = swayRot; swayFromDx = swayDx;
            swayToRot = rot; swayToDx = dx;
            swayDur = (620.0 + rnd.NextDouble() * 260.0) * (1.0 + 0.30 * f);
            swayHold = (220.0 + rnd.NextDouble() * 320.0) * (1.0 + 0.40 * f);
            swayMode = 1; swayStart = now;
        }

        // 偶尔随机东张西望：间隔约 7～16 秒（越累越少），2～3 次小幅度后穿插一次中等幅度，
// 偶尔连续看两个方向再回到正前方。不读取也不跟随鼠标，避免鼠标移动时触发重绘造成桌面卡顿。
        void UpdateGaze(double now)
        {
            if (paused || slimeActive || cycleState != CycleWork || workElapsedMs >= RemindAtMs) return;
            if (gazeMode == 0)
            {
                if (now >= nextGazeAt) StartGaze(now);
                return;
            }
            float f = (float)fatigue;
            if (gazeMode == 1 || gazeMode == 3)
            {
                double t = (now - gazeStart) / gazeDur;
                if (t >= 1.0)
                {
                    gazeX = gazeToX; gazeY = gazeToY;
                    if (gazeMode == 1)
                    {
                        gazeMode = 2; gazeStart = now;
                    }
                    else
                    {
                        gazeX = 0f; gazeY = 0f;
                        gazeMode = 0;
                        nextGazeAt = now + 7000.0 + rnd.NextDouble() * 9000.0 + 7000.0 * f
                            + (gazeIsMedium ? 2500.0 + rnd.NextDouble() * 3000.0 : 0.0);
                    }
                }
                else
                {
                    double e = Ease(t);
                    gazeX = (float)(gazeFromX + (gazeToX - gazeFromX) * e);
                    gazeY = (float)(gazeFromY + (gazeToY - gazeFromY) * e);
                }
            }
            else if (gazeMode == 2)
            {
                if (now - gazeStart >= gazeHold)
                {
                    if (gazeHops > 0)
                    {
                        gazeHops--;
                        PickGazeTarget(now);
                    }
                    else
                    {
                        gazeFromX = gazeX; gazeFromY = gazeY;
                        gazeToX = 0f; gazeToY = 0f;
                        gazeDur = 220.0 + rnd.NextDouble() * 140.0;
                        gazeMode = 3; gazeStart = now;
                    }
                }
            }
        }

        void StartGaze(double now)
        {
            bool medium = smallGlanceCount >= smallGlanceTarget;
            if (medium)
            {
                smallGlanceCount = 0;
                smallGlanceTarget = 2 + rnd.Next(2); // 2～3 次小幅后安排下一次中等幅度
            }
            else
            {
                smallGlanceCount++;
            }
            gazeIsMedium = medium;
            gazeHops = rnd.NextDouble() < (medium ? 0.55 : 0.40) ? 1 : 0;
            PickGazeTarget(now);
        }

        void PickGazeTarget(double now)
        {
            double ang = rnd.NextDouble() * Math.PI * 2.0;
            bool medium = gazeIsMedium;
            double rad = medium ? 4.4 + rnd.NextDouble() * 2.4 : 1.8 + rnd.NextDouble() * 1.7;
            float tx = (float)(Math.Cos(ang) * rad * (medium ? 1.0 : 1.05));
            float ty = (float)(Math.Sin(ang) * rad * (medium ? 0.82 : 0.78));
            float maxX = medium ? 6.8f : 3.2f;
            float maxY = medium ? 5.2f : 2.6f;
            if (tx > maxX) tx = maxX;
            if (tx < -maxX) tx = -maxX;
            if (ty > maxY) ty = maxY;
            if (ty < -maxY) ty = -maxY;
            float f = (float)fatigue;
            gazeFromX = gazeX; gazeFromY = gazeY;
            gazeToX = tx; gazeToY = ty;
            double durBase = medium ? 330.0 + rnd.NextDouble() * 160.0 : 240.0 + rnd.NextDouble() * 160.0;
            double holdBase = medium ? 520.0 + rnd.NextDouble() * 620.0 : 420.0 + rnd.NextDouble() * 600.0;
            gazeDur = durBase * (1.0 + 0.25 * f);
            gazeHold = holdBase * (1.0 + 0.25 * f);
            gazeMode = 1; gazeStart = now;
        }

        // 隔 3～5 分钟来一次“史莱姆”大动作：整个窗口带着眼睛滑出去、挤压拉伸、果冻回弹再回到原位。
        // 按疲劳程度使用不同风格：0 低疲劳 Q弹弹跳；1 中疲劳 软软滑行；2 高疲劳 瘫软拖行。
        void UpdateSlime(double now)
        {
            if (!slimeActive)
            {
                if (paused || cycleState != CycleWork || workElapsedMs >= RemindAtMs) return;
                if (now >= nextSlimeAt) StartSlime(now);
                return;
            }
            if (paused || cycleState != CycleWork || workElapsedMs >= RemindAtMs)
            {
                EndSlime(true);
                nextSlimeAt = now + 10000.0 / timeScale;
                return;
            }

            double u = (now - slimeStart) / slimeDur;
            if (u >= 1.0)
            {
                EndSlime(true);
                nextSlimeAt = now + (180000.0 + rnd.NextDouble() * 120000.0) / timeScale;
                return;
            }
            if (u < 0.0) u = 0.0;

            float move = 0f;
            float antic = 0f, slideSt = 0f, wob = 0f, retSt = 0f;
            if (u < 0.18)
            {
                float q = (float)(u / 0.18);
                antic = (float)Math.Sin(Math.PI * q);
            }
            else if (u < 0.60)
            {
                float q = (float)((u - 0.18) / 0.42);
                move = (float)Ease(q);
                slideSt = (float)Math.Sin(Math.PI * q);
            }
            else if (u < 0.82)
            {
                float q = (float)((u - 0.60) / 0.22);
                move = 1f;
                wob = (float)(Math.Exp(-3.2 * q) * Math.Sin(q * Math.PI * 3.0));
            }
            else
            {
                float q = (float)((u - 0.82) / 0.18);
                move = 1f - (float)Ease(q);
                retSt = (float)Math.Sin(Math.PI * q);
            }

            // 挤压—拉伸—回弹；中/高疲劳版本额外向下瘫一点
            float amp = slimeStretch;
            float scaleDelta = -0.07f * antic + amp * slideSt * 0.95f + amp * 0.85f * wob + amp * 0.50f * retSt;
            float sx = 1f + scaleDelta * 0.90f;
            float sy = 1f - scaleDelta * 1.05f;
            if (slimeStyle == 1)
            {
                sy -= 0.035f * (slideSt + 0.55f * wob);
                sx += 0.020f * slideSt;
            }
            else if (slimeStyle == 2)
            {
                sy -= 0.070f * (slideSt + 0.50f * wob);
                sx += 0.030f * slideSt;
            }
            slimeSx = sx; slimeSy = sy;
            slimeRot = slimeRotAmt * move + slimeRotAmt * 0.25f * wob;
            slimeJelly = -0.55f * antic + 0.70f * slideSt + 0.85f * wob + 0.35f * retSt;

            // 瞳孔跟着移动方向看过去（大动作时幅度也比平时大）
            float f = (float)fatigue;
            float dirX = slimeMoveX >= 0f ? 1f : -1f;
            float dirY = Math.Abs(slimeMoveY) < 0.01f ? 0f : (slimeMoveY > 0f ? 1f : -1f);
            gazeX = dirX * (4.8f - 1.4f * f) * move;
            gazeY = dirY * (2.6f - 0.7f * f) * move;

            // 移动整个窗口（限制在可见屏幕内，结束后回到原位）
            int px = (int)Math.Round(slimeMoveX * move * dpiScale);
            int py = (int)Math.Round(slimeMoveY * move * dpiScale);
            Rectangle vs = SystemInformation.VirtualScreen;
            int nx = slimeBaseLocX + px;
            int ny = slimeBaseLocY + py;
            if (nx < vs.Left) nx = vs.Left;
            if (nx > vs.Right - W) nx = vs.Right - W;
            if (ny < vs.Top) ny = vs.Top;
            if (ny > vs.Bottom - W) ny = vs.Bottom - W;
            if (Location.X != nx || Location.Y != ny) Location = new Point(nx, ny);
        }

        void StartSlime(double now)
        {
            float f = (float)fatigue;
            slimeStyle = f < 0.35f ? 0 : (f < 0.70f ? 1 : 2);
            float dir = rnd.NextDouble() < 0.5 ? -1f : 1f;
            if (slimeStyle == 0)
            {
                // Q弹弹跳：幅度最大、弹性最强、速度快
                slimeMoveX = dir * (10.5f + (float)rnd.NextDouble() * 4.0f);
                slimeMoveY = -1.0f + (float)rnd.NextDouble() * 3.0f;
                slimeRotAmt = dir * (6.0f + (float)rnd.NextDouble() * 3.0f);
                slimeStretch = 0.15f;
                slimeDur = 1400.0 + rnd.NextDouble() * 350.0;
            }
            else if (slimeStyle == 1)
            {
                // 软软滑行：移动略慢，向下坠一点，柔和的果冻晃动
                slimeMoveX = dir * (9.0f + (float)rnd.NextDouble() * 3.5f);
                slimeMoveY = 1.5f + (float)rnd.NextDouble() * 2.5f;
                slimeRotAmt = dir * (4.2f + (float)rnd.NextDouble() * 2.0f);
                slimeStretch = 0.12f;
                slimeDur = 1850.0 + rnd.NextDouble() * 450.0;
            }
            else
            {
                // 瘫软拖行：幅度最小、慢而沉、下垂明显
                slimeMoveX = dir * (7.0f + (float)rnd.NextDouble() * 3.0f);
                slimeMoveY = 2.5f + (float)rnd.NextDouble() * 3.0f;
                slimeRotAmt = dir * (2.8f + (float)rnd.NextDouble() * 1.6f);
                slimeStretch = 0.085f;
                slimeDur = 2400.0 + rnd.NextDouble() * 600.0;
            }
            slimeBaseLocX = Left;
            slimeBaseLocY = Top;
            slimeStart = now;
            slimeActive = true;
            slimeRot = 0f; slimeSx = 1f; slimeSy = 1f; slimeJelly = 0f;
            gazeMode = 0; gazeX = 0f; gazeY = 0f;
            swayMode = 0; swayRot = 0f; swayDx = 0f;
            nextGazeAt = now + slimeDur + 3500.0 + rnd.NextDouble() * 3500.0;
        }

        void EndSlime(bool restoreLocation)
        {
            slimeActive = false;
            slimeRot = 0f; slimeSx = 1f; slimeSy = 1f; slimeJelly = 0f;
            if (restoreLocation) Location = new Point(slimeBaseLocX, slimeBaseLocY);
            gazeX = 0f; gazeY = 0f;
            hasRendered = false;
            lastRenderMs = -1000.0;
        }

        // 固定 40 分钟极限倒计时：0～30 分钟累积疲劳，30/35/40 分钟触发渐强的极限疲惫表现
        void UpdateCycle(double elapsedMs)
        {
            if (paused) return;
            if (elapsedMs < 0.0) elapsedMs = 0.0;
            if (elapsedMs > 2000.0) elapsedMs = 2000.0; // 系统休眠/卡顿后不一次性跳很多
            if (cycleState == CycleWork)
            {
                double oldMin = workElapsedMs / NominalMinuteMs;
                workElapsedMs += elapsedMs;
                if (workElapsedMs > WorkLimitMs) workElapsedMs = WorkLimitMs;
                double wm = workElapsedMs / NominalMinuteMs;
                fatigue = Math.Min(1.0, wm / 30.0);
                if (fatigue < 0.0) fatigue = 0.0;
                UpdateWorkFx(wm);
                if (oldMin < 30.0 && wm >= 30.0)
                {
                    // 到 30 分钟：停下玩耍动作，进入“非常疲惫、不停眨眼”的提醒状态
                    CalmExpressions();
                    UpdateMenuState();
                }
            }
            else if (cycleState == CycleResting)
            {
                if (restElapsedMs < RestNeedMs)
                {
                    restElapsedMs += elapsedMs;
                    if (restElapsedMs >= RestNeedMs)
                    {
                        restElapsedMs = RestNeedMs;
                        UpdateMenuState();
                    }
                }
                // 休息恢复：能量条每走一点，眼睛的疲劳和极限特效就跟着退一点
                float r = (float)(restElapsedMs / RestNeedMs);
                float calm = 1f - (float)Ease(r);
                fatigue = restStartFatigue * calm;
                fx = ScaleFx(restStartFx, calm);
            }
        }

        static float Ramp(double v, double a, double b)
        {
            if (v <= a) return 0f;
            if (v >= b) return 1f;
            float t = (float)((v - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        void UpdateWorkFx(double wm)
        {
            Preview.EyeFx f = new Preview.EyeFx();
            f.wince = Ramp(wm, 29.2, 30.0);      // 30 分钟：眼皮发紧、强忍酸痛、不停眨眼
            f.tearWell = Ramp(wm, 32.0, 35.0);   // 35 分钟：眼眶里饱含泪水
            f.tremble = Ramp(wm, 33.5, 35.0);    // 35 分钟：眼球控制不住打颤
            f.collapse = Ramp(wm, 39.2, 40.0);   // 40 分钟：整个人趴下、瘫软
            f.stream = Ramp(wm, 39.4, 40.0);     // 40 分钟：不停流泪
            fx = f;
        }

        static Preview.EyeFx ScaleFx(Preview.EyeFx a, float k)
        {
            Preview.EyeFx r = new Preview.EyeFx();
            r.wince = a.wince * k;
            r.tearWell = a.tearWell * k;
            r.tremble = a.tremble * k;
            r.collapse = a.collapse * k;
            r.stream = a.stream * k;
            return r;
        }

        // 取消正在进行的张望/晃动/史莱姆动作，让眼睛安静下来
        void CalmExpressions()
        {
            if (slimeActive) EndSlime(true);
            gazeMode = 0; gazeX = 0f; gazeY = 0f;
            swayMode = 0; swayRot = 0f; swayDx = 0f;
            hasRendered = false;
            lastRenderMs = -1000.0;
        }

        // 点“开始休息”/右键“现在休息”
        void StartRest()
        {
            if (cycleState == CycleResting) return;
            restStartFatigue = fatigue;
            restStartFx = fx;
            cycleState = CycleResting;
            restElapsedMs = 0.0;
            if (restBtn != null && restBtn.Visible) restBtn.Hide();
            CalmExpressions();
            UpdateMenuState();
        }

        // 眼睛旁边按钮：提醒阶段显示“开始休息”；休息满 5 分钟后显示“休息好了”
        void UpdateRestButton()
        {
            if (restBtn == null) return;
            string label = null;
            if (!paused)
            {
                if (cycleState == CycleWork && workElapsedMs >= RemindAtMs) label = "开始休息";
                else if (cycleState == CycleResting && restElapsedMs >= RestNeedMs) label = "休息好了";
            }
            if (label != null)
            {
                if (restBtn.Label != label) restBtn.Label = label;
                PositionRestButton();
                if (!restBtn.Visible) restBtn.Show();
            }
            else if (restBtn.Visible)
            {
                restBtn.Hide();
            }
        }

        void OnRestButtonClick()
        {
            if (paused) return;
            if (cycleState == CycleWork && workElapsedMs >= RemindAtMs) StartRest();
            else if (cycleState == CycleResting && restElapsedMs >= RestNeedMs) ConfirmRest();
        }

        void PositionRestButton()
        {
            if (restBtn == null) return;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int bw = restBtn.Width, bh = restBtn.Height;
            int x = Right - (int)(18 * dpiScale);
            int y = Top + (W - bh) / 2;
            if (x + bw > wa.Right - 4)
            {
                // 右边放不下就放左边
                x = Left - bw + (int)(18 * dpiScale);
            }
            if (x < wa.Left + 4)
            {
                // 左右都放不下就放下面，再不行放上面
                x = Left + (W - bw) / 2;
                y = Bottom - (int)(8 * dpiScale);
                if (y + bh > wa.Bottom - 4) y = Top - bh + (int)(8 * dpiScale);
            }
            if (x < wa.Left + 4) x = wa.Left + 4;
            if (x + bw > wa.Right - 4) x = wa.Right - 4 - bw;
            if (y < wa.Top + 4) y = wa.Top + 4;
            if (y + bh > wa.Bottom - 4) y = wa.Bottom - 4 - bh;
            Point target = new Point(x, y);
            if (restBtn.Location != target) restBtn.Location = target;
        }

        // 点“休息好了”：疲劳清零，重新开始 30 分钟工作倒计时
        void ConfirmRest()
        {
            cycleState = CycleWork;
            workElapsedMs = 0.0;
            restElapsedMs = 0.0;
            fatigue = 0.0;
            restStartFatigue = 0.0;
            fx = new Preview.EyeFx();
            restStartFx = new Preview.EyeFx();
            baseTearWell = baseTremble = baseCollapse = 0f;
            // 新一轮开始，表情动作从“现在”重新排期，避免刚休息完就立刻触发上次排队的大动作
            double now = sw.Elapsed.TotalMilliseconds;
            nextSwayAt = now + 1600.0 + rnd.NextDouble() * 2600.0;
            nextGazeAt = now + 4500.0 + rnd.NextDouble() * 5500.0;
            nextSlimeAt = now + (180000.0 + rnd.NextDouble() * 120000.0) / timeScale;
            hasRendered = false;
            lastRenderMs = -1000.0;
            if (restBtn != null && restBtn.Visible) restBtn.Hide();
            UpdateMenuState();
        }

        static double Ease(double t)
        {
            if (t < 0) t = 0;
            if (t > 1) t = 1;
            return 0.5 * (1.0 - Math.Cos(Math.PI * t));
        }

        void Render()
        {
            if (bmp == null || IsDisposed) return;
            if (baseBmp == null || baseBmp.Width != W)
            {
                if (baseBmp != null) baseBmp.Dispose();
                baseBmp = new Bitmap(W, W, PixelFormat.Format32bppPArgb);
                baseValid = false;
            }
            float f = (float)fatigue;
            float timeSec = (float)sw.Elapsed.TotalSeconds;
            // 疲劳程度、晃动、张望或极限特效变化时才重画底图
            if (!baseValid
                || Math.Abs(f - baseFatigue) > 0.005f
                || Math.Abs(swayRot - baseSwayRot) > 0.04f
                || Math.Abs(swayDx - baseSwayDx) > 0.04f
                || Math.Abs(slimeRot - baseSlimeRot) > 0.02f
                || Math.Abs(slimeSx - baseSlimeSx) > 0.002f
                || Math.Abs(slimeSy - baseSlimeSy) > 0.002f
                || Math.Abs(slimeJelly - baseSlimeJelly) > 0.02f
                || Math.Abs(fx.tearWell - baseTearWell) > 0.008f
                || Math.Abs(fx.tremble - baseTremble) > 0.008f
                || Math.Abs(fx.collapse - baseCollapse) > 0.003f
                || fx.tremble > 0.004f
                || (p < 0.25f && (Math.Abs(gazeX - baseGazeX) > 0.04f || Math.Abs(gazeY - baseGazeY) > 0.04f)))
            {
                using (Graphics bg = Graphics.FromImage(baseBmp))
                {
                    bg.Clear(Color.Transparent);
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    bg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    bg.CompositingQuality = CompositingQuality.HighQuality;
                    Preview.DrawBase(bg, W, gazeX, gazeY, f, swayRot, swayDx, slimeRot, slimeSx, slimeSy, slimeJelly, fx, timeSec);
                }
                baseFatigue = f;
                baseSwayRot = swayRot; baseSwayDx = swayDx;
                baseGazeX = gazeX; baseGazeY = gazeY;
                baseSlimeRot = slimeRot; baseSlimeSx = slimeSx; baseSlimeSy = slimeSy; baseSlimeJelly = slimeJelly;
                baseTearWell = fx.tearWell; baseTremble = fx.tremble; baseCollapse = fx.collapse;
                baseValid = true;
            }
            bool restVis = cycleState == CycleResting;
            float restFill = cycleState == CycleResting ? (float)(restElapsedMs / RestNeedMs) : 0f;
            if (restFill > 1f) restFill = 1f;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImageUnscaled(baseBmp, 0, 0);
                g.CompositingMode = CompositingMode.SourceOver;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                Preview.DrawOverlay(g, W, (float)p, paused, f, swayRot, swayDx, restVis, restFill, timeSec,
                    slimeRot, slimeSx, slimeSy, slimeJelly, fx);
            }
            PushLayered();
        }

        void PushLayered()
        {
            if (!IsHandleCreated) return;
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(memDc, hBmp);
                SIZE size = new SIZE(); size.cx = W; size.cy = W;
                POINT src = new POINT(); src.X = 0; src.Y = 0;
                BLENDFUNCTION blend = new BLENDFUNCTION();
                blend.BlendOp = 0; blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255; blend.AlphaFormat = 1;
                UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memDc, old);
                if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        // ---------- 交互 ----------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (slimeActive)
            {
                EndSlime(true);
                nextSlimeAt = sw.Elapsed.TotalMilliseconds + 15000.0 / timeScale;
            }
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                dragCursor = Cursor.Position;
                dragLoc = Location;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                Point cp = Cursor.Position;
                Location = new Point(dragLoc.X + (cp.X - dragCursor.X), dragLoc.Y + (cp.Y - dragCursor.Y));
                if (restBtn != null && restBtn.Visible) PositionRestButton();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && dragging)
            {
                dragging = false;
                Capture = false;
                ClampToScreen();
                SaveSettings();
            }
            else if (e.Button == MouseButtons.Right)
            {
                UpdateMenuState();
                menu.Show(Cursor.Position);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            try { if (restBtn != null) restBtn.Close(); } catch { }
        }

        void ClampToScreen()
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            int x = Left, y = Top;
            if (x > vs.Right - W) x = vs.Right - W;
            if (x < vs.Left) x = vs.Left;
            if (y > vs.Bottom - W) y = vs.Bottom - W;
            if (y < vs.Top) y = vs.Top;
            Location = new Point(x, y);
        }

        // ---------- 右键菜单 ----------
        void BuildMenu()
        {
            menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;

            miStatus = new ToolStripMenuItem("工作倒计时");
            miStatus.Enabled = false;
            menu.Items.Add(miStatus);
            menu.Items.Add(new ToolStripSeparator());

            miPause = new ToolStripMenuItem("暂停眨眼提醒");
            miPause.Click += delegate
            {
                paused = !paused;
                if (!paused)
                {
                    double now = sw.Elapsed.TotalMilliseconds;
                    double openMs = OpenMs + 300.0 * fatigue;
                    double u0 = Math.Acos(2.0 * p - 1.0) / Math.PI;
                    phase = 3;
                    phaseStart = now - u0 * openMs;
                }
                UpdateMenuState();
            };
            menu.Items.Add(miPause);

            miRested = new ToolStripMenuItem("现在休息");
            miRested.Click += delegate { OnRestMenuAction(); };
            menu.Items.Add(miRested);

            miSize = new ToolStripMenuItem("大小");
            for (int i = 0; i < sizes.Length; i++)
            {
                int sz = sizes[i];
                ToolStripMenuItem it = new ToolStripMenuItem(sizeNames[i]);
                it.Tag = sz;
                it.Click += delegate { ChangeSize(sz); };
                miSize.DropDownItems.Add(it);
            }
            menu.Items.Add(miSize);

            miAutoStart = new ToolStripMenuItem("开机自动启动");
            miAutoStart.Click += delegate { ToggleAutoStart(); };
            menu.Items.Add(miAutoStart);

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { Close(); };
            menu.Items.Add(miExit);

            menu.Opening += delegate { UpdateMenuState(); };
            UpdateMenuState();
        }

        static string FormatMs(double ms)
        {
            if (ms < 0.0) ms = 0.0;
            int total = (int)Math.Ceiling(ms / 1000.0);
            return string.Format("{0:00}:{1:00}", total / 60, total % 60);
        }

        void UpdateMenuState()
        {
            miPause.Text = paused ? "继续眨眼提醒" : "暂停眨眼提醒";
            if (miStatus != null)
            {
                if (paused) miStatus.Text = "已暂停 · 计时冻结";
                else if (cycleState == CycleWork)
                {
                    if (workElapsedMs < RemindAtMs)
                        miStatus.Text = "距休息提醒：还剩 " + FormatMs(RemindAtMs - workElapsedMs);
                    else if (workElapsedMs < WorkLimitMs)
                        miStatus.Text = "已工作 " + FormatMs(workElapsedMs) + " · 该休息了";
                    else
                        miStatus.Text = "已到 40 分钟极限 · 快休息吧";
                }
                else if (restElapsedMs >= RestNeedMs) miStatus.Text = "休息完成：点「休息好了」";
                else miStatus.Text = "休息中：还剩 " + FormatMs(RestNeedMs - restElapsedMs);
            }
            if (cycleState == CycleWork)
            {
                miRested.Text = workElapsedMs >= RemindAtMs ? "开始休息" : "现在休息";
                miRested.Enabled = true;
            }
            else if (restElapsedMs >= RestNeedMs)
            {
                miRested.Text = "休息好了";
                miRested.Enabled = true;
            }
            else
            {
                miRested.Text = "休息中…";
                miRested.Enabled = false;
            }
            if (paused) miRested.Enabled = false;
            miAutoStart.Checked = IsAutoStart();
            foreach (ToolStripItem it in miSize.DropDownItems)
            {
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi != null && mi.Tag is int) mi.Checked = ((int)mi.Tag == logicalSize);
            }
        }

        void OnRestMenuAction()
        {
            if (cycleState == CycleWork) StartRest();
            else if (restElapsedMs >= RestNeedMs) ConfirmRest();
        }

        void ChangeSize(int logical)
        {
            if (logical == logicalSize) return;
            int cx = Left + Width / 2, cy = Top + Height / 2;
            logicalSize = logical;
            W = (int)Math.Round(logicalSize * dpiScale);
            if (bmp != null) { bmp.Dispose(); bmp = null; }
            if (baseBmp != null) { baseBmp.Dispose(); baseBmp = null; }
            baseValid = false;
            bmp = new Bitmap(W, W, PixelFormat.Format32bppPArgb);
            Bounds = new Rectangle(cx - W / 2, cy - W / 2, W, W);
            ClampToScreen();
            hasRendered = false;
            lastRenderMs = -1000.0;
            Render();
            SaveSettings();
        }

        // ---------- 开机自启 ----------
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "EyeFatigueReminder";

        bool IsAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    return k != null && k.GetValue(RunName) != null;
                }
            }
            catch { return false; }
        }

        void ToggleAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k == null) return;
                    if (IsAutoStart()) k.DeleteValue(RunName, false);
                    else k.SetValue(RunName, "\"" + exePath + "\"");
                }
            }
            catch { }
            UpdateMenuState();
        }

        // ---------- 设置 ----------
        void LoadSettings(out int x, out int y, out int size)
        {
            x = int.MinValue; y = int.MinValue; size = 112;
            try
            {
                if (File.Exists(settingsPath))
                {
                    foreach (string line in File.ReadAllLines(settingsPath))
                    {
                        string[] kv = line.Split('=');
                        if (kv.Length != 2) continue;
                        string k = kv[0].Trim(), v = kv[1].Trim();
                        int n;
                        if (!int.TryParse(v, out n)) continue;
                        if (k == "x") x = n;
                        else if (k == "y") y = n;
                        else if (k == "size") size = n;
                    }
                }
            }
            catch { }
            if (size != 84 && size != 112 && size != 144) size = 112;
        }

        void SaveSettings()
        {
            try
            {
                File.WriteAllLines(settingsPath, new string[]
                {
                    "x=" + Left,
                    "y=" + Top,
                    "size=" + logicalSize
                });
            }
            catch { }
        }
    }

    // ---------- 休息确认按钮（不抢焦点的小浮窗） ----------
    class RestConfirmButton : Form
    {
        const int WS_EX_TOOLWINDOW = 0x80;
        const int WS_EX_NOACTIVATE = 0x08000000;

        public event EventHandler Confirmed;
        float scale;
        bool hover;
        string label = "我休息好了";

        public string Label
        {
            get { return label; }
            set
            {
                if (value == null) value = "";
                if (label != value)
                {
                    label = value;
                    Text = value;
                    Invalidate();
                }
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        public RestConfirmButton(float dpi)
        {
            scale = dpi <= 0f ? 1f : dpi;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = "我休息好了";
            Size = new Size((int)Math.Round(98 * scale), (int)Math.Round(30 * scale));
            BackColor = Color.FromArgb(47, 148, 228);
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            using (GraphicsPath gp = RoundRect(new Rectangle(0, 0, Width, Height), Height / 2))
                Region = new Region(gp);
        }

        static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            int d = rad * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
            e.Graphics.Clear(hover ? Color.FromArgb(30, 120, 205) : Color.FromArgb(47, 148, 228));
            using (Pen border = new Pen(Color.FromArgb(150, 255, 255, 255), 1.0f))
                e.Graphics.DrawRectangle(border, 1, 1, Width - 3, Height - 3);
            using (Font f = new Font("Microsoft YaHei", (float)Math.Round(12.5 * scale), FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush tb = new SolidBrush(Color.White))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                e.Graphics.DrawString(label, f, tb, new RectangleF(0, 0, Width, Height), sf);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left)
            {
                EventHandler h = Confirmed;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    // ---------- 小眼睛绘制（窗口与预览图共用） ----------
    static class Preview
    {
        // 极限疲劳特效强度（0～1）
        public struct EyeFx
        {
            public float wince;     // 30 分钟起：眼皮发紧、强忍酸痛
            public float tearWell;  // 35 分钟起：眼眶里饱含泪水
            public float tremble;   // 35 分钟起：眼球控制不住抖动
            public float collapse;  // 40 分钟起：整只眼睛瘫软趴下
            public float stream;    // 40 分钟起：不停流泪
        }

        static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }

        static Color LerpC(int aR, int aG, int aB, int bR, int bG, int bB, float t)
        {
            t = Clamp01(t);
            return Color.FromArgb((int)(aR + (bR - aR) * t), (int)(aG + (bG - aG) * t), (int)(aB + (bB - aB) * t));
        }

        static Color MixColor(Color a, Color b, float t)
        {
            t = Clamp01(t);
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        // 方案C：整个球体蔫掉的形状（顶部更扁、底部更坠并向两侧鼓出）；jelly 为史莱姆形变时的果冻鼓动
        static GraphicsPath MakeBlobPathC(float s, float jelly = 0f)
        {
            float d = (float)Math.Pow(s, 0.9);
            int n = 48;
            PointF[] pts = new PointF[n + 1];
            for (int i = 0; i <= n; i++)
            {
                double th = (i % n) * 2.0 * Math.PI / n;
                float sn = (float)Math.Sin(th);
                float cs = (float)Math.Cos(th);
                float top = Math.Max(0f, -sn);
                float bot = Math.Max(0f, sn);
                float wob = jelly * (0.075f * bot - 0.045f * top) * (1f - 0.45f * d);
                // 比上一版更蔫：顶部更压扁、底部更沉并向两侧摊下去（底部保持圆润，不出现凹口）
                float r = 44f * (1f + d * (-0.235f * top + 0.100f * bot + 0.045f * bot * cs * cs) + wob);
                pts[i] = new PointF(56f + r * cs, 56f + r * sn);
            }
            GraphicsPath p = new GraphicsPath();
            p.AddCurve(pts, 0.5f);
            return p;
        }

        static LinearGradientBrush MakeBodyBrushC(float f)
        {
            Color cTop = LerpC(255, 255, 255, 226, 231, 225, f);
            Color cMid = LerpC(241, 250, 255, 214, 222, 216, f);
            Color cBot = LerpC(209, 230, 247, 162, 181, 188, f);
            LinearGradientBrush body = new LinearGradientBrush(new PointF(56f, 12f), new PointF(56f, 100f), cTop, cBot);
            ColorBlend cb = new ColorBlend();
            cb.Colors = new Color[] { cTop, cMid, cBot };
            cb.Positions = new float[] { 0f, 0.55f, 1f };
            body.InterpolationColors = cb;
            return body;
        }

        // 眼白底色：用多段平滑采样合成一整条连续渐变（底色 + 顶部眼睑阴影 + 底部微弱暗部 + 疲劳色调），
        // 不再用两层渐变叠加，避免出现明显的色带分界线。
        static Color EyeWhiteColor(float f, float t)
        {
            t = Clamp01(t);
            Color cTop = LerpC(255, 255, 255, 230, 229, 220, f);
            Color cMid = LerpC(247, 251, 255, 214, 221, 214, f);
            Color cBot = LerpC(210, 231, 247, 166, 183, 185, f);

            Color c;
            if (t < 0.48f)
            {
                float u = t / 0.48f;
                u = u * u * (3f - 2f * u);
                c = MixColor(cTop, cMid, u);
            }
            else
            {
                float u = (t - 0.48f) / 0.52f;
                u = u * u * (3f - 2f * u);
                c = MixColor(cMid, cBot, u);
            }

            // 顶部眼睑投影：平滑衰减到中上部，不出现折线边界
            float topShadow = (float)Math.Pow(Math.Max(0f, 1f - t / 0.56f), 1.55) * 0.33f;
            if (topShadow > 0.0001f) c = MixColor(c, Color.FromArgb(100, 140, 172), topShadow);

            // 底部微弱收敛暗部
            float bottomShade = (float)Math.Pow(Math.Max(0f, (t - 0.52f) / 0.48f), 1.7) * 0.10f;
            if (bottomShade > 0.0001f) c = MixColor(c, Color.FromArgb(120, 148, 170), bottomShade);

            // 疲劳后眼白略泛暖、发灰
            if (f > 0.001f)
            {
                c = MixColor(c, Color.FromArgb(222, 136, 128), 0.185f * f);
                c = MixColor(c, Color.FromArgb(144, 149, 132), 0.155f * f);
            }
            return c;
        }

        static LinearGradientBrush MakeEyeWhiteBrush(float f)
        {
            const int stops = 28;
            Color[] colors = new Color[stops + 1];
            float[] positions = new float[stops + 1];
            for (int i = 0; i <= stops; i++)
            {
                float t = i / (float)stops;
                colors[i] = EyeWhiteColor(f, t);
                positions[i] = t;
            }
            LinearGradientBrush br = new LinearGradientBrush(new PointF(56f, 25.5f), new PointF(56f, 86.5f), colors[0], colors[stops]);
            ColorBlend cb = new ColorBlend();
            cb.Colors = colors;
            cb.Positions = positions;
            br.InterpolationColors = cb;
            br.WrapMode = WrapMode.TileFlipXY;
            return br;
        }

        public static Bitmap RenderEye(int size, float p, bool paused)
        {
            return RenderEye(size, p, paused, 0f, 0f, 0f, false, 1f, 0f);
        }

        public static Bitmap RenderEye(int size, float p, bool paused,
            float fatigue, float swayRot, float swayDx, bool restActive, float restRemain, float timeSec)
        {
            return RenderEye(size, p, paused, 0f, 0f, fatigue, swayRot, swayDx, restActive, restRemain, timeSec);
        }

        public static Bitmap RenderEye(int size, float p, bool paused, float gx, float gy,
            float fatigue, float swayRot, float swayDx, bool restActive, float restRemain, float timeSec)
        {
            return RenderEyeFx(size, p, paused, gx, gy, fatigue, swayRot, swayDx, restActive, restRemain, timeSec, new EyeFx());
        }

        public static Bitmap RenderEyeFx(int size, float p, bool paused, float gx, float gy,
            float fatigue, float swayRot, float swayDx, bool restActive, float restRemain, float timeSec, EyeFx fx)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                DrawBase(g, size, gx, gy, fatigue, swayRot, swayDx, 0f, 1f, 1f, 0f, fx, timeSec);
                DrawOverlay(g, size, p, paused, fatigue, swayRot, swayDx, restActive, restRemain, timeSec, 0f, 1f, 1f, 0f, fx);
            }
            return b;
        }

        static void DrawCapillaries(Graphics g, float s)
        {
            float va = Clamp01((s - 0.10f) / 0.90f);
            if (va <= 0.01f) return;
            int baseA = 124;
            Color cMain = Color.FromArgb((int)(baseA * va), 186, 88, 96);
            Color cFork = Color.FromArgb((int)(baseA * 0.76f * va), 192, 98, 104);
            Color cHalo = Color.FromArgb((int)(baseA * 0.22f * va), 198, 108, 110);

            PointF[][] mains = new PointF[][]
            {
                new PointF[] { new PointF(27.0f, 57.0f), new PointF(30.5f, 55.6f), new PointF(33.5f, 56.8f), new PointF(38.8f, 54.8f) },
                new PointF[] { new PointF(85.0f, 55.6f), new PointF(81.2f, 54.6f), new PointF(77.8f, 56.0f), new PointF(72.6f, 54.4f) },
                new PointF[] { new PointF(29.4f, 48.2f), new PointF(32.8f, 49.6f), new PointF(35.8f, 49.0f), new PointF(38.2f, 50.4f) },
                new PointF[] { new PointF(82.6f, 47.6f), new PointF(79.2f, 49.0f), new PointF(76.4f, 48.6f), new PointF(74.0f, 50.0f) }
            };
            PointF[][] forks = new PointF[][]
            {
                new PointF[] { new PointF(32.8f, 56.3f), new PointF(33.8f, 58.8f), new PointF(36.2f, 60.2f), new PointF(38.8f, 61.4f) },
                new PointF[] { new PointF(36.0f, 55.9f), new PointF(36.8f, 53.4f), new PointF(38.6f, 52.0f), new PointF(40.4f, 51.6f) },
                new PointF[] { new PointF(78.4f, 55.6f), new PointF(77.2f, 58.2f), new PointF(75.0f, 59.6f), new PointF(72.2f, 60.8f) },
                new PointF[] { new PointF(74.8f, 55.0f), new PointF(74.0f, 52.6f), new PointF(72.2f, 51.2f), new PointF(70.6f, 50.8f) }
            };

            using (Pen hp = new Pen(cHalo, 2.4f))
            {
                hp.StartCap = LineCap.Round; hp.EndCap = LineCap.Round;
                for (int i = 0; i < mains.Length; i++)
                    g.DrawBezier(hp, mains[i][0], mains[i][1], mains[i][2], mains[i][3]);
            }
            using (Pen mp = new Pen(cMain, 0.85f))
            {
                mp.StartCap = LineCap.Round; mp.EndCap = LineCap.Round;
                for (int i = 0; i < mains.Length; i++)
                    g.DrawBezier(mp, mains[i][0], mains[i][1], mains[i][2], mains[i][3]);
            }
            using (Pen fp = new Pen(cFork, 0.62f))
            {
                fp.StartCap = LineCap.Round; fp.EndCap = LineCap.Round;
                for (int i = 0; i < forks.Length; i++)
                    g.DrawBezier(fp, forks[i][0], forks[i][1], forks[i][2], forks[i][3]);
            }
        }

        static void ApplyEyeTransform(Graphics g, float d, float swayRot, float swayDx,
            float slimeRot, float slimeSx, float slimeSy)
        {
            g.TranslateTransform(56f + swayDx, 56f);
            g.RotateTransform(6.8f * d + swayRot + slimeRot);
            if (Math.Abs(slimeSx - 1f) > 0.0001f || Math.Abs(slimeSy - 1f) > 0.0001f)
                g.ScaleTransform(slimeSx, slimeSy);
            g.TranslateTransform(-56f, -56f);
        }

        // 40 分钟极限“趴在地上”：绕底部压扁、向两侧摊开（底图和眼皮/描边共用，保证对齐）
        static void ApplyCollapseTransform(Graphics g, float collapse)
        {
            collapse = Clamp01(collapse);
            if (collapse <= 0.001f) return;
            float sx = 1f + 0.16f * collapse;
            float sy = 1f - 0.44f * collapse;
            g.TranslateTransform(56f, 101f);
            g.ScaleTransform(sx, sy);
            g.TranslateTransform(-56f, -101f);
        }

        // 静态底图：投影、整个蔫掉的球体、眼白、虹膜、瞳孔、眼袋；带整体歪头、左右晃动和史莱姆形变
        public static void DrawBase(Graphics g, float size, float gx, float gy, float fatigue, float swayRot, float swayDx,
            float slimeRot, float slimeSx, float slimeSy, float slimeJelly, EyeFx fx, float timeSec)
        {
            float scale = size / 112f;
            float f = Clamp01(fatigue);
            float d = (float)Math.Pow(f, 0.9);
            float tearWell = Clamp01(fx.tearWell);
            float tremble = Clamp01(fx.tremble);
            float collapse = Clamp01(fx.collapse);

            GraphicsState outer = g.Save();
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            GraphicsState cf = g.Save();
            ApplyCollapseTransform(g, collapse);
            GraphicsState tf = g.Save();
            ApplyEyeTransform(g, d, swayRot, swayDx, slimeRot, slimeSx, slimeSy);

            GraphicsPath orbPath = MakeBlobPathC(f, slimeJelly);
            try
            {
                // 柔和投影
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(9, 15, 32, 52)))
                {
                    for (int i = 0; i < 5; i++)
                    {
                        GraphicsState ss = g.Save();
                        float sc = 1.075f - i * 0.012f;
                        g.TranslateTransform(0f, 2.8f);
                        g.TranslateTransform(56f, 56f); g.ScaleTransform(sc, sc); g.TranslateTransform(-56f, -56f);
                        g.FillPath(sb, orbPath);
                        g.Restore(ss);
                    }
                }

                Color cLine = LerpC(46, 58, 75, 102, 113, 122, f);
                Color cRim = LerpC(15, 44, 70, 78, 98, 110, f);

                using (LinearGradientBrush body = MakeBodyBrushC(f))
                {
                    g.FillPath(body, orbPath);

                    // 球体高光（疲劳后逐渐失去光泽）
                    GraphicsState s1 = g.Save();
                    g.SetClip(orbPath);
                    GraphicsState s3 = g.Save();
                    g.TranslateTransform(45f, 20.5f); g.RotateTransform(-15f);
                    int glA = (int)(130f * (1f - 0.82f * f));
                    if (glA > 2)
                    {
                        using (SolidBrush gl = new SolidBrush(Color.FromArgb(glA, 255, 255, 255)))
                            g.FillEllipse(gl, -17f, -3.7f, 34f, 7.4f);
                    }
                    g.Restore(s3);
                    int gl2A = (int)(38f * (1f - 0.78f * f));
                    if (gl2A > 2)
                    {
                        using (SolidBrush gl2 = new SolidBrush(Color.FromArgb(gl2A, 255, 255, 255)))
                            g.FillEllipse(gl2, 68f, 80f, 24f, 12f);
                    }
                    g.Restore(s1);

                    // 外圈描边
                    using (Pen ring = new Pen(cLine, 3.4f))
                    {
                        ring.LineJoin = LineJoin.Round;
                        g.DrawPath(ring, orbPath);
                    }
                }

                // 眼球内部：眼白 + 血丝 + 虹膜 + 瞳孔 + 眼神光
                RectangleF ap = new RectangleF(25.5f, 25.5f, 61f, 61f);
                using (GraphicsPath apPath = new GraphicsPath())
                {
                    apPath.AddEllipse(ap);
                    GraphicsState s2 = g.Save();
                    g.SetClip(apPath);

                    using (LinearGradientBrush scl = MakeEyeWhiteBrush(f))
                        g.FillRectangle(scl, ap);

                    DrawCapillaries(g, f);

                    // 虹膜（逐渐褪色发灰、目光微微下垂；35 分钟后控制不住打颤）
                    Color icCenter = LerpC(92, 192, 238, 144, 164, 168, f);
                    Color icSurround = LerpC(16, 78, 124, 66, 94, 100, f);
                    float jx = 0f, jy = 0f;
                    if (tremble > 0.001f)
                    {
                        jx = (1.35f * (float)Math.Sin(timeSec * 37.0 + 0.9) + 0.55f * (float)Math.Sin(timeSec * 23.0 + 1.7)) * tremble;
                        jy = (0.95f * (float)Math.Sin(timeSec * 31.0) + 0.40f * (float)Math.Sin(timeSec * 19.0 + 0.6)) * tremble;
                    }
                    float ix = 56f + gx + jx, iy = 56f + gy + 1.5f * f + jy;
                    using (GraphicsPath iris = new GraphicsPath())
                    {
                        iris.AddEllipse(ix - 15.5f, iy - 15.5f, 31f, 31f);
                        using (PathGradientBrush pg = new PathGradientBrush(iris))
                        {
                            pg.CenterPoint = new PointF(ix, iy + 2.5f);
                            pg.CenterColor = icCenter;
                            pg.SurroundColors = new Color[] { icSurround };
                            pg.FocusScales = new PointF(0.28f, 0.28f);
                            g.FillPath(pg, iris);
                        }
                        using (Pen rim = new Pen(cRim, 2f))
                            g.DrawEllipse(rim, ix - 15.5f, iy - 15.5f, 31f, 31f);
                    }
                    using (SolidBrush pb = new SolidBrush(LerpC(17, 29, 43, 46, 56, 64, f)))
                        g.FillEllipse(pb, ix - 7.3f, iy - 7.3f, 14.6f, 14.6f);

                    // 眼神光变小变暗
                    float hw = 8.4f - 3.1f * f;
                    int ha = (int)(255f - 100f * f);
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(ha, 255, 255, 255)))
                        g.FillEllipse(hb, ix - 9.8f + (8.4f - hw) * 0.3f, iy - 10.2f + (8.4f - hw) * 0.3f, hw, hw);
                    float hw2 = 4.2f - 1.4f * f;
                    int ha2 = (int)(175f - 135f * f);
                    if (ha2 > 10)
                    {
                        using (SolidBrush hb2 = new SolidBrush(Color.FromArgb(ha2, 255, 255, 255)))
                            g.FillEllipse(hb2, ix + 3.4f, iy + 3.6f, hw2, hw2);
                    }
                    // 35 分钟后：眼眶里饱含泪水（积在眼白下方，随眨眼被挤压）
                    DrawTearWell(g, tearWell, timeSec);
                    g.Restore(s2);
                }

                // 眼袋 / 黑眼圈（更明显）
                if (f > 0.01f)
                {
                    using (GraphicsPath innerPath = new GraphicsPath())
                    {
                        innerPath.AddEllipse(new RectangleF(13.8f, 13.8f, 84.4f, 84.4f));
                        GraphicsState s4 = g.Save();
                        g.SetClip(innerPath);
                        using (SolidBrush dc = new SolidBrush(Color.FromArgb((int)(46f * f), 78, 100, 128)))
                            g.FillEllipse(dc, 29f, 80f, 54f, 19f);
                        using (SolidBrush bag = new SolidBrush(Color.FromArgb((int)(92f * f), 68, 92, 124)))
                            g.FillEllipse(bag, 35.5f, 86.0f, 41f, 11.2f);
                        using (Pen bagPen = new Pen(Color.FromArgb((int)(196f * Math.Min(1f, f * 1.2f)), 72, 98, 132), 2.7f))
                        {
                            bagPen.StartCap = LineCap.Round; bagPen.EndCap = LineCap.Round;
                            using (GraphicsPath bp = new GraphicsPath())
                            {
                                bp.AddBezier(new PointF(39.6f, 90.0f), new PointF(46.6f, 94.2f), new PointF(65.4f, 94.2f), new PointF(72.4f, 90.0f));
                                g.DrawPath(bagPen, bp);
                            }
                        }
                        if (f > 0.45f)
                        {
                            float a2 = Clamp01((f - 0.45f) / 0.55f);
                            using (Pen bagPen2 = new Pen(Color.FromArgb((int)(142f * a2), 86, 110, 142), 1.7f))
                            {
                                bagPen2.StartCap = LineCap.Round; bagPen2.EndCap = LineCap.Round;
                                using (GraphicsPath bp2 = new GraphicsPath())
                                {
                                    bp2.AddBezier(new PointF(43.0f, 94.8f), new PointF(48.2f, 97.2f), new PointF(63.8f, 97.2f), new PointF(69.0f, 94.8f));
                                    g.DrawPath(bagPen2, bp2);
                                }
                            }
                        }
                        g.Restore(s4);
                    }
                }
            }
            finally
            {
                orbPath.Dispose();
                g.Restore(tf);
                g.Restore(cf);
                g.Restore(outer);
            }
        }

        // 35 分钟后眼眶里饱含的泪水：贴着下眼白的一汪半透明水光 + 晃动的反光高光（被眼白裁剪）
        static void DrawTearWell(Graphics g, float tw, float timeSec)
        {
            tw = Clamp01(tw);
            if (tw <= 0.01f) return;
            float shimmer = 0.5f + 0.5f * (float)Math.Sin(timeSec * 3.6f);
            using (GraphicsPath pool = new GraphicsPath())
            {
                pool.AddEllipse(30.5f, 64.5f, 51f, 28f);
                using (LinearGradientBrush wb = new LinearGradientBrush(new PointF(56f, 64.5f), new PointF(56f, 91f),
                    Color.FromArgb(0, 190, 232, 255), Color.FromArgb(165, 130, 205, 244)))
                {
                    ColorBlend cb = new ColorBlend();
                    cb.Colors = new Color[]
                    {
                        Color.FromArgb(0, 190, 232, 255),
                        Color.FromArgb((int)(66f * tw), 178, 226, 251),
                        Color.FromArgb((int)(160f * tw), 118, 198, 244)
                    };
                    cb.Positions = new float[] { 0f, 0.52f, 1f };
                    wb.InterpolationColors = cb;
                    g.FillPath(wb, pool);
                }
            }
            // 水面反光弧（随呼吸轻轻晃）
            int aEdge = (int)(152f * tw * (0.72f + 0.28f * shimmer));
            if (aEdge > 4)
            {
                using (Pen edge = new Pen(Color.FromArgb(aEdge, 255, 255, 255), 1.5f))
                {
                    edge.StartCap = edge.EndCap = LineCap.Round;
                    using (GraphicsPath arc = new GraphicsPath())
                    {
                        float dy = 0.7f * (float)Math.Sin(timeSec * 2.8f);
                        arc.AddBezier(new PointF(36.2f, 73.2f), new PointF(45f, 80.8f + dy), new PointF(67f, 80.8f + dy), new PointF(75.8f, 73.2f));
                        g.DrawPath(edge, arc);
                    }
                }
            }
            // 泪膜上的两点亮光
            int aGlint = (int)(188f * tw * (0.62f + 0.38f * shimmer));
            if (aGlint > 4)
            {
                using (SolidBrush glint = new SolidBrush(Color.FromArgb(aGlint, 255, 255, 255)))
                {
                    g.FillEllipse(glint, 39.3f, 75.6f, 8.8f, 3.1f);
                    g.FillEllipse(glint, 66.4f, 77.6f, 5.6f, 2.2f);
                }
            }
        }

        static void DrawZ(Graphics g, Pen pen, float x, float y, float sz)
        {
            PointF[] pts = new PointF[]
            {
                new PointF(x, y), new PointF(x + sz, y), new PointF(x, y + sz), new PointF(x + sz, y + sz)
            };
            g.DrawLines(pen, pts);
        }

        // 动态图层：斜眼皮（含疲劳下垂、歪斜）、眼眶淡出、闭眼弧线、休息环、Zzz、暂停蒙层
        static GraphicsPath RoundRectF(float x, float y, float w, float h, float rad)
        {
            if (rad > h / 2f) rad = h / 2f;
            if (rad > w / 2f) rad = w / 2f;
            float d = rad * 2f;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // 40 分钟极限：眼泪顺着下眼睑往下淌 + 泪滴 + 身下一小滩水（画在瘫软后的眼睛外面）
        static void DrawStreamingTears(Graphics g, float stream, float collapse, float timeSec)
        {
            float s = Clamp01(stream);
            if (s <= 0.01f) return;
            collapse = Clamp01(collapse);
            float cy = 79.0f + 9.7f * collapse;      // 下眼睑在瘫软前后的屏幕高度
            float sxScale = 1f + 0.16f * collapse;
            float lx = 56f - 13.4f * sxScale;
            float rx = 56f + 14.4f * sxScale;

            // 身下的小水滩
            float rip = (float)Math.Sin(timeSec * 3.2f);
            using (GraphicsPath puddle = new GraphicsPath())
            {
                puddle.AddEllipse(17f, 99.0f, 78f, 10.0f);
                using (LinearGradientBrush pb = new LinearGradientBrush(new PointF(56f, 99f), new PointF(56f, 109f),
                    Color.FromArgb((int)(118f * s), 126, 200, 242), Color.FromArgb((int)(38f * s), 160, 222, 252)))
                {
                    ColorBlend cb = new ColorBlend();
                    cb.Colors = new Color[]
                    {
                        Color.FromArgb((int)(78f * s), 112, 190, 238),
                        Color.FromArgb((int)(116f * s), 132, 204, 244),
                        Color.FromArgb((int)(34f * s), 170, 226, 252)
                    };
                    cb.Positions = new float[] { 0f, 0.45f, 1f };
                    pb.InterpolationColors = cb;
                    g.FillPath(pb, puddle);
                }
            }
            using (Pen rim = new Pen(Color.FromArgb((int)(118f * s), 228, 247, 255), 1.1f))
            {
                rim.StartCap = rim.EndCap = LineCap.Round;
                g.DrawArc(rim, 21f + rip * 1.2f, 100.4f, 68f - rip * 2.4f, 7.2f, 8f, 164f);
            }

            // 两道不断往下流的泪痕 + 掉落的泪滴
            for (int i = 0; i < 2; i++)
            {
                float x0 = i == 0 ? lx : rx;
                float ph = i == 0 ? 0f : 1.9f;
                float w1 = (float)Math.Sin(timeSec * 2.8f + ph);
                float w2 = (float)Math.Sin(timeSec * 3.6f + ph * 1.7f);
                PointF p0 = new PointF(x0, cy - 0.6f);
                PointF p1 = new PointF(x0 - 1.6f + w1 * 0.9f, cy + 5.2f);
                PointF p2 = new PointF(x0 + 1.4f - w2 * 0.8f, cy + 11.2f);
                PointF p3 = new PointF(x0 - 0.6f + w1 * 0.7f, 106.4f);
                using (Pen sp = new Pen(Color.FromArgb((int)(148f * s), 146, 214, 252), 2.1f))
                {
                    sp.StartCap = sp.EndCap = LineCap.Round;
                    g.DrawBezier(sp, p0, p1, p2, p3);
                }
                using (Pen sh = new Pen(Color.FromArgb((int)(195f * s), 244, 252, 255), 0.85f))
                {
                    sh.StartCap = sh.EndCap = LineCap.Round;
                    PointF q0 = new PointF(p0.X - 0.45f, p0.Y);
                    PointF q1 = new PointF(p1.X - 0.45f, p1.Y);
                    PointF q2 = new PointF(p2.X - 0.45f, p2.Y);
                    PointF q3 = new PointF(p3.X - 0.45f, p3.Y);
                    g.DrawBezier(sh, q0, q1, q2, q3);
                }
                for (int k = 0; k < 2; k++)
                {
                    float q = (timeSec * 0.86f + ph * 0.17f + k * 0.5f) % 1f;
                    if (q < 0f) q += 1f;
                    float dy = cy + 2.0f + q * 15.5f;
                    if (dy > 108.0f) continue;
                    float dx = x0 + (float)Math.Sin(timeSec * 2.2f + k * 1.4f + ph) * 1.5f;
                    float rr = 1.55f + 0.4f * q;
                    int alpha = (int)(218f * s * (1f - 0.55f * q));
                    if (alpha < 3) continue;
                    DrawTearDrop(g, dx, dy, rr, Color.FromArgb(Math.Min(255, alpha), 164, 222, 253));
                    using (SolidBrush hl = new SolidBrush(Color.FromArgb(Math.Min(255, (int)(alpha * 0.92f)), 255, 255, 255)))
                        g.FillEllipse(hl, dx - rr * 0.45f, dy - rr * 0.32f, rr * 0.55f, rr * 0.55f);
                }
            }
        }

        static void DrawTearDrop(Graphics g, float cx, float cy, float r, Color c)
        {
            using (GraphicsPath p = new GraphicsPath())
            using (SolidBrush b = new SolidBrush(c))
            {
                p.AddBezier(cx, cy - r * 1.9f, cx + r * 0.35f, cy - r * 0.9f, cx + r, cy - r * 0.2f, cx + r, cy);
                p.AddArc(cx - r, cy - r, 2f * r, 2f * r, 0f, 180f);
                p.AddBezier(cx - r, cy, cx - r, cy - r * 0.2f, cx - r * 0.35f, cy - r * 0.9f, cx, cy - r * 1.9f);
                p.CloseFigure();
                g.FillPath(b, p);
            }
        }

        public static void DrawOverlay(Graphics g, float size, float p, bool paused,
            float fatigue, float swayRot, float swayDx, bool restActive, float restRemain, float timeSec,
            float slimeRot, float slimeSx, float slimeSy, float slimeJelly, EyeFx fx)
        {
            float scale = size / 112f;
            float f = Clamp01(fatigue);
            float d = (float)Math.Pow(f, 0.9);
            float wince = Clamp01(fx.wince);
            float tremble = Clamp01(fx.tremble);
            float collapse = Clamp01(fx.collapse);
            float stream = Clamp01(fx.stream);
            GraphicsState saved = g.Save();
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            RectangleF ap = new RectangleF(25.5f, 25.5f, 61f, 61f);

            // 与底图相同的整体瘫软/歪头/晃动/史莱姆变换
            GraphicsState cf = g.Save();
            ApplyCollapseTransform(g, collapse);
            GraphicsState tf = g.Save();
            ApplyEyeTransform(g, d, swayRot, swayDx, slimeRot, slimeSx, slimeSy);

            // 疲劳让上眼皮明显下垂、下眼皮微抬，且眼皮带斜度（左右不对称）；
            // 30 分钟后更紧更沉，35 分钟发抖时眼皮跟着轻轻打颤
            float droopU = (0.72f + 0.09f * wince + 0.09f * collapse) * (float)Math.Pow(f, 1.12);
            if (droopU > 0.90f) droopU = 0.90f;
            float droopL = (0.23f + 0.03f * wince + 0.07f * collapse) * f;
            if (droopL > 0.42f) droopL = 0.42f;
            float cU = p + (1f - p) * droopU;
            float cL = p + (1f - p) * droopL;
            if (cU > 1f) cU = 1f;
            if (cL > 1f) cL = 1f;
            float lidShake = (wince * 0.35f + tremble * 0.65f) * (float)Math.Sin(timeSec * 37.0f);
            float lidShake2 = (wince * 0.25f + tremble * 0.50f) * (float)Math.Sin(timeSec * 29.0f + 1.2f);
            float tiltU = 11.0f * d + swayRot * 0.45f + lidShake * 0.9f;
            float tiltL = -4.8f * d + swayRot * 0.25f + lidShake2 * 1.2f;

            if (cU > 0.001f || cL > 0.001f)
            {
                using (GraphicsPath apPath = new GraphicsPath())
                using (LinearGradientBrush body = MakeBodyBrushC(f))
                {
                    apPath.AddEllipse(ap);
                    GraphicsState s2 = g.Save();
                    g.SetClip(apPath);

                    const float top = 25.5f, bottom = 86.5f, closedY = 61.5f;
                    float yU = top + (closedY - top) * cU;
                    float yL = bottom - (bottom - closedY) * cL;

                    // 上眼皮（旋转，形成斜眼皮 + 眼睑投影 + 双眼皮褶）
                    if (cU > 0.01f)
                    {
                        GraphicsState lu = g.Save();
                        g.TranslateTransform(56f, 56f); g.RotateTransform(tiltU); g.TranslateTransform(-56f, -56f);
                        g.FillRectangle(body, 18f, 18f, 76f, (yU - 18f) + 0.6f);
                        if (cU < 0.995f)
                        {
                            using (LinearGradientBrush ls = new LinearGradientBrush(new PointF(56f, yU), new PointF(56f, yU + 8f),
                                Color.FromArgb((int)(112f * Math.Min(1f, cU * 3f)), 38, 56, 82), Color.FromArgb(0, 38, 56, 82)))
                                g.FillRectangle(ls, 18f, yU, 76f, 8f);
                            using (Pen lash = new Pen(Color.FromArgb(46, 58, 75), 2.4f))
                            {
                                lash.StartCap = LineCap.Round; lash.EndCap = LineCap.Round;
                                g.DrawLine(lash, 16f, yU, 96f, yU);
                            }
                            if (cU > 0.09f)
                            {
                                float ca = Clamp01((cU - 0.09f) / 0.12f);
                                using (Pen crease = new Pen(Color.FromArgb((int)(125f * ca), 96, 120, 146), 1.3f))
                                    g.DrawLine(crease, 16f, yU - 3.1f, 96f, yU - 3.1f);
                            }
                        }
                        g.Restore(lu);
                    }
                    // 下眼皮（反向微斜）
                    if (cL > 0.01f)
                    {
                        GraphicsState ll = g.Save();
                        g.TranslateTransform(56f, 56f); g.RotateTransform(tiltL); g.TranslateTransform(-56f, -56f);
                        g.FillRectangle(body, 18f, yL, 76f, 90f - yL);
                        if (cL < 0.995f)
                        {
                            using (LinearGradientBrush ls2 = new LinearGradientBrush(new PointF(56f, yL - 5f), new PointF(56f, yL),
                                Color.FromArgb(0, 60, 80, 105), Color.FromArgb(85, 60, 80, 105)))
                                g.FillRectangle(ls2, 18f, yL - 5f, 76f, 5f);
                            using (Pen le = new Pen(Color.FromArgb(105, 52, 70, 92), 1.5f))
                                g.DrawLine(le, 16f, yL, 96f, yL);
                        }
                        g.Restore(ll);
                    }
                    g.Restore(s2);
                }
            }

            // 眼眶描边（快闭合时淡出）
            float ringA = 1f - Clamp01((cU - 0.82f) / 0.14f);
            if (ringA > 0.01f)
            {
                using (Pen apPen = new Pen(Color.FromArgb((int)(255f * ringA), 46, 58, 75), 3.2f))
                    g.DrawEllipse(apPen, ap);
            }
            // 闭眼弧线（跟着眼皮斜度微微倾斜）
            float arcA = Clamp01((cU - 0.78f) / 0.22f);
            if (arcA > 0.01f)
            {
                GraphicsState la = g.Save();
                g.TranslateTransform(56f, 56f); g.RotateTransform(tiltU * 0.8f); g.TranslateTransform(-56f, -56f);
                using (Pen cp2 = new Pen(Color.FromArgb((int)(255f * arcA), 46, 58, 75), 3.4f))
                {
                    cp2.StartCap = LineCap.Round; cp2.EndCap = LineCap.Round;
                    using (GraphicsPath arc = new GraphicsPath())
                    {
                        arc.AddBezier(new PointF(36f, 57.5f), new PointF(43f, 68.5f), new PointF(69f, 68.5f), new PointF(76f, 57.5f));
                        g.DrawPath(cp2, arc);
                    }
                }
                g.Restore(la);
            }

            // 暂停时变灰（覆盖整个变形的球体）
            if (paused)
            {
                using (GraphicsPath op = MakeBlobPathC(f, slimeJelly))
                using (SolidBrush dim = new SolidBrush(Color.FromArgb(100, 122, 140, 156)))
                    g.FillPath(dim, op);
            }
            g.Restore(tf);
            g.Restore(cf);

            // 40 分钟极限：泪水止不住地往外流（画在瘫软后的眼睛外面，不跟着压扁）
            DrawStreamingTears(g, stream, collapse, timeSec);

            // 休息恢复：恢复环 + 上方横向恢复条（“血条”）边走边涨 + Zzz
            if (restActive)
            {
                float fill = Clamp01(restRemain);
                float cx = 56f, cy = 56f, rr = 52.0f;
                float pulse = 0.72f + 0.28f * (float)Math.Sin(timeSec * 2.3 + 0.6);
                using (Pen track = new Pen(Color.FromArgb(60, 88, 118, 148), 2.2f))
                    g.DrawEllipse(track, cx - rr, cy - rr, rr * 2f, rr * 2f);
                if (fill > 0.004f)
                {
                    Color arcColor = MixColor(Color.FromArgb(61, 155, 224), Color.FromArgb(72, 198, 138), fill);
                    using (Pen arcPen = new Pen(Color.FromArgb(238, arcColor), 3.0f))
                    {
                        arcPen.StartCap = LineCap.Round; arcPen.EndCap = LineCap.Round;
                        g.DrawArc(arcPen, cx - rr, cy - rr, rr * 2f, rr * 2f, -90f, 360f * fill);
                    }
                }
                // 眼睛上方横向恢复条（血条）：休息 5 分钟从空涨到满，满了变绿提示可以点“休息好了”
                float bx = 26f, by = 2.0f, bw = 60f, bh = 6.6f, br = bh / 2f;
                using (GraphicsPath barTrack = RoundRectF(bx, by, bw, bh, br))
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(128, 34, 48, 68)))
                    g.FillPath(tb, barTrack);
                if (fill > 0.004f)
                {
                    GraphicsState bs = g.Save();
                    using (GraphicsPath clip = RoundRectF(bx + 1f, by + 1f, bw - 2f, bh - 2f, (bh - 2f) / 2f))
                        g.SetClip(clip, CombineMode.Intersect);
                    using (LinearGradientBrush fb = new LinearGradientBrush(
                        new RectangleF(bx, by, bw, bh),
                        Color.FromArgb(248, 68, 174, 244), Color.FromArgb(248, 72, 202, 148), 0f))
                        g.FillRectangle(fb, bx + 1f, by + 1f, (bw - 2f) * fill, bh - 2f);
                    g.Restore(bs);
                }
                using (GraphicsPath barEdge = RoundRectF(bx + 0.5f, by + 0.5f, bw - 1f, bh - 1f, br))
                using (Pen bp = new Pen(Color.FromArgb(175, 255, 255, 255), 1.0f))
                    g.DrawPath(bp, barEdge);
                // 飘动的 Zzz
                float bob1 = 2.0f * (float)Math.Sin(timeSec * 2.3);
                float bob2 = 2.6f * (float)Math.Sin(timeSec * 2.3 + 1.3);
                int a1 = (int)(205f * pulse);
                int a2 = (int)(220f * (1.35f - pulse));
                if (a1 < 60) a1 = 60;
                if (a2 < 60) a2 = 60;
                using (Pen z1 = new Pen(Color.FromArgb(a1, 46, 58, 75), 1.9f))
                using (Pen z2 = new Pen(Color.FromArgb(a2, 46, 58, 75), 2.5f))
                {
                    z1.StartCap = z1.EndCap = LineCap.Round; z1.LineJoin = LineJoin.Round;
                    z2.StartCap = z2.EndCap = LineCap.Round; z2.LineJoin = LineJoin.Round;
                    DrawZ(g, z1, 95.2f, 19.8f + bob1 * 0.7f, 6.0f);
                    DrawZ(g, z2, 98.2f, 11.4f + bob2 * 0.6f, 8.6f);
                }
            }

            g.Restore(saved);
        }

        static Font MakeFont(float px, FontStyle style)
        {
            try { return new Font("Microsoft YaHei", px, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, px, style, GraphicsUnit.Pixel); }
        }

        public static void SavePreview(string path)
        {
            int CW = 1400, CH = 990;
            using (Bitmap canvas = new Bitmap(CW, CH, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(canvas))
            using (Font fLabel = MakeFont(20f, FontStyle.Bold))
            using (Font fLabel2 = MakeFont(18f, FontStyle.Bold))
            using (Font fHead = MakeFont(20f, FontStyle.Bold))
            using (Font fSmall = MakeFont(15.5f, FontStyle.Regular))
            using (Font fSize = MakeFont(16f, FontStyle.Regular))
            using (SolidBrush white = new SolidBrush(Color.FromArgb(240, 246, 252)))
            using (SolidBrush soft = new SolidBrush(Color.FromArgb(196, 212, 230)))
            using (Pen div = new Pen(Color.FromArgb(38, 255, 255, 255), 1.5f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                using (LinearGradientBrush bg = new LinearGradientBrush(new Point(0, 0), new Point(CW, CH),
                    Color.FromArgb(24, 38, 58), Color.FromArgb(50, 80, 110)))
                    g.FillRectangle(bg, 0, 0, CW, CH);

                // ---- 第一排：眨眼过程 ----
                g.DrawString("眨眼过程 · 每 1–3 秒缓慢眨一次（30 分钟后变成疲惫地不停眨眼）", fHead, white, 50, 18);
                string[] labels = { "睁眼 · 待机", "眨眼途中 · 缓慢合上", "完全闭眼" };
                float[] states = { 0f, 0.55f, 1f };
                int big = 142;
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    for (int i = 0; i < 3; i++)
                    {
                        int cx = 230 + i * 330;
                        using (Bitmap e = RenderEye(big, states[i], false))
                            g.DrawImage(e, cx - big / 2, 46, big, big);
                        g.DrawString(labels[i], fLabel2, white, new RectangleF(cx - 180, 192, 360, 30), sf);
                    }
                }
                g.DrawLine(div, 50, 232, CW - 50, 232);

                // ---- 第二排：5～40 分钟 8 个阶段 ----
                g.DrawString("疲劳状态 · 0–30 分钟每 5 分钟一级；30 / 35 / 40 分钟是递进的极限表现", fHead, white, 50, 244);
                int[] mins = { 5, 10, 15, 20, 25, 30, 35, 40 };
                string[] flabels = { "略微发蔫", "有点蔫了", "蔫头耷脑", "没精打采", "很累了", "极度疲惫 · 不停眨眼", "饱含泪水 · 眼球发抖", "趴地流泪 · 到极限" };
                int fsz = 148;
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    for (int i = 0; i < 8; i++)
                    {
                        int cx = 106 + i * 170;
                        float fVal = mins[i] / 30f; if (fVal > 1f) fVal = 1f;
                        EyeFx fx = new EyeFx();
                        if (mins[i] >= 30) fx.wince = 1f;
                        if (mins[i] >= 35) { fx.tearWell = 1f; fx.tremble = 1f; }
                        if (mins[i] >= 40) { fx.collapse = 1f; fx.stream = 1f; }
                        float bp = mins[i] == 30 ? 0.25f : (mins[i] == 40 ? 0.12f : 0f);
                        using (Bitmap e = RenderEyeFx(fsz, bp, false, 0f, 0f, fVal, 0f, 0f, false, 0f, i == 6 ? 1.4f : 2.2f, fx))
                            g.DrawImage(e, cx - fsz / 2, 280, fsz, fsz);
                        g.DrawString(mins[i] + " 分钟", fLabel, white, new RectangleF(cx - 84, 430, 168, 28), sf);
                        g.DrawString(flabels[i], fSmall, soft, new RectangleF(cx - 86, 458, 172, 40), sf);
                    }
                }

                g.DrawLine(div, 50, 506, CW - 50, 506);

                // ---- 第三排：从 40 分钟极限开始休息，眼睛随恢复条一起慢慢恢复 ----
                g.DrawString("休息 5 分钟 · 恢复过程：上方恢复条（血条）走满，眼睛同时慢慢消肿、收泪、起身", fHead, white, 50, 520);
                float[] rfs = { 0f, 0.25f, 0.50f, 0.75f, 1f };
                string[] rlabels = { "刚开始休息", "恢复 25%", "恢复 50%", "恢复 75%", "恢复完成 · 等点「休息好了」" };
                int rsz = 138;
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    for (int i = 0; i < 5; i++)
                    {
                        float r = rfs[i];
                        float e = r * r * (3f - 2f * r);
                        float calm = 1f - e;
                        EyeFx rf = new EyeFx();
                        rf.wince = calm; rf.tearWell = calm; rf.tremble = calm; rf.collapse = calm; rf.stream = calm;
                        int cx = 150 + i * 232;
                        using (Bitmap ex = RenderEyeFx(rsz, 0f, false, 0f, 0f, calm, 0f, 0f, true, r, 1.7f + i * 1.1f, rf))
                            g.DrawImage(ex, cx - rsz / 2, 558, rsz, rsz);
                        g.DrawString(rlabels[i], fSmall, white, new RectangleF(cx - 108, 700, 216, 24), sf);
                    }
                }
                g.DrawLine(div, 50, 742, CW - 50, 742);

                // ---- 第四排：桌面实际大小 + 说明 ----
                g.DrawString("桌面实际大小（右键可切换）：", fSmall, soft, 50, 758);
                int[] szs = { 84, 112, 144 };
                string[] sNames = { "小 84 px", "中 112 px", "大 144 px" };
                int[] xs = { 66, 240, 438 };
                int bottom = 930;
                for (int i = 0; i < 3; i++)
                {
                    using (Bitmap e = RenderEye(szs[i], 0f, false))
                        g.DrawImage(e, xs[i], bottom - szs[i], szs[i], szs[i]);
                    g.DrawString(sNames[i], fSize, white, xs[i] + szs[i] + 10, bottom - 22);
                }

                string tips = "· 固定 40 分钟极限倒计时，不检测键鼠：0–30 分钟每 5 分钟更蔫一点，平时随机轻晃 / 东张西望 / 史莱姆大动作\n"
                    + "· 30 分钟：非常疲惫、眼皮发沉、不停眨眼，眼睛旁出现「开始休息」；不休息会继续走到 35 / 40 分钟\n"
                    + "· 35 分钟：眼眶里饱含泪水、眼球控制不住发抖；40 分钟：整只眼睛瘫软趴在地上、眼泪止不住一直流\n"
                    + "· 点「开始休息」后休息 5 分钟：恢复环 + 上方恢复条从空涨到满，眼睛同时慢慢消肿收泪、起身\n"
                    + "· 恢复条走满后出现「休息好了」按钮，点一下清零并重新开始 40 分钟\n"
                    + "· 可随时右键查看状态、提前“现在休息”或暂停（暂停冻结计时）";
                g.DrawString(tips, fSmall, soft, new RectangleF(688, 766, 670, 200));

                canvas.Save(path, ImageFormat.Png);
            }
        }

        public static void SaveIcon(string path)
        {
            int[] sizes = { 256, 64, 48, 32, 16 };
            List<byte[]> pngs = new List<byte[]>();
            foreach (int s in sizes)
            {
                using (Bitmap b = RenderEye(s, 0f, false))
                using (MemoryStream ms = new MemoryStream())
                {
                    b.Save(ms, ImageFormat.Png);
                    pngs.Add(ms.ToArray());
                }
            }
            using (FileStream fs = new FileStream(path, FileMode.Create))
            using (BinaryWriter w = new BinaryWriter(fs))
            {
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0);
                    w.Write((ushort)1); w.Write((ushort)32);
                    w.Write((uint)pngs[i].Length);
                    w.Write((uint)offset);
                    offset += pngs[i].Length;
                }
                for (int i = 0; i < pngs.Count; i++) w.Write(pngs[i]);
            }
        }
    }
}