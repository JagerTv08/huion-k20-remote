using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace HuionVolume;

public partial class MainWindow
{
    internal Forms.ContextMenuStrip CreateTrayMenu(bool direct)
    {
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = direct, ShowCheckMargin = false };
        if (!direct)
        {
            menu.Items.Add("Открыть пульт", null, (_, _) => ShowFromTray());
            menu.Items.Add("Выход", null, (_, _) => Dispatcher.BeginInvoke(() => Close()));
            return menu;
        }

        bool highContrast = Forms.SystemInformation.HighContrast;
        var colors = new TrayMenuColors(theme);
        Color background = highContrast ? SystemColors.Menu : colors.ToolStripDropDownBackground;
        Color surface = highContrast ? SystemColors.Window : colors.Surface;
        Color text = highContrast ? SystemColors.MenuText : colors.Text;
        Color accent = highContrast ? SystemColors.WindowText : colors.Accent;
        menu.MinimumSize = new Size(280, 0);
        menu.Padding = new Forms.Padding(7);
        menu.BackColor = background;
        menu.ForeColor = text;
        if (!highContrast)
            menu.Renderer = new TrayMenuRenderer(colors);

        var font = new Font("Segoe UI", 10f);
        var titleFont = new Font(font, System.Drawing.FontStyle.Bold);
        var volumeFont = new Font("Segoe UI Semibold", 13f);
        menu.Font = font;
        var images = new Dictionary<TrayGlyph, Bitmap>();
        Image IconFor(TrayGlyph glyph)
        {
            if (!images.TryGetValue(glyph, out var bitmap))
            {
                bitmap = DrawTrayGlyph(glyph, glyph is TrayGlyph.Plus or TrayGlyph.Minus or TrayGlyph.Sound or TrayGlyph.Muted
                    ? accent : text);
                images.Add(glyph, bitmap);
            }
            return bitmap;
        }

        var header = new Forms.TableLayoutPanel
        {
            Size = new Size(264, 94), ColumnCount = 2, RowCount = 2,
            Padding = new Forms.Padding(11, 6, 11, 10), Margin = Forms.Padding.Empty, BackColor = surface
        };
        header.ColumnStyles.Add(new Forms.ColumnStyle(Forms.SizeType.Percent, 64));
        header.ColumnStyles.Add(new Forms.ColumnStyle(Forms.SizeType.Percent, 36));
        header.RowStyles.Add(new Forms.RowStyle(Forms.SizeType.Percent, 50));
        header.RowStyles.Add(new Forms.RowStyle(Forms.SizeType.Percent, 50));

        var audioProfile = new Forms.Label
        {
            Dock = Forms.DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleLeft, Font = titleFont, ForeColor = text, Margin = Forms.Padding.Empty
        };
        var audioState = new Forms.Label
        {
            Dock = Forms.DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
            Font = volumeFont, ForeColor = accent, Margin = Forms.Padding.Empty
        };
        header.Controls.Add(audioProfile, 0, 0);
        header.Controls.Add(audioState, 1, 0);

        var controls = new Forms.TableLayoutPanel
        {
            Dock = Forms.DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Forms.Padding.Empty
        };
        for (int index = 0; index < 3; index++)
            controls.ColumnStyles.Add(new Forms.ColumnStyle(Forms.SizeType.Percent, 100f / 3));

