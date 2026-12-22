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

        // Top-level inline 2-tab switcher (embedded directly in TopHeader)
        private readonly Button workspaceMusicTabButton = new Button();
        private readonly Button workspacePlaylistsTabButton = new Button();
        private readonly Panel workspaceHost = new Panel();

        // Music Library tab controls
        private readonly Panel musicWorkspacePanel = new Panel();
        private readonly Panel baselineAdoptionBanner = new Panel();
        private readonly TableLayoutPanel baselineAdoptionRow = new TableLayoutPanel();
        private readonly Label baselineAdoptionLabel = new Label();
        private readonly Button adoptBaselineButton = new Button();
        private readonly Button musicChipAllButton = new Button();
        private readonly Button musicChipAddedButton = new Button();
        private readonly Button musicChipUpdatedButton = new Button();
        private readonly Button musicChipMovedButton = new Button();
        private readonly Button musicChipRemovedButton = new Button();
        private readonly TextBox musicSearchBox = new TextBox();
        private readonly Panel musicSearchHost;
        private readonly CheckBox musicShowPathsCheck = new CheckBox();
        private readonly Button musicUncheckRemovalsButton = new Button();
        private readonly DataGridView musicSyncGrid = new DataGridView();
        private readonly Label musicFooterLeftLabel = new Label();
        private readonly Label musicFooterRightLabel = new Label();
        private readonly System.Windows.Forms.Timer musicSearchTimer = new System.Windows.Forms.Timer { Interval = 120 };

        // Additional unified footer action buttons
        private readonly Button syncMusicButton = new Button();
        private readonly Button syncAllUnifiedButton = new Button();

        // Music tab state
        private WorkspaceTabMode activeWorkspaceTab = WorkspaceTabMode.Music;
        private MusicFilterMode activeMusicFilter = MusicFilterMode.All;
        private AudioSyncPlan? currentMusicPlan;
        private readonly HashSet<string> checkedMusicItemIds = new HashSet<string>(StringComparer.Ordinal);
        private List<AudioSyncItem> visibleMusicItems = new List<AudioSyncItem>();
        private bool pendingMusicSelectionDirty;

        private FlowLayoutPanel BuildWorkspaceTabsControl()
        {
            var tabs = new FlowLayoutPanel
            {
                Name = "WorkspaceTabs",
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 1, 8, 0)
            };

            workspaceMusicTabButton.Text = "Music";
            workspaceMusicTabButton.AutoSize = true;
            workspaceMusicTabButton.MinimumSize = new Size(0, 26);
            workspaceMusicTabButton.Padding = new Padding(8, 0, 8, 0);
            workspaceMusicTabButton.Margin = new Padding(0, 0, 4, 0);
            workspaceMusicTabButton.Click += (_, _) => SwitchWorkspaceTab(WorkspaceTabMode.Music);

            workspacePlaylistsTabButton.Text = "Playlists";
            workspacePlaylistsTabButton.AutoSize = true;
            workspacePlaylistsTabButton.MinimumSize = new Size(0, 26);
            workspacePlaylistsTabButton.Padding = new Padding(8, 0, 8, 0);
            workspacePlaylistsTabButton.Margin = new Padding(0);
            workspacePlaylistsTabButton.Click += (_, _) => SwitchWorkspaceTab(WorkspaceTabMode.Playlists);

            tabs.Controls.Add(workspaceMusicTabButton);
            tabs.Controls.Add(workspacePlaylistsTabButton);
            return tabs;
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
            musicWorkspacePanel.Padding = new Padding(12, 8, 12, 6);

            // Slim first-run baseline adoption banner (hidden once adopted)
            baselineAdoptionBanner.Name = "BaselineAdoptionBanner";
            baselineAdoptionBanner.Dock = DockStyle.Top;
            baselineAdoptionBanner.Height = 36;
            baselineAdoptionBanner.Padding = new Padding(10, 4, 10, 4);
            baselineAdoptionBanner.Margin = new Padding(0, 0, 0, 6);
            baselineAdoptionBanner.Visible = false;

            baselineAdoptionRow.Dock = DockStyle.Fill;
            baselineAdoptionRow.ColumnCount = 2;
            baselineAdoptionRow.Margin = new Padding(0);
            baselineAdoptionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            baselineAdoptionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            baselineAdoptionLabel.AutoSize = true;
            baselineAdoptionLabel.Font = theme.SmallBoldFont;
            baselineAdoptionLabel.Anchor = AnchorStyles.Left;

            adoptBaselineButton.Text = "Adopt Baseline (0 B)";
            adoptBaselineButton.AutoSize = true;
            adoptBaselineButton.MinimumSize = new Size(134, 24);
            adoptBaselineButton.Margin = new Padding(8, 1, 0, 0);
            adoptBaselineButton.Click += (_, _) => SafeRunAsync(AdoptBaselineNowAsync);

            baselineAdoptionRow.Controls.Add(baselineAdoptionLabel, 0, 0);
            baselineAdoptionRow.Controls.Add(adoptBaselineButton, 1, 0);
            baselineAdoptionBanner.Controls.Add(baselineAdoptionRow);

            // Single clean filter + search toolbar (mirrors Playlists tab filter row)
            var filterBar = new TableLayoutPanel
            {
                Name = "MusicFilterBar",
                Dock = DockStyle.Top,
                Height = 36,
                ColumnCount = 2,
                Padding = new Padding(0, 4, 0, 6),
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
            musicShowPathsCheck.Checked = false;
            musicShowPathsCheck.Margin = new Padding(0, 5, 8, 0);
            musicShowPathsCheck.CheckedChanged += (_, _) => RenderMusicGrid();

            musicUncheckRemovalsButton.Text = "Skip Removals";
            musicUncheckRemovalsButton.AutoSize = true;
            musicUncheckRemovalsButton.MinimumSize = new Size(94, 26);
            musicUncheckRemovalsButton.Margin = new Padding(0);
            musicUncheckRemovalsButton.Click += (_, _) => UncheckAllMusicRemovals();

            rightControls.Controls.Add(musicSearchHost);
            rightControls.Controls.Add(musicShowPathsCheck);
            rightControls.Controls.Add(musicUncheckRemovalsButton);

            filterBar.Controls.Add(chipFlow, 0, 0);
            filterBar.Controls.Add(rightControls, 1, 0);

            ConfigureMusicSyncGrid();

            var musicFooter = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 24,
                ColumnCount = 2,
                Padding = new Padding(2, 4, 2, 0)
            };
            musicFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65F));
            musicFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35F));

            musicFooterLeftLabel.Font = theme.SmallFont;
            musicFooterLeftLabel.AutoSize = true;
            musicFooterLeftLabel.Text = "Refresh to compare your MusicBee library against the connected phone.";

            musicFooterRightLabel.Font = theme.SmallFont;
            musicFooterRightLabel.AutoSize = true;
            musicFooterRightLabel.Anchor = AnchorStyles.Right;
            musicFooterRightLabel.Text = string.Empty;

            musicFooter.Controls.Add(musicFooterLeftLabel, 0, 0);
            musicFooter.Controls.Add(musicFooterRightLabel, 1, 0);

            // WinForms dock order: Fill first, Bottom next, Top in reverse visual order.
            musicWorkspacePanel.Controls.Add(musicSyncGrid);
            musicWorkspacePanel.Controls.Add(musicFooter);
            musicWorkspacePanel.Controls.Add(filterBar);
            musicWorkspacePanel.Controls.Add(baselineAdoptionBanner);
        }

        private void ConfigureMusicChip(Button chip, string text, MusicFilterMode mode)
        {
            chip.Text = text;
            chip.AutoSize = true;
            chip.MinimumSize = new Size(0, 26);
            chip.Padding = new Padding(6, 0, 6, 0);
            chip.Margin = new Padding(0, 0, 4, 0);
            chip.Click += (_, _) =>
            {
                activeMusicFilter = mode;
                RenderMusicSummary();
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
            musicSyncGrid.RowTemplate.Height = 29;
            musicSyncGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicSelect",
                HeaderText = string.Empty,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 30,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicTrack",
                HeaderText = "Track — Artist",
                FillWeight = 42,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicAlbum",
                HeaderText = "Album",
                FillWeight = 26,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicAction",
                HeaderText = "Action",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 96,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicDetail",
                HeaderText = "Reason",
                FillWeight = 20,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            musicSyncGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicSize",
                HeaderText = "Size",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 76,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });

            musicSyncGrid.CellMouseDown += MusicSyncGridCellMouseDown;
            musicSyncGrid.ColumnHeaderMouseClick += MusicSyncGridColumnHeaderMouseClick;
            musicSyncGrid.KeyDown += MusicSyncGridKeyDown;
            musicSyncGrid.CellPainting += MusicSyncGridCellPainting;
        }

        private void MusicSyncGridColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
        {
            if (busy || e.ColumnIndex != 0 || visibleMusicItems.Count == 0)
            {
                return;
            }

            ToggleVisibleMusicItems();
        }

        private void MusicSyncGridCellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
        {
            if (busy || e.Button != MouseButtons.Left || e.RowIndex < 0 || e.RowIndex >= visibleMusicItems.Count)
            {
                return;
            }

            if (e.ColumnIndex == 0)
            {
                ToggleMusicGridRow(e.RowIndex);
            }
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
            if (!checkedMusicItemIds.Remove(item.ItemId))
            {
                checkedMusicItemIds.Add(item.ItemId);
            }

            musicSyncGrid.InvalidateRow(rowIndex);
            musicSyncGrid.InvalidateColumn(0);
            OnMusicSelectionChanged();
        }

        private void MusicSyncGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex == -1 && e.ColumnIndex == 0)
            {
                e.PaintBackground(e.CellBounds, false);
                bool allChecked = visibleMusicItems.Count > 0
                    && visibleMusicItems.All(i => checkedMusicItemIds.Contains(i.ItemId));
                bool someChecked = !allChecked
                    && visibleMusicItems.Any(i => checkedMusicItemIds.Contains(i.ItemId));
                var box = new Rectangle(
                    e.CellBounds.Left + ((e.CellBounds.Width - 14) / 2),
                    e.CellBounds.Top + ((e.CellBounds.Height - 14) / 2),
                    14,
                    14);
                ShmembeeDrawing.DrawCheckGlyph(e.Graphics, box, allChecked, someChecked, theme);
                e.Handled = true;
                return;
            }

            if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.RowIndex >= visibleMusicItems.Count)
            {
                return;
            }

            AudioSyncItem item = visibleMusicItems[e.RowIndex];
            bool isChecked = checkedMusicItemIds.Contains(item.ItemId);
            bool isSelected = musicSyncGrid.Rows[e.RowIndex].Selected;
            Color bg = isSelected
                ? theme.SelectionSurface
                : (e.RowIndex % 2 == 1
                    ? MusicBeeTheme.BlendColours(theme.Surface, theme.Background, 0.14F)
                    : theme.Surface);
            using (var bgBrush = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(bgBrush, e.CellBounds);
            }

            using (var pen = new Pen(theme.SubtleBorder, 1F))
            {
                e.Graphics.DrawLine(
                    pen,
                    e.CellBounds.Left,
                    e.CellBounds.Bottom - 1,
                    e.CellBounds.Right,
                    e.CellBounds.Bottom - 1);
            }

            string col = musicSyncGrid.Columns[e.ColumnIndex].Name;
            string text = Convert.ToString(e.Value, CultureInfo.InvariantCulture) ?? string.Empty;

            if (col == "MusicSelect")
            {
                if (isChecked)
                {
                    using (var accentBar = new SolidBrush(theme.Accent))
                    {
                        e.Graphics.FillRectangle(accentBar, e.CellBounds.Left, e.CellBounds.Top, 2, e.CellBounds.Height);
                    }
                }

                var box = new Rectangle(
                    e.CellBounds.Left + ((e.CellBounds.Width - 14) / 2),
                    e.CellBounds.Top + ((e.CellBounds.Height - 14) / 2),
                    14,
                    14);
                ShmembeeDrawing.DrawCheckGlyph(e.Graphics, box, isChecked, indeterminate: false, theme);
                e.Handled = true;
            }
            else if (col == "MusicTrack")
            {
                var rect = new Rectangle(e.CellBounds.Left + 6, e.CellBounds.Top, e.CellBounds.Width - 10, e.CellBounds.Height);
                TextRenderer.DrawText(
                    e.Graphics,
                    text,
                    isChecked ? theme.BoldFont : theme.Font,
                    rect,
                    isChecked ? theme.Foreground : theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
            }
            else if (col == "MusicAlbum" || col == "MusicDetail")
            {
                var rect = new Rectangle(e.CellBounds.Left + 6, e.CellBounds.Top, e.CellBounds.Width - 10, e.CellBounds.Height);
                TextRenderer.DrawText(
                    e.Graphics,
                    text,
                    theme.SmallFont,
                    rect,
                    theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
            }
            else if (col == "MusicAction")
            {
                Color accent = GetMusicActionColor(item.Action);
                string label = GetMusicActionLabel(item.Action);
                ShmembeeDrawing.DrawPill(
                    e.Graphics,
                    label,
                    theme.SmallBoldFont,
                    new Point(e.CellBounds.Left + 6, e.CellBounds.Top + Math.Max(2, (e.CellBounds.Height - 20) / 2)),
                    Math.Max(24, e.CellBounds.Width - 12),
                    20,
                    theme.SoftFill(accent),
                    theme.SoftBorder(accent),
                    accent);
                e.Handled = true;
            }
            else if (col == "MusicSize")
            {
                var rect = new Rectangle(e.CellBounds.Left + 4, e.CellBounds.Top, e.CellBounds.Width - 10, e.CellBounds.Height);
                TextRenderer.DrawText(
                    e.Graphics,
                    text,
                    theme.MonoFont,
                    rect,
                    item.Action == AudioSyncActionKind.Removed ? theme.DangerColor : theme.Muted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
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
            workspaceMusicTabButton.Text = musicTotal > 0
                ? "Music (" + musicTotal + ")"
                : "Music";

            int playlistChanged = playlistRows.Count(r =>
                !controller.IsPlaylistIgnored(r.RowId)
                && r.VisualState != HarnessPlaylistVisualState.Unchanged);
            int playlistStaged = GetConfirmedStagedDrafts().Count;
            workspacePlaylistsTabButton.Text = playlistStaged > 0
                ? "Playlists (" + playlistStaged + " staged)"
                : (playlistChanged > 0 ? "Playlists (" + playlistChanged + ")" : "Playlists");

            theme.StyleSegmentedButton(workspaceMusicTabButton, activeWorkspaceTab == WorkspaceTabMode.Music);
            theme.StyleSegmentedButton(workspacePlaylistsTabButton, activeWorkspaceTab == WorkspaceTabMode.Playlists);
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

            musicSyncGrid.Invalidate();
            OnMusicSelectionChanged();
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

            musicSyncGrid.Invalidate();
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
            int maxPx = controller.Settings.EffectiveMaxEmbeddedArtworkPixels;
            string artText = maxPx > 0 ? "Artwork: ≤" + maxPx + "px" : "Artwork: original";

            if (plan == null)
            {
                baselineAdoptionBanner.Visible = false;
                musicFooterLeftLabel.Text = "Refresh to compare your MusicBee library against the connected phone.";
                musicFooterRightLabel.Text = artText;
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

            musicChipAllButton.Text = "All (" + plan.Items.Count + ")";
            musicChipAddedButton.Text = "+ Added (" + plan.AddedCount + ")";
            musicChipUpdatedButton.Text = "~ Updated (" + plan.UpdatedCount + ")";
            musicChipMovedButton.Text = "→ Moved (" + plan.MovedCount + ")";
            musicChipRemovedButton.Text = "− Removed (" + plan.RemovedCount + ")";

            theme.StyleSegmentedButton(musicChipAllButton, activeMusicFilter == MusicFilterMode.All);
            theme.StyleSegmentedButton(musicChipAddedButton, activeMusicFilter == MusicFilterMode.Added);
            theme.StyleSegmentedButton(musicChipUpdatedButton, activeMusicFilter == MusicFilterMode.Updated);
            theme.StyleSegmentedButton(musicChipMovedButton, activeMusicFilter == MusicFilterMode.Moved);
            theme.StyleSegmentedButton(musicChipRemovedButton, activeMusicFilter == MusicFilterMode.Removed);

            musicUncheckRemovalsButton.Visible = plan.RemovedCount > 0;

            string caseNote = plan.CaseOnlyMatchedCount > 0
                ? " (" + plan.CaseOnlyMatchedCount.ToString("N0", CultureInfo.CurrentCulture) + " case-insensitive)"
                : string.Empty;
            musicFooterLeftLabel.Text =
                plan.TotalLibraryTracks.ToString("N0", CultureInfo.CurrentCulture) + " PC tracks · "
                + plan.TotalPhoneAudioFiles.ToString("N0", CultureInfo.CurrentCulture) + " phone audio files · "
                + plan.UnchangedCount.ToString("N0", CultureInfo.CurrentCulture) + " unchanged" + caseNote;

            List<AudioSyncItem> selected = GetSelectedMusicItems();
            long transferBytes = selected
                .Where(i => i.Action == AudioSyncActionKind.Added || i.Action == AudioSyncActionKind.Updated)
                .Sum(i => i.EstimatedBytes);
            musicFooterRightLabel.Text =
                selected.Count + " of " + plan.Items.Count + " selected (" + FormatByteSize(transferBytes) + ") · " + artText;
        }

        private void RenderMusicGrid()
        {
            AudioSyncPlan? plan = currentMusicPlan;
            string query = musicSearchBox.Text.Trim();
            bool showPaths = musicShowPathsCheck.Checked;

            if (musicSyncGrid.Columns["MusicTrack"] != null)
            {
                musicSyncGrid.Columns["MusicTrack"]!.HeaderText = showPaths ? "Phone Path" : "Track — Artist";
            }

            if (musicSyncGrid.Columns["MusicAlbum"] != null)
            {
                musicSyncGrid.Columns["MusicAlbum"]!.HeaderText = showPaths ? "Previous / Album" : "Album";
            }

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
                    string titleText = !string.IsNullOrWhiteSpace(item.Title) && !string.IsNullOrWhiteSpace(item.Artist)
                        ? item.Title + " — " + item.Artist
                        : (!string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.TargetPhonePath);

                    string primaryCell = showPaths ? item.TargetPhonePath : titleText;
                    string secondaryCell = showPaths
                        ? (item.Action == AudioSyncActionKind.Moved && !string.IsNullOrWhiteSpace(item.PreviousPhonePath)
                            ? "From: " + item.PreviousPhonePath
                            : item.Album)
                        : (item.Action == AudioSyncActionKind.Moved && !string.IsNullOrWhiteSpace(item.PreviousPhonePath)
                            ? item.PreviousPhonePath + " → " + item.TargetPhonePath
                            : item.Album);
                    string sizeCell = item.Action == AudioSyncActionKind.Moved
                        ? "0 B"
                        : (item.Action == AudioSyncActionKind.Removed
                            ? "-" + FormatByteSize(item.EstimatedBytes)
                            : FormatByteSize(item.EstimatedBytes));

                    var row = new DataGridViewRow();
                    row.CreateCells(
                        musicSyncGrid,
                        string.Empty,
                        primaryCell,
                        secondaryCell,
                        GetMusicActionLabel(item.Action),
                        item.Reason,
                        sizeCell);
                    row.Cells[1].ToolTipText = item.TargetPhonePath;
                    row.Cells[2].ToolTipText = item.PreviousPhonePath ?? item.TargetPhonePath;
                    rows[i] = row;
                }

                musicSyncGrid.Rows.AddRange(rows);
            }

            musicSyncGrid.ResumeLayout();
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
            int skippedRemovals = result.Outcomes.Count(o =>
                !o.Succeeded
                && o.Item.Action == AudioSyncActionKind.Removed
                && o.Detail.StartsWith("Skipped deletion", StringComparison.Ordinal));
            int realFailures = Math.Max(0, result.FailedCount - skippedRemovals);

            var lines = new List<string>
            {
                "Elapsed: " + result.Elapsed.TotalSeconds.ToString("F1", CultureInfo.CurrentCulture) + "s"
                    + (result.WasCancelled ? " (cancelled)" : string.Empty),
                "Added: " + result.AddedCount
                    + " · Updated: " + result.UpdatedCount
                    + " · Moved: " + result.MovedCount
                    + " · Removed: " + result.RemovedCount
                    + (realFailures > 0 ? " · Failed: " + realFailures : string.Empty)
                    + (skippedRemovals > 0 ? " · Skipped removals: " + skippedRemovals : string.Empty)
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

            if (skippedRemovals > 0)
            {
                lines.Add("Skipped " + skippedRemovals + " removal(s) for safety because earlier audio transfers failed.");
            }

            foreach (AudioSyncItemOutcome failure in result.Outcomes
                .Where(o => !o.Succeeded
                    && !(o.Item.Action == AudioSyncActionKind.Removed
                        && o.Detail.StartsWith("Skipped deletion", StringComparison.Ordinal)))
                .Take(5))
            {
                lines.Add("Error (" + failure.Item.TargetPhonePath + "): " + failure.Detail);
            }

            return string.Join(Environment.NewLine, lines);
        }

        private void ApplyMusicWorkspaceThemeStyles()
        {
            musicWorkspacePanel.BackColor = theme.Background;
            musicSearchHost.BackColor = theme.Surface;
            musicSearchBox.BackColor = theme.Surface;
            musicFooterLeftLabel.ForeColor = theme.Muted;
            musicFooterRightLabel.ForeColor = theme.Muted;

            Color adoptTint = theme.SoftFill(theme.Accent);
            baselineAdoptionBanner.BackColor = adoptTint;
            baselineAdoptionRow.BackColor = adoptTint;
            baselineAdoptionLabel.BackColor = adoptTint;
            baselineAdoptionLabel.ForeColor = theme.Accent;
            baselineAdoptionBanner.Paint -= OnBaselineBannerPaint;
            baselineAdoptionBanner.Paint += OnBaselineBannerPaint;
            theme.StyleSemanticButton(adoptBaselineButton, theme.Accent);

            theme.StyleGhostButton(musicUncheckRemovalsButton, subtleBorder: true);
            UpdateWorkspaceTabChrome();
        }

        private void OnBaselineBannerPaint(object? sender, PaintEventArgs e)
        {
            if (sender is Control banner)
            {
                using (var pen = new Pen(theme.SoftBorder(theme.Accent), 1F))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, banner.Width - 1, banner.Height - 1);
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
