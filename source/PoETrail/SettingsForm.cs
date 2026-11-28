using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class SettingsForm : Form
    {
        private static readonly string[] Shapes = { "화살표", "원형 조준점", "십자 조준점", "모서리 조준점" };
        private static readonly string[] Colors =
        {
            "하늘색", "분홍색", "초록색", "노란색", "주황색",
            "빨간색", "파란색", "보라색", "회색", "반전 문양"
        };
        private static readonly string[] ThemeLabels = { "무지개", "사이버펑크", "비전", "블룸" };
        private static readonly bool HighContrast = SystemInformation.HighContrast;
        private static readonly Color WindowColor = HighContrast ? SystemColors.Window : Color.FromArgb(22, 28, 39);
        private static readonly Color PanelColor = HighContrast ? SystemColors.Control : Color.FromArgb(32, 41, 56);
        private static readonly Color TextColor = HighContrast ? SystemColors.WindowText : Color.FromArgb(243, 246, 252);
        private static readonly Color MutedColor = HighContrast ? SystemColors.WindowText : Color.FromArgb(174, 186, 205);
        private static readonly Color BorderColor = HighContrast ? SystemColors.WindowText : Color.FromArgb(57, 70, 91);
        private static readonly Color AccentColor = HighContrast ? SystemColors.Highlight : Color.FromArgb(194, 173, 255);
        private static readonly Color AccentText = HighContrast ? SystemColors.HighlightText : Color.FromArgb(21, 15, 36);

        private readonly CursorChoice[] shapeChoices = new CursorChoice[Shapes.Length];
        private readonly CursorChoice[] colorChoices = new CursorChoice[Colors.Length];
        private readonly CheckBox pointerEnabled = Toggle("커스텀 커서 표시");
        private readonly CheckBox suppressNative = Toggle("게임 기본 커서 숨기기");
        private readonly CheckBox trailEnabled = Toggle("플라즈마 잔상 표시");
        private readonly NumericUpDown cursorSize = Number(16, 128, 8);
        private readonly NumericUpDown trailSize = Number(16, 128, 1);
        private readonly NumericUpDown lifeMillis = Number(100, 1000, 10);
        private readonly NumericUpDown cycle = Number(0.1m, 20, 0.1m, 1);
        private readonly NumericUpDown offset = Number(0, 500, 1);
        private readonly ComboBox trailTheme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CursorPreview preview = new CursorPreview();
        private readonly Label previewValue = new Label { AutoSize = true, ForeColor = TextColor };
        private readonly ToolTip tips = new ToolTip { ShowAlways = true };
        private int shape;
        private int color;
        private bool loading;

        internal Settings Options { get; private set; }
        internal event EventHandler ApplyRequested;

        internal SettingsForm(Settings current)
        {
            Options = current.Copy();
            Text = "PoE 커서·잔상 설정";
            Font = SystemFonts.MessageBoxFont;
            BackColor = WindowColor;
            ForeColor = TextColor;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1000, 620);
            MinimumSize = new Size(850, 585);
            ShowInTaskbar = false;
            MinimizeBox = false;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            var root = Stack(4);
            root.Dock = DockStyle.Fill;
            root.AutoSize = false;
            root.Padding = new Padding(24, 19, 24, 15);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 12));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Add(root, Heading("PoE 커서·잔상 설정", 19, new Padding(0, 0, 0, 3)), 0);

            var columnLayout = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            columnLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
            columnLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
            columnLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            columnLayout.Controls.Add(BuildEditor(), 0, 0);
            columnLayout.Controls.Add(BuildPreview(), 1, 0);
            Add(root, columnLayout, 2);
            Add(root, BuildFooter(), 3);
            Controls.Add(root);

            foreach (var input in new[] { cursorSize, trailSize, lifeMillis, cycle, offset })
                input.ValueChanged += (sender, args) => RefreshPreview();
            foreach (var input in new[] { pointerEnabled, suppressNative, trailEnabled })
                input.CheckedChanged += (sender, args) => RefreshPreview();
            trailTheme.SelectedIndexChanged += (sender, args) => RefreshPreview();
            LoadDraft(Options);
        }

        private Control BuildEditor()
        {
            var area = Stack(2);
            area.AutoSize = false;
            area.Dock = DockStyle.Fill;
            area.Margin = new Padding(0, 0, 17, 0);
            area.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            area.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var navigation = new FlowLayoutPanel
            {
                AutoSize = true, WrapContents = false, Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 10)
            };
            var cursorTab = new CursorChoice("커서 모양", true) { Size = new Size(112, 36) };
            var trailTab = new CursorChoice("플라즈마 잔상", true) { Size = new Size(118, 36) };
            navigation.Controls.AddRange(new Control[] { cursorTab, trailTab });
            Add(area, navigation, 0);

            var editor = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, AutoScroll = true, BackColor = PanelColor };
            Control cursorPage = BuildCursorPage();
            Control trailPage = BuildTrailPage();
            editor.Controls.Add(trailPage);
            editor.Controls.Add(cursorPage);
            Add(area, editor, 1);
            cursorTab.CheckedChanged += (sender, args) =>
            {
                cursorPage.Visible = cursorTab.Checked;
                trailPage.Visible = !cursorTab.Checked;
                editor.AutoScrollPosition = Point.Empty;
            };
            cursorTab.Checked = true;
            return area;
        }

        private Control BuildCursorPage()
        {
            var content = EditorPage(7);
            Add(content, pointerEnabled, 0);
            Add(content, Heading("마우스 모양", 11, new Padding(0, 13, 0, 6)), 1);
            Add(content, Gallery(shapeChoices, Shapes, 4, 65, true), 2);
            Add(content, Heading("색상", 11, new Padding(0, 12, 0, 5)), 3);
            Add(content, Gallery(colorChoices, Colors, 5, 34, false), 4);
            Add(content, SliderField("커서 크기 (px)", cursorSize, 8), 5);
            Add(content, suppressNative, 6);
            tips.SetToolTip(suppressNative, "PoE가 활성화되고 커스텀 커서가 정상 표시될 때 적용합니다.");
            return content;
        }

        private Control BuildTrailPage()
        {
            var content = EditorPage(6);
            trailTheme.BackColor = WindowColor;
            trailTheme.ForeColor = TextColor;
            trailTheme.FlatStyle = FlatStyle.Flat;
            if (!HighContrast)
            {
                trailTheme.DrawMode = DrawMode.OwnerDrawFixed;
                trailTheme.DrawItem += DrawTheme;
            }
            trailTheme.Items.AddRange(ThemeLabels);
            Add(content, trailEnabled, 0);
            Add(content, Field("색상 테마", trailTheme), 1);
            Add(content, SliderField("입자 크기 (px)", trailSize, 1), 2);
            Add(content, SliderField("잔상이 남는 시간 (ms)", lifeMillis, 10), 3);
            Add(content, SliderField("색상 전환 속도", cycle, 0.1m), 4);
            Add(content, SliderField("오른쪽·아래 거리 (px)", offset, 1), 5);
            tips.SetToolTip(cycle, "값이 클수록 잔상 색상이 더 빠르게 바뀝니다.");
            return content;
        }

        private void DrawTheme(object sender, DrawItemEventArgs args)
        {
            if (args.Index < 0) return;
            bool selected = (args.State & DrawItemState.Selected) != 0;
            using (var background = new SolidBrush(selected ? PanelColor : WindowColor))
                args.Graphics.FillRectangle(background, args.Bounds);
            var bounds = Rectangle.Inflate(args.Bounds, -4, 0);
            TextRenderer.DrawText(args.Graphics, ThemeLabels[args.Index], Font, bounds,
                trailTheme.Enabled ? TextColor : MutedColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            args.DrawFocusRectangle();
        }

        private static TableLayoutPanel EditorPage(int rows)
        {
            var content = Stack(rows);
            content.Padding = new Padding(17, 12, 17, 15);
            content.BackColor = PanelColor;
            return content;
        }

        private Control Gallery(CursorChoice[] choices, string[] names, int columns, int height, bool shapeGallery)
        {
            var grid = new TableLayoutPanel
            {
                ColumnCount = columns, RowCount = (choices.Length + columns - 1) / columns,
                AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty
            };
            for (int column = 0; column < columns; column++)
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            for (int row = 0; row < grid.RowCount; row++)
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int index = 0; index < choices.Length; index++)
            {
                int selected = index;
                var choice = new CursorChoice(names[index], shapeGallery)
                {
                    Height = height, Dock = DockStyle.Top, Margin = new Padding(0, 0, 5, 5)
                };
                choice.CheckedChanged += (sender, args) =>
                {
                    if (loading || !choice.Checked) return;
                    if (shapeGallery) shape = selected;
                    else color = selected;
                    UpdateGallery();
                    RefreshPreview();
                };
                tips.SetToolTip(choice, names[index]);
                choices[index] = choice;
                grid.Controls.Add(choice, index % columns, index / columns);
            }
            return grid;
        }

        private Control BuildPreview()
        {
            var card = Stack(4);
            card.AutoSize = false;
            card.Dock = DockStyle.Fill;
            card.BackColor = PanelColor;
            card.Padding = new Padding(15, 12, 15, 12);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Add(card, Heading("실시간 미리보기", 13, new Padding(0, 0, 0, 3)), 0);
            previewValue.Margin = new Padding(0, 0, 0, 12);
            Add(card, previewValue, 1);
            preview.Dock = DockStyle.Fill;
            preview.Margin = Padding.Empty;
            Add(card, preview, 2);
            Add(card, LabelFor("미리보기 위에서 마우스를 움직여 보세요.", MutedColor, new Padding(0, 9, 0, 0)), 3);
            return card;
        }

        private Control BuildFooter()
        {
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1,
                Margin = new Padding(0, 13, 0, 0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var reset = ActionButton("기본값 복원");
            reset.Anchor = AnchorStyles.Left;
            reset.Click += (sender, args) => LoadDraft(new Settings());
            footer.Controls.Add(reset, 0, 0);

            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var cancel = ActionButton("취소");
            var apply = ActionButton("적용");
            var ok = ActionButton("확인", true);
            cancel.DialogResult = DialogResult.Cancel;
            apply.Click += (sender, args) =>
            {
                CommitDraft();
                var handler = ApplyRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            ok.Click += (sender, args) =>
            {
                CommitDraft();
                DialogResult = DialogResult.OK;
            };
            buttons.Controls.AddRange(new Control[] { cancel, apply, ok });
            footer.Controls.Add(buttons, 1, 0);
            AcceptButton = ok;
            CancelButton = cancel;
            return footer;
        }

        private void LoadDraft(Settings settings)
        {
            var draft = settings.Copy();
            draft.Normalize();
            loading = true;
            shape = draft.CursorAsset / Colors.Length;
            color = draft.CursorAsset % Colors.Length;
            shapeChoices[shape].Checked = true;
            colorChoices[color].Checked = true;
            cursorSize.Value = draft.CursorSize;
            pointerEnabled.Checked = draft.PointerEnabled;
            suppressNative.Checked = draft.SuppressNativeCursor;
            trailEnabled.Checked = draft.TrailEnabled;
            trailTheme.SelectedIndex = Array.IndexOf(Settings.Themes, draft.Theme);
            trailSize.Value = draft.TrailSize;
            lifeMillis.Value = draft.LifeMillis;
            cycle.Value = (decimal)draft.Cycle;
            offset.Value = draft.Offset;
            loading = false;
            UpdateGallery();
            RefreshPreview();
        }

        private Settings ReadDraft()
        {
            var draft = Options.Copy();
            draft.CursorAsset = shape * Colors.Length + color;
            draft.CursorSize = (int)cursorSize.Value;
            draft.PointerEnabled = pointerEnabled.Checked;
            draft.SuppressNativeCursor = suppressNative.Checked;
            draft.TrailEnabled = trailEnabled.Checked;
            draft.Theme = Settings.Themes[trailTheme.SelectedIndex];
            draft.TrailSize = (int)trailSize.Value;
            draft.LifeMillis = (int)lifeMillis.Value;
            draft.Cycle = (double)cycle.Value;
            draft.Offset = (int)offset.Value;
            draft.Normalize();
            return draft;
        }

        private void CommitDraft()
        {
            Options = ReadDraft();
            cursorSize.Value = Options.CursorSize;
        }

        private void UpdateGallery()
        {
            for (int i = 0; i < shapeChoices.Length; i++)
                shapeChoices[i].SetAsset(i * Colors.Length + color);
            for (int i = 0; i < colorChoices.Length; i++)
                colorChoices[i].SetAsset(shape * Colors.Length + i);
        }

        private void RefreshPreview()
        {
            if (loading || trailTheme.SelectedIndex < 0) return;
            var draft = ReadDraft();
            suppressNative.Enabled = draft.PointerEnabled;
            trailTheme.Enabled = trailSize.Enabled = lifeMillis.Enabled = cycle.Enabled = offset.Enabled = draft.TrailEnabled;
            previewValue.Text = draft.PointerEnabled
                ? String.Format("{0}  /  {1}  /  {2}px", Shapes[shape], Colors[color], draft.CursorSize)
                : "게임 기본 커서";
            preview.Configure(draft);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tips.Dispose();
                Icon icon = Icon;
                Icon = null;
                if (icon != null) icon.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs args)
        {
            base.OnHandleCreated(args);
            const int immersiveDarkMode = 20;
            const int captionColor = 35;
            const int captionTextColor = 36;
            if (HighContrast) return;
            int dark = 1;
            int background = ColorTranslator.ToWin32(WindowColor);
            int foreground = ColorTranslator.ToWin32(TextColor);
            DwmSetWindowAttribute(Handle, immersiveDarkMode, ref dark, sizeof(int));
            DwmSetWindowAttribute(Handle, captionColor, ref background, sizeof(int));
            DwmSetWindowAttribute(Handle, captionTextColor, ref foreground, sizeof(int));
        }

        private static TableLayoutPanel Stack(int rows)
        {
            var table = new TableLayoutPanel
            {
                ColumnCount = 1, RowCount = rows, Dock = DockStyle.Top, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return table;
        }

        private static void Add(TableLayoutPanel table, Control control, int row)
        {
            table.Controls.Add(control, 0, row);
        }

        private Label Heading(string text, float size, Padding margin)
        {
            var label = LabelFor(text, TextColor, margin);
            var font = new Font(Font.FontFamily, size, FontStyle.Bold);
            label.Font = font;
            label.Disposed += (sender, args) => font.Dispose();
            return label;
        }

        private static Label LabelFor(string text, Color color, Padding margin)
        {
            return new Label { Text = text, ForeColor = color, AutoSize = true, Margin = margin };
        }

        private static CheckBox Toggle(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, Margin = new Padding(0, 6, 0, 5) };
        }

        private static NumericUpDown Number(decimal minimum, decimal maximum, decimal increment, int places = 0)
        {
            return new NumericUpDown
            {
                Minimum = minimum, Maximum = maximum, Increment = increment, DecimalPlaces = places,
                TextAlign = HorizontalAlignment.Right, BackColor = WindowColor, ForeColor = TextColor
            };
        }

        private static Control Field(string text, Control input)
        {
            var row = new TableLayoutPanel
            {
                AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, RowCount = 1,
                Margin = new Padding(0, 6, 0, 3)
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            var label = LabelFor(text, TextColor, Padding.Empty);
            label.Anchor = AnchorStyles.Left;
            input.AccessibleName = text;
            input.Dock = DockStyle.Top;
            input.Margin = Padding.Empty;
            row.Controls.Add(label, 0, 0);
            row.Controls.Add(input, 1, 0);
            return row;
        }

        private static Control SliderField(string text, NumericUpDown number, decimal increment)
        {
            var controls = new TableLayoutPanel
            {
                AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty
            };
            controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 66));
            var slider = new TrackBar
            {
                Maximum = (int)((number.Maximum - number.Minimum) / increment), TickStyle = TickStyle.None,
                Height = 25, AutoSize = false, Dock = DockStyle.Fill, AccessibleName = text,
                BackColor = PanelColor, Margin = new Padding(0, 0, 5, 0)
            };
            number.AccessibleName = text + " 직접 입력";
            number.Dock = DockStyle.Top;
            number.Margin = Padding.Empty;
            controls.Controls.Add(slider, 0, 0);
            controls.Controls.Add(number, 1, 0);
            var row = Field(text, controls);
            bool syncing = false;
            slider.ValueChanged += (sender, args) =>
            {
                if (!syncing) number.Value = number.Minimum + slider.Value * increment;
            };
            EventHandler showValue = (sender, args) =>
            {
                syncing = true;
                slider.Value = (int)Math.Round((number.Value - number.Minimum) / increment);
                syncing = false;
            };
            number.ValueChanged += showValue;
            showValue(number, EventArgs.Empty);
            number.EnabledChanged += (sender, args) => slider.Enabled = number.Enabled;
            return row;
        }

        private static Button ActionButton(string text, bool primary = false)
        {
            var button = new Button
            {
                Text = text, Width = text.Length > 4 ? 105 : 80, Height = 34, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? AccentColor : PanelColor, ForeColor = primary ? AccentText : TextColor,
                Cursor = Cursors.Hand, Margin = new Padding(0, 0, 6, 0)
            };
            button.FlatAppearance.BorderColor = primary ? AccentColor : BorderColor;
            return button;
        }

        private sealed class CursorChoice : RadioButton
        {
            private readonly bool showLabel;
            private int currentAsset = -1;
            private Bitmap picture;
            private bool hover;

            internal CursorChoice(string text, bool showLabel)
            {
                Text = text;
                AccessibleName = text;
                this.showLabel = showLabel;
                Appearance = Appearance.Button;
                Margin = new Padding(0, 0, 5, 0);
                Cursor = Cursors.Hand;
                DoubleBuffered = true;
                CheckedChanged += (sender, args) => Invalidate();
                MouseEnter += (sender, args) => { hover = true; Invalidate(); };
                MouseLeave += (sender, args) => { hover = false; Invalidate(); };
            }

            internal void SetAsset(int asset)
            {
                if (currentAsset == asset) return;
                Point hotspot;
                Bitmap next = LegacyPointer.Load(asset, 32, out hotspot);
                if (picture != null) picture.Dispose();
                picture = next;
                currentAsset = asset;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs args)
            {
                var bounds = ClientRectangle;
                if (bounds.Width < 4 || bounds.Height < 4) return;
                Color foreground = Checked && HighContrast ? AccentText : TextColor;
                Color background = Checked
                    ? (HighContrast ? AccentColor : Color.FromArgb(49, 42, 73))
                    : (hover ? PanelColor : WindowColor);
                args.Graphics.Clear(background);
                using (var pen = new Pen(Checked ? AccentColor : BorderColor, Checked ? 2f : 1f))
                    args.Graphics.DrawRectangle(pen, 1, 1, bounds.Width - 3, bounds.Height - 3);

                if (picture != null)
                {
                    int height = showLabel ? Math.Max(16, bounds.Height - Font.Height - 11) : bounds.Height - 7;
                    int size = Math.Min(height, Math.Min(bounds.Width - 8, picture.Width));
                    args.Graphics.DrawImage(picture, (bounds.Width - size) / 2, showLabel ? 5 : (bounds.Height - size) / 2, size, size);
                }
                if (showLabel)
                {
                    var label = bounds;
                    if (picture != null) label = new Rectangle(4, bounds.Height - Font.Height - 6, bounds.Width - 8, Font.Height + 2);
                    TextRenderer.DrawText(args.Graphics, Text, Font, label, foreground,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(args.Graphics, Rectangle.Inflate(bounds, -4, -4), foreground, background);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && picture != null) picture.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
