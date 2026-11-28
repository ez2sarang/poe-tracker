using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal abstract class SettingsWindow : Form
    {
        protected static readonly bool HighContrast = SystemInformation.HighContrast;
        protected static readonly Color WindowColor = HighContrast ? SystemColors.Window : Color.FromArgb(22, 28, 39);
        protected static readonly Color PanelColor = HighContrast ? SystemColors.Control : Color.FromArgb(32, 41, 56);
        protected static readonly Color TextColor = HighContrast ? SystemColors.WindowText : Color.FromArgb(243, 246, 252);
        protected static readonly Color MutedColor = HighContrast ? SystemColors.WindowText : Color.FromArgb(174, 186, 205);
        protected static readonly Color BorderColor = HighContrast ? SystemColors.WindowText : Color.FromArgb(57, 70, 91);
        protected static readonly Color AccentColor = HighContrast ? SystemColors.Highlight : Color.FromArgb(194, 173, 255);
        protected static readonly Color AccentText = HighContrast ? SystemColors.HighlightText : Color.FromArgb(21, 15, 36);
        protected static readonly Color SelectionColor = HighContrast ? SystemColors.Highlight : Color.FromArgb(49, 42, 73);

        private readonly Icon windowIcon;

        protected SettingsWindow(string title, Size size, Size minimumSize)
        {
            Text = title;
            Font = SystemFonts.MessageBoxFont;
            BackColor = WindowColor;
            ForeColor = TextColor;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = size;
            MinimumSize = minimumSize;
            ShowInTaskbar = false;
            MinimizeBox = false;
            windowIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Icon = windowIcon;
        }

        protected void SetContent(Control content, Control footer)
        {
            var root = Stack(4);
            root.Dock = DockStyle.Fill;
            root.AutoSize = false;
            root.Padding = new Padding(24, 19, 24, 15);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 12));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Add(root, Heading(Text, 19, new Padding(0, 0, 0, 3)), 0);
            Add(root, content, 2);
            Add(root, footer, 3);
            Controls.Add(root);
        }

        protected static Control Footer(Button leading, params Button[] actions)
        {
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1,
                Margin = new Padding(0, 13, 0, 0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            if (leading != null)
            {
                leading.Anchor = AnchorStyles.Left;
                footer.Controls.Add(leading, 0, 0);
            }
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            buttons.Controls.AddRange(actions);
            footer.Controls.Add(buttons, 1, 0);
            return footer;
        }

        protected static Button ActionButton(string text, bool primary = false)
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

        protected static TableLayoutPanel Stack(int rows)
        {
            var table = new TableLayoutPanel
            {
                ColumnCount = 1, RowCount = rows, Dock = DockStyle.Top, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return table;
        }

        protected static void Add(TableLayoutPanel table, Control control, int row)
        {
            table.Controls.Add(control, 0, row);
        }

        protected Label Heading(string text, float size, Padding margin)
        {
            var label = LabelFor(text, TextColor, margin);
            var font = new Font(Font.FontFamily, size, FontStyle.Bold);
            label.Font = font;
            label.Disposed += (sender, args) => font.Dispose();
            return label;
        }

        protected static Label LabelFor(string text, Color color, Padding margin)
        {
            return new Label { Text = text, ForeColor = color, AutoSize = true, Margin = margin };
        }

        protected static CheckBox Toggle(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, Margin = new Padding(0, 6, 0, 5) };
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

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && windowIcon != null) windowIcon.Dispose();
        }
    }
}
