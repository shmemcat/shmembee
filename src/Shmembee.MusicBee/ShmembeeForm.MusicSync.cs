using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Shmembee.Application.AudioSync;
using Shmembee.Core.AudioSync;

namespace MusicBeePlugin
{
    internal sealed partial class ShmembeeForm
    {
        private enum WorkspaceTabMode
        {
            Music,
            Playlists
        }

        private enum MusicFilterMode
        {
            All,
            Added,
            Updated,
            Moved,
            Removed
        }

        // Top-level 2-tab workspace navigation
        private readonly Panel workspaceTabBar = new Panel();
        private readonly Button workspaceMusicTabButton = new Button();
        private readonly Button workspacePlaylistsTabButton = new Button();
        private readonly Label workspaceMetaLabel = new Label();
        private readonly Panel workspaceHost = new Panel();

        // Music Library tab controls
        private readonly Panel musicWorkspacePanel = new Panel();
        private readonly Panel baselineAdoptionBanner = new Panel();
        private readonly Label baselineAdoptionLabel = new Label();
        private readonly Button adoptBaselineButton = new Button();
        private readonly Label musicStatAddedLabel = new Label();
        private readonly Label musicStatUpdatedLabel = new Label();
        private readonly Label musicStatMovedLabel = new Label();
        private readonly Label musicStatRemovedLabel = new Label();
        private readonly Button musicChipAllButton = new Button();
        private readonly Button musicChipAddedButton = new Button();
        private readonly Button musicChipUpdatedButton = new Button();
        private readonly Button musicChipMovedButton = new Button();
        private readonly Button musicChipRemovedButton = new Button();
        private readonly TextBox musicSearchBox = new TextBox();
        private readonly Panel musicSearchHost;
        private readonly CheckBox musicShowPathsCheck = new CheckBox();
        private readonly Button musicCheckAllButton = new Button();
        private readonly Button musicUncheckRemovalsButton = new Button();
        private readonly DataGridView musicSyncGrid = new DataGridView();
        private readonly Label musicFooterInfoLabel = new Label();
        private readonly System.Windows.Forms.Timer musicSearchTimer = new System.Windows.Forms.Timer { Interval = 120 };

        // Additional unified footer action buttons (Idea #3)
        private readonly Button syncMusicButton = new Button();
        private readonly Button syncAllUnifiedButton = new Button();

        // Music tab state
        private WorkspaceTabMode activeWorkspaceTab = WorkspaceTabMode.Music;
        private MusicFilterMode activeMusicFilter = MusicFilterMode.All;
        private AudioSyncPlan? currentMusicPlan;
        private readonly HashSet<string> checkedMusicItemIds = new HashSet<string>(StringComparer.Ordinal);
        private List<AudioSyncItem> visibleMusicItems = new List<AudioSyncItem>();
        private bool pendingMusicSelectionDirty;

        private Panel BuildWorkspaceTabBar()
        {
            workspaceTabBar.Name = "WorkspaceTabBar";
            workspaceTabBar.Dock = DockStyle.Top;
            workspaceTabBar.Height = 38;
            workspaceTabBar.Padding = new Padding(14, 4, 14, 4);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            var tabs = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0)
            };

            workspaceMusicTabButton.Text = "Music Library";
            workspaceMusicTabButton.AutoSize = true;
            workspaceMusicTabButton.MinimumSize = new Size(136, 28);
            workspaceMusicTabButton.Margin = new Padding(0, 0, 6, 0);
            workspaceMusicTabButton.Click += (_, _) => SwitchWorkspaceTab(WorkspaceTabMode.Music);

            workspacePlaylistsTabButton.Text = "Playlists";
            workspacePlaylistsTabButton.AutoSize = true;
            workspacePlaylistsTabButton.MinimumSize = new Size(124, 28);
            workspacePlaylistsTabButton.Margin = new Padding(0);
            workspacePlaylistsTabButton.Click += (_, _) => SwitchWorkspaceTab(WorkspaceTabMode.Playlists);

            tabs.Controls.Add(workspaceMusicTabButton);
            tabs.Controls.Add(workspacePlaylistsTabButton);

            workspaceMetaLabel.Text = "Artwork target: ≤"
                + controller.Settings.EffectiveMaxEmbeddedArtworkPixels + "px";
            workspaceMetaLabel.Font = theme.SmallFont;
            workspaceMetaLabel.AutoSize = true;
            workspaceMetaLabel.Anchor = AnchorStyles.Right;
            workspaceMetaLabel.Margin = new Padding(8, 6, 0, 0);