        var hints = new Forms.ToolTip();
        Forms.Button AudioButton(TrayGlyph glyph, string label)
        {
            var button = new Forms.Button
            {
                Dock = Forms.DockStyle.Fill, Margin = new Forms.Padding(2, 1, 2, 1),
                AccessibleName = label, Image = IconFor(glyph), Text = "",
                FlatStyle = Forms.FlatStyle.Flat, BackColor = background, UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = highContrast ? SystemColors.WindowText : colors.MenuBorder;
            button.FlatAppearance.MouseOverBackColor = highContrast ? SystemColors.Highlight : colors.MenuItemSelected;
            hints.SetToolTip(button, label);
            return button;
        }

        var quieter = AudioButton(TrayGlyph.Minus, "Тише");
        var mute = AudioButton(TrayGlyph.Sound, "Выключить звук");
        var louder = AudioButton(TrayGlyph.Plus, "Громче");
        async Task ChangeVolume(Func<Task> action)
        {
            await action();
            if (!menu.IsDisposed)
                UpdateVolume();
        }
        quieter.Click += async (_, _) => await ChangeVolume(() => Adjust(-1));
        mute.Click += async (_, _) => await ChangeVolume(ToggleMute);
        louder.Click += async (_, _) => await ChangeVolume(() => Adjust(1));
        controls.Controls.Add(quieter, 0, 0);
        controls.Controls.Add(mute, 1, 0);
        controls.Controls.Add(louder, 2, 0);
        header.Controls.Add(controls, 0, 1);
        header.SetColumnSpan(controls, 2);
        menu.Items.Add(new Forms.ToolStripControlHost(header)
        {
            AutoSize = false, Size = header.Size, Margin = new Forms.Padding(0, 0, 0, 6)
        });

        Forms.ToolStripMenuItem Item(string title, TrayGlyph glyph)
        {
            return new Forms.ToolStripMenuItem(title, IconFor(glyph))
            {
                ForeColor = text, Padding = new Forms.Padding(4, 5, 5, 5), ImageScaling = Forms.ToolStripItemImageScaling.None
            };
        }

        var settingsItem = Item("Настройки", TrayGlyph.Settings);
        settingsItem.Click += (_, _) => { NavSettings.IsSelected = true; ShowFromTray(); };
        var quickMenuItem = Item("Быстрое меню K20", TrayGlyph.Grid);
        quickMenuItem.Click += (_, _) => PresentQuickMenu();
        var profiles = Item("Профили", TrayGlyph.Profiles);
        var startup = Item("Автозапуск", TrayGlyph.Startup);
        startup.ToolTipText = "Запускать пульт в трее с Windows";
        startup.Click += (_, _) => ToggleStartup(startup);
        var exit = Item("Выход", TrayGlyph.Exit);
        exit.Click += (_, _) => Dispatcher.BeginInvoke(() => Close());

        if (!highContrast)
        {
            profiles.DropDown.Renderer = menu.Renderer;
            profiles.DropDown.BackColor = background;
            profiles.DropDown.ForeColor = text;
        }
        menu.Items.AddRange([settingsItem, quickMenuItem, profiles, new Forms.ToolStripSeparator(), startup, exit]);

        void UpdateVolume()
        {
            audioProfile.Text = lastRouting?.Audio.Name ?? Active.Name;
            bool available = lastVolume is { Levels.Count: > 0 };
            bool muted = available && lastVolume!.IsMuted;
            audioState.Font = available && !muted ? volumeFont : font;
            audioState.ForeColor = available && !muted ? accent : highContrast ? text : colors.Muted;
            audioState.Text = !available ? "Нет сеанса" : muted ? "Без звука" : lastVolume!.Display;
            quieter.Enabled = mute.Enabled = louder.Enabled = available;
            mute.Image = IconFor(muted ? TrayGlyph.Muted : TrayGlyph.Sound);
            string muteLabel = muted ? "Включить звук" : "Выключить звук";
            if (mute.AccessibleName != muteLabel)
            {
                mute.AccessibleName = muteLabel;
                hints.SetToolTip(mute, muteLabel);
            }
        }

        void Refresh()
        {
            SyncProfiles();
            UpdateVolume();
            UpdateStartupItem(startup);
            var previousItems = profiles.DropDownItems.Cast<Forms.ToolStripItem>().ToArray();
            profiles.DropDownItems.Clear();
            foreach (var item in previousItems)
                item.Dispose();
            foreach (var profile in settings.Profiles)
            {
                var item = new Forms.ToolStripMenuItem(profile.Name.Replace("&", "&&"))
                {
                    Checked = profile.Id == settings.ActiveId,
                    ForeColor = text,
                    Padding = new Forms.Padding(4, 3, 5, 3)
                };
                item.Click += async (_, _) => await SelectProfile(profile.Id, show: true);
                profiles.DropDownItems.Add(item);
            }
            profiles.Available = settings.Profiles.Length > 1;
        }

        var refresh = new Forms.Timer { Interval = 200 };
        refresh.Tick += (_, _) => UpdateVolume();
        menu.Opening += (_, _) => Refresh();
        menu.Opened += (_, _) => refresh.Start();
        menu.Closed += (_, _) => refresh.Stop();
        menu.Disposed += (_, _) =>
        {
            refresh.Dispose();
            hints.Dispose();
            font.Dispose();
            titleFont.Dispose();
            volumeFont.Dispose();
            foreach (var image in images.Values)
                image.Dispose();
        };

        Refresh();
        return menu;
    }

    private enum TrayGlyph { Minus, Plus, Sound, Muted, Settings, Grid, Profiles, Startup, Exit }

