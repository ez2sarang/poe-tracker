using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class FlaskShortcutForm : SettingsWindow
    {
        private static readonly Keys[] MouseKeys = { Keys.MButton, Keys.XButton1, Keys.XButton2 };
        private readonly FlaskOptions original;
        private readonly CheckBox active = Toggle("단축키 사용");
        private readonly CheckBox ctrl = Toggle("Ctrl");
        private readonly CheckBox shift = Toggle("Shift");
        private readonly CheckBox alt = Toggle("Alt");
        private readonly ComboBox trigger = new ComboBox
        {
            AccessibleName = "실행 키", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, FlatStyle = FlatStyle.Flat,
            BackColor = WindowColor, ForeColor = TextColor, Margin = new Padding(0, 2, 0, 11)
        };

        internal FlaskOptions Options
        {
            get
            {
                var result = original.Copy();
                result.Shortcut = active.Checked;
                result.ShortcutKey = (int)((KeyChoice)trigger.SelectedItem).Key;
                result.ShortcutModifiers = (int)((ctrl.Checked ? Keys.Control : Keys.None)
                    | (shift.Checked ? Keys.Shift : Keys.None) | (alt.Checked ? Keys.Alt : Keys.None));
                return result;
            }
        }

        internal FlaskShortcutForm(FlaskOptions options)
            : base("단축키 설정", new Size(450, 380), new Size(436, 412))
        {
            original = options;
            active.Checked = options.Shortcut;
            ctrl.Checked = (options.ShortcutModifiers & (int)Keys.Control) != 0;
            shift.Checked = (options.ShortcutModifiers & (int)Keys.Shift) != 0;
            alt.Checked = (options.ShortcutModifiers & (int)Keys.Alt) != 0;
            foreach (Keys key in Choices())
            {
                int index = trigger.Items.Add(new KeyChoice(key));
                if ((int)key == options.ShortcutKey) trigger.SelectedIndex = index;
            }

            var fields = Stack(7);
            fields.AutoSize = false;
            fields.Dock = DockStyle.Fill;
            fields.BackColor = PanelColor;
            fields.Padding = new Padding(16, 12, 16, 10);
            Add(fields, active, 0);
            var modifiers = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
            modifiers.Controls.AddRange(new Control[] { ctrl, shift, alt });
            Add(fields, modifiers, 1);
            Add(fields, Heading("실행 키", 10, new Padding(0, 5, 0, 2)), 2);
            Add(fields, trigger, 3);
            var chord = LabelFor(Describe(Options), TextColor, new Padding(0, 0, 0, 8));
            trigger.SelectedIndexChanged += (sender, args) => chord.Text = Describe(Options);
            foreach (var modifier in new[] { ctrl, shift, alt })
                modifier.CheckedChanged += (sender, args) => chord.Text = Describe(Options);
            Add(fields, chord, 4);
            Add(fields, LabelFor("자동 물약 실행 중 활성화된 게임 창에서 동작합니다.", MutedColor, new Padding(0, 0, 0, 5)), 5);
            Add(fields, LabelFor("우클릭 → T 입력 → 2초 후 좌클릭", MutedColor, Padding.Empty), 6);

            var cancel = ActionButton("취소");
            cancel.DialogResult = DialogResult.Cancel;
            var save = ActionButton("확인", true);
            save.DialogResult = DialogResult.OK;
            AcceptButton = save;
            CancelButton = cancel;
            SetContent(fields, Footer(null, cancel, save));
        }

        internal static string Describe(FlaskOptions options)
        {
            var parts = new List<string>();
            if ((options.ShortcutModifiers & (int)Keys.Control) != 0) parts.Add("Ctrl");
            if ((options.ShortcutModifiers & (int)Keys.Shift) != 0) parts.Add("Shift");
            if ((options.ShortcutModifiers & (int)Keys.Alt) != 0) parts.Add("Alt");
            parts.Add(KeyName((Keys)options.ShortcutKey));
            return string.Join(" + ", parts.ToArray());
        }

        private static IEnumerable<Keys> Choices()
        {
            foreach (Keys key in MouseKeys) yield return key;
            yield return Keys.Space;
            for (Keys key = Keys.A; key <= Keys.Z; key++) yield return key;
            for (Keys key = Keys.D0; key <= Keys.D9; key++) yield return key;
            for (Keys key = Keys.F1; key <= Keys.F12; key++) yield return key;
        }

        private static string KeyName(Keys key)
        {
            switch (key)
            {
                case Keys.MButton: return "휠 클릭";
                case Keys.XButton1: return "마우스 측면 버튼 1";
                case Keys.XButton2: return "마우스 측면 버튼 2";
                case Keys.Space: return "스페이스바";
                default: return key >= Keys.D0 && key <= Keys.D9 ? ((int)(key - Keys.D0)).ToString() : key.ToString();
            }
        }

        private sealed class KeyChoice
        {
            internal readonly Keys Key;
            internal KeyChoice(Keys key) { Key = key; }
            public override string ToString() { return KeyName(Key); }
        }
    }
}
