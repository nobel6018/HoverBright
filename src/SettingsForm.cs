using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HoverBright
{
    /// <summary>클릭한 뒤 원하는 키 조합을 누르면 기록되는 입력칸. Backspace/Delete = 지우기.</summary>
    class HotkeyBox : TextBox
    {
        [DllImport("user32.dll")] static extern short GetKeyState(int vk);

        string value = "";
        public string Value
        {
            get { return value; }
            set { this.value = value ?? ""; Text = this.value.Length == 0 ? "(없음)" : this.value; }
        }

        public HotkeyBox()
        {
            ReadOnly = true;
            BackColor = SystemColors.Window;
            Cursor = Cursors.Hand;
            ShortcutsEnabled = false;
        }

        protected override bool IsInputKey(Keys keyData) { return true; }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Alt/F10 같은 시스템 키도 메뉴로 넘기지 않고 직접 받는다
            const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
            if (msg.Msg == WM_KEYDOWN || msg.Msg == WM_SYSKEYDOWN)
            {
                Record(keyData & Keys.KeyCode, keyData & Keys.Modifiers);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        protected override void OnEnter(EventArgs e) { base.OnEnter(e); Text = "키 조합을 누르세요…"; BeginInvoke((Action)(() => SelectionLength = 0)); }
        protected override void OnLeave(EventArgs e) { base.OnLeave(e); Value = value; }

        static bool Down(int vk) { return (GetKeyState(vk) & 0x8000) != 0; }

        void Record(Keys key, Keys mods)
        {
            if ((key == Keys.Back || key == Keys.Delete) && mods == Keys.None) { Value = ""; return; }
            if (key == Keys.Escape && mods == Keys.None) { Value = value; Parent.SelectNextControl(this, true, true, true, true); return; }

            var parts = new List<string>();
            if ((mods & Keys.Control) != 0) parts.Add("Ctrl");
            if ((mods & Keys.Alt) != 0) parts.Add("Alt");
            if ((mods & Keys.Shift) != 0) parts.Add("Shift");
            if (Down(0x5B) || Down(0x5C)) parts.Add("Win");

            bool modifierOnly = key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu
                || key == Keys.LWin || key == Keys.RWin || key == Keys.None;
            if (modifierOnly)
            {
                Text = parts.Count > 0 ? string.Join("+", parts) + "+…" : "키 조합을 누르세요…";
                return;
            }
            parts.Add(key.ToString());
            Value = string.Join("+", parts);
        }
    }

    class SettingsForm : Form
    {
        readonly Settings original;
        public Settings Result;

        readonly HotkeyBox up = new HotkeyBox(), down = new HotkeyBox(), upFine = new HotkeyBox(),
                           downFine = new HotkeyBox(), allUp = new HotkeyBox(), allDown = new HotkeyBox();
        readonly NumericUpDown step = new NumericUpDown { Minimum = 1, Maximum = 50 };
        readonly NumericUpDown fineStep = new NumericUpDown { Minimum = 1, Maximum = 50 };
        readonly NumericUpDown osdMs = new NumericUpDown { Minimum = 300, Maximum = 10000, Increment = 100 };
        readonly CheckBox mediaKeys = new CheckBox { Text = "키보드 밝기 키(HID)를 커서 위치 모니터에 적용", AutoSize = true };
        readonly CheckBox laptopKeys = new CheckBox { Text = "노트북 Fn 밝기 키를 커서 위치 모니터에 적용", AutoSize = true };
        readonly CheckBox showOsd = new CheckBox { Text = "화면 표시(OSD) 보이기", AutoSize = true };
        readonly CheckBox autoUpdate = new CheckBox { Text = "새 버전 자동 업데이트", AutoSize = true };
        public readonly CheckBox Startup = new CheckBox { Text = "Windows 시작 시 실행", AutoSize = true };

        public SettingsForm(Settings s, bool startup)
        {
            original = s;
            Text = "HoverBright 설정 (v" + Updater.CurrentText + ")";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ShowInTaskbar = true;
            TopMost = true;

            var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(14) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Header(t, "단축키 — 입력칸을 클릭하고 키를 누르세요 (Backspace: 지우기)");
            Row(t, "밝기 올리기", up);
            Row(t, "밝기 내리기", down);
            Row(t, "미세 올리기", upFine);
            Row(t, "미세 내리기", downFine);
            Row(t, "모든 모니터 올리기", allUp);
            Row(t, "모든 모니터 내리기", allDown);

            Header(t, "단계");
            Row(t, "한 번에 바뀌는 밝기(%)", step);
            Row(t, "미세 조절 단계(%)", fineStep);

            Header(t, "기타");
            Full(t, mediaKeys);
            Full(t, laptopKeys);
            Full(t, showOsd);
            Row(t, "OSD 표시 시간(ms)", osdMs);
            Full(t, Startup);
            Full(t, autoUpdate);

            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 14, 0, 0) };
            var ok = new Button { Text = "저장", AutoSize = true, DialogResult = DialogResult.None };
            var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
            var defaults = new Button { Text = "기본값", AutoSize = true };
            ok.Click += (a, b) => Save();
            defaults.Click += (a, b) => Fill(new Settings());
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            buttons.Controls.Add(defaults);
            t.Controls.Add(buttons);
            t.SetColumnSpan(buttons, 2);
            CancelButton = cancel;
            ActiveControl = ok;

            Controls.Add(t);
            Fill(s);
            Startup.Checked = startup;
        }

        static void Header(TableLayoutPanel t, string text)
        {
            var l = new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, t.Controls.Count == 0 ? 0 : 12, 0, 4) };
            t.Controls.Add(l);
            t.SetColumnSpan(l, 2);
        }

        static void Row(TableLayoutPanel t, string label, Control c)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 4, 16, 4) });
            c.Width = 190;
            c.Anchor = AnchorStyles.Left;
            t.Controls.Add(c);
        }

        static void Full(TableLayoutPanel t, Control c)
        {
            c.Margin = new Padding(8, 3, 0, 3);
            t.Controls.Add(c);
            t.SetColumnSpan(c, 2);
        }

        void Fill(Settings s)
        {
            up.Value = s.KeyUp; down.Value = s.KeyDown;
            upFine.Value = s.KeyUpFine; downFine.Value = s.KeyDownFine;
            allUp.Value = s.KeyAllUp; allDown.Value = s.KeyAllDown;
            step.Value = s.Step; fineStep.Value = s.FineStep; osdMs.Value = s.OsdMilliseconds;
            mediaKeys.Checked = s.MediaKeys; laptopKeys.Checked = s.LaptopKeysFollowMouse; showOsd.Checked = s.ShowOsd; autoUpdate.Checked = s.AutoUpdate;
        }

        void Save()
        {
            var boxes = new[] { up, down, upFine, downFine, allUp, allDown };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in boxes)
            {
                if (b.Value.Length == 0) continue;
                uint m, vk;
                if (!Settings.ParseHotkey(b.Value, out m, out vk))
                {
                    MessageBox.Show(this, "인식할 수 없는 키입니다: " + b.Value, Text);
                    return;
                }
                if (!seen.Add(b.Value))
                {
                    MessageBox.Show(this, "같은 단축키가 두 번 지정되었습니다: " + b.Value, Text);
                    return;
                }
            }

            var s = original.Clone();
            s.KeyUp = up.Value; s.KeyDown = down.Value;
            s.KeyUpFine = upFine.Value; s.KeyDownFine = downFine.Value;
            s.KeyAllUp = allUp.Value; s.KeyAllDown = allDown.Value;
            s.Step = (int)step.Value; s.FineStep = (int)fineStep.Value; s.OsdMilliseconds = (int)osdMs.Value;
            s.MediaKeys = mediaKeys.Checked; s.LaptopKeysFollowMouse = laptopKeys.Checked; s.ShowOsd = showOsd.Checked; s.AutoUpdate = autoUpdate.Checked;
            Result = s;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}




