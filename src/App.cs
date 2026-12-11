using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HoverBright
{
    class App : ApplicationContext
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string AppName = "HoverBright";

        Settings cfg;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly MsgWindow msg;
        readonly Osd osd = new Osd();
        readonly Control ui = new Control();
        readonly Timer displayDebounce = new Timer();
        readonly Timer repeatTimer = new Timer();
        List<Mon> mons = new List<Mon>();
        readonly Dictionary<string, int> lastKnown = new Dictionary<string, int>();
        readonly Dictionary<IntPtr, IntPtr> preparsed = new Dictionary<IntPtr, IntPtr>();
        ManagementEventWatcher panelWatcher;
        IntPtr trayHIcon;
        int rawDir;
        int lastRawKeyTick = Environment.TickCount - 100000;
        int hotkeyCount;

        public App()
        {
            IntPtr force = ui.Handle; // BeginInvoke 대상 생성
            cfg = Settings.Load();
            msg = new MsgWindow(this);

            tray.Text = AppName;
            UpdateTrayIcon();
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                var mi = typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
                if (mi != null) mi.Invoke(tray, null);
            };
            menu.Renderer = new ToolStripProfessionalRenderer();
            menu.Opening += (s, e) => { BuildMenu(); e.Cancel = false; };

            hiddenPanelPrep.Tick += (s, e) => PrepareHiddenPanels();
            burstRevert.Tick += (s, e) => EndBurst();
            displayDebounce.Interval = 1200;
            displayDebounce.Tick += (s, e) => { displayDebounce.Stop(); RefreshMonitors(); };

            repeatTimer.Tick += (s, e) =>
            {
                repeatTimer.Interval = 90;
                if (rawDir != 0) { lastRawKeyTick = Environment.TickCount; OnBrightnessKey(rawDir); }
                else repeatTimer.Stop();
            };

            RefreshMonitors();
            ApplyInputSettings();
            StartPanelWatcher();

            // 자동 업데이트: 시작 1분 뒤 한 번, 이후 6시간마다
            updateTimer.Interval = 60 * 1000;
            updateTimer.Tick += (s, e) => { updateTimer.Interval = 6 * 60 * 60 * 1000; if (cfg.AutoUpdate) CheckForUpdate(false); };
            updateTimer.Start();
            if (Program.AfterUpdate)
            {
                tray.ShowBalloonTip(4000, AppName, "v" + Updater.CurrentText + "(으)로 업데이트했습니다.", ToolTipIcon.Info);
                System.Threading.ThreadPool.QueueUserWorkItem(_ => Updater.Cleanup());
            }
        }

        // ------------------------------------------------------------------ 업데이트

        readonly Timer updateTimer = new Timer();
        bool updating;

        /// <param name="manual">메뉴에서 직접 누른 경우: 결과를 항상 알려준다</param>
        void CheckForUpdate(bool manual)
        {
            if (updating) return;
            updating = true;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                Updater.Release r = null;
                string newExe = null;
                Exception error = null;
                try
                {
                    r = Updater.Latest();
                    if (Updater.IsNewer(r)) newExe = Updater.Download(r);
                }
                catch (Exception ex) { error = ex; }
                ui.BeginInvoke((Action)(() => FinishUpdate(manual, r, newExe, error)));
            });
        }

        void FinishUpdate(bool manual, Updater.Release r, string newExe, Exception error)
        {
            updating = false;
            if (error != null)
            {
                Log("update check failed: " + error.Message);
                if (manual) tray.ShowBalloonTip(4000, AppName, "업데이트 확인 실패: " + error.Message, ToolTipIcon.Warning);
                return;
            }
            if (newExe == null)
            {
                if (manual) tray.ShowBalloonTip(3000, AppName, "최신 버전입니다 (v" + Updater.CurrentText + ").", ToolTipIcon.Info);
                return;
            }
            if (settingsForm != null) return; // 설정 창을 쓰는 중이면 다음 확인 때 적용
            try
            {
                Updater.ApplyAndRestart(newExe);
                ExitThread();
            }
            catch (Exception ex)
            {
                tray.ShowBalloonTip(5000, AppName, "업데이트를 적용하지 못했습니다(" + ex.Message + "). " + r.PageUrl + " 에서 직접 받아 주세요.", ToolTipIcon.Warning);
            }
        }

        // ------------------------------------------------------------------ 모니터

        void RefreshMonitors()
        {
            foreach (var m in mons)
                if (m.Brightness >= 0) lastKnown[m.Key] = m.Brightness;
            var old = mons;
            mons = new List<Mon>();
            foreach (var m in old) m.Dispose();

            burstRevert.Stop(); burstPanel = null; revertPanel = null; burstLast = -1;
            foreach (var m in hiddenPanels) m.Dispose();
            hiddenPanels.Clear();

            mons = Mon.Enumerate();
            foreach (var m in mons)
            {
                int b;
                if (lastKnown.TryGetValue(m.Key, out b)) m.Brightness = b;
                m.Start();
            }

            // 덮개를 닫았거나 '두 번째 화면만' 모드라 화면 목록에 없는 내장 패널:
            // 그래도 Fn 밝기 키 이벤트는 이 패널로 오므로 따로 추적한다.
            foreach (var inst in WmiPanel.BrightnessInstances())
            {
                bool shown = false;
                foreach (var m in mons)
                    if (string.Equals(m.WmiInstance, inst, StringComparison.OrdinalIgnoreCase)) shown = true;
                if (shown) continue;
                var p = new Mon { WmiInstance = inst, Key = inst, Device = "hidden panel", Name = WmiPanel.LaptopName() };
                hiddenPanels.Add(p);
                p.Start();
            }
            Log("monitors: " + mons.Count + ", hidden panels: " + hiddenPanels.Count);
            if (hiddenPanels.Count > 0) { hiddenPrepTries = 0; hiddenPanelPrep.Stop(); hiddenPanelPrep.Start(); }
        }

        const int HiddenPanelLevel = 50;
        readonly List<Mon> hiddenPanels = new List<Mon>();
        readonly Timer hiddenPanelPrep = new Timer { Interval = 1000 };

        /// <summary>꺼진 패널이 0%나 100%면 그 방향 키가 이벤트를 내지 않으므로 가운데로 옮겨 둔다.</summary>
        void PrepareHiddenPanels()
        {
            if (!cfg.LaptopKeysFollowMouse) { hiddenPanelPrep.Stop(); return; }
            bool pending = false;
            foreach (var p in hiddenPanels)
            {
                if (p.State == MonState.Reading) { pending = true; continue; }
                Log("hidden panel " + p.WmiInstance + " state=" + p.State + " b=" + p.Brightness);
                if (p.State == MonState.Ok && p.Brightness != HiddenPanelLevel)
                    p.Set(HiddenPanelLevel);
            }
            if (!pending || ++hiddenPrepTries > 20) { hiddenPanelPrep.Stop(); hiddenPrepTries = 0; }
        }
        int hiddenPrepTries;

        static readonly bool debug = Environment.GetEnvironmentVariable("HOVERBRIGHT_DEBUG") == "1";
        static void Log(string s)
        {
            if (!debug) return;
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Dir, "debug.log"), DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine); }
            catch { }
        }

        Mon MonitorUnderCursor()
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return mons.Count > 0 ? mons[0] : null;
            IntPtr h = Native.MonitorFromPoint(p, 2 /*NEAREST*/);
            foreach (var m in mons) if (m.HMon == h) return m;
            foreach (var m in mons) if (m.Bounds.Contains(p.X, p.Y)) return m;
            // 열거 정보가 낡았을 수 있음
            displayDebounce.Stop(); displayDebounce.Start();
            return null;
        }

        int Snap(int current, int delta)
        {
            int step = Math.Abs(delta);
            int target;
            if (step <= 1) target = current + delta;
            else if (delta > 0) target = (current / step + 1) * step;
            else target = ((current + step - 1) / step - 1) * step;
            return Math.Max(0, Math.Min(100, target));
        }

        void Adjust(Mon m, int delta)
        {
            if (m == null) return;
            if (m.State == MonState.Unsupported)
            {
                m.RequestRead();
                Osd(m, -1, "DDC/CI 응답 없음 — 모니터 메뉴에서 DDC/CI를 켜세요");
                return;
            }
            if (m.Brightness < 0)
            {
                Osd(m, -1, "밝기 읽는 중…");
                return;
            }
            int nb = Snap(m.Brightness, delta);
            Log("adjust " + m.Name + " " + m.Brightness + " -> " + nb);
            m.Set(nb);
            lastKnown[m.Key] = nb;
            Osd(m, nb, null);
        }

        void AdjustAll(int delta)
        {
            Mon cur = MonitorUnderCursor();
            foreach (var m in mons)
            {
                if (m.State == MonState.Unsupported || m.Brightness < 0) continue;
                int nb = Snap(m.Brightness, delta);
                m.Set(nb);
                lastKnown[m.Key] = nb;
                if (m == cur) Osd(m, nb, null);
            }
        }

        void Osd(Mon m, int value, string message)
        {
            if (cfg.ShowOsd) osd.Show(m, value, message, cfg.OsdMilliseconds);
        }

        // ------------------------------------------------------------------ 입력

        void ApplyInputSettings()
        {
            UnregisterHotkeys();
            var failed = new List<string>();
            foreach (var k in new[] { cfg.KeyUp, cfg.KeyDown, cfg.KeyUpFine, cfg.KeyDownFine, cfg.KeyAllUp, cfg.KeyAllDown })
            {
                hotkeyCount++;
                uint mods, vk;
                if (string.IsNullOrWhiteSpace(k)) continue;
                if (!Settings.ParseHotkey(k, out mods, out vk) || !Native.RegisterHotKey(msg.Handle, hotkeyCount, mods, vk))
                    failed.Add(k);
            }
            if (failed.Count > 0)
                tray.ShowBalloonTip(4000, AppName, "단축키를 등록하지 못했습니다(이미 사용 중이거나 잘못된 이름): " + string.Join(", ", failed), ToolTipIcon.Warning);

            // HID Consumer Control (밝기 키 0x6F/0x70)
            var rid = new Native.RAWINPUTDEVICE[1];
            rid[0].usUsagePage = 0x0C;
            rid[0].usUsage = 0x01;
            if (cfg.MediaKeys) { rid[0].dwFlags = Native.RIDEV_INPUTSINK; rid[0].hwndTarget = msg.Handle; }
            else { rid[0].dwFlags = 0x1 /*RIDEV_REMOVE*/; rid[0].hwndTarget = IntPtr.Zero; }
            Native.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
        }

        void OnHotkey(int id)
        {
            switch (id)
            {
                case 1: Adjust(MonitorUnderCursor(), cfg.Step); break;
                case 2: Adjust(MonitorUnderCursor(), -cfg.Step); break;
                case 3: Adjust(MonitorUnderCursor(), cfg.FineStep); break;
                case 4: Adjust(MonitorUnderCursor(), -cfg.FineStep); break;
                case 5: AdjustAll(cfg.Step); break;
                case 6: AdjustAll(-cfg.Step); break;
            }
        }

        /// <summary>키보드의 밝기 키 (HID consumer). 내장 패널 위에서는 Windows가 직접 처리하게 둔다.</summary>
        void OnBrightnessKey(int dir)
        {
            Mon m = MonitorUnderCursor();
            if (m == null || m.IsInternal) return;
            Adjust(m, dir * cfg.Step);
        }

        IntPtr GetPreparsed(IntPtr device)
        {
            IntPtr pp;
            if (preparsed.TryGetValue(device, out pp)) return pp;
            uint size = 0;
            Native.GetRawInputDeviceInfo(device, Native.RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            pp = IntPtr.Zero;
            if (size > 0)
            {
                pp = Marshal.AllocHGlobal((int)size);
                if (Native.GetRawInputDeviceInfo(device, Native.RIDI_PREPARSEDDATA, pp, ref size) == unchecked((uint)-1))
                {
                    Marshal.FreeHGlobal(pp);
                    pp = IntPtr.Zero;
                }
            }
            preparsed[device] = pp;
            return pp;
        }

        void OnRawInput(IntPtr hRaw)
        {
            uint header = (uint)(8 + 2 * IntPtr.Size);
            uint size = 0;
            Native.GetRawInputData(hRaw, Native.RID_INPUT, IntPtr.Zero, ref size, header);
            if (size == 0) return;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Native.GetRawInputData(hRaw, Native.RID_INPUT, buf, ref size, header) != size) return;
                if (Marshal.ReadInt32(buf, 0) != 2 /*RIM_TYPEHID*/) return;
                IntPtr device = Marshal.ReadIntPtr(buf, 8);
                int sizeHid = Marshal.ReadInt32(buf, (int)header);
                int count = Marshal.ReadInt32(buf, (int)header + 4);
                if (sizeHid <= 0 || count <= 0) return;
                IntPtr pp = GetPreparsed(device);
                if (pp == IntPtr.Zero) return;

                bool parsed = false, up = false, down = false;
                var report = new byte[sizeHid];
                var usages = new ushort[64];
                for (int i = 0; i < count; i++)
                {
                    Marshal.Copy(IntPtr.Add(buf, (int)header + 8 + i * sizeHid), report, 0, sizeHid);
                    uint len = (uint)usages.Length;
                    if (Native.HidP_GetUsages(0, 0x0C, 0, usages, ref len, pp, report, (uint)sizeHid) != Native.HIDP_STATUS_SUCCESS) continue;
                    parsed = true;
                    for (int j = 0; j < len; j++)
                    {
                        if (usages[j] == 0x6F) up = true;
                        else if (usages[j] == 0x70) down = true;
                    }
                }
                if (!parsed) return;
                int dir = up ? 1 : down ? -1 : 0;
                if (dir == rawDir) return;
                rawDir = dir;
                if (dir != 0)
                {
                    lastRawKeyTick = Environment.TickCount;
                    OnBrightnessKey(dir);
                    repeatTimer.Stop();
                    repeatTimer.Interval = 450;
                    repeatTimer.Start();
                }
                else repeatTimer.Stop();
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        // ------------------------------------------------------------------ 노트북 Fn 밝기 키

        void StartPanelWatcher()
        {
            try
            {
                panelWatcher = new ManagementEventWatcher(new ManagementScope(@"root\wmi"),
                    new WqlEventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
                panelWatcher.EventArrived += (s, e) =>
                {
                    try
                    {
                        string inst = (string)e.NewEvent["InstanceName"];
                        int b = Convert.ToInt32(e.NewEvent["Brightness"]);
                        ui.BeginInvoke((Action)(() => OnPanelBrightnessChanged(inst, b)));
                    }
                    catch { }
                };
                panelWatcher.Start();
            }
            catch { panelWatcher = null; }
        }

        /// <summary>
        /// 내장 패널 밝기가 바뀌었다 (Fn 키, 설정 앱, 절전 디밍 등).
        /// 커서가 다른 모니터 위에 있고 키 입력으로 보이면: 내장 패널은 되돌리고 커서 아래 모니터를 조절.
        /// </summary>
        void OnPanelBrightnessChanged(string instance, int b)
        {
            Mon panel = null;
            foreach (var m in mons)
                if (m.IsInternal && string.Equals(m.WmiInstance, instance, StringComparison.OrdinalIgnoreCase)) panel = m;
            bool hidden = false;
            if (panel == null)
                foreach (var m in hiddenPanels)
                    if (string.Equals(m.WmiInstance, instance, StringComparison.OrdinalIgnoreCase)) { panel = m; hidden = true; }
            if (panel == null) return;
            bool echo = panel.WasRecentlySet(b);
            Log("panel event b=" + b + " known=" + panel.Brightness + " burstLast=" + burstLast + " hidden=" + hidden + " echo=" + echo);
            if (echo) return; // 우리가 보낸 값의 메아리

            // 원복 직후 드라이버가 늦게 보내는 이전 값 → 키가 아님, 다시 원복만
            if (burstPanel == null && unchecked(Environment.TickCount - revertTick) < 400 && revertPanel == panel)
            {
                panel.Set(revertValue);
                return;
            }

            // 노트북 Fn 밝기 키(F5/F6)는 키 입력이 전혀 발생하지 않고 이 이벤트만 온다.
            // 키 한 번 = 보통 10% 변화. 큰 변화(전원 연결/분리, 설정 앱 등)는 키로 보지 않는다.
            // 누르는 동안에는 이전 이벤트 값과 비교해 단계를 세고, 키를 놓은 뒤 한 번에 원복한다
            // (즉시 원복하면 드라이버가 이벤트를 중복으로 보낸다).
            bool inBurst = burstPanel == panel;
            int prev = inBurst ? burstLast : panel.Brightness;

            // 누르는 중 같은 값이 다시 오면(중복 이벤트) 무시
            if (inBurst && b == prev)
            {
                burstRevert.Stop(); burstRevert.Start();
                return;
            }

            // 가운데로 옮긴 직후 드라이버가 늦게 보내는 이전 값(예: 100)은 무시하고 계속 누르는 중으로 본다
            if (inBurst && unchecked(Environment.TickCount - recenterTick) < 500 && Math.Abs(b - prev) > 20)
            {
                Log("ignore stale " + b + " after recenter");
                burstRevert.Stop(); burstRevert.Start();
                return;
            }
            Mon cur = MonitorUnderCursor();
            bool redirect = cfg.LaptopKeysFollowMouse && cur != null && cur != panel && !cur.IsInternal
                && prev >= 0 && (inBurst
                    ? b != prev && Math.Abs(b - prev) <= 50          // 누르는 중: 순서가 뒤섞여도 합계가 맞도록 모두 센다
                    : Math.Abs(b - prev) >= 5 && Math.Abs(b - prev) <= 20); // 새로 누름: 키 한 번 크기의 변화만

            if (!redirect)
            {
                if (inBurst) { burstPanel = null; burstRevert.Stop(); }
                // 커서가 노트북 화면 위에 있을 때 밝기 키: Windows는 10%씩 바꾸므로
                // 외부 모니터와 같은 단계(Step)로 고쳐 맞춘다. 정확히 키 한 번 크기의 변화만 키로 본다
                // (설정 앱 슬라이더 같은 다른 변경과 싸우지 않도록).
                int d = b - prev;
                bool keyLike = !hidden && cur == panel && prev >= 0
                    && (Math.Abs(d) == panelKeyUnit || Math.Abs(d) == 2 * panelKeyUnit
                        || ((b == 0 || b == 100) && d != 0 && Math.Abs(d) < panelKeyUnit)); // 끝에서는 10보다 작게 움직임
                if (keyLike)
                {
                    int target = prev;
                    for (int i = Math.Max(1, Math.Abs(d) / panelKeyUnit); i > 0; i--) target = Snap(target, Math.Sign(d) * cfg.Step);
                    if (target != b) panel.Set(target); // 정책 밝기로 쓰므로 다음 키도 이 값에서 이어진다
                    else panel.Brightness = b;
                    lastKnown[panel.Key] = target;
                    Osd(panel, target, null);
                    return;
                }
                panel.Brightness = b;
                lastKnown[panel.Key] = b;
                return;
            }

            if (!inBurst)
            {
                burstPanel = panel;
                burstBase = hidden ? HiddenPanelLevel : panel.Brightness; // 꺼진 패널은 50%로: 위/아래 모두 여유
            }
            burstLast = b;
            if (unchecked(Environment.TickCount - lastRawKeyTick) > 800) // raw input에서 이미 처리한 키가 아니면
            {
                // 이벤트가 합쳐지거나 순서가 바뀌어 와도 합계가 맞도록 변화량에 비례해 단계를 센다
                int d = b - prev;
                if (!inBurst && Math.Abs(d) < panelKeyUnit) panelKeyUnit = Math.Max(5, Math.Abs(d)); // 키 한 번의 변화량(보통 10). 순서가 뒤섞이지 않는 첫 이벤트에서만 학습
                int steps = Math.Max(1, (int)Math.Round(Math.Abs(d) / (double)panelKeyUnit));
                for (int i = 0; i < steps; i++) Adjust(cur, Math.Sign(d) * cfg.Step);
            }

            // 0%나 100%에 닿으면 Windows가 그 방향으로 더 이상 이벤트를 내지 않는다(꾹 누르기가 멈춤).
            // 누르는 동안에는 패널을 50%로 옮겨 여유를 만들고, 키를 놓으면 원래 값으로 되돌린다.
            if (b <= 0 || b >= 100)
            {
                Log("recenter panel from " + b);
                panel.Set(HiddenPanelLevel);
                burstLast = HiddenPanelLevel;
                recenterTick = Environment.TickCount;
            }
            burstRevert.Stop(); burstRevert.Start();
        }

        int panelKeyUnit = 10;
        Mon burstPanel, revertPanel;
        int burstBase, burstLast = -1, revertValue, revertTick, recenterTick = Environment.TickCount - 100000;
        readonly Timer burstRevert = new Timer { Interval = 600 };

        void EndBurst()
        {
            burstRevert.Stop();
            if (burstPanel == null) return;
            revertPanel = burstPanel;
            revertValue = burstBase;
            revertTick = Environment.TickCount;
            Log("revert panel to " + burstBase);
            burstPanel.Set(burstBase);
            burstPanel = null;
            burstLast = -1;
        }

        // ------------------------------------------------------------------ 트레이

        void UpdateTrayIcon()
        {
            bool light = false;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    if (k != null) light = Convert.ToInt32(k.GetValue("SystemUsesLightTheme", 0)) == 1;
            }
            catch { }

            int size = 32;
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Color c = light ? Color.FromArgb(30, 30, 30) : Color.White;
                    float cx = size / 2f, r = 6.5f;
                    using (var b = new SolidBrush(c))
                    using (var p = new Pen(c, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.FillEllipse(b, cx - r, cx - r, r * 2, r * 2);
                        for (int i = 0; i < 8; i++)
                        {
                            double a = i * Math.PI / 4;
                            float co = (float)Math.Cos(a), si = (float)Math.Sin(a);
                            g.DrawLine(p, cx + co * 10.5f, cx + si * 10.5f, cx + co * 14f, cx + si * 14f);
                        }
                    }
                }
                IntPtr h = bmp.GetHicon();
                tray.Icon = Icon.FromHandle(h);
                if (trayHIcon != IntPtr.Zero) Native.DestroyIcon(trayHIcon);
                trayHIcon = h;
            }
        }

        void BuildMenu()
        {
            // Dispose()가 항목을 컬렉션에서 빼므로 복사본을 돌면서 정리
            var oldItems = new ToolStripItem[menu.Items.Count];
            menu.Items.CopyTo(oldItems, 0);
            menu.Items.Clear();
            foreach (var it in oldItems) it.Dispose();

            float dpi = 96f;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX;
            float s = dpi / 96f;

            foreach (var m in mons)
            {
                var mon = m;
                string status = mon.State == MonState.Unsupported ? "DDC/CI 미지원"
                              : mon.Brightness < 0 ? "읽는 중…" : mon.Brightness + "%";
                var label = new ToolStripMenuItem(mon.Name + "   " + status) { Enabled = false };
                menu.Items.Add(label);

                var tb = new TrackBar
                {
                    Minimum = 0, Maximum = 100, TickStyle = TickStyle.None,
                    Value = Math.Max(0, Math.Min(100, mon.Brightness)),
                    Enabled = mon.State != MonState.Unsupported && mon.Brightness >= 0,
                    AutoSize = false, Width = (int)(240 * s), Height = (int)(30 * s),
                    SmallChange = 1, LargeChange = cfg.Step,
                    BackColor = SystemColors.Window,
                };
                tb.ValueChanged += (sender, e) =>
                {
                    mon.Set(tb.Value);
                    lastKnown[mon.Key] = tb.Value;
                    label.Text = mon.Name + "   " + tb.Value + "%";
                };
                menu.Items.Add(new ToolStripControlHost(tb) { AutoSize = false, Size = new Size(tb.Width, tb.Height) });
            }
            if (mons.Count == 0) menu.Items.Add(new ToolStripMenuItem("모니터 없음") { Enabled = false });

            menu.Items.Add(new ToolStripSeparator());
            string down = cfg.KeyDown.Length > 0 ? cfg.KeyDown : "없음", up = cfg.KeyUp.Length > 0 ? cfg.KeyUp : "없음";
            menu.Items.Add(new ToolStripMenuItem("단축키: 내리기 " + down + " / 올리기 " + up) { Enabled = false });
            var settingsItem = new ToolStripMenuItem("설정...", null, (a, b) => ShowSettings());
            settingsItem.Font = new Font(settingsItem.Font, FontStyle.Bold);
            menu.Items.Add(settingsItem);
            menu.Items.Add("모니터 다시 검색", null, (a, b) => RefreshMonitors());
            menu.Items.Add("업데이트 확인 (현재 v" + Updater.CurrentText + ")", null, (a, b) => CheckForUpdate(true));
            var startup = new ToolStripMenuItem("Windows 시작 시 실행") { Checked = IsStartup() };
            startup.Click += (a, b) => SetStartup(!IsStartup());
            menu.Items.Add(startup);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("종료", null, (a, b) => ExitThread());
        }

        SettingsForm settingsForm;

        void ShowSettings()
        {
            if (settingsForm != null) { settingsForm.Activate(); return; }
            // 창이 열려 있는 동안 전역 단축키를 풀어야 입력칸에서 F5 등을 받을 수 있다
            UnregisterHotkeys();
            settingsForm = new SettingsForm(cfg, IsStartup());
            settingsForm.FormClosed += (a, b) =>
            {
                var f = settingsForm;
                settingsForm = null;
                if (f.DialogResult == DialogResult.OK && f.Result != null)
                {
                    cfg = f.Result;
                    try { cfg.Save(); } catch (Exception ex) { MessageBox.Show("설정을 저장하지 못했습니다: " + ex.Message, AppName); }
                    if (f.Startup.Checked != IsStartup()) SetStartup(f.Startup.Checked);
                }
                ApplyInputSettings();
                f.Dispose();
            };
            settingsForm.Show();
            settingsForm.Activate();
        }

        void UnregisterHotkeys()
        {
            for (int i = 1; i <= hotkeyCount; i++) Native.UnregisterHotKey(msg.Handle, i);
            hotkeyCount = 0;
        }

        static bool IsStartup()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(AppName) != null;
        }

        static void SetStartup(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue(AppName, false);
            }
        }

        protected override void ExitThreadCore()
        {
            try { if (panelWatcher != null) panelWatcher.Stop(); } catch { }
            tray.Visible = false;
            tray.Dispose();
            foreach (var m in mons) m.Dispose();
            foreach (var m in hiddenPanels) m.Dispose();
            osd.Dispose();
            msg.DestroyHandle();
            base.ExitThreadCore();
        }

        // ------------------------------------------------------------------ 메시지 창

        class MsgWindow : NativeWindow
        {
            readonly App app;
            public MsgWindow(App app)
            {
                this.app = app;
                CreateHandle(new CreateParams { Caption = "HoverBright" }); // 최상위 창이어야 WM_DISPLAYCHANGE 브로드캐스트를 받음
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case Native.WM_HOTKEY:
                        app.OnHotkey(m.WParam.ToInt32());
                        return;
                    case Native.WM_INPUT:
                        try { app.OnRawInput(m.LParam); } catch { }
                        break;
                    case Native.WM_DISPLAYCHANGE:
                        app.displayDebounce.Stop(); app.displayDebounce.Start();
                        break;
                    case Native.WM_POWERBROADCAST:
                        if (m.WParam.ToInt32() == 0x12 /*PBT_APMRESUMEAUTOMATIC*/ || m.WParam.ToInt32() == 0x7)
                        { app.displayDebounce.Stop(); app.displayDebounce.Start(); }
                        break;
                    case Native.WM_SETTINGCHANGE:
                        try { app.UpdateTrayIcon(); } catch { }
                        break;
                }
                base.WndProc(ref m);
            }
        }
    }
}







