using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Settings;

namespace MusicBeePlugin
{
    internal sealed class HistoryAndMatchesDialog : Form
    {
        private readonly PlaylistSyncController controller;
        private readonly MusicBeeTheme theme;
        private readonly Button historyTabButton = new Button();
        private readonly Button matchesTabButton = new Button();
        private readonly Button pairingsTabButton = new Button();
        private readonly Panel contentHost = new Panel();
        private readonly Panel historyPage = new Panel();
        private readonly Panel matchesPage = new Panel();
        private readonly Panel pairingsPage = new Panel();
        private readonly DataGridView historyGrid = new DataGridView();
        private readonly DataGridView matchesGrid = new DataGridView();
        private readonly DataGridView pairingsGrid = new DataGridView();
        private readonly TextBox matchFilterBox = new TextBox();
        private readonly Button removeMatchButton = new Button();
        private readonly Button removePairingButton = new Button();

        public HistoryAndMatchesDialog(
            PlaylistSyncController controller,
            MusicBeeTheme theme)
        {
            this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));

            Text = "History, Saved Matches & Pairings";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(680, 480);
            Size = new Size(860, 580);
            ShowInTaskbar = false;

            BuildUi();
            this.theme.Apply(this);
            ApplyCustomStyling();
            this.theme.ApplyDarkTitleBar(this);