    private static Bitmap DrawTrayGlyph(TrayGlyph glyph, Color color)
    {
        var image = new Bitmap(20, 20);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

        switch (glyph)
        {
            case TrayGlyph.Minus:
            case TrayGlyph.Plus:
                graphics.DrawLine(pen, 4.5f, 10, 15.5f, 10);
                if (glyph == TrayGlyph.Plus)
                    graphics.DrawLine(pen, 10, 4.5f, 10, 15.5f);
                break;
            case TrayGlyph.Sound:
            case TrayGlyph.Muted:
                graphics.DrawPolygon(pen, new PointF[] { new(3, 8), new(6, 8), new(10, 4), new(10, 16), new(6, 12), new(3, 12) });
                if (glyph == TrayGlyph.Sound)
                {
                    graphics.DrawArc(pen, 9.5f, 6, 6.5f, 8, -56, 112);
                    graphics.DrawArc(pen, 8.5f, 3, 10, 14, -51, 102);
                }
                else
                {
                    graphics.DrawLine(pen, 13, 8, 17, 12);
                    graphics.DrawLine(pen, 13, 12, 17, 8);
                }
                break;
            case TrayGlyph.Settings:
                graphics.DrawLine(pen, 3, 5, 17, 5);
                graphics.DrawLine(pen, 3, 10, 17, 10);
                graphics.DrawLine(pen, 3, 15, 17, 15);
                graphics.DrawLine(pen, 7, 3.2f, 7, 6.8f);
                graphics.DrawLine(pen, 13, 8.2f, 13, 11.8f);
                graphics.DrawLine(pen, 8, 13.2f, 8, 16.8f);
                break;
            case TrayGlyph.Grid:
                graphics.DrawRectangle(pen, 3, 3, 5, 5);
                graphics.DrawRectangle(pen, 12, 3, 5, 5);
                graphics.DrawRectangle(pen, 3, 12, 5, 5);
                graphics.DrawRectangle(pen, 12, 12, 5, 5);
                break;
            case TrayGlyph.Profiles:
                graphics.DrawPolygon(pen, new PointF[] { new(3, 7), new(10, 3), new(17, 7), new(10, 11) });
                graphics.DrawLines(pen, new PointF[] { new(3, 11), new(10, 15), new(17, 11) });
                break;
            case TrayGlyph.Startup:
                graphics.DrawEllipse(pen, 3, 3, 14, 14);
                graphics.DrawLines(pen, new PointF[] { new(10, 6), new(10, 10), new(13, 12) });
                break;
            case TrayGlyph.Exit:
                graphics.DrawLines(pen, new PointF[] { new(10, 4), new(4, 4), new(4, 16), new(10, 16) });
                graphics.DrawLine(pen, 8, 10, 17, 10);
                graphics.DrawLines(pen, new PointF[] { new(14, 7), new(17, 10), new(14, 13) });
                break;
        }
        return image;
    }

    private sealed class TrayMenuRenderer(TrayMenuColors colors) : Forms.ToolStripProfessionalRenderer(colors)
    {
        protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs args)
        {
            args.ArrowColor = colors.Muted;
            base.OnRenderArrow(args);
        }

        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs args)
        {
            Rectangle bounds = args.ImageRectangle;
            using var pen = new Pen(colors.Accent, Math.Max(1f, bounds.Width / 8f))
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            args.Graphics.DrawLines(pen, new PointF[]
            {
                new(bounds.Left + bounds.Width * .2f, bounds.Top + bounds.Height * .5f),
                new(bounds.Left + bounds.Width * .43f, bounds.Top + bounds.Height * .72f),
                new(bounds.Left + bounds.Width * .8f, bounds.Top + bounds.Height * .29f)
            });
        }
    }

    private sealed class TrayMenuColors(HuionTheme palette) : Forms.ProfessionalColorTable
    {
        private readonly Color background = ToDrawing(palette.Canvas);
        private readonly Color outline = ToDrawing(palette.Outline);
        private readonly Color selected = ToDrawing(palette.Selection);

        internal Color Surface { get; } = ToDrawing(palette.Control);
        internal Color Accent { get; } = ToDrawing(palette.Accent);
        internal Color Text { get; } = ToDrawing(palette.Text);
        internal Color Muted { get; } = ToDrawing(palette.Muted);
        public override Color ToolStripDropDownBackground => background;
        public override Color ImageMarginGradientBegin => background;
        public override Color ImageMarginGradientMiddle => background;
        public override Color ImageMarginGradientEnd => background;
        public override Color MenuBorder => outline;
        public override Color MenuItemBorder => selected;
        public override Color MenuItemSelected => selected;
        public override Color MenuItemSelectedGradientBegin => selected;
        public override Color MenuItemSelectedGradientEnd => selected;
        public override Color CheckBackground => selected;
        public override Color CheckSelectedBackground => selected;
        public override Color SeparatorDark => outline;
        public override Color SeparatorLight => background;

        private static Color ToDrawing(System.Windows.Media.Color color) => Color.FromArgb(color.R, color.G, color.B);
    }
}
