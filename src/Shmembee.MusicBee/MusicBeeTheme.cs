using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    internal sealed class MusicBeeTheme : IDisposable
    {
        private MusicBeeTheme(
            Color background,
            Color surface,
            Color raisedSurface,
            Color border,
            Color foreground,
            Color muted,
            Color accent,
            Color selection,
            Color disabled,
            Color modified,
            bool windowBordersSkinned,
            Font font)
        {
            Background = background;
            Surface = surface;
            RaisedSurface = raisedSurface;
            Border = border;
            Foreground = foreground;
            Muted = muted;
            Accent = accent;
            Selection = selection;
            Disabled = disabled;
            Modified = modified;
            WindowBordersSkinned = windowBordersSkinned;
            Font = font;
            IsDarkBackground =
                ((Background.R * 299) + (Background.G * 587) + (Background.B * 114)) / 1000 < 128;
            SurfaceAlt = Blend(Surface, Background, 0.45F);
            SubtleBorder = Blend(Border, Background, 0.55F);
            HoverSurface = Blend(Surface, Foreground, IsDarkBackground ? 0.06F : 0.05F);
            SelectionSurface = Blend(Surface, Accent, IsDarkBackground ? 0.16F : 0.12F);
            DangerSurface = Blend(Surface, DangerColor, IsDarkBackground ? 0.10F : 0.08F);
            WarningSurface = Blend(Surface, WarningColor, IsDarkBackground ? 0.10F : 0.08F);
            AccentForeground = ComputeContrastInk(Accent);
            BoldFont = new Font(Font, FontStyle.Bold);
            TitleFont = new Font(Font.FontFamily, Font.Size + 3.5F, FontStyle.Bold, GraphicsUnit.Point);
            SectionFont = new Font(Font.FontFamily, Font.Size + 1.5F, FontStyle.Bold, GraphicsUnit.Point);
            SmallFont = new Font(Font.FontFamily, Math.Max(Font.Size - 1F, 7.5F), FontStyle.Regular, GraphicsUnit.Point);
            SmallBoldFont = new Font(Font.FontFamily, Math.Max(Font.Size - 1F, 7.5F), FontStyle.Bold, GraphicsUnit.Point);
            MonoFont = new Font("Consolas", Math.Max(Font.Size - 0.75F, 8F), FontStyle.Regular, GraphicsUnit.Point);
        }

        public Color Background { get; }
        public Color Surface { get; }
        public Color SurfaceAlt { get; }
        public Color RaisedSurface { get; }
        public Color HoverSurface { get; }
        public Color Border { get; }
        public Color SubtleBorder { get; }
        public Color Foreground { get; }
        public Color Muted { get; }
        public Color Accent { get; }
        public Color AccentForeground { get; }
        public Color Selection { get; }
        public Color SelectionSurface { get; }
        public Color DangerSurface { get; }
        public Color WarningSurface { get; }
        public Color Disabled { get; }
        public Color Modified { get; }
        public bool WindowBordersSkinned { get; }
        public bool IsDarkBackground { get; }

        public static Color Success => Color.FromArgb(76, 175, 125);
        public static Color Warning => Color.FromArgb(229, 169, 75);
        public static Color Danger => Color.FromArgb(224, 98, 98);
        public static Color Info => Color.FromArgb(94, 162, 229);

        public Color SuccessColor => IsDarkBackground ? Success : Color.FromArgb(30, 130, 80);
        public Color WarningColor => IsDarkBackground ? Warning : Color.FromArgb(179, 107, 0);
        public Color DangerColor => IsDarkBackground ? Danger : Color.FromArgb(198, 55, 55);
        public Color InfoColor => IsDarkBackground ? Info : Color.FromArgb(34, 102, 181);

        public Font Font { get; }
        public Font BoldFont { get; }
        public Font TitleFont { get; }
        public Font SectionFont { get; }
        public Font SmallFont { get; }
        public Font SmallBoldFont { get; }
        public Font MonoFont { get; }

        public Color SoftFill(Color semantic) =>
            Blend(Surface, semantic, IsDarkBackground ? 0.18F : 0.13F);

        public Color SoftBorder(Color semantic) =>
            Blend(Surface, semantic, IsDarkBackground ? 0.44F : 0.36F);

        public static Color BlendColours(Color first, Color second, float amount) =>
            Blend(first, second, amount);

        public static MusicBeeTheme CreateDefault()
        {
            Color background = Color.FromArgb(24, 26, 28);
            Color foreground = Color.FromArgb(232, 234, 236);
            Color surface = Color.FromArgb(34, 37, 40);
            Font font;
            using (Font fallbackFont = SystemFonts.MessageBoxFont)
            {
                font = new Font(
                    fallbackFont.FontFamily,
                    Math.Max(fallbackFont.Size, 9F),
                    FontStyle.Regular,
                    GraphicsUnit.Point);
            }

            return new MusicBeeTheme(
                background,
                surface,
                Color.FromArgb(43, 47, 50),
                Color.FromArgb(65, 70, 74),
                foreground,
                Color.FromArgb(157, 163, 168),
                Color.FromArgb(0, 174, 172),
                Color.FromArgb(0, 145, 143),
                Color.FromArgb(112, 117, 121),
                Color.FromArgb(91, 118, 133),
                false,
                font);
        }

        public static MusicBeeTheme FromApi(Plugin.MusicBeeApiInterface api)
        {
            Color background = ReadColour(
                api,
                Plugin.SkinElement.SkinSubPanel,
                Plugin.ElementState.ElementStateDefault,
                Plugin.ElementComponent.ComponentBackground,
                Color.FromArgb(28, 29, 30));
            Color foreground = ReadColour(
                api,
                Plugin.SkinElement.SkinSubPanel,
                Plugin.ElementState.ElementStateDefault,
                Plugin.ElementComponent.ComponentForeground,
                Color.FromArgb(229, 231, 233));
            Color surface = ReadColour(
                api,
                Plugin.SkinElement.SkinInputPanel,
                Plugin.ElementState.ElementStateDefault,
                Plugin.ElementComponent.ComponentBackground,
                Color.FromArgb(37, 39, 40));
            Color border = ReadColour(
                api,
                Plugin.SkinElement.SkinInputControl,
                Plugin.ElementState.ElementStateDefault,
                Plugin.ElementComponent.ComponentBorder,
                Color.FromArgb(65, 68, 70));
            Color accent = ReadColour(
                api,
                Plugin.SkinElement.SkinButton,
                Plugin.ElementState.ElementStateHighlight,
                Plugin.ElementComponent.ComponentBackground,
                Color.FromArgb(0, 172, 170));
            Color selection = ReadColour(
                api,
                Plugin.SkinElement.SkinButton,
                Plugin.ElementState.ElementStateHighlight,
                Plugin.ElementComponent.ComponentBackground,
                accent);
            Color disabled = ReadColour(
                api,
                Plugin.SkinElement.SkinSubPanel,
                Plugin.ElementState.ElementStateDisabled,
                Plugin.ElementComponent.ComponentForeground,
                Blend(foreground, background, 0.55F));
            Color modified = ReadColour(
                api,
                Plugin.SkinElement.SkinSubPanel,
                Plugin.ElementState.ElementStateModified,
                Plugin.ElementComponent.ComponentBackground,
                Blend(surface, accent, 0.2F));
            bool windowBordersSkinned = api.Setting_IsWindowBordersSkinned != null
                && api.Setting_IsWindowBordersSkinned();
            Font? hostFont = api.Setting_GetDefaultFont?.Invoke();
            Font font;
            if (hostFont != null)
            {
                font = new Font(
                    hostFont.FontFamily,
                    Math.Max(hostFont.Size, 9F),
                    hostFont.Style,
                    GraphicsUnit.Point);
            }
            else
            {
                using (Font fallbackFont = SystemFonts.MessageBoxFont)
                {
                    font = new Font(
                        fallbackFont.FontFamily,
                        Math.Max(fallbackFont.Size, 9F),
                        fallbackFont.Style,
                        GraphicsUnit.Point);
                }
            }
            return new MusicBeeTheme(
                background,
                surface,
                Blend(surface, foreground, 0.06F),
                border,
                foreground,
                Blend(foreground, background, 0.43F),
                accent,
                selection,
                disabled,
                modified,
                windowBordersSkinned,
                font);
        }

        public void Apply(Control root)
        {
            root.Font = Font;
            ApplyRecursive(root);
        }

        public void StylePrimaryButton(Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = Accent;
            button.ForeColor = AccentForeground;
            button.Font = BoldFont;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Accent;
            button.FlatAppearance.MouseOverBackColor = Blend(Accent, Foreground, 0.14F);
            button.FlatAppearance.MouseDownBackColor = Blend(Accent, Background, 0.18F);
            button.Cursor = Cursors.Hand;
        }

        public void StyleSecondaryButton(Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = RaisedSurface;
            button.ForeColor = Foreground;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = Blend(RaisedSurface, Accent, 0.20F);
            button.FlatAppearance.MouseDownBackColor = Blend(RaisedSurface, Accent, 0.32F);
            button.Cursor = Cursors.Hand;
        }

        public void StyleGhostButton(Button button, bool subtleBorder = true)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = Background;
            button.ForeColor = Muted;
            button.FlatAppearance.BorderSize = subtleBorder ? 1 : 0;
            button.FlatAppearance.BorderColor = SubtleBorder;
            button.FlatAppearance.MouseOverBackColor = HoverSurface;
            button.FlatAppearance.MouseDownBackColor = RaisedSurface;
            button.Cursor = Cursors.Hand;
        }

        public void StyleSemanticButton(Button button, Color semantic)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = SoftFill(semantic);
            button.ForeColor = semantic;
            button.Font = BoldFont;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = SoftBorder(semantic);
            button.FlatAppearance.MouseOverBackColor = Blend(Surface, semantic, IsDarkBackground ? 0.28F : 0.22F);
            button.FlatAppearance.MouseDownBackColor = Blend(Surface, semantic, IsDarkBackground ? 0.38F : 0.30F);
            button.Cursor = Cursors.Hand;
        }

        public void StyleSegmentedButton(Button button, bool active, Color? activeSemantic = null)
        {
            Color color = activeSemantic ?? Accent;
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.FlatAppearance.BorderSize = 1;
            button.Cursor = Cursors.Hand;
            if (active)
            {
                button.BackColor = SoftFill(color);
                button.ForeColor = color;
                button.Font = SmallBoldFont;
                button.FlatAppearance.BorderColor = SoftBorder(color);
                button.FlatAppearance.MouseOverBackColor = Blend(Surface, color, 0.24F);
                button.FlatAppearance.MouseDownBackColor = Blend(Surface, color, 0.32F);
            }
            else
            {
                button.BackColor = Surface;
                button.ForeColor = Muted;
                button.Font = SmallFont;
                button.FlatAppearance.BorderColor = SubtleBorder;
                button.FlatAppearance.MouseOverBackColor = HoverSurface;
                button.FlatAppearance.MouseDownBackColor = RaisedSurface;
            }
        }

        public void ApplyContextMenu(ContextMenuStrip menu)
        {
            menu.BackColor = RaisedSurface;
            menu.ForeColor = Foreground;
            menu.Font = Font;
            menu.ShowImageMargin = false;
            menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColorTable(this));
        }

        public void ApplyDarkTitleBar(Form form)
        {
            if (!IsDarkBackground || !form.IsHandleCreated)
            {
                return;
            }

            try
            {
                int enabled = 1;
                int attribute = 20;
                int result = DwmSetWindowAttribute(
                    form.Handle,
                    attribute,
                    ref enabled,
                    sizeof(int));
                if (result != 0)
                {
                    attribute = 19;
                    _ = DwmSetWindowAttribute(form.Handle, attribute, ref enabled, sizeof(int));
                }
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        public void Dispose()
        {
            Font.Dispose();
            BoldFont.Dispose();
            TitleFont.Dispose();
            SectionFont.Dispose();
            SmallFont.Dispose();
            SmallBoldFont.Dispose();
            MonoFont.Dispose();
        }

        private void ApplyRecursive(Control control)
        {
            if (control.Font == null
                || (control.Font.Style == FontStyle.Regular
                    && Math.Abs(control.Font.Size - Font.Size) < 0.01F))
            {
                control.Font = Font;
            }

            control.ForeColor = Foreground;
            if (control is DataGridView grid)
            {
                ApplyGrid(grid);
            }
            else if (control is TextBoxBase
                || control is ListBox
                || control is ComboBox
                || control is ListView)
            {
                control.BackColor = Surface;
            }
            else if (control is Button button)
            {
                StyleSecondaryButton(button);
                AttachDisabledTextPainter(button);
            }
            else if (control is SplitContainer splitter)
            {
                splitter.BackColor = SubtleBorder;
                splitter.Panel1.BackColor = Background;
                splitter.Panel2.BackColor = Background;
            }
            else
            {
                control.BackColor = Background;
            }

            foreach (Control child in control.Controls)
            {
                ApplyRecursive(child);
            }
        }

        private void AttachDisabledTextPainter(Button button)
        {
            button.Paint -= OnDisabledButtonPaint;
            button.Paint += OnDisabledButtonPaint;
        }

        private void OnDisabledButtonPaint(object? sender, PaintEventArgs e)
        {
            if (!(sender is Button button) || button.Enabled)
            {
                return;
            }

            Rectangle bounds = button.ClientRectangle;
            using (var bg = new SolidBrush(RaisedSurface))
            using (var pen = new Pen(SubtleBorder, 1F))
            {
                e.Graphics.FillRectangle(bg, bounds);
                e.Graphics.DrawRectangle(pen, 0, 0, bounds.Width - 1, bounds.Height - 1);
            }

            TextRenderer.DrawText(
                e.Graphics,
                button.Text,
                button.Font,
                bounds,
                Disabled,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        public void ApplyGrid(DataGridView grid)
        {
            ShmembeeDrawing.EnableDoubleBuffering(grid);
            grid.BackgroundColor = Surface;
            grid.GridColor = SubtleBorder;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = 28;
            grid.ColumnHeadersDefaultCellStyle.BackColor = RaisedSurface;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            grid.ColumnHeadersDefaultCellStyle.Font = SmallBoldFont;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = RaisedSurface;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Muted;
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
            grid.DefaultCellStyle.BackColor = Surface;
            grid.DefaultCellStyle.ForeColor = Foreground;
            grid.DefaultCellStyle.SelectionBackColor = SelectionSurface;
            grid.DefaultCellStyle.SelectionForeColor = Foreground;
            grid.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
            grid.AlternatingRowsDefaultCellStyle.BackColor = Blend(Surface, Background, 0.14F);
            grid.AlternatingRowsDefaultCellStyle.SelectionBackColor = SelectionSurface;
            grid.AlternatingRowsDefaultCellStyle.SelectionForeColor = Foreground;
        }

        private static Color ComputeContrastInk(Color background)
        {
            int luminance = ((background.R * 299) + (background.G * 587) + (background.B * 114)) / 1000;
            return luminance >= 145 ? Color.FromArgb(14, 22, 24) : Color.White;
        }

        private static Color ReadColour(
            Plugin.MusicBeeApiInterface api,
            Plugin.SkinElement element,
            Plugin.ElementState state,
            Plugin.ElementComponent component,
            Color fallback)
        {
            if (api.Setting_GetSkinElementColour == null)
            {
                return fallback;
            }

            int value = api.Setting_GetSkinElementColour(element, state, component);
            return Color.FromArgb(
                (value >> 16) & 0xff,
                (value >> 8) & 0xff,
                value & 0xff);
        }

        private static Color Blend(Color first, Color second, float amount)
        {
            float inverse = 1F - amount;
            return Color.FromArgb(
                Math.Max(0, Math.Min(255, (int)((first.R * inverse) + (second.R * amount)))),
                Math.Max(0, Math.Min(255, (int)((first.G * inverse) + (second.G * amount)))),
                Math.Max(0, Math.Min(255, (int)((first.B * inverse) + (second.B * amount)))));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(
            IntPtr window,
            int attribute,
            ref int value,
            int valueSize);

        private sealed class DarkMenuColorTable : ProfessionalColorTable
        {
            private readonly MusicBeeTheme theme;

            public DarkMenuColorTable(MusicBeeTheme theme)
            {
                this.theme = theme;
            }

            public override Color MenuBorder => theme.Border;
            public override Color ToolStripDropDownBackground => theme.RaisedSurface;
            public override Color MenuItemSelected => theme.SelectionSurface;
            public override Color MenuItemBorder => theme.SoftBorder(theme.Accent);
            public override Color ImageMarginGradientBegin => theme.RaisedSurface;
            public override Color ImageMarginGradientMiddle => theme.RaisedSurface;
            public override Color ImageMarginGradientEnd => theme.RaisedSurface;
            public override Color SeparatorDark => theme.SubtleBorder;
            public override Color SeparatorLight => theme.SubtleBorder;
        }
    }
}