            LoadHistory();
            LoadMatches();
            LoadPairings();
            ShowPage(historyPage);
        }

        public bool ModifiedSavedState { get; private set; }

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
                RowCount = 3,
                Padding = new Padding(16)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var tabs = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, 0, 0, 10)
            };
            historyTabButton.Text = "Sync History";
            historyTabButton.AutoSize = true;
            historyTabButton.MinimumSize = new Size(110, 28);
            historyTabButton.Margin = new Padding(0, 0, 6, 0);
            historyTabButton.Click += (_, _) => ShowPage(historyPage);

            matchesTabButton.Text = "Saved Track Matches";
            matchesTabButton.AutoSize = true;
            matchesTabButton.MinimumSize = new Size(145, 28);
            matchesTabButton.Margin = new Padding(0, 0, 6, 0);
            matchesTabButton.Click += (_, _) => ShowPage(matchesPage);

            pairingsTabButton.Text = "Manual Playlist Pairings";
            pairingsTabButton.AutoSize = true;
            pairingsTabButton.MinimumSize = new Size(160, 28);
            pairingsTabButton.Margin = new Padding(0);
            pairingsTabButton.Click += (_, _) => ShowPage(pairingsPage);

            tabs.Controls.Add(historyTabButton);
            tabs.Controls.Add(matchesTabButton);
            tabs.Controls.Add(pairingsTabButton);
            root.Controls.Add(tabs, 0, 0);

            contentHost.Dock = DockStyle.Fill;
            BuildHistoryPage();
            BuildMatchesPage();
            BuildPairingsPage();
            contentHost.Controls.Add(historyPage);
            contentHost.Controls.Add(matchesPage);
            contentHost.Controls.Add(pairingsPage);
            root.Controls.Add(contentHost, 0, 1);

            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                ColumnCount = 2,
                Padding = new Padding(0, 12, 0, 0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var openLogsButton = new Button
            {
                Name = "OpenLogsButton",
                Text = "Open Sync Logs Folder",
                AutoSize = true,
                MinimumSize = new Size(155, 30)
            };
            openLogsButton.Click += (_, _) =>
            {
                try
                {
                    Directory.CreateDirectory(controller.SyncLogDirectory);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = controller.SyncLogDirectory,
                        UseShellExecute = true
                    });
                }
                catch (Exception)
                {
                }
            };
            var closeButton = new Button
            {
                Name = "CloseButton",
                Text = "Close",
                AutoSize = true,
                MinimumSize = new Size(84, 30),
                DialogResult = DialogResult.OK
            };
            footer.Controls.Add(openLogsButton, 0, 0);
            footer.Controls.Add(closeButton, 1, 0);
            root.Controls.Add(footer, 0, 2);

            AcceptButton = closeButton;
            CancelButton = closeButton;
            Controls.Add(root);
            ResumeLayout();
        }

        private void BuildHistoryPage()
        {
            historyPage.Dock = DockStyle.Fill;
            historyGrid.Dock = DockStyle.Fill;
            historyGrid.AutoGenerateColumns = false;
            historyGrid.AllowUserToAddRows = false;
            historyGrid.AllowUserToDeleteRows = false;
            historyGrid.AllowUserToResizeRows = false;
            historyGrid.ReadOnly = true;
            historyGrid.RowHeadersVisible = false;
            historyGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            historyGrid.MultiSelect = false;
            historyGrid.RowTemplate.Height = 30;
            historyGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "When",
                HeaderText = "Timestamp",
                FillWeight = 20
            });
            historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Playlist",
                HeaderText = "Playlist",
                FillWeight = 24
            });
            historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Status",
                HeaderText = "Status",
                FillWeight = 16
            });
            historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Details",
                HeaderText = "Details",
                FillWeight = 40
            });
            historyGrid.CellFormatting += (_, e) =>
            {
                if (e.RowIndex >= 0 && historyGrid.Columns[e.ColumnIndex].Name == "Status")
                {
                    string status = Convert.ToString(e.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                    e.CellStyle.ForeColor = status.Equals("completed", StringComparison.OrdinalIgnoreCase)
                        ? theme.SuccessColor
                        : status.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0
                            ? theme.DangerColor
                            : theme.WarningColor;
                }
            };
            historyPage.Controls.Add(historyGrid);
        }

        private void BuildMatchesPage()
        {
            matchesPage.Dock = DockStyle.Fill;
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                Padding = new Padding(0, 0, 0, 8)
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            matchFilterBox.Dock = DockStyle.Fill;
            matchFilterBox.AccessibleName = "Filter saved track matches";
            matchFilterBox.TextChanged += (_, _) => LoadMatches();
            removeMatchButton.Text = "Remove Selected Match";
            removeMatchButton.AutoSize = true;
            removeMatchButton.MinimumSize = new Size(165, 28);
            removeMatchButton.Margin = new Padding(8, 0, 0, 0);
            removeMatchButton.Enabled = false;
            removeMatchButton.Click += (_, _) => RemoveSelectedMatch();
            bar.Controls.Add(matchFilterBox, 0, 0);
            bar.Controls.Add(removeMatchButton, 1, 0);

            matchesGrid.Dock = DockStyle.Fill;
            matchesGrid.AutoGenerateColumns = false;
            matchesGrid.AllowUserToAddRows = false;
            matchesGrid.AllowUserToDeleteRows = false;
            matchesGrid.AllowUserToResizeRows = false;
            matchesGrid.ReadOnly = true;
            matchesGrid.RowHeadersVisible = false;
            matchesGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            matchesGrid.MultiSelect = false;
            matchesGrid.RowTemplate.Height = 30;
            matchesGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            matchesGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "PhonePath",
                HeaderText = "Phone Path",
                FillWeight = 48
            });
            matchesGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicBeeTrack",
                HeaderText = "Matched MusicBee Track",
                FillWeight = 52
            });
            matchesGrid.SelectionChanged += (_, _) =>
                removeMatchButton.Enabled = matchesGrid.CurrentRow?.Tag is string;

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(matchesGrid, 0, 1);
            matchesPage.Controls.Add(layout);
        }

        private void BuildPairingsPage()
        {
            pairingsPage.Dock = DockStyle.Fill;
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 0, 0, 8)
            };
            removePairingButton.Text = "Remove Selected Pairing";
            removePairingButton.AutoSize = true;
            removePairingButton.MinimumSize = new Size(170, 28);
            removePairingButton.Enabled = false;
            removePairingButton.Click += (_, _) => RemoveSelectedPairing();
            bar.Controls.Add(removePairingButton);

            pairingsGrid.Dock = DockStyle.Fill;
            pairingsGrid.AutoGenerateColumns = false;
            pairingsGrid.AllowUserToAddRows = false;
            pairingsGrid.AllowUserToDeleteRows = false;
            pairingsGrid.AllowUserToResizeRows = false;
            pairingsGrid.ReadOnly = true;
            pairingsGrid.RowHeadersVisible = false;
            pairingsGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            pairingsGrid.MultiSelect = false;
            pairingsGrid.RowTemplate.Height = 30;
            pairingsGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            pairingsGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicBee",
                HeaderText = "MusicBee Playlist",
                FillWeight = 50
            });
            pairingsGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Phone",
                HeaderText = "Phone Playlist File",
                FillWeight = 50
            });
            pairingsGrid.SelectionChanged += (_, _) =>
                removePairingButton.Enabled = pairingsGrid.CurrentRow?.Tag is string;

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(pairingsGrid, 0, 1);
            pairingsPage.Controls.Add(layout);
        }

        private void ApplyCustomStyling()
        {
            BackColor = theme.Background;
            theme.StyleSemanticButton(removeMatchButton, theme.DangerColor);
            theme.StyleSemanticButton(removePairingButton, theme.DangerColor);
            if (Controls.Find("OpenLogsButton", true).FirstOrDefault() is Button openLogs)
            {
                theme.StyleGhostButton(openLogs, subtleBorder: true);
            }
        }

        private void ShowPage(Control page)
        {
            historyPage.Visible = page == historyPage;
            matchesPage.Visible = page == matchesPage;
            pairingsPage.Visible = page == pairingsPage;
            page.BringToFront();
            theme.StyleSegmentedButton(historyTabButton, page == historyPage);
            theme.StyleSegmentedButton(matchesTabButton, page == matchesPage);
            theme.StyleSegmentedButton(pairingsTabButton, page == pairingsPage);
        }

        private void LoadHistory()
        {
            historyGrid.Rows.Clear();
            IReadOnlyList<SynchronizationHistoryListItem> items;
            try
            {
                items = controller.ReadHistory(150);
            }
            catch (Exception exception)
            {
                historyGrid.Rows.Add(
                    DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture),
                    "(history error)",
                    "failed",
                    "Could not read sync history database: " + exception.Message);
                historyTabButton.Text = "Sync History (Error)";
                return;
            }

            foreach (SynchronizationHistoryListItem item in items)
            {
                DateTimeOffset localTime = (item.CompletedUtc ?? item.StartedUtc).ToLocalTime();
                historyGrid.Rows.Add(
                    localTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture),
                    item.PlaylistId ?? "(unknown)",
                    item.Status,
                    item.Details ?? string.Empty);
            }

            historyTabButton.Text = "Sync History (" + items.Count + ")";
        }

        private void LoadMatches()
        {
            matchesGrid.Rows.Clear();
            IReadOnlyDictionary<string, string> matches = controller.GetManualMatches();
            string filter = matchFilterBox.Text.Trim();
            foreach (KeyValuePair<string, string> pair in matches.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            {
                string displayTrack = controller.TrackMetadata.TryGetValue(pair.Value, out TrackDisplayInfo? info)
                    ? info.DisplayTitle + "  (" + Path.GetFileName(pair.Value) + ")"
                    : pair.Value;
                if (filter.Length > 0
                    && pair.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && displayTrack.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                int idx = matchesGrid.Rows.Add(pair.Key, displayTrack);
                matchesGrid.Rows[idx].Tag = pair.Key;
                matchesGrid.Rows[idx].Cells["MusicBeeTrack"].ToolTipText = pair.Value;
            }

            matchesTabButton.Text = "Saved Track Matches (" + matches.Count + ")";
            removeMatchButton.Enabled = matchesGrid.CurrentRow?.Tag is string;
        }

        private void LoadPairings()
        {
            pairingsGrid.Rows.Clear();
            List<PlaylistAssociation> explicitPairings = controller.Settings.PlaylistAssociations
                .Where(item => item.IsExplicitCorrection)
                .ToList();
            foreach (PlaylistAssociation association in explicitPairings)
            {
                string mbName = string.IsNullOrWhiteSpace(association.MusicBeePlaylistName)
                    ? association.PlaylistId
                    : association.MusicBeePlaylistName;
                int idx = pairingsGrid.Rows.Add(mbName, association.PhoneBackingName);
                pairingsGrid.Rows[idx].Tag = string.IsNullOrWhiteSpace(association.MusicBeePlaylistId)
                    ? association.PlaylistId
                    : association.MusicBeePlaylistId;
            }

            pairingsTabButton.Text = "Manual Pairings (" + explicitPairings.Count + ")";
            removePairingButton.Enabled = pairingsGrid.CurrentRow?.Tag is string;
        }

        private void RemoveSelectedMatch()
        {
            if (!(matchesGrid.CurrentRow?.Tag is string phonePath))
            {
                return;
            }

            if (controller.RemoveManualMatch(phonePath))
            {
                ModifiedSavedState = true;
                LoadMatches();
            }
        }

        private void RemoveSelectedPairing()
        {
            if (!(pairingsGrid.CurrentRow?.Tag is string musicBeeId))
            {
                return;
            }

            if (controller.RemoveExplicitPairing(musicBeeId))
            {
                ModifiedSavedState = true;
                LoadPairings();
            }
        }
    }
}
