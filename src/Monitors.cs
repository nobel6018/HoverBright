using System;
using System.Collections.Generic;
using System.Drawing;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace HoverBright
{
    enum MonState { Reading, Ok, Unsupported }

    /// <summary>
    /// 하나의 디스플레이(HMONITOR). 외부 모니터는 DDC/CI(VCP 0x10), 노트북 내장 패널은 WMI로 제어.
    /// 실제 하드웨어 통신은 모니터별 백그라운드 스레드에서 처리하고, 연타 시 마지막 값만 보낸다.
    /// </summary>
    class Mon : IDisposable
    {
        public IntPtr HMon;
        public string Device;       // \\.\DISPLAY1
        public string Key;          // 안정적인 식별자 (PnP 인스턴스)
        public string Name;
        public string WmiInstance;  // 내장 패널이면 WMI 인스턴스 이름
        public Rectangle Bounds, Work;
        public Native.PHYSICAL_MONITOR[] Phys = new Native.PHYSICAL_MONITOR[0];

        volatile int brightness = -1;
        volatile MonState state = MonState.Reading;
        uint ddcMax = 100;
        int pendingTarget = -1;
        int setGeneration;
        volatile bool readRequested, stopping;
        readonly AutoResetEvent signal = new AutoResetEvent(false);
        Thread worker;
        readonly List<KeyValuePair<int, int>> recentSets = new List<KeyValuePair<int, int>>(); // (값, tick) - UI 스레드 전용

        public bool IsInternal { get { return WmiInstance != null; } }
        public int Brightness { get { return brightness; } set { brightness = value; } }
        public MonState State { get { return state; } }

        public void Start()
        {
            readRequested = true;
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Name = "mon " + Device;
            worker.Start();
            signal.Set();
        }

        public void RequestRead()
        {
            if (state == MonState.Unsupported) state = MonState.Reading;
            readRequested = true;
            signal.Set();
        }

        /// <summary>UI 스레드에서 호출: 밝기를 즉시 반영하고 하드웨어 쓰기를 예약.</summary>
        public void Set(int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            brightness = percent;
            Interlocked.Increment(ref setGeneration);
            int now = Environment.TickCount;
            recentSets.RemoveAll(p => unchecked(now - p.Value) > 2500);
            recentSets.Add(new KeyValuePair<int, int>(percent, now));
            Interlocked.Exchange(ref pendingTarget, percent);
            signal.Set();
        }

        public bool WasRecentlySet(int percent)
        {
            int now = Environment.TickCount;
            // 한 번 확인된 메아리는 소비한다 (같은 값을 나중에 키로 다시 만들 수 있으므로)
            int i = recentSets.FindIndex(p => p.Key == percent && unchecked(now - p.Value) < 1000);
            if (i < 0) return false;
            recentSets.RemoveAt(i);
            return true;
        }

        void Loop()
        {
            while (!stopping)
            {
                signal.WaitOne();
                if (stopping) break;
                if (readRequested)
                {
                    readRequested = false;
                    DoRead();
                }
                int t = Interlocked.Exchange(ref pendingTarget, -1);
                if (t >= 0)
                {
                    try { DoSet(t); } catch { }
                    if (!IsInternal) Thread.Sleep(20); // 일부 모니터는 연속 명령 사이에 간격이 필요
                }
            }
        }

        void DoRead()
        {
            int gen = setGeneration;
            int v = -1;
            try
            {
                if (IsInternal)
                {
                    v = WmiPanel.Get(WmiInstance);
                }
                else
                {
                    for (int attempt = 0; attempt < 3 && v < 0 && !stopping; attempt++)
                    {
                        foreach (var p in Phys)
                        {
                            uint cur, max;
                            if (Native.GetVCPFeatureAndVCPFeatureReply(p.hPhysicalMonitor, 0x10, IntPtr.Zero, out cur, out max) && max > 0)
                            {
                                ddcMax = max;
                                v = (int)Math.Round(cur * 100.0 / max);
                                break;
                            }
                        }
                        if (v < 0) Thread.Sleep(200);
                    }
                }
            }
            catch { v = -1; }

            if (v >= 0)
            {
                if (gen == setGeneration) brightness = Math.Max(0, Math.Min(100, v));
                state = MonState.Ok;
            }
            else
            {
                state = MonState.Unsupported;
            }
        }

        void DoSet(int percent)
        {
            if (IsInternal)
            {
                bool ok = false;
                try { ok = PolicyBrightness.Set(percent); } catch { }
                if (!ok) WmiPanel.Set(WmiInstance, percent);
                return;
            }
            uint v = (uint)Math.Round(percent * ddcMax / 100.0);
            bool any = false;
            foreach (var p in Phys)
                any |= Native.SetVCPFeature(p.hPhysicalMonitor, 0x10, v);
            if (any && state != MonState.Ok) state = MonState.Ok;
        }

        public void Dispose()
        {
            stopping = true;
            signal.Set();
            bool joined = worker == null || worker.Join(1500);
            if (joined)
                foreach (var p in Phys)
                    if (p.hPhysicalMonitor != IntPtr.Zero) Native.DestroyPhysicalMonitor(p.hPhysicalMonitor);
        }

        // ---------------------------------------------------------------- 열거

        static readonly Regex InstanceSuffix = new Regex(@"_\d+$");

        static string Normalize(string wmiOrPnp)
        {
            if (string.IsNullOrEmpty(wmiOrPnp)) return null;
            return InstanceSuffix.Replace(wmiOrPnp, "").ToUpperInvariant();
        }

        // \\?\DISPLAY#LEN41B7#5&18402a09&0&UID256#{e6f07b5f-...}  ->  DISPLAY\LEN41B7\5&18402A09&0&UID256
        static string InterfaceToInstance(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            string s = id;
            if (s.StartsWith(@"\\?\")) s = s.Substring(4);
            int g = s.IndexOf("#{", StringComparison.Ordinal);
            if (g >= 0) s = s.Substring(0, g);
            return s.Replace('#', '\\').ToUpperInvariant();
        }

        public static List<Mon> Enumerate()
        {
            var names = new Dictionary<string, string>();
            foreach (var kv in WmiPanel.FriendlyNames()) names[Normalize(kv.Key)] = kv.Value;
            var internals = new Dictionary<string, string>();
            foreach (var inst in WmiPanel.BrightnessInstances()) internals[Normalize(inst)] = inst;

            var list = new List<Mon>();
            Native.MonitorEnumProc proc = delegate (IntPtr h, IntPtr dc, ref Native.RECT r, IntPtr d)
            {
                var mi = new Native.MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                if (!Native.GetMonitorInfo(h, ref mi)) return true;

                var m = new Mon();
                m.HMon = h;
                m.Device = mi.szDevice;
                m.Bounds = Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
                m.Work = Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);

                string inst = null, devString = null;
                var dd = new Native.DISPLAY_DEVICE();
                dd.cb = Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
                for (uint i = 0; Native.EnumDisplayDevices(mi.szDevice, i, ref dd, 1 /*EDD_GET_DEVICE_INTERFACE_NAME*/); i++)
                {
                    bool active = (dd.StateFlags & 1) != 0;
                    if (inst == null || active)
                    {
                        inst = InterfaceToInstance(dd.DeviceID);
                        devString = dd.DeviceString;
                    }
                    if (active) break;
                    dd.cb = Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
                }

                m.Key = inst ?? mi.szDevice;
                string friendly;
                if (inst != null && names.TryGetValue(inst, out friendly) && friendly.Length > 0) m.Name = friendly;

                string wmi;
                if (inst != null && internals.TryGetValue(inst, out wmi))
                {
                    m.WmiInstance = wmi;
                    if (m.Name == null) m.Name = WmiPanel.LaptopName();
                }
                else
                {
                    uint n;
                    if (Native.GetNumberOfPhysicalMonitorsFromHMONITOR(h, out n) && n > 0)
                    {
                        var arr = new Native.PHYSICAL_MONITOR[n];
                        if (Native.GetPhysicalMonitorsFromHMONITOR(h, n, arr)) m.Phys = arr;
                    }
                    if (m.Name == null && m.Phys.Length > 0 && !string.IsNullOrEmpty(m.Phys[0].szPhysicalMonitorDescription)
                        && !m.Phys[0].szPhysicalMonitorDescription.StartsWith("Generic"))
                        m.Name = m.Phys[0].szPhysicalMonitorDescription;
                }
                if (m.Name == null) m.Name = devString ?? mi.szDevice;
                list.Add(m);
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
            GC.KeepAlive(proc);

            // 이름이 같은 모니터 구분
            var seen = new Dictionary<string, int>();
            foreach (var m in list)
            {
                int c;
                seen.TryGetValue(m.Name, out c);
                seen[m.Name] = c + 1;
                if (c > 0) m.Name = m.Name + " (" + (c + 1) + ")";
            }
            list.Sort((a, b) => a.Bounds.Left != b.Bounds.Left ? a.Bounds.Left.CompareTo(b.Bounds.Left) : a.Bounds.Top.CompareTo(b.Bounds.Top));
            return list;
        }
    }

    /// <summary>
    /// 전원 계획의 '디스플레이 밝기' 값을 바꿔 내장 패널 밝기를 설정한다.
    /// 노트북 밝기 키도 이 값을 바꾸므로, WMI 재정의(WmiSetBrightness)와 달리 키 처리와 충돌하지 않는다.
    /// </summary>
    static class PolicyBrightness
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

        static Guid SubVideo = new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
        static Guid Brightness = new Guid("aded5e82-b909-4619-9949-f5d71dac0bcb");

        public static bool Set(int percent)
        {
            IntPtr p;
            if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return false;
            Guid scheme = (Guid)Marshal.PtrToStructure(p, typeof(Guid));
            LocalFree(p);
            SYSTEM_POWER_STATUS st;
            bool onBattery = GetSystemPowerStatus(out st) && st.ACLineStatus == 0;
            uint r = onBattery
                ? PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubVideo, ref Brightness, (uint)percent)
                : PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubVideo, ref Brightness, (uint)percent);
            if (r != 0) return false;
            return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
        }
    }

    /// <summary>노트북 내장 패널 밝기 (root\wmi).</summary>
    static class WmiPanel
    {
        static readonly ManagementScope Scope = new ManagementScope(@"root\wmi");

        public static Dictionary<string, string> FriendlyNames()
        {
            var r = new Dictionary<string, string>();
            try
            {
                using (var s = new ManagementObjectSearcher(Scope, new SelectQuery("WmiMonitorID")))
                    foreach (ManagementObject mo in s.Get())
                        using (mo)
                        {
                            var chars = mo["UserFriendlyName"] as ushort[];
                            string name = "";
                            if (chars != null)
                                foreach (var c in chars) { if (c == 0) break; name += (char)c; }
                            r[(string)mo["InstanceName"]] = name.Trim();
                        }
            }
            catch { }
            return r;
        }

        static string laptopName;

        /// <summary>내장 패널은 EDID에 이름이 없는 경우가 많아 노트북 모델명(제조사 정보)을 쓴다.</summary>
        public static string LaptopName()
        {
            if (laptopName != null) return laptopName;
            string name = null;
            try
            {
                // Lenovo는 Version에 친숙한 모델명이, 대부분의 다른 제조사는 Model에 들어 있다
                name = Clean(Query(@"root\cimv2", "Win32_ComputerSystemProduct", "Version"));
                if (name == null) name = Clean(Query(@"root\cimv2", "Win32_ComputerSystem", "Model"));
            }
            catch { }
            laptopName = name ?? "내장 디스플레이";
            return laptopName;
        }

        static string Query(string ns, string cls, string prop)
        {
            using (var s = new ManagementObjectSearcher(new ManagementScope(ns), new SelectQuery(cls)))
                foreach (ManagementObject mo in s.Get())
                    using (mo)
                    {
                        var v = mo[prop] as string;
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
            return null;
        }

        static string Clean(string v)
        {
            if (v == null) return null;
            v = v.Trim();
            string l = v.ToLowerInvariant();
            if (v.Length == 0 || l == "none" || l.Contains("to be filled") || l.Contains("system version")
                || l.Contains("system product") || l.Contains("default string") || l == "not applicable") return null;
            return v;
        }

        public static List<string> BrightnessInstances()
        {
            var r = new List<string>();
            try
            {
                using (var s = new ManagementObjectSearcher(Scope, new SelectQuery("WmiMonitorBrightness")))
                    foreach (ManagementObject mo in s.Get())
                        using (mo)
                        {
                            object active = mo["Active"];
                            if (active == null || (bool)active) r.Add((string)mo["InstanceName"]);
                        }
            }
            catch { }
            return r;
        }

        public static int Get(string instance)
        {
            using (var s = new ManagementObjectSearcher(Scope, new SelectQuery("WmiMonitorBrightness")))
                foreach (ManagementObject mo in s.Get())
                    using (mo)
                        if (string.Equals((string)mo["InstanceName"], instance, StringComparison.OrdinalIgnoreCase))
                            return Convert.ToInt32(mo["CurrentBrightness"]);
            return -1;
        }

        public static bool Set(string instance, int percent)
        {
            using (var s = new ManagementObjectSearcher(Scope, new SelectQuery("WmiMonitorBrightnessMethods")))
                foreach (ManagementObject mo in s.Get())
                    using (mo)
                        if (string.Equals((string)mo["InstanceName"], instance, StringComparison.OrdinalIgnoreCase))
                        {
                            mo.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
                            return true;
                        }
            return false;
        }
    }
}