            layout.Controls.Add(tabs, 0, 0);
            layout.Controls.Add(workspaceMetaLabel, 1, 0);
            workspaceTabBar.Controls.Add(layout);
            return workspaceTabBar;
        }

        private Panel BuildWorkspaceHost()
        {
            workspaceHost.Dock = DockStyle.Fill;
            workspaceHost.Padding = new Padding(0);

            BuildMusicWorkspace();
            SplitContainer playlistSplit = BuildSplitWorkspace();

            musicWorkspacePanel.Dock = DockStyle.Fill;
            playlistSplit.Dock = DockStyle.Fill;

            workspaceHost.Controls.Add(playlistSplit);
            workspaceHost.Controls.Add(musicWorkspacePanel);

            ApplyWorkspaceTabVisibility();
            return workspaceHost;
        }

        private void BuildMusicWorkspace()
        {
            musicWorkspacePanel.Name = "MusicWorkspacePanel";
            musicWorkspacePanel.Padding = new Padding(14, 10, 14, 8);

            // First-run baseline adoption banner (hidden when not applicable)
            baselineAdoptionBanner.Name = "BaselineAdoptionBanner";
            baselineAdoptionBanner.Dock = DockStyle.Top;
            baselineAdoptionBanner.Height = 40;
            baselineAdoptionBanner.Padding = new Padding(12, 6, 12, 6);
            baselineAdoptionBanner.Visible = false;

            var adoptionRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                Margin = new Padding(0)
            };
            adoptionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            adoptionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            baselineAdoptionLabel.AutoSize = true;
            baselineAdoptionLabel.Font = theme.SmallBoldFont;
            baselineAdoptionLabel.Anchor = AnchorStyles.Left;

            adoptBaselineButton.Text = "Adopt Baseline (0 B)";
            adoptBaselineButton.AutoSize = true;
            adoptBaselineButton.MinimumSize = new Size(138, 26);
            adoptBaselineButton.Margin = new Padding(8, 0, 0, 0);
            adoptBaselineButton.Click += (_, _) => SafeRunAsync(AdoptBaselineNowAsync);

            adoptionRow.Controls.Add(baselineAdoptionLabel, 0, 0);
            adoptionRow.Controls.Add(adoptBaselineButton, 1, 0);
            baselineAdoptionBanner.Controls.Add(adoptionRow);

            // Metric strip
            var statsStrip = new TableLayoutPanel
            {
                Name = "MusicStatsStrip",
                Dock = DockStyle.Top,
                Height = 52,
                ColumnCount = 4,
                Padding = new Padding(0, 4, 0, 8),
                Margin = new Padding(0)
            };
            for (int i = 0; i < 4; i++)
            {
                statsStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
            }

            statsStrip.Controls.Add(CreateMusicStatCard("New Tracks", musicStatAddedLabel, new Padding(0, 0, 6, 0)), 0, 0);
            statsStrip.Controls.Add(CreateMusicStatCard("Updated", musicStatUpdatedLabel, new Padding(3, 0, 3, 0)), 1, 0);
            statsStrip.Controls.Add(CreateMusicStatCard("Renamed / Moved", musicStatMovedLabel, new Padding(3, 0, 3, 0)), 2, 0);
            statsStrip.Controls.Add(CreateMusicStatCard("Removed on PC", musicStatRemovedLabel, new Padding(6, 0, 0, 0)), 3, 0);

            // Filter chips + Search + Bulk controls
            var filterBar = new TableLayoutPanel
            {
                Name = "MusicFilterBar",
                Dock = DockStyle.Top,
                Height = 36,
                ColumnCount = 2,
                Padding = new Padding(0, 2, 0, 6),
                Margin = new Padding(0)
            };
            filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var chipFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                Margin = new Padding(0)
            };
            ConfigureMusicChip(musicChipAllButton, "All", MusicFilterMode.All);
            ConfigureMusicChip(musicChipAddedButton, "+ Added", MusicFilterMode.Added);
            ConfigureMusicChip(musicChipUpdatedButton, "~ Updated", MusicFilterMode.Updated);
            ConfigureMusicChip(musicChipMovedButton, "→ Moved", MusicFilterMode.Moved);
            ConfigureMusicChip(musicChipRemovedButton, "− Removed", MusicFilterMode.Removed);
            chipFlow.Controls.Add(musicChipAllButton);
            chipFlow.Controls.Add(musicChipAddedButton);
            chipFlow.Controls.Add(musicChipUpdatedButton);
            chipFlow.Controls.Add(musicChipMovedButton);
            chipFlow.Controls.Add(musicChipRemovedButton);

            var rightControls = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(8, 0, 0, 0)
            };
            musicSearchBox.AccessibleName = "Filter music sync items";
            musicSearchBox.TextChanged += (_, _) =>
            {
                musicSearchTimer.Stop();
                musicSearchTimer.Start();
            };
            musicSearchHost.Margin = new Padding(0, 0, 8, 0);

            musicShowPathsCheck.Text = "Paths";
            musicShowPathsCheck.AutoSize = true;
            musicShowPathsCheck.Checked = true;
            musicShowPathsCheck.Margin = new Padding(0, 5, 8, 0);
            musicShowPathsCheck.CheckedChanged += (_, _) => RenderMusicGrid();

            musicCheckAllButton.Text = "Check Visible";
            musicCheckAllButton.AutoSize = true;
            musicCheckAllButton.MinimumSize = new Size(104, 26);
            musicCheckAllButton.Margin = new Padding(0, 0, 5, 0);
            musicCheckAllButton.Click += (_, _) => ToggleVisibleMusicItems();

            musicUncheckRemovalsButton.Text = "Skip Removals";
            musicUncheckRemovalsButton.AutoSize = true;
            musicUncheckRemovalsButton.MinimumSize = new Size(98, 26);
            musicUncheckRemovalsButton.Margin = new Padding(0);
            musicUncheckRemovalsButton.Click += (_, _) => UncheckAllMusicRemovals();

            rightControls.Controls.Add(musicSearchHost);
            rightControls.Controls.Add(musicShowPathsCheck);
            rightControls.Controls.Add(musicCheckAllButton);
            rightControls.Controls.Add(musicUncheckRemovalsButton);

            filterBar.Controls.Add(chipFlow, 0, 0);
            filterBar.Controls.Add(rightControls, 1, 0);

            ConfigureMusicSyncGrid();

            musicFooterInfoLabel.Dock = DockStyle.Bottom;
            musicFooterInfoLabel.Height = 22;
            musicFooterInfoLabel.Font = theme.SmallFont;
            musicFooterInfoLabel.Padding = new Padding(2, 4, 2, 0);
            musicFooterInfoLabel.Text = "Scan phone to inspect MusicBee audio library parity.";

            // WinForms dock order: Fill first, Bottom next, Top in reverse visual order.
            musicWorkspacePanel.Controls.Add(musicSyncGrid);
            musicWorkspacePanel.Controls.Add(musicFooterInfoLabel);
            musicWorkspacePanel.Controls.Add(filterBar);
            musicWorkspacePanel.Controls.Add(statsStrip);
            musicWorkspacePanel.Controls.Add(baselineAdoptionBanner);
        }

        private Panel CreateMusicStatCard(string title, Label valueLabel, Padding margin)
        {
            var card = new Panel
            {
                Name = "MusicStatCard",
                Dock = DockStyle.Fill,
                Margin = margin,
                Padding = new Padding(10, 4, 10, 4)
            };

            var titleLabel = new Label
            {
                Name = "MusicStatTitle",
                Text = title,
                Font = theme.SmallFont,
                Dock = DockStyle.Top,
                AutoSize = true
            };

            valueLabel.Text = "0";
            valueLabel.Font = theme.BoldFont;
            valueLabel.Dock = DockStyle.Fill;
            valueLabel.AutoSize = false;
            valueLabel.TextAlign = ContentAlignment.MiddleLeft;

            card.Controls.Add(valueLabel);
            card.Controls.Add(titleLabel);
            return card;
        }

        private void ConfigureMusicChip(Button chip, string text, MusicFilterMode mode)
        {
            chip.Text = text;
            chip.AutoSize = true;
            chip.MinimumSize = new Size(64, 26);
            chip.Margin = new Padding(0, 0, 4, 0);
            chip.Click += (_, _) =>
            {
                activeMusicFilter = mode;
                RenderMusicGrid();
            };
        }

        private void ConfigureMusicSyncGrid()
        {
            musicSyncGrid.Dock = DockStyle.Fill;
            musicSyncGrid.AutoGenerateColumns = false;
            musicSyncGrid.AllowUserToAddRows = false;
            musicSyncGrid.AllowUserToDeleteRows = false;
            musicSyncGrid.AllowUserToResizeRows = false;
            musicSyncGrid.RowHeadersVisible = false;
            musicSyncGrid.ReadOnly = true;
            musicSyncGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            musicSyncGrid.MultiSelect = false;
            musicSyncGrid.RowTemplate.Height = 38;
            musicSyncGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

            musicSyncGrid.Columns.Add(new DataGridViewCheckBoxColumn
            {
                Name = "MusicInclude",
                HeaderText = "Sync",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 44,
                ReadOnly = true
            });
            var trackColumn = new DataGridViewTextBoxColumn
            {
                Name = "MusicTrack",
                HeaderText = "Track & Target Phone Path",
                FillWeight = 58,
                ReadOnly = true
            };
            trackColumn.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            musicSyncGrid.Columns.Add(trackColumn);
            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicAction",
                HeaderText = "Action",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 96,
                ReadOnly = true
            });
            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicDetail",
                HeaderText = "Reason / Pipeline",
                FillWeight = 28,
                ReadOnly = true
            });
            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicSize",
                HeaderText = "Size",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 86,
                ReadOnly = true
            });

            musicSyncGrid.CellClick += MusicSyncGridCellClick;
            musicSyncGrid.KeyDown += MusicSyncGridKeyDown;
            musicSyncGrid.CellPainting += MusicSyncGridCellPainting;
        }

        private void MusicSyncGridCellClick(object? sender, DataGridViewCellEventArgs e)
        {
            if (busy || e.RowIndex < 0 || e.RowIndex >= visibleMusicItems.Count || e.ColumnIndex != 0)
            {
                return;
            }

            ToggleMusicGridRow(e.RowIndex);
        }

        private void MusicSyncGridKeyDown(object? sender, KeyEventArgs e)
        {
            if (busy || e.KeyCode != Keys.Space || musicSyncGrid.CurrentRow == null)
            {
                return;
            }

            int rowIndex = musicSyncGrid.CurrentRow.Index;
            if (rowIndex >= 0 && rowIndex < visibleMusicItems.Count)
            {
                ToggleMusicGridRow(rowIndex);
                e.Handled = true;
            }
        }

        private void ToggleMusicGridRow(int rowIndex)
        {
            AudioSyncItem item = visibleMusicItems[rowIndex];
            if (checkedMusicItemIds.Contains(item.ItemId))
            {
                checkedMusicItemIds.Remove(item.ItemId);
            }
            else
            {
                checkedMusicItemIds.Add(item.ItemId);
            }

            musicSyncGrid.Rows[rowIndex].Cells[0].Value = checkedMusicItemIds.Contains(item.ItemId);
            OnMusicSelectionChanged();
        }

        private void MusicSyncGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= visibleMusicItems.Count)
            {
                return;
            }

            if (e.ColumnIndex == 2)
            {
                e.PaintBackground(e.CellBounds, (e.State & DataGridViewElementStates.Selected) != 0);
                AudioSyncItem item = visibleMusicItems[e.RowIndex];
                Color accent = GetMusicActionColor(item.Action);
                string label = GetMusicActionLabel(item.Action);
                ShmembeeDrawing.DrawPill(
                    e.Graphics,
                    label,
                    theme.SmallBoldFont,
                    new Point(e.CellBounds.X + 6, e.CellBounds.Y + Math.Max(2, (e.CellBounds.Height - 20) / 2)),
                    Math.Max(24, e.CellBounds.Width - 12),
                    20,
                    theme.SoftFill(accent),
                    theme.SoftBorder(accent),
                    accent);
                e.Handled = true;
            }
        }

        private Color GetMusicActionColor(AudioSyncActionKind action) =>
            action switch
            {
                AudioSyncActionKind.Added => theme.SuccessColor,
                AudioSyncActionKind.Updated => theme.Accent,
                AudioSyncActionKind.Moved => theme.WarningColor,
                AudioSyncActionKind.Removed => theme.DangerColor,
                _ => theme.Muted
            };

        private static string GetMusicActionLabel(AudioSyncActionKind action) =>
            action switch
            {
                AudioSyncActionKind.Added => "+ Added",
                AudioSyncActionKind.Updated => "~ Updated",
                AudioSyncActionKind.Moved => "→ Moved",
                AudioSyncActionKind.Removed => "− Removed",
                _ => action.ToString()
            };

        private void SwitchWorkspaceTab(WorkspaceTabMode mode)
        {
            if (activeWorkspaceTab == mode)
            {
                return;
            }

            activeWorkspaceTab = mode;
            ApplyWorkspaceTabVisibility();

            if (mode == WorkspaceTabMode.Playlists)
            {
                ApplySafeSplitterLayout();
                if (pendingMusicSelectionDirty && controller.HasPhoneSnapshot && !busy)
                {
                    pendingMusicSelectionDirty = false;
                    SafeRunAsync(() => RefreshAsync(reloadPhoneSnapshot: false, reloadMusicBeeLibrary: false));
                }
            }
        }

        private void ApplyWorkspaceTabVisibility()
        {
            bool showingMusic = activeWorkspaceTab == WorkspaceTabMode.Music;
            musicWorkspacePanel.Visible = showingMusic;
            splitContainer.Visible = !showingMusic;
            UpdateWorkspaceTabChrome();
        }

        private void UpdateWorkspaceTabChrome()
        {
            int musicTotal = currentMusicPlan?.Items.Count ?? 0;
            int musicChecked = GetSelectedMusicItems().Count;
            workspaceMusicTabButton.Text = musicTotal > 0
                ? "Music Library (" + musicChecked + "/" + musicTotal + ")"
                : "Music Library (0)";

            int playlistChanged = playlistRows.Count(r =>
                !controller.IsPlaylistIgnored(r.RowId)
                && r.VisualState != HarnessPlaylistVisualState.Unchanged);
            int playlistStaged = GetConfirmedStagedDrafts().Count;
            workspacePlaylistsTabButton.Text = playlistStaged > 0
                ? "Playlists (" + playlistStaged + " staged)"
                : "Playlists (" + playlistChanged + ")";

            if (activeWorkspaceTab == WorkspaceTabMode.Music)
            {
                theme.StylePrimaryButton(workspaceMusicTabButton);
                theme.StyleGhostButton(workspacePlaylistsTabButton, subtleBorder: true);
            }
            else
            {
                theme.StyleGhostButton(workspaceMusicTabButton, subtleBorder: true);
                theme.StylePrimaryButton(workspacePlaylistsTabButton);
            }

            int maxPx = controller.Settings.EffectiveMaxEmbeddedArtworkPixels;
            string artText = maxPx > 0 ? "Artwork: ≤" + maxPx + "px" : "Artwork: original";
            string unchangedText = currentMusicPlan != null
                ? " · " + currentMusicPlan.UnchangedCount.ToString("N0", CultureInfo.CurrentCulture) + " unchanged"
                : string.Empty;
            workspaceMetaLabel.Text = artText + unchangedText;
        }

        private void SyncMusicPlanFromController(bool resetSelections)
        {
            currentMusicPlan = controller.CurrentAudioSyncPlan;
            if (resetSelections)
            {
                checkedMusicItemIds.Clear();
                if (currentMusicPlan != null)
                {
                    foreach (AudioSyncItem item in currentMusicPlan.Items)
                    {
                        if (item.DefaultIncluded)
                        {
                            checkedMusicItemIds.Add(item.ItemId);
                        }
                    }
                }

                pendingMusicSelectionDirty = false;
            }
            else if (currentMusicPlan != null)
            {
                var validIds = new HashSet<string>(
                    currentMusicPlan.Items.Select(i => i.ItemId),
                    StringComparer.Ordinal);
                checkedMusicItemIds.IntersectWith(validIds);
            }

            controller.SetPendingAudioSyncSelection(GetSelectedMusicItems());
            RenderMusicWorkspace();
        }

        private List<AudioSyncItem> GetSelectedMusicItems()
        {
            if (currentMusicPlan == null)
            {
                return new List<AudioSyncItem>();
            }

            return currentMusicPlan.Items
                .Where(item => checkedMusicItemIds.Contains(item.ItemId))
                .ToList();
        }

        private void OnMusicSelectionChanged()
        {
            controller.SetPendingAudioSyncSelection(GetSelectedMusicItems());
            pendingMusicSelectionDirty = true;
            RenderMusicSummary();
            UpdateMusicBulkButtonText();
            UpdateWorkspaceTabChrome();
            UpdateFooterSummary();
        }

        private void ToggleVisibleMusicItems()
        {
            if (busy || visibleMusicItems.Count == 0)
            {
                return;
            }

            bool allChecked = visibleMusicItems.All(item => checkedMusicItemIds.Contains(item.ItemId));
            BulkToggleVisibleMusicItems(check: !allChecked);
        }

        private void BulkToggleVisibleMusicItems(bool check)
        {
            if (busy || visibleMusicItems.Count == 0)
            {
                return;
            }

            foreach (AudioSyncItem item in visibleMusicItems)
            {
                if (check)
                {
                    checkedMusicItemIds.Add(item.ItemId);
                }
                else
                {
                    checkedMusicItemIds.Remove(item.ItemId);
                }
            }

            RenderMusicGrid();
            OnMusicSelectionChanged();
        }

        private void UpdateMusicBulkButtonText()
        {
            bool allChecked = visibleMusicItems.Count > 0
                && visibleMusicItems.All(item => checkedMusicItemIds.Contains(item.ItemId));
            musicCheckAllButton.Text = allChecked ? "Uncheck Visible" : "Check Visible";
        }

        private void UncheckAllMusicRemovals()
        {
            if (busy || currentMusicPlan == null)
            {
                return;
            }

            foreach (AudioSyncItem item in currentMusicPlan.Items)
            {
                if (item.Action == AudioSyncActionKind.Removed)
                {
                    checkedMusicItemIds.Remove(item.ItemId);
                }
            }

            RenderMusicGrid();
            OnMusicSelectionChanged();
        }

        private void RenderMusicWorkspace()
        {
            RenderMusicSummary();
            RenderMusicGrid();
            UpdateWorkspaceTabChrome();
            UpdateFooterSummary();
        }

        private void RenderMusicSummary()
        {
            AudioSyncPlan? plan = currentMusicPlan;
            if (plan == null)
            {
                baselineAdoptionBanner.Visible = false;
                musicStatAddedLabel.Text = "—";
                musicStatUpdatedLabel.Text = "—";
                musicStatMovedLabel.Text = "—";
                musicStatRemovedLabel.Text = "—";
                musicFooterInfoLabel.Text = "Refresh to compare your MusicBee library against the connected phone.";
                return;
            }

            if (plan.AdoptableBaselineEntries.Count > 0)
            {
                baselineAdoptionBanner.Visible = true;
                baselineAdoptionLabel.Text =
                    plan.AdoptableBaselineEntries.Count.ToString("N0", CultureInfo.CurrentCulture)
                    + " existing phone tracks match your library and will be adopted into the SQLite manifest without re-uploading.";
            }
            else
            {
                baselineAdoptionBanner.Visible = false;
            }

            List<AudioSyncItem> selected = GetSelectedMusicItems();
            int addCount = selected.Count(i => i.Action == AudioSyncActionKind.Added);
            long addBytes = selected.Where(i => i.Action == AudioSyncActionKind.Added).Sum(i => i.EstimatedBytes);
            int updCount = selected.Count(i => i.Action == AudioSyncActionKind.Updated);
            long updBytes = selected.Where(i => i.Action == AudioSyncActionKind.Updated).Sum(i => i.EstimatedBytes);
            int movCount = selected.Count(i => i.Action == AudioSyncActionKind.Moved);
            int remCount = selected.Count(i => i.Action == AudioSyncActionKind.Removed);
            long remBytes = selected.Where(i => i.Action == AudioSyncActionKind.Removed).Sum(i => i.EstimatedBytes);

            musicStatAddedLabel.Text = "+" + addCount + " (" + FormatByteSize(addBytes) + ")";
            musicStatAddedLabel.ForeColor = addCount > 0 ? theme.SuccessColor : theme.Muted;
            musicStatUpdatedLabel.Text = "~" + updCount + " (" + FormatByteSize(updBytes) + ")";
            musicStatUpdatedLabel.ForeColor = updCount > 0 ? theme.Accent : theme.Muted;
            musicStatMovedLabel.Text = "→" + movCount + " (0 B)";
            musicStatMovedLabel.ForeColor = movCount > 0 ? theme.WarningColor : theme.Muted;
            musicStatRemovedLabel.Text = "−" + remCount + " (" + FormatByteSize(remBytes) + ")";
            musicStatRemovedLabel.ForeColor = remCount > 0 ? theme.DangerColor : theme.Muted;

            musicChipAllButton.Text = "All (" + plan.Items.Count + ")";
            musicChipAddedButton.Text = "+ Added (" + plan.AddedCount + ")";
            musicChipUpdatedButton.Text = "~ Updated (" + plan.UpdatedCount + ")";
            musicChipMovedButton.Text = "→ Moved (" + plan.MovedCount + ")";
            musicChipRemovedButton.Text = "− Removed (" + plan.RemovedCount + ")";

            StyleMusicChip(musicChipAllButton, activeMusicFilter == MusicFilterMode.All);
            StyleMusicChip(musicChipAddedButton, activeMusicFilter == MusicFilterMode.Added);
            StyleMusicChip(musicChipUpdatedButton, activeMusicFilter == MusicFilterMode.Updated);
            StyleMusicChip(musicChipMovedButton, activeMusicFilter == MusicFilterMode.Moved);
            StyleMusicChip(musicChipRemovedButton, activeMusicFilter == MusicFilterMode.Removed);

            string caseNote = plan.CaseOnlyMatchedCount > 0
                ? " (" + plan.CaseOnlyMatchedCount.ToString("N0", CultureInfo.CurrentCulture) + " case-insensitive)"
                : string.Empty;
            musicFooterInfoLabel.Text =
                plan.TotalLibraryTracks.ToString("N0", CultureInfo.CurrentCulture) + " PC tracks · "
                + plan.TotalPhoneAudioFiles.ToString("N0", CultureInfo.CurrentCulture) + " phone audio files · "
                + plan.UnchangedCount.ToString("N0", CultureInfo.CurrentCulture) + " unchanged skipped" + caseNote;
        }

        private void StyleMusicChip(Button chip, bool selected)
        {
            if (selected)
            {
                theme.StyleSemanticButton(chip, theme.Accent);
            }
            else
            {
                theme.StyleGhostButton(chip, subtleBorder: true);
            }
        }

        private void RenderMusicGrid()
        {
            AudioSyncPlan? plan = currentMusicPlan;
            string query = musicSearchBox.Text.Trim();
            bool showPaths = musicShowPathsCheck.Checked;

            visibleMusicItems = plan == null
                ? new List<AudioSyncItem>()
                : plan.Items.Where(item =>
                {
                    if (activeMusicFilter == MusicFilterMode.Added && item.Action != AudioSyncActionKind.Added)
                    {
                        return false;
                    }

                    if (activeMusicFilter == MusicFilterMode.Updated && item.Action != AudioSyncActionKind.Updated)
                    {
                        return false;
                    }

                    if (activeMusicFilter == MusicFilterMode.Moved && item.Action != AudioSyncActionKind.Moved)
                    {
                        return false;
                    }

                    if (activeMusicFilter == MusicFilterMode.Removed && item.Action != AudioSyncActionKind.Removed)
                    {
                        return false;
                    }

                    if (query.Length > 0)
                    {
                        bool match =
                            item.Artist.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                            || item.Album.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                            || item.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                            || item.TargetPhonePath.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                            || (item.PreviousPhonePath?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (!match)
                        {
                            return false;
                        }
                    }

                    return true;
                }).ToList();

            musicSyncGrid.SuspendLayout();
            musicSyncGrid.Rows.Clear();
            if (visibleMusicItems.Count > 0)
            {
                var rows = new DataGridViewRow[visibleMusicItems.Count];
                for (int i = 0; i < visibleMusicItems.Count; i++)
                {
                    AudioSyncItem item = visibleMusicItems[i];
                    bool isChecked = checkedMusicItemIds.Contains(item.ItemId);
                    string titleLine = !string.IsNullOrWhiteSpace(item.Artist) && !string.IsNullOrWhiteSpace(item.Title)
                        ? item.Artist + " — " + item.Title
                        : (!string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.TargetPhonePath);
                    string trackCell = showPaths
                        ? (item.Action == AudioSyncActionKind.Moved && !string.IsNullOrWhiteSpace(item.PreviousPhonePath)
                            ? titleLine + Environment.NewLine + item.PreviousPhonePath + " → " + item.TargetPhonePath
                            : titleLine + Environment.NewLine + item.TargetPhonePath)
                        : titleLine;
                    string sizeCell = item.Action == AudioSyncActionKind.Moved
                        ? "0 B"
                        : (item.Action == AudioSyncActionKind.Removed
                            ? "-" + FormatByteSize(item.EstimatedBytes)
                            : FormatByteSize(item.EstimatedBytes));

                    var row = new DataGridViewRow();
                    row.CreateCells(
                        musicSyncGrid,
                        isChecked,
                        trackCell,
                        GetMusicActionLabel(item.Action),
                        item.Reason,
                        sizeCell);
                    rows[i] = row;
                }

                musicSyncGrid.Rows.AddRange(rows);
            }

            musicSyncGrid.ResumeLayout();
            UpdateMusicBulkButtonText();
        }

        private async Task AdoptBaselineNowAsync()
        {
            if (busy || currentMusicPlan == null || currentMusicPlan.AdoptableBaselineEntries.Count == 0)
            {
                return;
            }

            int adopted = 0;
            await RunOperationAsync(
                "0% — Adopting existing phone tracks into local manifest…",
                _ => Task.Run(() => controller.AdoptAudioSyncBaseline(), CancellationToken.None),
                count =>
                {
                    adopted = count;
                    SyncMusicPlanFromController(resetSelections: false);
                },
                pillStatus: "Saving manifest baseline…");

            if (adopted > 0 && !IsDisposed)
            {
                MessageBox.Show(
                    this,
                    "Adopted " + adopted.ToString("N0", CultureInfo.CurrentCulture)
                        + " existing phone audio track(s) into the local SQLite manifest (0 bytes transferred).",
                    "Shmembee — Baseline Adopted",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        }

        private async Task SyncMusicOnlyAsync()
        {
            if (busy)
            {
                return;
            }

            AudioSyncPlan? plan = currentMusicPlan;
            if (plan == null)
            {
                return;
            }

            List<AudioSyncItem> selected = GetSelectedMusicItems();
            if (selected.Count == 0 && plan.AdoptableBaselineEntries.Count == 0)
            {
                return;
            }

            if (!ConfirmAudioSync(selected, plan.AdoptableBaselineEntries.Count, stagedPlaylistsCount: 0))
            {
                return;
            }

            var progress = new Progress<HarnessOperationProgress>(update =>
            {
                if (!IsDisposed)
                {
                    progressBar.Percentage = update.Percentage;
                    busyLabel.Text = update.Percentage + "% — " + update.Status;
                }
            });

            AudioSyncExecutionResult? syncResult = null;
            await RunOperationAsync(
                "0% — Syncing music library over ADB…",
                token => Task.Run(
                    () => controller.ApplyAudioSync(selected, token, progress),
                    CancellationToken.None),
                result =>
                {
                    syncResult = result;
                    SyncMusicPlanFromController(resetSelections: true);
                    UpdateDevicePill();
                },
                completeWhenCancelled: true,
                onFailureOrCancel: () =>
                {
                    SyncMusicPlanFromController(resetSelections: false);
                    UpdateDevicePill();
                },
                pillStatus: "Syncing music over ADB…");

            if (syncResult != null && !IsDisposed)
            {
                if (controller.HasPhoneSnapshot)
                {
                    await RefreshAsync(reloadPhoneSnapshot: false, reloadMusicBeeLibrary: false);
                }

                ShowAudioSyncResultDialog(syncResult);
            }
        }

        private async Task SyncAllUnifiedAsync()
        {
            if (busy)
            {
                return;
            }

            List<AudioSyncItem> selectedMusic = GetSelectedMusicItems();
            List<PlaylistReviewDraft> stagedPlaylists = GetConfirmedStagedDrafts();
            int adoptable = currentMusicPlan?.AdoptableBaselineEntries.Count ?? 0;

            bool hasMusicWork = selectedMusic.Count > 0 || adoptable > 0;
            bool hasPlaylistWork = stagedPlaylists.Count > 0;
            if (!hasMusicWork && !hasPlaylistWork)
            {
                return;
            }

            if (hasMusicWork && !hasPlaylistWork)
            {
                await SyncMusicOnlyAsync();
                return;
            }

            if (!hasMusicWork && hasPlaylistWork)
            {
                await ApplyAllAsync();
                return;
            }

            if (!ConfirmAudioSync(selectedMusic, adoptable, stagedPlaylists.Count))
            {
                return;
            }

            var progress = new Progress<HarnessOperationProgress>(update =>
            {
                if (!IsDisposed)
                {
                    progressBar.Percentage = update.Percentage;
                    busyLabel.Text = update.Percentage + "% — " + update.Status;
                }
            });

            AudioSyncExecutionResult? audioResult = null;
            HarnessBatchApplyResult? playlistResult = null;

            await RunOperationAsync(
                "0% — Syncing music library (Step 1 of 2)…",
                token => Task.Run(
                    () =>
                    {
                        AudioSyncExecutionResult musicRes = controller.ApplyAudioSync(selectedMusic, token, progress);
                        if (musicRes.WasCancelled)
                        {
                            return (musicRes, (HarnessBatchApplyResult?)null);
                        }

                        // Clear pending-music overlay so ApplyAll only resolves tracks physically present on phone.
                        controller.SetPendingAudioSyncSelection(Array.Empty<AudioSyncItem>());
                        controller.RefreshPlaylistRows(
                            progress: null,
                            reloadPhoneSnapshot: false,
                            reloadMusicBeeLibrary: false,
                            cancellationToken: token);

                        HarnessBatchApplyResult plRes = controller.ApplyAll(stagedPlaylists, token, stageProgress: progress);
                        return (musicRes, (HarnessBatchApplyResult?)plRes);
                    },
                    CancellationToken.None),
                combined =>
                {
                    audioResult = combined.Item1;
                    playlistResult = combined.Item2;
                    if (playlistResult != null)
                    {
                        foreach (string rowId in playlistResult.SucceededRowIds)
                        {
                            reviewDrafts.Remove(rowId);
                        }

                        SaveReviewDrafts();
                    }

                    string? prevId = selectedPlaylistRow?.RowId;
                    playlistRows = controller.LoadedRows;
                    UpdateDraftFreshness();
                    RestoreSelectedPlaylist(prevId);
                    SyncMusicPlanFromController(resetSelections: true);
                    UpdateDevicePill();
                    RenderPlaylistList();
                    RenderDetailPane();
                    ApplyCompleted?.Invoke(this, EventArgs.Empty);
                },
                completeWhenCancelled: true,
                onFailureOrCancel: () =>
                {
                    string? prevId = selectedPlaylistRow?.RowId;
                    playlistRows = controller.LoadedRows;
                    UpdateDraftFreshness();
                    RestoreSelectedPlaylist(prevId);
                    SyncMusicPlanFromController(resetSelections: false);
                    UpdateDevicePill();
                    RenderPlaylistList();
                    RenderDetailPane();
                },
                pillStatus: "Syncing Music & Playlists…");

            if (audioResult != null && !IsDisposed)
            {
                string summary = FormatAudioSyncSummary(audioResult);
                if (playlistResult != null)
                {
                    summary += Environment.NewLine + Environment.NewLine
                        + "Playlists: " + playlistResult.SucceededCount + " applied"
                        + (playlistResult.FailedCount > 0 ? ", " + playlistResult.FailedCount + " failed" : string.Empty)
                        + ".";
                    if (playlistResult.FailedCount > 0 && !string.IsNullOrWhiteSpace(playlistResult.Summary))
                    {
                        summary += Environment.NewLine + playlistResult.Summary;
                    }
                }

                MessageBox.Show(
                    this,
                    summary,
                    "Shmembee — Unified Sync Complete",
                    MessageBoxButtons.OK,
                    audioResult.FailedCount > 0 || (playlistResult?.FailedCount ?? 0) > 0
                        ? MessageBoxIcon.Warning
                        : MessageBoxIcon.Information);
            }
        }

        private bool ConfirmAudioSync(
            IReadOnlyList<AudioSyncItem> selectedMusic,
            int adoptableCount,
            int stagedPlaylistsCount)
        {
            int add = selectedMusic.Count(i => i.Action == AudioSyncActionKind.Added);
            int upd = selectedMusic.Count(i => i.Action == AudioSyncActionKind.Updated);
            int mov = selectedMusic.Count(i => i.Action == AudioSyncActionKind.Moved);
            int rem = selectedMusic.Count(i => i.Action == AudioSyncActionKind.Removed);
            long transferBytes = selectedMusic
                .Where(i => i.Action == AudioSyncActionKind.Added || i.Action == AudioSyncActionKind.Updated)
                .Sum(i => i.EstimatedBytes);

            var lines = new List<string>
            {
                "Target device: " + controller.Settings.DeviceName + " (direct ADB)"
            };
            if (add > 0)
            {
                lines.Add("• Add " + add + " new track(s)");
            }

            if (upd > 0)
            {
                lines.Add("• Update " + upd + " modified track(s)");
            }

            if (mov > 0)
            {
                lines.Add("• Move/rename " + mov + " track(s) in place on phone (0 B)");
            }

            if (rem > 0)
            {
                lines.Add("• DELETE " + rem + " unlisted audio file(s) from phone");
            }

            if (adoptableCount > 0)
            {
                lines.Add("• Adopt " + adoptableCount.ToString("N0", CultureInfo.CurrentCulture) + " existing phone track(s) into manifest (0 B)");
            }

            if (transferBytes > 0)
            {
                lines.Add("Estimated transfer: " + FormatByteSize(transferBytes)
                    + (controller.Settings.EffectiveMaxEmbeddedArtworkPixels > 0
                        ? " (artwork resized ≤" + controller.Settings.EffectiveMaxEmbeddedArtworkPixels + "px)"
                        : string.Empty));
            }

            if (stagedPlaylistsCount > 0)
            {
                lines.Add("• Then apply " + stagedPlaylistsCount + " staged playlist(s)");
            }

            DialogResult answer = MessageBox.Show(
                this,
                string.Join(Environment.NewLine, lines) + Environment.NewLine + Environment.NewLine + "Proceed?",
                stagedPlaylistsCount > 0 ? "Confirm Sync All (Music → Playlists)" : "Confirm Music Library Sync",
                MessageBoxButtons.OKCancel,
                rem > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question);
            return answer == DialogResult.OK;
        }

        private void ShowAudioSyncResultDialog(AudioSyncExecutionResult result)
        {
            MessageBox.Show(
                this,
                FormatAudioSyncSummary(result),
                "Shmembee — Music Sync Complete",
                MessageBoxButtons.OK,
                result.FailedCount > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        private static string FormatAudioSyncSummary(AudioSyncExecutionResult result)
        {
            var lines = new List<string>
            {
                "Elapsed: " + result.Elapsed.TotalSeconds.ToString("F1", CultureInfo.CurrentCulture) + "s"
                    + (result.WasCancelled ? " (cancelled)" : string.Empty),
                "Added: " + result.AddedCount
                    + " · Updated: " + result.UpdatedCount
                    + " · Moved: " + result.MovedCount
                    + " · Removed: " + result.RemovedCount
                    + (result.FailedCount > 0 ? " · Failed: " + result.FailedCount : string.Empty)
            };
            if (result.AdoptedBaselineCount > 0)
            {
                lines.Add("Adopted into baseline: " + result.AdoptedBaselineCount.ToString("N0", CultureInfo.CurrentCulture) + " track(s)");
            }

            if (result.BytesTransferred > 0)
            {
                lines.Add("Transferred: " + FormatByteSize(result.BytesTransferred)
                    + " (" + result.PassThroughArtworkCount + " pass-through, "
                    + result.ResizedArtworkCount + " resized"
                    + (result.CoverCacheHits > 0 ? ", " + result.CoverCacheHits + " cover cache hits" : string.Empty)
                    + ")");
            }

            foreach (AudioSyncItemOutcome failure in result.Outcomes.Where(o => !o.Succeeded).Take(5))
            {
                lines.Add("Error (" + failure.Item.TargetPhonePath + "): " + failure.Detail);
            }

            return string.Join(Environment.NewLine, lines);
        }

        private void ApplyMusicWorkspaceThemeStyles()
        {
            workspaceTabBar.BackColor = theme.SurfaceAlt;
            workspaceMetaLabel.ForeColor = theme.Muted;
            musicWorkspacePanel.BackColor = theme.Background;
            musicSearchHost.BackColor = theme.Surface;
            musicSearchBox.BackColor = theme.Surface;
            musicFooterInfoLabel.ForeColor = theme.Muted;

            Color adoptTint = theme.SoftFill(theme.Accent);
            baselineAdoptionBanner.BackColor = adoptTint;
            baselineAdoptionLabel.BackColor = adoptTint;
            baselineAdoptionLabel.ForeColor = theme.Foreground;
            theme.StylePrimaryButton(adoptBaselineButton);

            foreach (Control card in Controls.Find("MusicStatCard", true))
            {
                card.BackColor = theme.Surface;
                card.Paint -= OnMusicStatCardPaint;
                card.Paint += OnMusicStatCardPaint;
            }

            foreach (Control title in Controls.Find("MusicStatTitle", true))
            {
                title.ForeColor = theme.Muted;
            }

            theme.StyleGhostButton(musicCheckAllButton, subtleBorder: true);
            theme.StyleGhostButton(musicUncheckRemovalsButton, subtleBorder: true);
            UpdateWorkspaceTabChrome();
        }

        private void OnMusicStatCardPaint(object? sender, PaintEventArgs e)
        {
            if (sender is Control card)
            {
                using (var pen = new Pen(theme.SubtleBorder, 1F))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
                }
            }
        }

        private void SetMusicControlsBusy(bool isBusy)
        {
            workspaceMusicTabButton.Enabled = !isBusy;
            workspacePlaylistsTabButton.Enabled = !isBusy;
            musicSyncGrid.Enabled = !isBusy;
            musicSearchBox.Enabled = !isBusy;
            musicShowPathsCheck.Enabled = !isBusy;
            musicCheckAllButton.Enabled = !isBusy;
            musicUncheckRemovalsButton.Enabled = !isBusy;
            adoptBaselineButton.Enabled = !isBusy;
            musicChipAllButton.Enabled = !isBusy;
            musicChipAddedButton.Enabled = !isBusy;
            musicChipUpdatedButton.Enabled = !isBusy;
            musicChipMovedButton.Enabled = !isBusy;
            musicChipRemovedButton.Enabled = !isBusy;
        }

        private static string FormatByteSize(long bytes)
        {
            if (bytes <= 0)
            {
                return "0 B";
            }

            if (bytes < 1024)
            {
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            }

            double kb = bytes / 1024.0;
            if (kb < 1024.0)
            {
                return kb.ToString("F1", CultureInfo.CurrentCulture) + " KB";
            }

            double mb = kb / 1024.0;
            if (mb < 1024.0)
            {
                return mb.ToString("F1", CultureInfo.CurrentCulture) + " MB";
            }

            return (mb / 1024.0).ToString("F2", CultureInfo.CurrentCulture) + " GB";
        }

        // Testing hooks for Net48X86RuntimeTests
        internal void SwitchToMusicTabForTesting() => SwitchWorkspaceTab(WorkspaceTabMode.Music);

        internal void SwitchToPlaylistsTabForTesting() => SwitchWorkspaceTab(WorkspaceTabMode.Playlists);

        internal void LoadAudioPlanForTesting(AudioSyncPlan plan)
        {
            currentMusicPlan = plan;
            checkedMusicItemIds.Clear();
            foreach (AudioSyncItem item in plan.Items)
            {
                if (item.DefaultIncluded)
                {
                    checkedMusicItemIds.Add(item.ItemId);
                }
            }

            controller.SetPendingAudioSyncSelection(GetSelectedMusicItems());
            RenderMusicWorkspace();
        }

        internal int MusicGridRowCountForTesting => musicSyncGrid.Rows.Count;

        internal int CheckedMusicItemCountForTesting => checkedMusicItemIds.Count;

        internal bool SyncMusicButtonEnabledForTesting => syncMusicButton.Enabled;

        internal bool SyncAllButtonEnabledForTesting => syncAllUnifiedButton.Enabled;
    }
}
