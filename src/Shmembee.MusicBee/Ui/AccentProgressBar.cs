using System;
using System.Drawing;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    internal sealed class AccentProgressBar : Control
    {
        private readonly MusicBeeTheme theme;
        private int percentage;

        public AccentProgressBar(MusicBeeTheme theme)
        {
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw,
                true);
            Height = 4;
            Dock = DockStyle.Top;
        }

        public int Percentage
        {
            get => percentage;
            set
            {
                int clamped = Math.Max(0, Math.Min(100, value));
                if (clamped != percentage)
                {
                    percentage = clamped;
                    Invalidate();
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var trackBrush = new SolidBrush(theme.SubtleBorder))
            {
                e.Graphics.FillRectangle(trackBrush, ClientRectangle);
            }

            if (percentage <= 0 || Width <= 0)
            {
                return;
            }

            int fillWidth = Math.Max(2, (int)Math.Round(Width * (percentage / 100.0)));
            using (var fillBrush = new SolidBrush(theme.Accent))
            {
                e.Graphics.FillRectangle(fillBrush, 0, 0, fillWidth, Height);
            }
        }
    }
}
