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
        private readonly NumericUpDown beforeKey = Seconds("우클릭을 뗀 뒤 T까지", "ShortcutBeforeKeyMs", 0, FlaskOptions.MaxBeforeKeyMs);
        private readonly NumericUpDown keyHold = Seconds("T 누르는 시간", "ShortcutKeyHoldMs", FlaskOptions.MinKeyHoldMs, FlaskOptions.MaxKeyHoldMs);
        private readonly NumericUpDown afterKey = Seconds("T를 뗀 뒤 좌클릭까지", "ShortcutAfterKeyMs", 0, FlaskOptions.MaxAfterKeyMs);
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
                result.ShortcutBeforeKeyMs = (int)(beforeKey.Value * 1000);
                result.ShortcutKeyHoldMs = (int)(keyHold.Value * 1000);
                result.ShortcutAfterKeyMs = (int)(afterKey.Value * 1000);
                return result;
            }
        }

        internal FlaskShortcutForm(FlaskOptions options)
            : base("단축키 매크로 설정", new Size(500, 543), new Size(444, 466))
        {
            original = options;
            active.Checked = options.Shortcut;
            ctrl.Checked = (options.ShortcutModifiers & (int)Keys.Control) != 0;
            shift.Checked = (options.ShortcutModifiers & (int)Keys.Shift) != 0;
            alt.Checked = (options.ShortcutModifiers & (int)Keys.Alt) != 0;
            SetTiming(options);
            foreach (Keys key in Choices())
            {
                int index = trigger.Items.Add(new KeyChoice(key));
                if ((int)key == options.ShortcutKey) trigger.SelectedIndex = index;
            }

            var fields = Stack(8);
            fields.Padding = new Padding(16, 12, 16, 12);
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
            Add(fields, Heading("실행 순서", 12, new Padding(0, 7, 0, 6)), 5);
            Add(fields, TimingTable(), 6);
            Add(fields, LabelFor("자동 물약 실행 중 활성화된 게임 창에서 동작합니다.", MutedColor, new Padding(0, 10, 0, 0)), 7);

            var body = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, AutoScroll = true, Margin = Padding.Empty };
            body.Controls.Add(fields);

            var reset = ActionButton("타이밍 기본값");
            reset.Name = "ResetShortcutTiming";
            reset.Click += (sender, args) => SetTiming(new FlaskOptions());
            var cancel = ActionButton("취소");
            cancel.DialogResult = DialogResult.Cancel;
            var save = ActionButton("저장", true);
            save.DialogResult = DialogResult.OK;
            AcceptButton = save;
            CancelButton = cancel;
            SetContent(body, Footer(reset, cancel, save));
        }

        private void SetTiming(FlaskOptions values)
        {
            beforeKey.Value = values.ShortcutBeforeKeyMs / 1000m;
            keyHold.Value = values.ShortcutKeyHoldMs / 1000m;
            afterKey.Value = values.ShortcutAfterKeyMs / 1000m;
        }

        private Control TimingTable()
        {
            var rows = new TableLayoutPanel
            {
                ColumnCount = 3, RowCount = 4, Dock = DockStyle.Top, AutoSize = true,
                Margin = Padding.Empty, Padding = new Padding(12, 6, 12, 4), BackColor = WindowColor
            };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rows.Controls.Add(LabelFor("우클릭", TextColor, new Padding(0, 6, 4, 6)), 0, 0);
            rows.Controls.Add(LabelFor("즉시", MutedColor, new Padding(0, 6, 4, 6)), 1, 0);
            var inputs = new[] { beforeKey, keyHold, afterKey };
            for (int index = 0; index < inputs.Length; index++)
            {
                var input = inputs[index];
                int row = index + 1;
                rows.Controls.Add(LabelFor(input.AccessibleName, TextColor, new Padding(0, 6, 6, 6)), 0, row);
                rows.Controls.Add(input, 1, row);
                rows.Controls.Add(LabelFor("초", MutedColor, new Padding(4, 6, 0, 6)), 2, row);
            }
            return rows;
        }

        private static NumericUpDown Seconds(string label, string name, int minimumMs, int maximumMs)
        {
            return new NumericUpDown
            {
                Name = name, AccessibleName = label, AccessibleDescription = "초 단위",
                Minimum = minimumMs / 1000m, Maximum = maximumMs / 1000m,
                Increment = .01m, DecimalPlaces = 3, TextAlign = HorizontalAlignment.Right, Dock = DockStyle.Top,
                BackColor = PanelColor, ForeColor = TextColor, Margin = new Padding(0, 2, 0, 2)
            };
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
