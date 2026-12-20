using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    internal sealed class SyncPlanSummaryItem
    {
        public SyncPlanSummaryItem(
            string displayName,
            string category,
            string detail,
            bool isDeletion,
            bool isAutoPlaylist)
        {
            DisplayName = displayName;
            Category = category;
            Detail = detail;
            IsDeletion = isDeletion;
            IsAutoPlaylist = isAutoPlaylist;
        }

        public string DisplayName { get; }
        public string Category { get; }
        public string Detail { get; }
        public bool IsDeletion { get; }
        public bool IsAutoPlaylist { get; }
    }

    internal sealed class ConfirmSyncDialog : Form
    {
        private readonly MusicBeeTheme theme;

        public ConfirmSyncDialog(
            MusicBeeTheme theme,
            string deviceName,
            IReadOnlyList<SyncPlanSummaryItem> items)
        {
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
            if (items == null)
            {
                throw new ArgumentNullException(nameof(items));
            }

            Text = "Confirm Sync Plan";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(460, 380);
            Size = new Size(540, Math.Min(640, 300 + (items.Count * 36)));
            ShowInTaskbar = false;

            BuildUi(deviceName, items);
            this.theme.Apply(this);
            ApplyCustomStyling(items.Any(item => item.IsDeletion));
            this.theme.ApplyDarkTitleBar(this);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyDarkTitleBar(this);
        }

        private void BuildUi(string deviceName, IReadOnlyList<SyncPlanSummaryItem> items)
        {
            SuspendLayout();
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(18)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var header = new Panel { Dock = DockStyle.Top, AutoSize = true };
            var title = new Label
            {
                Text = "Ready to sync " + items.Count + " playlist" + (items.Count == 1 ? "?" : "s?"),
                Font = theme.TitleFont,
                AutoSize = true,
                Dock = DockStyle.Top
            };
            var sub = new Label
            {
                Name = "SubLabel",
                Text = "Review the exact changes before writing to MusicBee and " + deviceName + ".",
                Font = theme.SmallFont,
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Top,
                Padding = new Padding(0, 4, 0, 12)
            };
            header.Controls.Add(sub);
            header.Controls.Add(title);
            root.Controls.Add(header, 0, 0);

            var scroll = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true
            };
            scroll.Resize += (_, _) =>
            {
                int width = Math.Max(260, scroll.ClientSize.Width - 10);
                foreach (Control child in scroll.Controls)
                {
                    child.Width = width;
                }
            };

            string[] categoryOrder = { "Push to Phone", "Import / Pull to MusicBee", "Custom Merge", "Deletions" };
            foreach (string category in categoryOrder)
            {
                List<SyncPlanSummaryItem> group = items
                    .Where(item => string.Equals(item.Category, category, StringComparison.Ordinal))
                    .ToList();
                if (group.Count == 0)
                {
                    continue;
                }

                scroll.Controls.Add(BuildSectionCard(category, group));
            }

            root.Controls.Add(scroll, 0, 1);

            var safetyCard = new Panel
            {
                Name = "SafetyCard",
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(12, 9, 12, 9),
                Margin = new Padding(0, 10, 0, 12)
            };
            var safetyText = new Label
            {
                Name = "SafetyText",
                Text = "Safe rollback enabled: Local backups of your MusicBee and Phone playlists are created first. "
                    + "If a later item fails, earlier successes stay intact and the failed item rolls back.",
                Font = theme.SmallFont,
                AutoSize = true,
                MaximumSize = new Size(470, 0),
                Dock = DockStyle.Fill
            };
            safetyCard.Controls.Add(safetyText);
            root.Controls.Add(safetyCard, 0, 2);

            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 4, 0, 0)
            };
            var confirmButton = new Button
            {
                Name = "ConfirmButton",
                Text = "Sync " + items.Count + " Playlist" + (items.Count == 1 ? string.Empty : "s"),
                AutoSize = true,
                MinimumSize = new Size(130, 32),
                DialogResult = DialogResult.OK,
                Margin = new Padding(0)
            };
            var cancelButton = new Button
            {
                Name = "CancelButton",
                Text = "Cancel",
                AutoSize = true,
                MinimumSize = new Size(84, 32),
                DialogResult = DialogResult.Cancel,
                Margin = new Padding(0, 0, 10, 0)
            };
            footer.Controls.Add(confirmButton);
            footer.Controls.Add(cancelButton);
            root.Controls.Add(footer, 0, 3);

            AcceptButton = confirmButton;
            CancelButton = cancelButton;
            Controls.Add(root);
            ResumeLayout();
        }

        private Panel BuildSectionCard(string category, List<SyncPlanSummaryItem> group)
        {
            bool isDeletion = string.Equals(category, "Deletions", StringComparison.Ordinal);
            var card = new Panel
            {
                Name = isDeletion ? "DeletionCard" : "SectionCard",
                Width = 480,
                AutoSize = true,
                Padding = new Padding(12, 10, 12, 10),
                Margin = new Padding(0, 0, 0, 10)
            };
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58F));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));

            var heading = new Label
            {
                Name = isDeletion ? "DeletionHeader" : "SectionHeader",
                Text = category.ToUpperInvariant() + " (" + group.Count + ")",
                Font = theme.SmallBoldFont,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            table.Controls.Add(heading, 0, 0);
            table.SetColumnSpan(heading, 2);

            for (int i = 0; i < group.Count; i++)
            {
                SyncPlanSummaryItem item = group[i];
                var nameLabel = new Label
                {
                    Text = item.DisplayName + (item.IsAutoPlaylist ? "  [AUTO]" : string.Empty),
                    Font = theme.BoldFont,
                    AutoSize = true,
                    UseMnemonic = false,
                    Margin = new Padding(0, 4, 8, 4)
                };
                var detailLabel = new Label
                {
                    Name = isDeletion ? "DeletionDetail" : "SectionDetail",
                    Text = item.Detail,
                    Font = theme.SmallFont,
                    AutoSize = true,
                    Anchor = AnchorStyles.Right,
                    Margin = new Padding(0, 5, 0, 4)
                };
                table.Controls.Add(nameLabel, 0, i + 1);
                table.Controls.Add(detailLabel, 1, i + 1);
            }

            card.Controls.Add(table);
            return card;
        }

        private void ApplyCustomStyling(bool hasDeletions)
        {
            BackColor = theme.Background;
            foreach (Control c in Controls.Find("SubLabel", true))
            {
                c.ForeColor = theme.Muted;
            }

            StyleCards("SectionCard", theme.Surface, theme.SubtleBorder);
            StyleCards("DeletionCard", theme.DangerSurface, theme.SoftBorder(theme.DangerColor));
            StyleCards("SafetyCard", theme.SurfaceAlt, theme.SubtleBorder);

            foreach (Control c in Controls.Find("SectionHeader", true))
            {
                c.ForeColor = theme.Muted;
            }

            foreach (Control c in Controls.Find("SectionDetail", true))
            {
                c.ForeColor = theme.Muted;
            }

            foreach (Control c in Controls.Find("DeletionHeader", true))
            {
                c.ForeColor = theme.DangerColor;
            }

            foreach (Control c in Controls.Find("DeletionDetail", true))
            {
                c.ForeColor = theme.DangerColor;
                c.Font = theme.SmallBoldFont;
            }

            foreach (Control c in Controls.Find("SafetyText", true))
            {
                c.ForeColor = theme.Muted;
            }

            if (Controls.Find("ConfirmButton", true).FirstOrDefault() is Button confirmButton)
            {
                if (hasDeletions)
                {
                    theme.StyleSemanticButton(confirmButton, theme.DangerColor);
                }
                else
                {
                    theme.StylePrimaryButton(confirmButton);
                }
            }

            if (Controls.Find("CancelButton", true).FirstOrDefault() is Button cancelButton)
            {
                theme.StyleGhostButton(cancelButton, subtleBorder: true);
            }
        }

        private void StyleCards(string name, Color fill, Color border)
        {
            foreach (Control card in Controls.Find(name, true))
            {
                SetBackColorRecursive(card, fill);
                card.Paint += (_, e) =>
                {
                    using (var pen = new Pen(border, 1F))
                    {
                        e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
                    }
                };
            }
        }

        private static void SetBackColorRecursive(Control control, Color color)
        {
            control.BackColor = color;
            foreach (Control child in control.Controls)
            {
                SetBackColorRecursive(child, color);
            }
        }
    }
}
