using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    internal sealed class SyncResultsDialog : Form
    {
        private readonly MusicBeeTheme theme;
        private readonly HarnessBatchApplyResult result;
        private readonly Color bannerColor;

        public SyncResultsDialog(MusicBeeTheme theme, HarnessBatchApplyResult result)
        {
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
            this.result = result ?? throw new ArgumentNullException(nameof(result));
            bool hasFailures = result.FailedCount > 0;
            bool hasAttention = hasFailures || result.WasCancelled || result.NotStartedCount > 0
                || result.Items.Any(item => item.HasWarning);
            bannerColor = hasFailures
                ? this.theme.DangerColor
                : hasAttention
                    ? this.theme.WarningColor
                    : this.theme.SuccessColor;

            Text = hasFailures
                ? "Playlist Changes Need Attention"
                : result.WasCancelled
                    ? "Playlist Changes Cancelled"
                    : "Sync Complete";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(520, 420);
            Size = new Size(600, 520);
            ShowInTaskbar = false;

            BuildUi();
            this.theme.Apply(this);
            ApplyCustomStyling();
            this.theme.ApplyDarkTitleBar(this);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyDarkTitleBar(this);
        }

        private void BuildUi()
        {
            SuspendLayout();
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(18)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var banner = new Panel
            {
                Name = "StatusBanner",
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(14, 12, 14, 12),
                Margin = new Padding(0, 0, 0, 12)
            };
            int total = result.SucceededCount + result.FailedCount + result.NotStartedCount;
            var bannerTitle = new Label
            {
                Text = result.SucceededCount + " of " + Math.Max(total, result.SucceededCount) + " playlist(s) synced",
                Font = theme.SectionFont,
                AutoSize = true,
                Dock = DockStyle.Top
            };
            string detailLine = "Completed in "
                + result.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture) + "s"
                + (result.FailedCount > 0 ? " · " + result.FailedCount + " failed" : string.Empty)
                + (result.WasCancelled ? " · Cancelled" : string.Empty)
                + (result.NotStartedCount > 0 ? " · " + result.NotStartedCount + " not started" : string.Empty);
            var bannerSub = new Label
            {
                Name = "BannerSub",
                Text = detailLine,
                Font = theme.SmallFont,
                AutoSize = true,
                Dock = DockStyle.Top,
                Padding = new Padding(0, 3, 0, 0)
            };
            banner.Controls.Add(bannerSub);
            banner.Controls.Add(bannerTitle);
            root.Controls.Add(banner, 0, 0);

            if (result.Items.Count > 0)
            {
                var grid = new DataGridView
                {
                    Dock = DockStyle.Fill,
                    AutoGenerateColumns = false,
                    AllowUserToAddRows = false,
                    AllowUserToDeleteRows = false,
                    AllowUserToResizeRows = false,
                    ReadOnly = true,
                    RowHeadersVisible = false,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                    MultiSelect = false,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
                };
                grid.RowTemplate.Height = 36;
                grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = "Playlist",
                    HeaderText = "Playlist",
                    FillWeight = 38
                });
                grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = "Outcome",
                    HeaderText = "Outcome",
                    FillWeight = 46
                });
                grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = "Time",
                    HeaderText = "Time",
                    FillWeight = 16
                });
                foreach (HarnessPlaylistApplyItem item in result.Items)
                {
                    string prefix = !item.Succeeded ? "✕ " : item.HasWarning ? "⚠ " : "✓ ";
                    int idx = grid.Rows.Add(
                        item.DisplayName,
                        prefix + item.Outcome + (string.IsNullOrWhiteSpace(item.Details) ? string.Empty : " — " + item.Details),
                        item.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture) + "s");
                    grid.Rows[idx].Cells["Outcome"].ToolTipText = item.Details;
                    grid.Rows[idx].Tag = item;
                }

                grid.CellFormatting += (_, e) =>
                {
                    if (e.RowIndex >= 0
                        && grid.Rows[e.RowIndex].Tag is HarnessPlaylistApplyItem item
                        && grid.Columns[e.ColumnIndex].Name == "Outcome")
                    {
                        e.CellStyle.ForeColor = !item.Succeeded
                            ? theme.DangerColor
                            : item.HasWarning
                                ? theme.WarningColor
                                : theme.SuccessColor;
                    }
                };
                root.Controls.Add(grid, 0, 1);
            }
            else
            {
                var box = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    Dock = DockStyle.Fill,
                    Text = result.Summary
                };
                root.Controls.Add(box, 0, 1);
            }

            if (result.SyncedAnyPhoneChange)
            {
                var notePanel = new Panel
                {
                    Name = "NotePanel",
                    Dock = DockStyle.Top,
                    AutoSize = true,
                    Padding = new Padding(12, 8, 12, 8),
                    Margin = new Padding(0, 10, 0, 0)
                };
                var note = new Label
                {
                    Name = "NoteLabel",
                    Text = "Phone playlists were updated directly over ADB. Refresh playlists in shmemplay (or reopen it) to pick up changes.",
                    Font = theme.SmallFont,
                    AutoSize = true,
                    MaximumSize = new Size(540, 0),
                    Dock = DockStyle.Fill
                };
                notePanel.Controls.Add(note);
                root.Controls.Add(notePanel, 0, 2);
            }

            var quickLinks = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, 10, 0, 6)
            };
            if (!string.IsNullOrWhiteSpace(result.MusicBeeBackupPath) && Directory.Exists(result.MusicBeeBackupPath))
            {
                var openMbBackup = new Button
                {
                    Text = "Open MusicBee Backup",
                    AutoSize = true,
                    MinimumSize = new Size(150, 28),
                    Margin = new Padding(0, 0, 8, 0)
                };
                openMbBackup.Click += (_, _) => OpenPath(result.MusicBeeBackupPath!);
                quickLinks.Controls.Add(openMbBackup);
            }

            if (!string.IsNullOrWhiteSpace(result.PhoneBackupPath) && Directory.Exists(result.PhoneBackupPath))
            {
                var openPhoneBackup = new Button
                {
                    Text = "Open Phone Backup",
                    AutoSize = true,
                    MinimumSize = new Size(138, 28),
                    Margin = new Padding(0, 0, 8, 0)
                };
                openPhoneBackup.Click += (_, _) => OpenPath(result.PhoneBackupPath!);
                quickLinks.Controls.Add(openPhoneBackup);
            }

            if (!string.IsNullOrWhiteSpace(result.SyncLogPath) && File.Exists(result.SyncLogPath))
            {
                var openLog = new Button
                {
                    Text = "Open Sync Log",
                    AutoSize = true,
                    MinimumSize = new Size(116, 28),
                    Margin = new Padding(0)
                };
                openLog.Click += (_, _) => OpenPath(result.SyncLogPath!);
                quickLinks.Controls.Add(openLog);
            }

            root.Controls.Add(quickLinks, 0, 3);

            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 6, 0, 0)
            };
            var doneButton = new Button
            {
                Name = "DoneButton",
                Text = "Done",
                AutoSize = true,
                MinimumSize = new Size(92, 32),
                DialogResult = DialogResult.OK
            };
            footer.Controls.Add(doneButton);
            root.Controls.Add(footer, 0, 4);

            AcceptButton = doneButton;
            CancelButton = doneButton;
            Controls.Add(root);
            ResumeLayout();
        }

        private void ApplyCustomStyling()
        {
            BackColor = theme.Background;
            Control? banner = Controls.Find("StatusBanner", true).FirstOrDefault();
            if (banner != null)
            {
                Color fill = theme.SoftFill(bannerColor);
                Color border = theme.SoftBorder(bannerColor);
                banner.BackColor = fill;
                foreach (Control child in banner.Controls)
                {
                    child.BackColor = fill;
                    if (child.Name == "BannerSub")
                    {
                        child.ForeColor = bannerColor;
                    }
                }

                banner.Paint += (_, e) =>
                {
                    using (var pen = new Pen(border, 1F))
                    {
                        e.Graphics.DrawRectangle(pen, 0, 0, banner.Width - 1, banner.Height - 1);
                    }
                };
            }

            Control? notePanel = Controls.Find("NotePanel", true).FirstOrDefault();
            if (notePanel != null)
            {
                notePanel.BackColor = theme.SurfaceAlt;
                foreach (Control child in notePanel.Controls)
                {
                    child.BackColor = theme.SurfaceAlt;
                    child.ForeColor = theme.Muted;
                }

                notePanel.Paint += (_, e) =>
                {
                    using (var pen = new Pen(theme.SubtleBorder, 1F))
                    {
                        e.Graphics.DrawRectangle(pen, 0, 0, notePanel.Width - 1, notePanel.Height - 1);
                    }
                };
            }

            if (Controls.Find("DoneButton", true).FirstOrDefault() is Button done)
            {
                theme.StylePrimaryButton(done);
            }
        }

        private static void OpenPath(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    UseShellExecute = true
                });
            }
            catch (Exception)
            {
            }
        }
    }
}
