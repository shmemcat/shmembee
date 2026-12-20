using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    internal static class ShmembeeDrawing
    {
        private const int EmSetCueBanner = 0x1501;
        private static readonly char[] TokenSeparators =
        {
            ' ', '-', '_', '.', '(', ')', '[', ']', '/', '\\', '&', ',', '\'', '"'
        };

        public static void ClearAndDisposeMenuItems(ContextMenuStrip menu)
        {
            if (menu == null || menu.Items.Count == 0)
            {
                return;
            }

            var removed = new ToolStripItem[menu.Items.Count];
            menu.Items.CopyTo(removed, 0);
            menu.Items.Clear();
            foreach (ToolStripItem item in removed)
            {
                item.Dispose();
            }
        }

        public static void EnableDoubleBuffering(Control control)
        {
            PropertyInfo? prop = typeof(Control).GetProperty(
                "DoubleBuffered",
                BindingFlags.Instance | BindingFlags.NonPublic);
            prop?.SetValue(control, true, null);
        }

        public static Panel CreateSearchBoxHost(
            TextBox textBox,
            string placeholder,
            MusicBeeTheme theme,
            int width = 0)
        {
            textBox.BorderStyle = BorderStyle.None;
            textBox.Dock = DockStyle.Fill;
            textBox.BackColor = theme.Surface;
            textBox.ForeColor = theme.Foreground;
            textBox.Margin = new Padding(0);

            var host = new Panel
            {
                Height = 28,
                Padding = new Padding(8, 5, 8, 4),
                BackColor = theme.Surface
            };
            if (width > 0)
            {
                host.Width = width;
            }
            else
            {
                host.Dock = DockStyle.Top;
            }

            host.Controls.Add(textBox);
            host.Paint += (_, e) =>
            {
                Color border = textBox.Focused ? theme.Accent : theme.Border;
                using (var pen = new Pen(border, 1F))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, host.Width - 1, host.Height - 1);
                }
            };
            textBox.Enter += (_, _) => host.Invalidate();
            textBox.Leave += (_, _) => host.Invalidate();
            textBox.HandleCreated += (_, _) => SetCueBanner(textBox, placeholder);
            if (textBox.IsHandleCreated)
            {
                SetCueBanner(textBox, placeholder);
            }

            return host;
        }

        public static void SetCueBanner(TextBox textBox, string placeholder)
        {
            if (!textBox.IsHandleCreated || string.IsNullOrEmpty(placeholder))
            {
                return;
            }

            try
            {
                _ = SendMessage(textBox.Handle, EmSetCueBanner, (IntPtr)1, placeholder);
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(
            IntPtr hWnd,
            int msg,
            IntPtr wParam,
            string lParam);

        public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int diameter = Math.Max(2, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
            var path = new GraphicsPath();
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return path;
            }

            var arc = new Rectangle(bounds.Location, new Size(diameter, diameter));
            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Rectangle DrawPill(
            Graphics graphics,
            string text,
            Font font,
            Point location,
            int maxWidth,
            int height,
            Color fill,
            Color border,
            Color foreground,
            int radius = 9)
        {
            Size measured = TextRenderer.MeasureText(
                graphics,
                text,
                font,
                new Size(Math.Max(20, maxWidth), height),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int width = Math.Min(maxWidth, measured.Width + 14);
            var rect = new Rectangle(location.X, location.Y, Math.Max(20, width), height);
            SmoothingMode previous = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = CreateRoundedRect(rect, radius))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, 1F))
            {
                graphics.FillPath(brush, path);
                graphics.DrawPath(pen, path);
            }

            graphics.SmoothingMode = previous;
            TextRenderer.DrawText(
                graphics,
                text,
                font,
                rect,
                foreground,
                TextFormatFlags.HorizontalCenter
                    | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.SingleLine
                    | TextFormatFlags.NoPrefix);
            return rect;
        }

        public static void DrawRoundedRectBox(
            Graphics graphics,
            Rectangle rect,
            int radius,
            Color fill,
            Color border)
        {
            SmoothingMode previous = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = CreateRoundedRect(rect, radius))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, 1F))
            {
                graphics.FillPath(brush, path);
                graphics.DrawPath(pen, path);
            }

            graphics.SmoothingMode = previous;
        }

        public static void DrawCheckGlyph(
            Graphics graphics,
            Rectangle box,
            bool isChecked,
            bool indeterminate,
            MusicBeeTheme theme)
        {
            Color fill = isChecked || indeterminate ? theme.Accent : theme.Surface;
            Color border = isChecked || indeterminate ? theme.Accent : theme.Border;
            DrawRoundedRectBox(graphics, box, 3, fill, border);
            if (indeterminate)
            {
                using (var pen = new Pen(theme.AccentForeground, 2F))
                {
                    int y = box.Top + (box.Height / 2);
                    graphics.DrawLine(pen, box.Left + 3, y, box.Right - 3, y);
                }
            }
            else if (isChecked)
            {
                SmoothingMode previous = graphics.SmoothingMode;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(theme.AccentForeground, 1.8F))
                {
                    graphics.DrawLines(
                        pen,
                        new[]
                        {
                            new Point(box.Left + 3, box.Top + (box.Height / 2)),
                            new Point(box.Left + (box.Width / 2) - 1, box.Bottom - 3),
                            new Point(box.Right - 3, box.Top + 3)
                        });
                }

                graphics.SmoothingMode = previous;
            }
        }

        public static string FormatDuration(int? seconds)
        {
            if (!seconds.HasValue || seconds.Value < 0)
            {
                return string.Empty;
            }

            int total = seconds.Value;
            int hours = total / 3600;
            int mins = (total % 3600) / 60;
            int secs = total % 60;
            return hours > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, mins, secs)
                : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", mins, secs);
        }

        public static int ComputeMatchScore(string sourcePath, TrackDisplayInfo candidate)
        {
            string fileName = Path.GetFileNameWithoutExtension(sourcePath ?? string.Empty);
            HashSet<string> sourceTokens = Tokenize(fileName);
            return ComputeMatchScore(sourcePath ?? string.Empty, fileName, sourceTokens, candidate);
        }

        public static int ComputeMatchScore(
            string sourcePath,
            string sourceFileName,
            HashSet<string> sourceTokens,
            TrackDisplayInfo candidate)
        {
            if (sourceTokens.Count == 0)
            {
                return 0;
            }

            HashSet<string> candidateTokens = Tokenize(
                candidate.Title
                + " "
                + candidate.Artist
                + " "
                + candidate.Album
                + " "
                + Path.GetFileNameWithoutExtension(candidate.Url));
            if (candidateTokens.Count == 0)
            {
                return 0;
            }

            int overlap = 0;
            foreach (string token in sourceTokens)
            {
                if (candidateTokens.Contains(token))
                {
                    overlap++;
                }
            }

            int score = (overlap * 100) / Math.Max(1, sourceTokens.Count);
            if (!string.IsNullOrWhiteSpace(candidate.Title)
                && sourceFileName.IndexOf(candidate.Title, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 35;
            }

            if (!string.IsNullOrWhiteSpace(candidate.Artist)
                && sourcePath.IndexOf(candidate.Artist, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 20;
            }

            return score;
        }

        public static HashSet<string> Tokenize(string value)
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(value))
            {
                return tokens;
            }

            foreach (string raw in value.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                if (raw.Length >= 2 && !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    tokens.Add(raw);
                }
            }

            return tokens;
        }
    }
}
