using System;
using System.Drawing;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class SettingsForm : SettingsWindow
    {
        private static readonly string[] Shapes = { "화살표", "원형 조준점", "십자 조준점", "모서리 조준점" };
        private static readonly string[] Colors =
        {
            "하늘색", "분홍색", "초록색", "노란색", "주황색",
            "빨간색", "파란색", "보라색", "회색", "반전 문양"
        };
        private static readonly string[] ThemeLabels = { "무지개", "사이버펑크", "비전", "블룸" };
        private readonly CursorChoice[] shapeChoices = new CursorChoice[Shapes.Length];
        private readonly CursorChoice[] colorChoices = new CursorChoice[Colors.Length];
        private readonly CheckBox useInGame = Toggle("게임에서 사용");
        private readonly CheckBox useInWindows = Toggle("Windows에서 사용");
        private readonly CheckBox pointerEnabled = Toggle("커서 모양");
        private readonly CheckBox trailEnabled = Toggle("잔상");
        private readonly CheckBox windowsPointer = Toggle("커서 모양");
        private readonly CheckBox windowsTrail = Toggle("잔상");
        private readonly CheckBox startWithWindows = Toggle("Windows 로그인 시 자동 실행");
        private readonly CheckBox suppressNative = Toggle("기본 포인터 숨기기");
        private readonly NumericUpDown cursorSize = Number(16, 128, 8);
        private readonly NumericUpDown trailSize = Number(16, 128, 1);
        private readonly NumericUpDown lifeMillis = Number(100, 1000, 10);
        private readonly NumericUpDown cycle = Number(0.1m, 20, 0.1m, 1);
        private readonly NumericUpDown offset = Number(0, 500, 1);
        private readonly ComboBox trailTheme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox previewScope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CursorPreview preview = new CursorPreview();
        private readonly Label previewValue = new Label { AutoSize = true, ForeColor = TextColor };
        private readonly ToolTip tips = new ToolTip { ShowAlways = true };
        private int shape;
        private int color;
        private bool loading;
        private bool startupRegistered;

        internal Settings Options { get; private set; }
        internal event EventHandler ApplyRequested;

        internal SettingsForm(Settings current)
            : base("PoE 커서·잔상 설정", new Size(1000, 620), new Size(850, 585))
        {
            Options = current.Copy();
            var columnLayout = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            columnLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
            columnLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
            columnLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            columnLayout.Controls.Add(BuildEditor(), 0, 0);
            columnLayout.Controls.Add(BuildPreview(), 1, 0);
            SetContent(columnLayout, BuildFooter());

            foreach (var input in new[] { cursorSize, trailSize, lifeMillis, cycle, offset })
                input.ValueChanged += (sender, args) => RefreshPreview();
            foreach (var input in new[] { useInGame, pointerEnabled, trailEnabled, suppressNative })
                input.CheckedChanged += (sender, args) => RefreshPreview();
            foreach (var input in new[] { useInWindows, windowsPointer, windowsTrail })
                input.CheckedChanged += (sender, args) =>
                {
                    if (!loading) previewScope.SelectedIndex = 1;
                    RefreshPreview();
                };
            trailTheme.SelectedIndexChanged += (sender, args) => RefreshPreview();
            previewScope.SelectedIndexChanged += (sender, args) => RefreshPreview();
            LoadDraft(Options);
            startWithWindows.Enabled = StartupRegistration.TryGetEnabled(out startupRegistered);
            startWithWindows.Checked = startupRegistered;
        }

        private Control BuildEditor()
        {
            var area = Stack(3);
            area.AutoSize = false;
            area.Dock = DockStyle.Fill;
            area.Margin = new Padding(0, 0, 17, 0);
            area.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            area.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            area.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var scopes = new TableLayoutPanel
            {
                AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 10),
                ColumnCount = 3, RowCount = 3
            };
            foreach (var width in new[] { 48f, 30f, 22f })
                scopes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
            scopes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            scopes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            scopes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            scopes.Controls.Add(useInGame, 0, 0);
            scopes.Controls.Add(pointerEnabled, 1, 0);
            scopes.Controls.Add(trailEnabled, 2, 0);
            scopes.Controls.Add(useInWindows, 0, 1);
            scopes.Controls.Add(windowsPointer, 1, 1);
            scopes.Controls.Add(windowsTrail, 2, 1);
            scopes.Controls.Add(startWithWindows, 0, 2);
            scopes.SetColumnSpan(startWithWindows, 3);
            pointerEnabled.AccessibleName = "게임 커서 모양";
            trailEnabled.AccessibleName = "게임 잔상";
            windowsPointer.AccessibleName = "Windows 커서 모양";
            windowsTrail.AccessibleName = "Windows 잔상";
            tips.SetToolTip(useInGame, "활성화된 PoE 1 창에 이 행에서 선택한 효과를 적용합니다.");
            tips.SetToolTip(useInWindows, "바탕화면과 일반 앱에 이 행에서 선택한 효과를 적용합니다.");
            tips.SetToolTip(startWithWindows, "이 Windows 계정에 로그인하면 PoE 도우미를 트레이에서 실행합니다.");
            Add(area, scopes, 0);
            var navigation = new FlowLayoutPanel
            {
                AutoSize = true, WrapContents = false, Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 10)
            };
            var cursorTab = new CursorChoice("커서 모양", true) { Size = new Size(112, 36) };
            var trailTab = new CursorChoice("플라즈마 잔상", true) { Size = new Size(118, 36) };
            navigation.Controls.AddRange(new Control[] { cursorTab, trailTab });
            Add(area, navigation, 1);

            var editor = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, AutoScroll = true, BackColor = PanelColor };
            Control cursorPage = BuildCursorPage();
            Control trailPage = BuildTrailPage();
            editor.Controls.Add(trailPage);
            editor.Controls.Add(cursorPage);
            Add(area, editor, 2);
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
            var content = EditorPage(6);
            Add(content, Heading("마우스 모양", 11, new Padding(0, 0, 0, 6)), 0);
            Add(content, Gallery(shapeChoices, Shapes, 4, 65, true), 1);
            Add(content, Heading("색상", 11, new Padding(0, 12, 0, 5)), 2);
            Add(content, Gallery(colorChoices, Colors, 5, 34, false), 3);
            Add(content, SliderField("커서 크기 (px)", cursorSize, 8), 4);
            Add(content, suppressNative, 5);
            tips.SetToolTip(suppressNative, "커서 모양을 켠 범위에서 대체 커서가 정상 표시될 때 적용합니다.");
            return content;
        }

        private Control BuildTrailPage()
        {
            var content = EditorPage(5);
            trailTheme.BackColor = WindowColor;
            trailTheme.ForeColor = TextColor;
            trailTheme.FlatStyle = FlatStyle.Flat;
            if (!HighContrast)
            {
                trailTheme.DrawMode = DrawMode.OwnerDrawFixed;
                trailTheme.DrawItem += DrawTheme;
            }
            trailTheme.Items.AddRange(ThemeLabels);
            Add(content, Field("색상 테마", trailTheme), 0);
            Add(content, SliderField("입자 크기 (px)", trailSize, 1), 1);
            Add(content, SliderField("잔상이 남는 시간 (ms)", lifeMillis, 10), 2);
            Add(content, SliderField("색상 전환 속도", cycle, 0.1m), 3);
            Add(content, SliderField("오른쪽·아래 거리 (px)", offset, 1), 4);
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
            var card = Stack(5);
            card.AutoSize = false;
            card.Dock = DockStyle.Fill;
            card.BackColor = PanelColor;
            card.Padding = new Padding(15, 12, 15, 12);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Add(card, Heading("실시간 미리보기", 13, new Padding(0, 0, 0, 3)), 0);
            previewScope.Items.AddRange(new[] { "게임", "Windows" });
            previewScope.SelectedIndex = 0;
            previewScope.AccessibleName = "미리보기 범위";
            previewScope.BackColor = WindowColor;
            previewScope.ForeColor = TextColor;
            previewScope.FlatStyle = FlatStyle.Flat;
            Add(card, Field("미리보기 범위", previewScope), 1);
            previewValue.Margin = new Padding(0, 0, 0, 12);
            Add(card, previewValue, 2);
            preview.Dock = DockStyle.Fill;
            preview.Margin = Padding.Empty;
            Add(card, preview, 3);
            Add(card, LabelFor("미리보기 위에서 마우스를 움직여 보세요.", MutedColor, new Padding(0, 9, 0, 0)), 4);
            return card;
        }

        private Control BuildFooter()
        {
            var reset = ActionButton("기본값 복원");
            reset.Click += (sender, args) =>
            {
                LoadDraft(new Settings());
                if (startWithWindows.Enabled) startWithWindows.Checked = false;
            };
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
            AcceptButton = ok;
            CancelButton = cancel;
            return Footer(reset, cancel, apply, ok);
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
            useInGame.Checked = draft.UseInGame;
            useInWindows.Checked = draft.UseInWindows;
            pointerEnabled.Checked = draft.PointerEnabled;
            suppressNative.Checked = draft.SuppressNativeCursor;
            trailEnabled.Checked = draft.TrailEnabled;
            windowsPointer.Checked = draft.WindowsPointerEnabled ?? draft.PointerEnabled;
            windowsTrail.Checked = draft.WindowsTrailEnabled ?? draft.TrailEnabled;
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
            draft.UseInGame = useInGame.Checked;
            draft.UseInWindows = useInWindows.Checked;
            draft.PointerEnabled = pointerEnabled.Checked;
            draft.SuppressNativeCursor = suppressNative.Checked;
            draft.TrailEnabled = trailEnabled.Checked;
            draft.WindowsPointerEnabled = windowsPointer.Checked;
            draft.WindowsTrailEnabled = windowsTrail.Checked;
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

        internal void ApplyStartupRegistration()
        {
            if (!startWithWindows.Enabled || startWithWindows.Checked == startupRegistered) return;
            StartupRegistration.Apply(startWithWindows.Checked);
            startupRegistered = startWithWindows.Checked;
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
            pointerEnabled.Enabled = trailEnabled.Enabled = draft.UseInGame;
            windowsPointer.Enabled = windowsTrail.Enabled = draft.UseInWindows;
            suppressNative.Enabled = draft.AnyPointer;
            trailTheme.Enabled = trailSize.Enabled = lifeMillis.Enabled = cycle.Enabled = offset.Enabled = draft.AnyTrail;
            CursorScope scope = previewScope.SelectedIndex == 1 ? CursorScope.Windows : CursorScope.Game;
            bool showPointer = draft.ShowsPointer(scope);
            draft.TrailEnabled = draft.ShowsTrail(scope);
            draft.PointerEnabled = showPointer;
            previewValue.Text = draft.PointerEnabled
                ? String.Format("{0}  /  {1}  /  {2}px", Shapes[shape], Colors[color], draft.CursorSize)
                : "기본 포인터";
            preview.Configure(draft);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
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
                Color background = Checked ? SelectionColor : (hover ? PanelColor : WindowColor);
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
