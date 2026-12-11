using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace HoverBright
{
    class Settings
    {
        public int Step = 5;
        public int FineStep = 1;
        public string KeyUp = "F6";
        public string KeyDown = "F5";
        public string KeyUpFine = "Alt+Shift+F6";
        public string KeyDownFine = "Alt+Shift+F5";
        const int CurrentVersion = 2;
        public string KeyAllUp = "";
        public string KeyAllDown = "";
        public bool MediaKeys = true;
        public bool LaptopKeysFollowMouse = true;
        public bool ShowOsd = true;
        public int OsdMilliseconds = 1500;
        public bool AutoUpdate = true;

        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HoverBright");
        public static readonly string FilePath = Path.Combine(Dir, "settings.ini");

        const string Template =
@"Version = {Version}
; HoverBright 설정 (트레이 메뉴 → '설정...' 창에서도 바꿀 수 있습니다) — 저장 후 트레이 메뉴의 '설정 다시 불러오기'를 누르세요.

; 한 번 누를 때 바뀌는 밝기(%). 이 값의 배수에 맞춰 정렬됩니다.
Step = {Step}
; 미세 조절 단축키의 단계(%)
FineStep = {FineStep}

; 단축키: Ctrl / Alt / Shift / Win + 키 이름 (F1, Up, PageUp, Oemplus, D1 ...)
; 비워두면 사용하지 않습니다.
; 마우스 커서가 있는 모니터에 적용됩니다.
KeyUp = {KeyUp}
KeyDown = {KeyDown}
KeyUpFine = {KeyUpFine}
KeyDownFine = {KeyDownFine}
; 모든 모니터를 한꺼번에 조절
KeyAllUp = {KeyAllUp}
KeyAllDown = {KeyAllDown}

; 키보드의 밝기 키(HID Consumer 밝기 키: 외장 키보드, 일부 노트북)를 커서 위치 모니터에 적용
MediaKeys = {MediaKeys}

; 노트북 Fn 밝기 키를 눌렀을 때 커서가 외부 모니터 위에 있으면
; 내장 화면 밝기를 되돌리고 커서 아래 모니터의 밝기를 대신 바꿉니다.
LaptopKeysFollowMouse = {LaptopKeysFollowMouse}

; 화면 표시(OSD)
ShowOsd = {ShowOsd}
OsdMilliseconds = {OsdMilliseconds}

; GitHub 릴리스에서 새 버전을 자동으로 받아 설치
AutoUpdate = {AutoUpdate}
";

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) { s.Save(); return s; }
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                s.Step = Int(map, "Step", s.Step, 1, 50);
                s.FineStep = Int(map, "FineStep", s.FineStep, 1, 50);
                s.KeyUp = Str(map, "KeyUp", s.KeyUp);
                s.KeyDown = Str(map, "KeyDown", s.KeyDown);
                s.KeyUpFine = Str(map, "KeyUpFine", s.KeyUpFine);
                s.KeyDownFine = Str(map, "KeyDownFine", s.KeyDownFine);
                s.KeyAllUp = Str(map, "KeyAllUp", s.KeyAllUp);
                s.KeyAllDown = Str(map, "KeyAllDown", s.KeyAllDown);
                s.MediaKeys = Bool(map, "MediaKeys", s.MediaKeys);
                s.LaptopKeysFollowMouse = Bool(map, "LaptopKeysFollowMouse", s.LaptopKeysFollowMouse);
                s.ShowOsd = Bool(map, "ShowOsd", s.ShowOsd);
                s.OsdMilliseconds = Int(map, "OsdMilliseconds", s.OsdMilliseconds, 300, 10000);
                s.AutoUpdate = Bool(map, "AutoUpdate", s.AutoUpdate);

                // v1 기본 단축키(Ctrl+Alt+F1/F2)를 그대로 쓰던 설정은 새 기본값(F5/F6)으로 옮긴다
                if (Int(map, "Version", 1, 1, 1000) < CurrentVersion)
                {
                    var d = new Settings();
                    if (s.KeyUp == "Ctrl+Alt+F2") s.KeyUp = d.KeyUp;
                    if (s.KeyDown == "Ctrl+Alt+F1") s.KeyDown = d.KeyDown;
                    if (s.KeyUpFine == "Ctrl+Alt+Shift+F2") s.KeyUpFine = d.KeyUpFine;
                    if (s.KeyDownFine == "Ctrl+Alt+Shift+F1") s.KeyDownFine = d.KeyDownFine;
                    s.Save();
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            string t = Template
                .Replace("{Version}", CurrentVersion.ToString())
                .Replace("{Step}", Step.ToString())
                .Replace("{FineStep}", FineStep.ToString())
                .Replace("{KeyUpFine}", KeyUpFine)
                .Replace("{KeyDownFine}", KeyDownFine)
                .Replace("{KeyUp}", KeyUp)
                .Replace("{KeyDown}", KeyDown)
                .Replace("{KeyAllUp}", KeyAllUp)
                .Replace("{KeyAllDown}", KeyAllDown)
                .Replace("{MediaKeys}", MediaKeys ? "true" : "false")
                .Replace("{LaptopKeysFollowMouse}", LaptopKeysFollowMouse ? "true" : "false")
                .Replace("{ShowOsd}", ShowOsd ? "true" : "false")
                .Replace("{OsdMilliseconds}", OsdMilliseconds.ToString())
                .Replace("{AutoUpdate}", AutoUpdate ? "true" : "false");
            File.WriteAllText(FilePath, t, new UTF8Encoding(true));
        }

        static int Int(Dictionary<string, string> m, string k, int def, int min, int max)
        {
            string v; int r;
            if (m.TryGetValue(k, out v) && int.TryParse(v, out r)) return Math.Max(min, Math.Min(max, r));
            return def;
        }
        static bool Bool(Dictionary<string, string> m, string k, bool def)
        {
            string v;
            if (!m.TryGetValue(k, out v)) return def;
            v = v.ToLowerInvariant();
            if (v == "true" || v == "1" || v == "yes" || v == "on") return true;
            if (v == "false" || v == "0" || v == "no" || v == "off") return false;
            return def;
        }
        static string Str(Dictionary<string, string> m, string k, string def)
        {
            string v;
            return m.TryGetValue(k, out v) ? v : def;
        }

        public Settings Clone() { return (Settings)MemberwiseClone(); }

        /// <summary>"Ctrl+Alt+F2" → RegisterHotKey 인자</summary>
        public static bool ParseHotkey(string text, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            foreach (var part in text.Split('+'))
            {
                string p = part.Trim();
                switch (p.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= 0x2; continue;
                    case "alt": mods |= 0x1; continue;
                    case "shift": mods |= 0x4; continue;
                    case "win": case "windows": mods |= 0x8; continue;
                }
                Keys k;
                if (p.Length == 1 && char.IsDigit(p[0])) k = Keys.D0 + (p[0] - '0');
                else if (!Enum.TryParse(p, true, out k)) return false;
                vk = (uint)k;
            }
            return vk != 0;
        }
    }
}

