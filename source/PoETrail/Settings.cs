using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace YoloMouse.PoETrail
{
    [Serializable]
    public sealed class Settings
    {
        internal static readonly string[] Themes = { "Rainbow", "Cyberpunk", "Arcane", "Bloom" };
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Settings));

        public int CursorAsset = 7;
        public int CursorSize = 64;
        public bool PointerEnabled = true;
        public bool SuppressNativeCursor = true;
        public bool TrailEnabled = true;
        public string Theme = "Rainbow";
        public int TrailSize = 32;
        public int LifeMillis = 350;
        public double Cycle = 3.0;
        public int Offset = 51;

        private static string SettingsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PoEPlasmaTrail", "settings.xml");
            }
        }

        internal static Settings Load()
        {
            try
            {
                string path = SettingsPath;
                if (!File.Exists(path)) return new Settings();
                var readerOptions = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 65536
                };
                using (var reader = XmlReader.Create(path, readerOptions))
                {
                    var options = Serializer.Deserialize(reader) as Settings ?? new Settings();
                    options.Normalize();
                    return options;
                }
            }
            catch (IOException) { return new Settings(); }
            catch (UnauthorizedAccessException) { return new Settings(); }
            catch (InvalidOperationException) { return new Settings(); }
            catch (XmlException) { return new Settings(); }
        }

        internal void Save()
        {
            Settings options = Copy();
            options.Normalize();
            string path = SettingsPath;
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporaryPath = Path.Combine(directory, "settings-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var writerOptions = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true };
                using (var destination = new FileStream(temporaryPath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    using (var writer = XmlWriter.Create(destination, writerOptions))
                    {
                        Serializer.Serialize(writer, options);
                    }
                    destination.Flush(true);
                }

                if (File.Exists(path)) File.Replace(temporaryPath, path, null);
                else File.Move(temporaryPath, path);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }

        internal Settings Copy()
        {
            return (Settings)MemberwiseClone();
        }

        internal void Normalize()
        {
            CursorAsset = Clamp(CursorAsset, 0, 39);
            CursorSize = (Clamp(CursorSize, 16, 128) + 4) / 8 * 8;
            Theme = Array.Find(Themes, name => String.Equals(name, Theme, StringComparison.OrdinalIgnoreCase))
                ?? Themes[0];
            TrailSize = Clamp(TrailSize, 16, 128);
            LifeMillis = Clamp(LifeMillis, 100, 1000);
            Cycle = Double.IsNaN(Cycle) ? 3.0 : Math.Max(0.1, Math.Min(20.0, Cycle));
            Offset = Clamp(Offset, 0, 500);
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }
    }

    internal sealed class SettingsForm : Form
    {
        private static readonly string[] Shapes = { "화살표", "원형 조준점", "십자 조준점", "모서리 조준점" };
        private static readonly string[] Colors =
        {
            "하늘색", "분홍색", "초록색", "노란색", "주황색",
            "빨간색", "파란색", "보라색", "회색", "반전 문양"
        };
        private static readonly string[] ThemeLabels = { "무지개", "사이버펑크", "비전", "블룸" };

        private readonly CheckBox pointerEnabled;
        private readonly CheckBox suppressNative;
        private readonly CheckBox trailEnabled;
        private readonly ComboBox cursorShape;
        private readonly ComboBox cursorColor;
        private readonly ComboBox trailTheme;
        private readonly NumericUpDown cursorSize;
        private readonly NumericUpDown trailSize;
        private readonly NumericUpDown lifeMillis;
        private readonly NumericUpDown cycle;
        private readonly NumericUpDown offset;

        internal Settings Options { get; private set; }
        internal event EventHandler ApplyRequested;

        internal SettingsForm(Settings current)
        {
            Options = current.Copy();
            Options.Normalize();

            Text = "PoE 커서와 잔상 설정";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(505, 545);
            MinimumSize = new Size(440, 350);
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            pointerEnabled = MakeToggle("커스텀 커서 표시", Options.PointerEnabled);
            suppressNative = MakeToggle("게임 기본 커서 숨기기", Options.SuppressNativeCursor);
            trailEnabled = MakeToggle("플라즈마 잔상 표시", Options.TrailEnabled);
            cursorShape = MakeChoice(Shapes, Options.CursorAsset / 10);
            cursorColor = MakeChoice(Colors, Options.CursorAsset % 10);
            trailTheme = MakeChoice(ThemeLabels, Array.IndexOf(Settings.Themes, Options.Theme));
            cursorSize = MakeNumber(16, 128, 8, Options.CursorSize);
            trailSize = MakeNumber(16, 128, 1, Options.TrailSize);
            lifeMillis = MakeNumber(100, 1000, 10, Options.LifeMillis);
            cycle = MakeNumber(0.1m, 20, 0.1m, (decimal)Options.Cycle, 1);
            offset = MakeNumber(0, 500, 1, Options.Offset);

            var cursorFields = MakeFields();
            AddToggle(cursorFields, pointerEnabled);
            AddToggle(cursorFields, suppressNative);
            AddField(cursorFields, "모양", cursorShape);
            AddField(cursorFields, "색상", cursorColor);
            AddField(cursorFields, "크기 (픽셀)", cursorSize);

            var trailFields = MakeFields();
            AddToggle(trailFields, trailEnabled);
            AddField(trailFields, "색상 테마", trailTheme);
            AddField(trailFields, "크기 (픽셀)", trailSize);
            AddField(trailFields, "잔상이 남는 시간 (밀리초)", lifeMillis);
            AddField(trailFields, "색이 바뀌는 주기 (초)", cycle);
            AddField(trailFields, "오른쪽·아래 거리 (픽셀)", offset);

            var settings = new TableLayoutPanel
            {
                ColumnCount = 1, RowCount = 2, Dock = DockStyle.Top, AutoSize = true
            };
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            settings.Controls.Add(MakeGroup("커서", cursorFields), 0, 0);
            settings.Controls.Add(MakeGroup("잔상", trailFields), 0, 1);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroll.Controls.Add(settings);

            var ok = new Button { Text = "확인", AutoSize = true };
            var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
            var apply = new Button { Text = "적용", AutoSize = true };
            ok.Click += (sender, args) =>
            {
                ReadOptions();
                DialogResult = DialogResult.OK;
            };
            apply.Click += (sender, args) =>
            {
                ReadOptions();
                var handler = ApplyRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill,
                AutoSize = true, WrapContents = false, Padding = new Padding(0, 8, 0, 0)
            };
            buttons.Controls.Add(apply);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            var root = new TableLayoutPanel
            {
                ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill,
                Padding = new Padding(15, 12, 15, 10)
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(scroll, 0, 0);
            root.Controls.Add(buttons, 0, 1);
            Controls.Add(root);
            AcceptButton = ok;
            CancelButton = cancel;

            pointerEnabled.CheckedChanged += (sender, args) => UpdateEnabledFields();
            trailEnabled.CheckedChanged += (sender, args) => UpdateEnabledFields();
            UpdateEnabledFields();
        }

        private void UpdateEnabledFields()
        {
            suppressNative.Enabled = cursorShape.Enabled = cursorColor.Enabled =
                cursorSize.Enabled = pointerEnabled.Checked;
            trailTheme.Enabled = trailSize.Enabled = lifeMillis.Enabled =
                cycle.Enabled = offset.Enabled = trailEnabled.Checked;
        }

        private void ReadOptions()
        {
            Options = new Settings
            {
                CursorAsset = cursorShape.SelectedIndex * 10 + cursorColor.SelectedIndex,
                CursorSize = Decimal.ToInt32(cursorSize.Value),
                PointerEnabled = pointerEnabled.Checked,
                SuppressNativeCursor = suppressNative.Checked,
                TrailEnabled = trailEnabled.Checked,
                Theme = Settings.Themes[trailTheme.SelectedIndex],
                TrailSize = Decimal.ToInt32(trailSize.Value),
                LifeMillis = Decimal.ToInt32(lifeMillis.Value),
                Cycle = Decimal.ToDouble(cycle.Value),
                Offset = Decimal.ToInt32(offset.Value)
            };
            Options.Normalize();
            cursorSize.Value = Options.CursorSize;
        }

        private static CheckBox MakeToggle(string text, bool value)
        {
            return new CheckBox { Text = text, Checked = value, AutoSize = true, Anchor = AnchorStyles.Left };
        }

        private static ComboBox MakeChoice(string[] choices, int selected)
        {
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            combo.Items.AddRange(choices);
            combo.SelectedIndex = Math.Max(0, selected);
            return combo;
        }

        private static NumericUpDown MakeNumber(decimal minimum, decimal maximum, decimal increment,
            decimal value, int decimalPlaces = 0)
        {
            return new NumericUpDown
            {
                Minimum = minimum, Maximum = maximum, Increment = increment,
                Value = value, DecimalPlaces = decimalPlaces, TextAlign = HorizontalAlignment.Right
            };
        }

        private static TableLayoutPanel MakeFields()
        {
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
            return table;
        }

        private static GroupBox MakeGroup(string title, TableLayoutPanel contents)
        {
            var group = new GroupBox
            {
                Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, Padding = new Padding(12, 8, 12, 7),
                Margin = new Padding(0, 0, 0, 8)
            };
            group.Controls.Add(contents);
            return group;
        }

        private static void AddToggle(TableLayoutPanel table, CheckBox item)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            item.Margin = new Padding(3, 4, 3, 4);
            table.Controls.Add(item, 0, row);
            table.SetColumnSpan(item, 2);
        }

        private static void AddField(TableLayoutPanel table, string text, Control input)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label = new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
            input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            input.AccessibleName = text;
            input.Margin = new Padding(3, 4, 3, 4);
            table.Controls.Add(label, 0, row);
            table.Controls.Add(input, 1, row);
        }
    }
}
