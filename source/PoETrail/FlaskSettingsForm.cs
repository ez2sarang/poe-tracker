using System.Drawing;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class FlaskSettingsForm : SettingsWindow
    {
        private readonly CheckBox autoStart = Toggle("트레이를 열 때 자동 물약 시작");
        private readonly CheckBox shortcut = Toggle("단축키 사용");
        private readonly CheckBox[] slots = new CheckBox[5];
        private readonly FlaskOptions original;

        internal FlaskOptions Options
        {
            get
            {
                var result = original.Copy();
                result.AutoStart = autoStart.Checked;
                result.Shortcut = shortcut.Checked;
                result.SkipSlotsMask = 0;
                for (int index = 0; index < slots.Length; index++)
                    if (slots[index].Checked) result.SkipSlotsMask |= 1 << index;
                return result;
            }
        }

        internal FlaskSettingsForm(FlaskOptions options)
            : base("자동 물약 설정", new Size(790, 355), new Size(730, 355))
        {
            original = options;
            autoStart.Checked = options.AutoStart;
            shortcut.Checked = options.Shortcut;
            var body = new TableLayoutPanel
            {
                ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.Controls.Add(BuildControls(options.SkipSlotsMask), 0, 0);
            body.Controls.Add(BuildHelp(), 1, 0);

            var cancel = ActionButton("취소");
            cancel.DialogResult = DialogResult.Cancel;
            var ok = ActionButton("확인", true);
            ok.DialogResult = DialogResult.OK;
            AcceptButton = ok;
            CancelButton = cancel;
            SetContent(body, Footer(null, cancel, ok));
        }

        private Panel BuildControls(int excluded)
        {
            var fields = Stack(5);
            fields.Padding = new Padding(16, 13, 16, 11);
            Add(fields, Heading("시작과 단축키", 13, new Padding(0, 0, 0, 6)), 0);
            Add(fields, autoStart, 1);
            Add(fields, shortcut, 2);

            Add(fields, Heading("이동속도 물약 제외 슬롯", 11, new Padding(0, 14, 0, 7)), 3);
            var slotBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top, ColumnCount = slots.Length, RowCount = 1, AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            for (int index = 0; index < slots.Length; index++)
            {
                slotBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / slots.Length));
                var slot = new CheckBox
                {
                    Text = (index + 1) + "번", AccessibleName = (index + 1) + "번 슬롯 자동 사용 제외",
                    Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, Dock = DockStyle.Top,
                    Height = 35, Margin = new Padding(0, 0, 5, 0), TextAlign = ContentAlignment.MiddleCenter,
                    Cursor = Cursors.Hand, Checked = (excluded & (1 << index)) != 0, UseVisualStyleBackColor = false,
                    BackColor = WindowColor
                };
                slot.FlatAppearance.CheckedBackColor = SelectionColor;
                slot.FlatAppearance.MouseOverBackColor = PanelColor;
                slot.CheckedChanged += (sender, args) => StyleSlot(slot);
                StyleSlot(slot);
                slotBar.Controls.Add(slot, index, 0);
                slots[index] = slot;
            }
            Add(fields, slotBar, 4);

            var card = new Panel
            {
                Dock = DockStyle.Fill, BackColor = PanelColor, Margin = new Padding(0, 0, 17, 0), AutoScroll = true
            };
            card.Controls.Add(fields);
            return card;
        }

        private Control BuildHelp()
        {
            var card = Stack(5);
            card.AutoSize = false;
            card.Dock = DockStyle.Fill;
            card.BackColor = PanelColor;
            card.Padding = new Padding(16, 13, 16, 11);
            Add(card, Heading("사용 기준", 13, new Padding(0, 0, 0, 14)), 0);
            Add(card, Heading("마나 물약", 10, new Padding(0, 0, 0, 5)), 1);
            Add(card, LabelFor("남은 마나가 점유를 뺀 최대 마나의\n25% 이하일 때 사용합니다.\n교체한 물약 위에 커서를 잠깐 올려 특성을 읽습니다.",
                MutedColor, new Padding(0, 0, 0, 13)), 2);
            Add(card, Heading(FlaskShortcutForm.Describe(original), 10, new Padding(0, 0, 0, 5)), 3);
            Add(card, LabelFor(string.Format("우클릭 → {0:0.###}초 후 T\nT를 {1:0.###}초 누르고, 뗀 뒤 {2:0.###}초 후 좌클릭",
                original.ShortcutBeforeKeyMs / 1000m, original.ShortcutKeyHoldMs / 1000m, original.ShortcutAfterKeyMs / 1000m),
                MutedColor, Padding.Empty), 4);
            return card;
        }

        private static void StyleSlot(CheckBox slot)
        {
            slot.FlatAppearance.BorderColor = slot.Checked ? AccentColor : BorderColor;
            slot.ForeColor = slot.Checked && HighContrast ? AccentText : TextColor;
        }
    }
}
