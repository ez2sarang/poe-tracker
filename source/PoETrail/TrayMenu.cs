using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class TrayMenu : ContextMenuStrip
    {
        private static readonly Color Surface = Color.FromArgb(22, 28, 39);
        private static readonly Color Selected = Color.FromArgb(37, 47, 65);
        private static readonly Color Border = Color.FromArgb(57, 68, 88);
        private static readonly Color TextColor = Color.FromArgb(243, 246, 252);
        private static readonly Color Subtle = Color.FromArgb(165, 176, 194);
        private static readonly Color Violet = Color.FromArgb(194, 173, 255);
        private static readonly Color Mint = Color.FromArgb(92, 219, 193);
        private static readonly Color Warning = Color.FromArgb(244, 199, 117);

        private readonly ToolStripLabel heading;
        private readonly ToolStripLabel cursorStatus;
        private readonly ToolStripLabel flaskStatus;
        private readonly ToolStripLabel stashStatus;
        private readonly ToolStripMenuItem cursorToggle;
        private readonly ToolStripMenuItem flaskToggle;
        private readonly ToolStripMenuItem stashSyncCommand;
        private readonly ToolStripMenuItem updateCommand;
        private readonly ToolStripSeparator updateSeparator = new ToolStripSeparator { Available = false };
        private readonly ToolStripRenderer darkRenderer = new MenuRenderer();
        private readonly Font headingFont;

        private readonly Bitmap cursor = Glyph(Violet, (g, p) => g.DrawPolygon(p, new[] {
            new PointF(4, 2), new PointF(12, 9), new PointF(8.3f, 9.4f), new PointF(7, 13)
        }));
        private readonly Bitmap settings = Glyph(Violet, (g, p) =>
        {
            g.DrawLine(p, 2, 4.5f, 14, 4.5f);
            g.DrawLine(p, 2, 11.5f, 14, 11.5f);
            using (var fill = new SolidBrush(Surface))
            {
                g.FillEllipse(fill, 5, 2.5f, 4, 4);
                g.FillEllipse(fill, 9, 9.5f, 4, 4);
            }
            g.DrawEllipse(p, 5, 2.5f, 4, 4);
            g.DrawEllipse(p, 9, 9.5f, 4, 4);
        });
        private readonly Bitmap power = Glyph(Subtle, (g, p) =>
        {
            g.DrawArc(p, 2.6f, 2.6f, 10.8f, 10.8f, -50, 280);
            g.DrawLine(p, 8, 1.6f, 8, 7.2f);
        });
        private readonly Bitmap play = Glyph(Mint, (g, p) => g.DrawPolygon(p, new[] {
            new PointF(5, 3), new PointF(12, 8), new PointF(5, 13)
        }));
        private readonly Bitmap stop = Glyph(Mint, (g, p) => g.DrawRectangle(p, 4, 4, 8, 8));
        private readonly Bitmap update = Glyph(Mint, (g, p) =>
        {
            g.DrawLine(p, 8, 2, 8, 10);
            g.DrawLines(p, new[] { new PointF(5, 7), new PointF(8, 10), new PointF(11, 7) });
            g.DrawLines(p, new[] { new PointF(3, 10), new PointF(3, 13), new PointF(13, 13), new PointF(13, 10) });
        });
        private readonly Bitmap flask = Glyph(Mint, (g, p) =>
        {
            g.DrawLine(p, 5.5f, 2, 10.5f, 2);
            g.DrawPolygon(p, new[] {
                new PointF(6.2f, 2), new PointF(6.2f, 5.7f), new PointF(3, 11),
                new PointF(3, 13.5f), new PointF(13, 13.5f), new PointF(13, 11),
                new PointF(9.8f, 5.7f), new PointF(9.8f, 2)
            });
            g.DrawLine(p, 4.8f, 10, 11.2f, 10);
        });
        private readonly Bitmap close = Glyph(Subtle, (g, p) =>
        {
            g.DrawLines(p, new[] {
                new PointF(7, 3), new PointF(3, 3), new PointF(3, 13), new PointF(7, 13)
            });
            g.DrawLine(p, 7, 8, 13.3f, 8);
            g.DrawLines(p, new[] {new PointF(10.6f, 5.3f), new PointF(13.3f, 8), new PointF(10.6f, 10.7f)});
        });
        private readonly Bitmap stash = Glyph(Violet, (g, p) =>
        {
            g.DrawRectangle(p, 2.5f, 4, 11, 9);
            g.DrawLine(p, 2.5f, 7.5f, 13.5f, 7.5f);
            g.DrawLine(p, 8, 7.5f, 8, 10);
        });

        private Color cursorTone = Subtle;
        private Color flaskTone = Subtle;
        private bool highContrast;

        internal string CursorSummary { get; private set; }
        internal string FlaskSummary { get; private set; }

        internal TrayMenu(Action editCursor, Action toggleCursor, Action toggleFlask, Action editFlask, Action editShortcut,
            Action syncStash, Action openHostedStash, Action openStashAtlas, Action applyUpdate, Action exit)
        {
            AccessibleName = Program.ProductName;
            Font = SystemFonts.MenuFont;
            headingFont = new Font(Font, FontStyle.Bold);
            ShowItemToolTips = true;
            ShowCheckMargin = false;
            DropShadowEnabled = true;
            heading = Label(Program.ProductName, cursor);
            heading.Font = headingFont;
            cursorStatus = Label("", null);
            flaskStatus = Label("", null);
            stashStatus = Label("", null);
            stashStatus.Available = false;
            cursorToggle = Command("커서·잔상 끄기", power, toggleCursor);
            flaskToggle = Command("자동 물약 시작", play, toggleFlask);
            updateCommand = Command("", update, applyUpdate);
            updateCommand.Available = false;
            updateCommand.ForeColor = Mint;
            var stashAtlasCommand = Command("스태시 아틀라스 열기…", stash, openStashAtlas);
            stashAtlasCommand.ToolTipText = "브라우저에서 카카오 PoE 계정으로 연결하고 탭을 골라 감정하세요.";
            stashSyncCommand = Command("카카오 보관함 동기화…", update, syncStash);
            stashSyncCommand.ToolTipText = "카카오 PoE 공식 웹의 개인 보관함을 읽고 연결된 운영 사이트에 저장합니다.";
            var hostedStashCommand = Command("내 보관함 열기…", stash, openHostedStash);
            hostedStashCommand.ToolTipText = "동기화된 품목을 봅니다. " + Program.HostedStashUrl;
            Items.AddRange(new ToolStripItem[] {
                heading,
                new ToolStripSeparator(),
                updateCommand,
                updateSeparator,
                cursorStatus,
                Command("커서 모양·잔상 설정…", settings, editCursor),
                cursorToggle,
                new ToolStripSeparator(),
                flaskStatus,
                flaskToggle,
                Command("자동 물약 설정…", flask, editFlask),
                Command("단축키 설정…", settings, editShortcut),
                new ToolStripSeparator(),
                stashSyncCommand,
                stashStatus,
                hostedStashCommand,
                stashAtlasCommand,
                new ToolStripSeparator(),
                Command("종료", close, exit)
            });
            ApplyAppearance();
        }

        internal void SetUpdate(string title, bool enabled)
        {
            bool available = !String.IsNullOrEmpty(title);
            if (available) SetText(updateCommand, title);
            if (updateCommand.Enabled != enabled) updateCommand.Enabled = enabled;
            if (updateCommand.Available != available)
            {
                updateCommand.Available = available;
                updateSeparator.Available = available;
            }
        }

        internal void SetStashSyncing(bool syncing)
        {
            SetText(stashSyncCommand, syncing ? "보관함 동기화 취소" : "카카오 보관함 동기화…");
            if (syncing) SetStashSyncStatus("카카오 PoE 공식 웹을 여는 중입니다.");
        }

        internal void SetStashSyncStatus(string status)
        {
            stashSyncCommand.ToolTipText = status;
            stashStatus.ToolTipText = status;
            SetText(stashStatus, status.Length > 36 ? status.Substring(0, 36) + "…" : status);
            stashStatus.Available = true;
        }

        internal void UpdateState(bool enabled, Settings options, string status, bool running, bool canToggle, bool needsApproval = false)
        {
            bool hasScope = options.UseInGame || options.UseInWindows;
            bool cursorOn = enabled && options.AnyPointer;
            bool trailOn = enabled && options.AnyTrail;
            if (!hasScope)
                CursorSummary = "사용 범위 꺼짐";
            else if (cursorOn != trailOn)
                CursorSummary = cursorOn ? "커서만 켜짐" : "잔상만 켜짐";
            else
                CursorSummary = cursorOn ? "커서·잔상 켜짐" : "커서·잔상 꺼짐";
            SetText(cursorStatus, CursorSummary);
            SetText(cursorToggle, enabled ? "커서·잔상 끄기" : "커서·잔상 켜기");
            cursorToggle.Enabled = options.AnyPointer || options.AnyTrail;
            cursorTone = cursorOn || trailOn ? Violet : Subtle;

            bool error = status.StartsWith("오류", StringComparison.Ordinal) ||
                status.StartsWith("확인 필요", StringComparison.Ordinal);
            string summary = error ? "확인 필요" : status;
            FlaskSummary = "물약 " + summary;
            SetText(flaskStatus, "자동 물약 · " + summary);
            if (flaskStatus.ToolTipText != status) flaskStatus.ToolTipText = status;
            SetText(flaskToggle, running ? "자동 물약 중지" : needsApproval ? "자동 물약 관리자 승인…" : "자동 물약 시작");
            Bitmap stateIcon = running ? stop : play;
            if (flaskToggle.Image != stateIcon) flaskToggle.Image = stateIcon;
            if (flaskToggle.Enabled != canToggle) flaskToggle.Enabled = canToggle;
            flaskTone = error || needsApproval ? Warning : running ? Mint : Subtle;
            UpdateLabelColors();
        }

        protected override void OnOpening(System.ComponentModel.CancelEventArgs args)
        {
            ApplyAppearance();
            base.OnOpening(args);
        }

        private void ApplyAppearance()
        {
            highContrast = SystemInformation.HighContrast;
            if (highContrast)
            {
                RenderMode = ToolStripRenderMode.System;
                BackColor = SystemColors.Menu;
                ForeColor = SystemColors.MenuText;
                ShowImageMargin = false;
            }
            else
            {
                Renderer = darkRenderer;
                BackColor = Surface;
                ForeColor = TextColor;
                ShowImageMargin = true;
            }
            foreach (ToolStripItem item in Items)
                if (!(item is ToolStripSeparator))
                    item.DisplayStyle = highContrast ? ToolStripItemDisplayStyle.Text : ToolStripItemDisplayStyle.ImageAndText;
            UpdateLabelColors();
        }

        private void UpdateLabelColors()
        {
            cursorStatus.ForeColor = highContrast ? SystemColors.MenuText : cursorTone;
            flaskStatus.ForeColor = highContrast ? SystemColors.MenuText : flaskTone;
            updateCommand.ForeColor = highContrast ? SystemColors.MenuText : Mint;
        }

        private static void SetText(ToolStripItem item, string text)
        {
            if (item.Text != text) item.Text = text;
        }

        private static ToolStripLabel Label(string title, Image image)
        {
            return new ToolStripLabel(title, image)
            {
                Padding = new Padding(image == null ? 9 : 6, 5, 14, 4),
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        private static ToolStripMenuItem Command(string title, Image image, Action action)
        {
            var item = new ToolStripMenuItem(title, image) { Padding = new Padding(0, 4, 0, 4) };
            item.Click += (sender, args) => action();
            return item;
        }

        private static Bitmap Glyph(Color color, Action<Graphics, Pen> draw)
        {
            var bitmap = new Bitmap(48, 48, PixelFormat.Format32bppPArgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.ScaleTransform(3, 3);
                draw(graphics, pen);
            }
            return bitmap;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            headingFont.Dispose();
            cursor.Dispose();
            settings.Dispose();
            power.Dispose();
            play.Dispose();
            stop.Dispose();
            update.Dispose();
            flask.Dispose();
            close.Dispose();
            stash.Dispose();
        }

        private sealed class MenuRenderer : ToolStripProfessionalRenderer
        {
            internal MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs args)
            {
                if (!args.Item.Enabled || !args.Item.Selected) return;
                Rectangle bounds = new Rectangle(Point.Empty, args.Item.Size);
                bounds.Inflate(-2, -1);
                using (var brush = new SolidBrush(Selected)) args.Graphics.FillRectangle(brush, bounds);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs args)
            {
                if (!args.Item.Enabled) args.TextColor = Subtle;
                base.OnRenderItemText(args);
            }
        }

        private sealed class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Surface; } }
            public override Color ImageMarginGradientBegin { get { return Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Surface; } }
            public override Color ImageMarginGradientEnd { get { return Surface; } }
            public override Color MenuBorder { get { return Border; } }
            public override Color SeparatorDark { get { return Border; } }
            public override Color SeparatorLight { get { return Surface; } }
        }
    }
}
