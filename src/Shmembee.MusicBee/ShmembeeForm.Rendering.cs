using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Shmembee.Core.AudioSync;
using Shmembee.Core.Reconciliation;
using Shmembee.Infrastructure.Persistence;

namespace MusicBeePlugin
{
    internal sealed partial class ShmembeeForm
    {
        private PlaylistReviewDraft GetOrCreateDraft(HarnessPlaylistRow row)
        {
            if (reviewDrafts.TryGetValue(row.RowId, out PlaylistReviewDraft draft)
                && string.Equals(draft.MusicBeeChecksum, row.MusicBeeChecksum, StringComparison.Ordinal)
                && string.Equals(draft.PhoneChecksum, row.PhoneChecksum, StringComparison.Ordinal))
            {
                draft.IsStale = false;
                draft.HydrateOccurrenceChoicesIfNeeded(row);
                return draft;
            }

            draft = PlaylistReviewDraft.Create(row);
            reviewDrafts[row.RowId] = draft;
            return draft;
        }

        private PlaylistReviewDraft? FindDraft(string rowId) =>
            reviewDrafts.TryGetValue(rowId, out PlaylistReviewDraft value) ? value : null;

        private List<PlaylistReviewDraft> GetConfirmedStagedDrafts() =>
            reviewDrafts.Values
                .Where(item => item.Action != PlaylistLandingAction.None
                    && item.IsConfirmed
                    && !item.IsStale
                    && playlistRows.Any(row =>
                        string.Equals(row.RowId, item.RowId, StringComparison.Ordinal)
                        && row.Diff != null))
                .ToList();

        private void LoadReviewDrafts()
        {
            if (reviewDraftStore == null)
            {
                return;
            }

            try
            {
                foreach (PersistedPlaylistReviewDraft persisted in reviewDraftStore.Load())
                {
                    PlaylistReviewDraft? draft = PlaylistReviewDraft.FromPersisted(persisted);
                    if (draft != null)
                    {
                        reviewDrafts[draft.RowId] = draft;
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private void UpdateDraftFreshness(bool requireConfirmation = false)
        {
            foreach (PlaylistReviewDraft draft in reviewDrafts.Values)
            {
                if (requireConfirmation)
                {
                    draft.IsConfirmed = false;
                }

                HarnessPlaylistRow? row = playlistRows.FirstOrDefault(item =>
                    string.Equals(item.RowId, draft.RowId, StringComparison.Ordinal));
                draft.IsStale = row == null
                    || row.Diff == null
                    || !string.Equals(draft.MusicBeeChecksum, row.MusicBeeChecksum, StringComparison.Ordinal)
                    || !string.Equals(draft.PhoneChecksum, row.PhoneChecksum, StringComparison.Ordinal);
            }
        }

        private void SaveReviewDrafts()
        {
            try
            {
                reviewDraftStore?.Save(
                    reviewDrafts.Values
                        .Where(item => item.Action != PlaylistLandingAction.None)
                        .Select(item => item.ToPersisted()));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        // ---------------- LEFT PANE: PLAYLIST LIST ----------------

        private void RenderPlaylistList()
        {
            int changedCount = 0;
            int stagedCount = 0;
            int ignoredCount = 0;
            int activeTotalCount = 0;

            foreach (HarnessPlaylistRow row in playlistRows)
            {
                bool ignored = controller.IsPlaylistIgnored(row.RowId);
                if (ignored)
                {
                    ignoredCount++;
                    continue;
                }

                activeTotalCount++;
                PlaylistReviewDraft? draft = FindDraft(row.RowId);
                bool isStaged = IsDraftActivelyStaged(row, draft);
                if (isStaged)
                {
                    stagedCount++;
                }

                if (row.VisualState != HarnessPlaylistVisualState.Unchanged
                    || (draft != null && draft.Action != PlaylistLandingAction.None && (!draft.IsConfirmed || draft.IsStale)))
                {
                    changedCount++;
                }
            }

            filterChangedButton.Text = "Changed (" + changedCount + ")";
            filterStagedButton.Text = "Staged (" + stagedCount + ")";
            filterAllButton.Text = "All (" + activeTotalCount + ")";
            filterIgnoredButton.Text = "Ignored (" + ignoredCount + ")";
            filterIgnoredButton.Visible = ignoredCount > 0 || activePlaylistFilter == PlaylistFilterMode.Ignored;

            theme.StyleSegmentedButton(filterChangedButton, activePlaylistFilter == PlaylistFilterMode.Changed);
            theme.StyleSegmentedButton(filterStagedButton, activePlaylistFilter == PlaylistFilterMode.Staged);
            theme.StyleSegmentedButton(filterAllButton, activePlaylistFilter == PlaylistFilterMode.All);
            theme.StyleSegmentedButton(filterIgnoredButton, activePlaylistFilter == PlaylistFilterMode.Ignored);

            string search = playlistSearchBox.Text.Trim();
            List<HarnessPlaylistRow> filtered = playlistRows.Where(row =>
            {
                bool ignored = controller.IsPlaylistIgnored(row.RowId);
                if (activePlaylistFilter == PlaylistFilterMode.Ignored)
                {
                    if (!ignored)
                    {
                        return false;
                    }
                }
                else if (ignored)
                {
                    return false;
                }

                if (search.Length > 0
                    && row.DisplayName.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return false;
                }

                PlaylistReviewDraft? draft = FindDraft(row.RowId);
                if (activePlaylistFilter == PlaylistFilterMode.Staged)
                {
                    return IsDraftActivelyStaged(row, draft);
                }

                if (activePlaylistFilter == PlaylistFilterMode.Changed)
                {
                    return row.VisualState != HarnessPlaylistVisualState.Unchanged
                        || IsDraftActivelyStaged(row, draft)
                        || (draft != null && draft.Action != PlaylistLandingAction.None && (!draft.IsConfirmed || draft.IsStale));
                }

                return true;
            }).ToList();

            string? targetRowId = selectedPlaylistRow?.RowId;
            suppressPlaylistSelectionEvent = true;
            playlistGrid.SuspendLayout();
            try
            {
                playlistGrid.Rows.Clear();
                int selectedIndex = -1;
                for (int i = 0; i < filtered.Count; i++)
                {
                    HarnessPlaylistRow row = filtered[i];
                    int idx = playlistGrid.Rows.Add(row.DisplayName, row.StatusText);
                    playlistGrid.Rows[idx].Tag = row;
                    if (string.Equals(row.RowId, targetRowId, StringComparison.Ordinal))
                    {
                        selectedIndex = idx;
                    }
                }

                if (selectedIndex < 0 && playlistGrid.Rows.Count > 0)
                {
                    selectedIndex = 0;
                }

                if (selectedIndex >= 0)
                {
                    playlistGrid.ClearSelection();
                    playlistGrid.Rows[selectedIndex].Selected = true;
                    playlistGrid.CurrentCell = playlistGrid.Rows[selectedIndex].Cells[0];
                    selectedPlaylistRow = playlistGrid.Rows[selectedIndex].Tag as HarnessPlaylistRow;
                }
                else
                {
                    selectedPlaylistRow = null;
                }
            }
            finally
            {
                playlistGrid.ResumeLayout();
                suppressPlaylistSelectionEvent = false;
            }

            UpdateFooterSummary();
        }

        private static bool IsDraftActivelyStaged(HarnessPlaylistRow row, PlaylistReviewDraft? draft) =>
            row.Diff != null
            && draft != null
            && draft.Action != PlaylistLandingAction.None
            && draft.IsConfirmed
            && !draft.IsStale;

        private void PlaylistGridSelectionChanged(object? sender, EventArgs e)
        {
            if (suppressPlaylistSelectionEvent)
            {
                return;
            }

            HarnessPlaylistRow? next = playlistGrid.CurrentRow?.Tag as HarnessPlaylistRow;
            if (next?.RowId == selectedPlaylistRow?.RowId)
            {
                return;
            }

            selectedPlaylistRow = next;
            checkedOccurrenceKeys.Clear();
            lastCheckedTrackRowIndex = -1;
            activeCategoryFilter = TrackCategoryFilter.All;
            showingOrderTab = false;
            RenderDetailPane();
        }

        private void PlaylistGridCellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0)
            {
                return;
            }

            if (!(playlistGrid.Rows[e.RowIndex].Tag is HarnessPlaylistRow row))
            {
                return;
            }

            bool selectionChanged = !string.Equals(
                selectedPlaylistRow?.RowId,
                row.RowId,
                StringComparison.Ordinal);
            playlistGrid.ClearSelection();
            playlistGrid.Rows[e.RowIndex].Selected = true;
            playlistGrid.CurrentCell = playlistGrid.Rows[e.RowIndex].Cells[0];
            if (selectionChanged && !string.Equals(selectedPlaylistRow?.RowId, row.RowId, StringComparison.Ordinal))
            {
                selectedPlaylistRow = row;
                RenderDetailPane();
            }

            ShowPlaylistContextMenu(row, Cursor.Position);
        }

        private void ShowPlaylistContextMenu(HarnessPlaylistRow row, Point screenLocation)
        {
            ShmembeeDrawing.ClearAndDisposeMenuItems(playlistContextMenu);
            bool hasDiff = row.Diff != null;
            bool ignored = controller.IsPlaylistIgnored(row.RowId);

            if (hasDiff && row.IsPaired)
            {
                var push = new ToolStripMenuItem("Stage MB → Phone");
                push.Click += (_, _) =>
                {
                    if (row.IsAutoPlaylist)
                    {
                        StageSelectedAction(PlaylistLandingAction.TakeMusicBee);
                    }
                    else
                    {
                        ApplyMirrorPreset(PlaylistSide.MusicBee);
                    }
                };
                var pull = new ToolStripMenuItem("Stage MB ← Phone")
                {
                    Enabled = !row.IsAutoPlaylist
                };
                pull.Click += (_, _) => ApplyMirrorPreset(PlaylistSide.Phone);
                playlistContextMenu.Items.Add(push);
                playlistContextMenu.Items.Add(pull);
            }
            else if (hasDiff && !row.IsPaired)
            {
                if (row.MusicBeePlaylistId != null)
                {
                    var copy = new ToolStripMenuItem("Stage Copy to Phone →");
                    copy.Click += (_, _) => StageSelectedAction(PlaylistLandingAction.TakeMusicBee);
                    playlistContextMenu.Items.Add(copy);
                    if (!row.IsAutoPlaylist)
                    {
                        var del = new ToolStripMenuItem("Stage Delete from MusicBee") { ForeColor = theme.DangerColor };
                        del.Click += (_, _) => StageSelectedAction(PlaylistLandingAction.TakePhone);
                        playlistContextMenu.Items.Add(del);
                    }
                }
                else
                {
                    var imp = new ToolStripMenuItem("← Stage Import to MusicBee");
                    imp.Click += (_, _) => StageSelectedAction(PlaylistLandingAction.TakePhone);
                    var del = new ToolStripMenuItem("Stage Delete from Phone") { ForeColor = theme.DangerColor };
                    del.Click += (_, _) => StageSelectedAction(PlaylistLandingAction.TakeMusicBee);
                    playlistContextMenu.Items.Add(imp);
                    playlistContextMenu.Items.Add(del);
                }

                var pair = new ToolStripMenuItem("Pair with another playlist…");
                pair.Click += (_, _) => SafeRunAsync(PairSelectedPlaylistAsync);
                playlistContextMenu.Items.Add(new ToolStripSeparator());
                playlistContextMenu.Items.Add(pair);
            }

            PlaylistReviewDraft? draft = FindDraft(row.RowId);
            if (IsDraftActivelyStaged(row, draft))
            {
                var unstage = new ToolStripMenuItem("Clear staged action");
                unstage.Click += (_, _) => UnstageSelectedPlaylist();
                playlistContextMenu.Items.Add(unstage);
            }

            if (playlistContextMenu.Items.Count > 0)
            {
                playlistContextMenu.Items.Add(new ToolStripSeparator());
            }

            var ignoreItem = new ToolStripMenuItem(ignored ? "Un-ignore playlist" : "Ignore playlist");
            ignoreItem.Click += (_, _) => ToggleIgnoreSelectedPlaylist();
            playlistContextMenu.Items.Add(ignoreItem);

            playlistContextMenu.Show(screenLocation);
        }

        private void PlaylistGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || !(playlistGrid.Rows[e.RowIndex].Tag is HarnessPlaylistRow row))
            {
                return;
            }

            PlaylistReviewDraft? draft = FindDraft(row.RowId);
            bool isSelected = playlistGrid.Rows[e.RowIndex].Selected;
            bool isStaged = IsDraftActivelyStaged(row, draft);
            bool isDeletion = isStaged && draft!.IsDeletion;

            Color bg = isDeletion
                ? theme.DangerSurface
                : isSelected
                    ? theme.SelectionSurface
                    : (e.RowIndex % 2 == 1
                        ? MusicBeeTheme.BlendColours(theme.Surface, theme.Background, 0.14F)
                        : theme.Surface);
            using (var bgBrush = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(bgBrush, e.CellBounds);
            }

            using (var linePen = new Pen(theme.SubtleBorder, 1F))
            {
                e.Graphics.DrawLine(
                    linePen,
                    e.CellBounds.Left,
                    e.CellBounds.Bottom - 1,
                    e.CellBounds.Right,
                    e.CellBounds.Bottom - 1);
            }

            string col = playlistGrid.Columns[e.ColumnIndex].Name;
            if (col == "PlaylistInfo")
            {
                if (isSelected || isStaged)
                {
                    Color stripe = isDeletion ? theme.DangerColor : theme.Accent;
                    using (var barBrush = new SolidBrush(stripe))
                    {
                        e.Graphics.FillRectangle(barBrush, e.CellBounds.Left, e.CellBounds.Top, 3, e.CellBounds.Height);
                    }
                }

                int left = e.CellBounds.Left + 10;
                int rightLimit = e.CellBounds.Right - 4;
                string title = row.DisplayName;
                int autoWidth = 0;
                if (row.IsAutoPlaylist)
                {
                    autoWidth = 42;
                }

                var titleRect = new Rectangle(left, e.CellBounds.Top + 4, Math.Max(40, rightLimit - left - autoWidth), 18);
                TextRenderer.DrawText(
                    e.Graphics,
                    title,
                    theme.BoldFont,
                    titleRect,
                    theme.Foreground,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                if (row.IsAutoPlaylist)
                {
                    Size measured = TextRenderer.MeasureText(
                        e.Graphics,
                        title,
                        theme.BoldFont,
                        titleRect.Size,
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    int badgeX = Math.Min(rightLimit - 40, left + measured.Width + 6);
                    ShmembeeDrawing.DrawPill(
                        e.Graphics,
                        "AUTO",
                        theme.SmallBoldFont,
                        new Point(badgeX, e.CellBounds.Top + 5),
                        40,
                        16,
                        theme.SoftFill(theme.InfoColor),
                        theme.SoftBorder(theme.InfoColor),
                        theme.InfoColor,
                        radius: 4);
                }

                string sub = BuildPlaylistSubtext(row);
                var subRect = new Rectangle(left, e.CellBounds.Top + 23, Math.Max(40, rightLimit - left), 16);
                TextRenderer.DrawText(
                    e.Graphics,
                    sub,
                    theme.SmallFont,
                    subRect,
                    theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
            }
            else if (col == "PlaylistBadge")
            {
                GetPlaylistBadge(row, draft, out string badgeText, out Color badgeColor);
                Size measured = TextRenderer.MeasureText(
                    e.Graphics,
                    badgeText,
                    theme.SmallBoldFont,
                    new Size(e.CellBounds.Width - 10, 20),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                int pillWidth = Math.Min(e.CellBounds.Width - 10, measured.Width + 14);
                int x = Math.Max(e.CellBounds.Left + 2, e.CellBounds.Right - pillWidth - 8);
                int y = e.CellBounds.Top + ((e.CellBounds.Height - 20) / 2);
                ShmembeeDrawing.DrawPill(
                    e.Graphics,
                    badgeText,
                    theme.SmallBoldFont,
                    new Point(x, y),
                    pillWidth,
                    20,
                    theme.SoftFill(badgeColor),
                    theme.SoftBorder(badgeColor),
                    badgeColor);
                e.Handled = true;
            }
        }

        private static string BuildPlaylistSubtext(HarnessPlaylistRow row)
        {
            if (row.VisualState == HarnessPlaylistVisualState.Attention)
            {
                return row.StatusText.Replace("ATTENTION: ", string.Empty);
            }

            if (row.Diff == null)
            {
                return row.StatusText;
            }

            if (!row.IsPaired)
            {
                return row.MusicBeePlaylistId != null
                    ? "MusicBee only · " + row.MusicBeeTrackCount + " tracks"
                    : "Phone only · " + row.PhoneTrackCount + " tracks";
            }

            if (row.VisualState == HarnessPlaylistVisualState.OrderOnly)
            {
                return row.MusicBeeTrackCount + " tracks · " + Math.Max(1, row.OrderMoveCount) + " moved";
            }

            if (row.VisualState == HarnessPlaylistVisualState.Unchanged)
            {
                return row.MusicBeeTrackCount + " tracks · Up to date";
            }

            return row.MusicBeeTrackCount + " MB · " + row.PhoneTrackCount + " Phone · " + row.TotalDiffCount + " diffs";
        }

        private void GetPlaylistBadge(
            HarnessPlaylistRow row,
            PlaylistReviewDraft? draft,
            out string text,
            out Color color)
        {
            if (IsDraftActivelyStaged(row, draft))
            {
                if (draft!.IsDeletion)
                {
                    text = "Delete ✕";
                    color = theme.DangerColor;
                    return;
                }

                if (draft.Action == PlaylistLandingAction.TakeMusicBee)
                {
                    text = "→ Phone";
                    color = theme.Accent;
                    return;
                }

                if (draft.Action == PlaylistLandingAction.TakePhone)
                {
                    text = "← MB";
                    color = theme.Accent;
                    return;
                }

                text = "Custom ✓";
                color = theme.Accent;
                return;
            }

            if (draft != null && draft.Action != PlaylistLandingAction.None && (!draft.IsConfirmed || draft.IsStale))
            {
                text = "Re-review";
                color = theme.WarningColor;
                return;
            }

            if (row.VisualState == HarnessPlaylistVisualState.Attention)
            {
                text = "⚠ Attention";
                color = theme.WarningColor;
                return;
            }

            if (row.Diff == null)
            {
                text = "Synced ✓";
                color = theme.SuccessColor;
                return;
            }

            if (!row.IsPaired)
            {
                if (row.MusicBeePlaylistId != null)
                {
                    text = "MB only";
                    color = theme.SuccessColor;
                }
                else
                {
                    text = "Phone";
                    color = theme.InfoColor;
                }

                return;
            }

            if (row.VisualState == HarnessPlaylistVisualState.OrderOnly)
            {
                text = "Order";
                color = theme.Muted;
                return;
            }

            if (row.VisualState == HarnessPlaylistVisualState.Unchanged)
            {
                text = "Synced ✓";
                color = theme.SuccessColor;
                return;
            }

            text = row.TotalDiffCount > 0
                ? row.TotalDiffCount + " diffs"
                : "Diff";
            color = row.UnmatchedCount > 0 ? theme.WarningColor : theme.InfoColor;
        }

        // ---------------- RIGHT PANE: DETAIL INSPECTOR ----------------

        private void RenderDetailPane()
        {
            HarnessPlaylistRow? row = selectedPlaylistRow;
            if (row == null)
            {
                detailEmptyTitle.Text = playlistRows.Count == 0
                    ? "No playlists loaded"
                    : "No playlists match this filter";
                detailEmptyBody.Text = playlistRows.Count == 0
                    ? "Click Refresh to scan your MusicBee library and connected phone over ADB."
                    : "Switch filter tabs (Changed / Staged / All) or clear the search box on the left.";
                detailEmptyPairButton.Visible = false;
                detailEmptyPanel.Visible = true;
                detailContentPanel.Visible = false;
                detailEmptyPanel.BringToFront();
                UpdateFooterSummary();
                return;
            }

            if (row.Diff == null)
            {
                detailEmptyTitle.Text = row.DisplayName;
                detailEmptyBody.Text = row.StatusText
                    + (row.VisualState == HarnessPlaylistVisualState.Attention
                        ? "\r\n\r\nResolve the duplicate or unreadable playlist, or pair it manually, then refresh."
                        : "\r\n\r\nThis playlist was already processed against the loaded snapshot. Click Refresh to compare again.");
                detailEmptyPairButton.Visible = false;
                detailEmptyPanel.Visible = true;
                detailContentPanel.Visible = false;
                detailEmptyPanel.BringToFront();
                UpdateFooterSummary();
                return;
            }

            detailEmptyPanel.Visible = false;
            detailContentPanel.Visible = true;
            detailContentPanel.BringToFront();

            PlaylistReviewDraft? existingDraft = FindDraft(row.RowId);
            bool isStaged = IsDraftActivelyStaged(row, existingDraft);
            bool isIgnored = controller.IsPlaylistIgnored(row.RowId);

            string titleTag = row.IsAutoPlaylist
                ? "  [AUTO]"
                : !row.IsPaired
                    ? (row.MusicBeePlaylistId != null ? "  [MusicBee Only]" : "  [Phone Only]")
                    : string.Empty;
            detailTitleLabel.Text = row.DisplayName + titleTag + (isIgnored ? "  (Ignored)" : string.Empty);

            if (row.IsPaired)
            {
                var parts = new List<string>
                {
                    row.MusicBeeTrackCount + " MusicBee",
                    row.PhoneTrackCount + " Phone"
                };
                if (row.TotalDiffCount > 0)
                {
                    parts.Add(row.TotalDiffCount + " diffs (+" + row.AddedMusicBeeCount + " MB, +" + row.AddedPhoneCount + " Phone, −" + row.RemovedCount + " removed)");
                }
                else if (row.OrderMoveCount > 0)
                {
                    parts.Add(row.OrderMoveCount + " tracks reordered");
                }
                else
                {
                    parts.Add("Up to date");
                }

                if (row.UnmatchedCount > 0)
                {
                    parts.Add(row.UnmatchedCount + " unmatched");
                }

                if (row.IsAutoPlaylist)
                {
                    parts.Add("Read-only Auto-Playlist in MusicBee");
                }

                detailMetaLabel.Text = string.Join(" · ", parts);
            }
            else
            {
                int count = row.MusicBeePlaylistId != null ? row.MusicBeeTrackCount : row.PhoneTrackCount;
                detailMetaLabel.Text = (row.MusicBeePlaylistId != null
                    ? count + " tracks in MusicBee · Not yet on Phone"
                    : count + " tracks on Phone · Not yet in MusicBee")
                    + (row.UnmatchedCount > 0 ? " · " + row.UnmatchedCount + " unresolved" : string.Empty);
            }

            // Configure action buttons without duplicating strategy presets
            bool pairedEditable = row.IsPaired && !row.IsAutoPlaylist;
            stageMbToPhoneButton.Visible = (!row.IsPaired && row.MusicBeePlaylistId != null)
                || (row.IsPaired && row.IsAutoPlaylist);
            stageMbToPhoneButton.Text = row.IsPaired ? "Push MB → Phone" : "Copy → Phone";
            stagePhoneToMbButton.Visible = !row.IsPaired && row.MusicBeePlaylistId == null;
            stagePhoneToMbButton.Text = "← Import to MB";
            stagePhoneToMbButton.Enabled = !busy;

            stageCustomButton.Visible = pairedEditable;
            stageCustomButton.Text = isStaged
                ? "✓ Staged"
                : "Stage Changes";

            pairPlaylistButton.Visible = !row.IsPaired;
            deletePlaylistButton.Visible = !row.IsPaired && !row.IsAutoPlaylist;
            deletePlaylistButton.Text = row.MusicBeePlaylistId == null
                ? "Delete from Phone"
                : "Delete from MB";

            unstagePlaylistButton.Visible = isStaged;
            ignorePlaylistButton.Text = isIgnored ? "Un-ignore" : "Ignore";

            // Style active staged button
            if (isStaged && existingDraft!.Action == PlaylistLandingAction.TakeMusicBee && !existingDraft.IsDeletion)
            {
                theme.StylePrimaryButton(stageMbToPhoneButton);
            }
            else
            {
                theme.StyleSecondaryButton(stageMbToPhoneButton);
            }

            if (isStaged && existingDraft!.Action == PlaylistLandingAction.TakePhone && !existingDraft.IsDeletion)
            {
                theme.StylePrimaryButton(stagePhoneToMbButton);
            }
            else
            {
                theme.StyleSecondaryButton(stagePhoneToMbButton);
            }

            if (isStaged && pairedEditable)
            {
                theme.StylePrimaryButton(stageCustomButton);
            }
            else
            {
                theme.StyleSemanticButton(stageCustomButton, theme.Accent);
            }

            if (isStaged && existingDraft!.IsDeletion)
            {
                deletePlaylistButton.Text = "✓ " + deletePlaylistButton.Text;
            }

            UpdateDynamicActionTooltips(row, isIgnored);

            // Tabs visibility
            detailTabBar.Visible = row.IsPaired;
            if (!row.IsPaired)
            {
                showingOrderTab = false;
            }

            tracksTabButton.Text = "Track Choices (" + row.TotalDiffCount + " diffs)";
            orderTabButton.Text = row.OrderMoveCount > 0
                ? "Track Order  ● " + row.OrderMoveCount + " moved"
                : "Track Order";

            tracksPresetRow.Visible = pairedEditable;
            presetStrip.Visible = pairedEditable;
            if (trackGrid.Columns["Select"] != null)
            {
                trackGrid.Columns["Select"]!.Visible = pairedEditable;
            }

            SwitchDetailTab(showingOrderTab);
            UpdateFooterSummary();
        }

        private void SwitchDetailTab(bool orderTab)
        {
            showingOrderTab = orderTab;
            tracksTabPanel.Visible = !orderTab;
            orderTabPanel.Visible = orderTab;
            theme.StyleSegmentedButton(tracksTabButton, !orderTab);
            theme.StyleSegmentedButton(orderTabButton, orderTab);

            if (orderTab)
            {
                orderTabPanel.BringToFront();
                SyncOrderRadiosFromDraft();
                RenderOrderGrid();
            }
            else
            {
                tracksTabPanel.BringToFront();
                RenderTrackGrid();
            }
        }

        private void StageSelectedAction(PlaylistLandingAction action)
        {
            if (selectedPlaylistRow == null || selectedPlaylistRow.Diff == null)
            {
                return;
            }

            if (selectedPlaylistRow.IsPaired && selectedPlaylistRow.IsAutoPlaylist && action == PlaylistLandingAction.TakePhone)
            {
                return;
            }

            SetPlaylistAction(selectedPlaylistRow, action, toggleOffIfSame: true);
            SaveReviewDrafts();
            RenderPlaylistList();
            RenderDetailPane();
        }

        private void StageOneSidedDelete()
        {
            if (selectedPlaylistRow == null || selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                return;
            }

            PlaylistLandingAction deleteAction = selectedPlaylistRow.MusicBeePlaylistId == null
                ? PlaylistLandingAction.TakeMusicBee
                : PlaylistLandingAction.TakePhone;
            StageSelectedAction(deleteAction);
        }

        private void StageCustomDraft()
        {
            if (selectedPlaylistRow?.Diff == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            MaterializeMirroredChoicesIfNeeded(selectedPlaylistRow, draft);
            draft.Action = PlaylistLandingAction.Custom;
            draft.IsConfirmed = true;
            draft.IsDeletion = false;
            if (!draft.OrderSide.HasValue)
            {
                draft.OrderSide = PlaylistSide.MusicBee;
            }

            SaveReviewDrafts();
            RenderPlaylistList();
            RenderDetailPane();
        }

        private static void MaterializeMirroredChoicesIfNeeded(
            HarnessPlaylistRow row,
            PlaylistReviewDraft draft)
        {
            if (row.Diff == null
                || !row.IsPaired
                || (draft.Action != PlaylistLandingAction.TakeMusicBee
                    && draft.Action != PlaylistLandingAction.TakePhone))
            {
                return;
            }

            PlaylistSide side = draft.Action == PlaylistLandingAction.TakeMusicBee
                ? PlaylistSide.MusicBee
                : PlaylistSide.Phone;
            foreach (PlaylistOccurrence occ in row.Diff.Occurrences)
            {
                bool onSide = side == PlaylistSide.MusicBee
                    ? occ.MusicBeeEntry != null
                    : occ.PhoneEntry != null;
                TryApplyKeepChoice(draft, occ, keep: onSide);
            }

            if (!draft.OrderSide.HasValue)
            {
                draft.OrderSide = side;
            }
        }

        private static OccurrenceChoice EffectiveChoiceFor(
            PlaylistOccurrence occ,
            PlaylistReviewDraft draft,
            bool isPaired)
        {
            if (isPaired && draft.IsConfirmed)
            {
                if (draft.Action == PlaylistLandingAction.TakeMusicBee)
                {
                    if (occ.MusicBeeEntry == null)
                    {
                        return OccurrenceChoice.Exclude;
                    }

                    return !occ.IsChoiceBlocked(OccurrenceChoice.MusicBee, out _)
                        ? OccurrenceChoice.MusicBee
                        : occ.Membership == OccurrenceMembership.Both
                            && !occ.IsChoiceBlocked(OccurrenceChoice.Phone, out _)
                            ? OccurrenceChoice.Phone
                            : OccurrenceChoice.Exclude;
                }

                if (draft.Action == PlaylistLandingAction.TakePhone)
                {
                    if (occ.PhoneEntry == null)
                    {
                        return OccurrenceChoice.Exclude;
                    }

                    return !occ.IsChoiceBlocked(OccurrenceChoice.Phone, out _)
                        ? OccurrenceChoice.Phone
                        : occ.Membership == OccurrenceMembership.Both
                            && !occ.IsChoiceBlocked(OccurrenceChoice.MusicBee, out _)
                            ? OccurrenceChoice.MusicBee
                            : OccurrenceChoice.Exclude;
                }
            }

            return draft.ChoiceFor(occ);
        }

        private static IEnumerable<PlaylistOccurrenceDecision> EffectiveDecisionsFor(
            IEnumerable<PlaylistOccurrence> occurrences,
            PlaylistReviewDraft draft,
            bool isPaired) =>
            occurrences.Select(occ => new PlaylistOccurrenceDecision(
                occ.Key,
                EffectiveChoiceFor(occ, draft, isPaired)));

        private void UnstageSelectedPlaylist()
        {
            if (selectedPlaylistRow == null)
            {
                return;
            }

            PlaylistReviewDraft? draft = FindDraft(selectedPlaylistRow.RowId);
            if (draft != null)
            {
                draft.Action = PlaylistLandingAction.None;
                draft.IsConfirmed = false;
                draft.IsDeletion = false;
                SaveReviewDrafts();
            }

            RenderPlaylistList();
            RenderDetailPane();
        }

        private void ToggleIgnoreSelectedPlaylist()
        {
            if (selectedPlaylistRow == null)
            {
                return;
            }

            bool nextIgnored = !controller.IsPlaylistIgnored(selectedPlaylistRow.RowId);
            controller.SetPlaylistIgnored(selectedPlaylistRow.RowId, nextIgnored);
            if (nextIgnored)
            {
                PlaylistReviewDraft? draft = FindDraft(selectedPlaylistRow.RowId);
                if (draft != null)
                {
                    draft.Action = PlaylistLandingAction.None;
                    draft.IsConfirmed = false;
                    draft.IsDeletion = false;
                    SaveReviewDrafts();
                }
            }

            RenderPlaylistList();
            RenderDetailPane();
        }

        private void SetPlaylistAction(
            HarnessPlaylistRow row,
            PlaylistLandingAction action,
            bool toggleOffIfSame)
        {
            PlaylistReviewDraft draft = GetOrCreateDraft(row);
            draft.Action = toggleOffIfSame && draft.Action == action && draft.IsConfirmed
                ? PlaylistLandingAction.None
                : action;
            draft.OrderSide = draft.Action == PlaylistLandingAction.TakeMusicBee
                ? PlaylistSide.MusicBee
                : draft.Action == PlaylistLandingAction.TakePhone
                    ? PlaylistSide.Phone
                    : (PlaylistSide?)null;
            draft.IsConfirmed = draft.Action != PlaylistLandingAction.None
                && draft.Action != PlaylistLandingAction.Custom;
            draft.IsDeletion = draft.Action != PlaylistLandingAction.None
                && !row.IsPaired
                && ((row.MusicBeePlaylistId != null && draft.Action == PlaylistLandingAction.TakePhone)
                    || (row.MusicBeePlaylistId == null && draft.Action == PlaylistLandingAction.TakeMusicBee));
        }

        // ---------------- TRACKS TAB: FILTER, SORT, MASS-SELECT, PAINT ----------------

        private void RenderTrackGrid(bool pruneHiddenChecks = false)
        {
            HarnessPlaylistRow? row = selectedPlaylistRow;
            if (row?.Diff == null)
            {
                visibleTrackItems.Clear();
                trackGrid.Rows.Clear();
                UpdateSelectionBanner();
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(row);
            IReadOnlyList<PlaylistOccurrence> allOccurrences = row.Diff.Occurrences;
            bool paired = row.IsPaired;

            // Compute category counts
            int diffCount = 0;
            int addedMb = 0;
            int addedPhone = 0;
            int removed = 0;
            int pathFix = 0;
            int unmatched = 0;
            var items = new List<TrackRowItem>(allOccurrences.Count);

            foreach (PlaylistOccurrence occ in allOccurrences)
            {
                bool isUnmatched = IsOccurrenceUnmatched(occ);
                bool isDiff = !paired
                    || occ.Membership != OccurrenceMembership.Both
                    || occ.HasPhonePathDifference
                    || isUnmatched;
                if (isDiff)
                {
                    diffCount++;
                }

                if (occ.Change == PlaylistOccurrenceChange.AddedInMusicBee)
                {
                    addedMb++;
                }
                else if (occ.Change == PlaylistOccurrenceChange.AddedOnPhone)
                {
                    addedPhone++;
                }
                else if (occ.Change == PlaylistOccurrenceChange.RemovedFromMusicBee
                    || occ.Change == PlaylistOccurrenceChange.RemovedFromPhone)
                {
                    removed++;
                }

                if (occ.HasPhonePathDifference)
                {
                    pathFix++;
                }

                if (isUnmatched)
                {
                    unmatched++;
                }

                items.Add(BuildTrackRowItem(occ, draft, isUnmatched, paired));
            }

            if ((activeCategoryFilter == TrackCategoryFilter.AddedMusicBee && (!paired || addedMb == 0))
                || (activeCategoryFilter == TrackCategoryFilter.AddedPhone && (!paired || addedPhone == 0))
                || (activeCategoryFilter == TrackCategoryFilter.Removed && (!paired || removed == 0))
                || (activeCategoryFilter == TrackCategoryFilter.PathUpdated && (!paired || pathFix == 0))
                || (activeCategoryFilter == TrackCategoryFilter.Unmatched && unmatched == 0)
                || (activeCategoryFilter == TrackCategoryFilter.AllTracks && !paired))
            {
                activeCategoryFilter = TrackCategoryFilter.All;
            }

            UpdateCategoryChips(paired, allOccurrences.Count, diffCount, addedMb, addedPhone, removed, pathFix, unmatched);

            string search = trackSearchBox.Text.Trim();
            IEnumerable<TrackRowItem> query = items;

            switch (activeCategoryFilter)
            {
                case TrackCategoryFilter.All:
                    if (paired)
                    {
                        query = query.Where(item =>
                            item.Occurrence.Membership != OccurrenceMembership.Both
                            || item.Occurrence.HasPhonePathDifference
                            || item.IsUnmatched);
                    }

                    break;
                case TrackCategoryFilter.AddedMusicBee:
                    query = query.Where(item => item.Occurrence.Change == PlaylistOccurrenceChange.AddedInMusicBee);
                    break;
                case TrackCategoryFilter.AddedPhone:
                    query = query.Where(item => item.Occurrence.Change == PlaylistOccurrenceChange.AddedOnPhone);
                    break;
                case TrackCategoryFilter.Removed:
                    query = query.Where(item =>
                        item.Occurrence.Change == PlaylistOccurrenceChange.RemovedFromMusicBee
                        || item.Occurrence.Change == PlaylistOccurrenceChange.RemovedFromPhone);
                    break;
                case TrackCategoryFilter.PathUpdated:
                    query = query.Where(item => item.Occurrence.HasPhonePathDifference);
                    break;
                case TrackCategoryFilter.Unmatched:
                    query = query.Where(item => item.IsUnmatched);
                    break;
                case TrackCategoryFilter.AllTracks:
                    break;
            }

            if (search.Length > 0)
            {
                query = query.Where(item =>
                    item.PrimaryText.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
                    || item.SecondaryText.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
                    || item.RawPath.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            // Sort
            query = ApplyTrackSort(query, paired);
            visibleTrackItems = query.ToList();

            // Prune checked keys that no longer exist on this playlist (and hidden rows when filtering).
            var validKeys = pruneHiddenChecks
                ? new HashSet<string>(visibleTrackItems.Select(i => i.Occurrence.Key), StringComparer.Ordinal)
                : new HashSet<string>(allOccurrences.Select(o => o.Key), StringComparer.Ordinal);
            checkedOccurrenceKeys.RemoveWhere(k => !validKeys.Contains(k));

            int firstVisible = trackGrid.FirstDisplayedScrollingRowIndex;
            trackGrid.SuspendLayout();
            try
            {
                trackGrid.Rows.Clear();
                foreach (TrackRowItem item in visibleTrackItems)
                {
                    int idx = trackGrid.Rows.Add(
                        string.Empty,
                        item.PrimaryText,
                        item.SecondaryText,
                        item.ChangeLabel,
                        item.DecisionLabel);
                    trackGrid.Rows[idx].Tag = item;
                    trackGrid.Rows[idx].Cells["Track"].ToolTipText = item.RawPath;
                    trackGrid.Rows[idx].Cells["Change"].ToolTipText = item.Tooltip;
                    trackGrid.Rows[idx].Cells["Decision"].ToolTipText = item.BlockedReason ?? string.Empty;
                }

                if (firstVisible >= 0 && firstVisible < trackGrid.Rows.Count)
                {
                    trackGrid.FirstDisplayedScrollingRowIndex = firstVisible;
                }
            }
            finally
            {
                trackGrid.ResumeLayout();
            }

            UpdateTrackSortGlyphs();
            UpdateSelectionBanner();
            UpdateTrackFooter(row, draft, allOccurrences.Count, visibleTrackItems.Count);
        }

        private TrackRowItem BuildTrackRowItem(
            PlaylistOccurrence occ,
            PlaylistReviewDraft draft,
            bool isUnmatched,
            bool isPaired)
        {
            string? mbUrl = occ.MusicBeeEntry?.MusicBeeValue
                ?? occ.MusicBeeEntry?.SourceValue
                ?? occ.PhoneEntry?.MusicBeeValue;
            string rawPath = occ.MusicBeeEntry?.SourceValue ?? occ.PhoneEntry?.SourceValue ?? string.Empty;
            TrackDisplayInfo? meta = mbUrl != null && controller.TrackMetadata.TryGetValue(mbUrl, out TrackDisplayInfo? found)
                ? found
                : null;

            string primary;
            string secondary;
            if (showPathsCheck.Checked || meta == null)
            {
                primary = meta != null && !showPathsCheck.Checked
                    ? meta.DisplayTitle
                    : showPathsCheck.Checked
                        ? rawPath
                        : Path.GetFileName(rawPath);
                secondary = showPathsCheck.Checked
                    ? (meta?.DisplayTitle ?? string.Empty)
                    : rawPath;
            }
            else
            {
                primary = meta.DisplayTitle;
                secondary = meta.Album;
                string dur = ShmembeeDrawing.FormatDuration(meta.DurationSeconds);
                if (!string.IsNullOrEmpty(dur))
                {
                    secondary = string.IsNullOrEmpty(secondary) ? dur : secondary + " · " + dur;
                }
            }

            OccurrenceChoice choice = EffectiveChoiceFor(occ, draft, isPaired);
            bool isKept = choice != OccurrenceChoice.Exclude;
            string? blockedReason = null;
            if (occ.Membership == OccurrenceMembership.MusicBeeOnly)
            {
                occ.IsChoiceBlocked(OccurrenceChoice.MusicBee, out blockedReason);
            }
            else if (occ.Membership == OccurrenceMembership.PhoneOnly)
            {
                occ.IsChoiceBlocked(OccurrenceChoice.Phone, out blockedReason);
            }

            string changeLabel;
            Color changeColor;
            string tooltip;
            if (isUnmatched)
            {
                changeLabel = "⚠ Unmatched";
                changeColor = theme.WarningColor;
                tooltip = blockedReason ?? occ.PhoneEntry?.UnavailableReason ?? "Could not match track uniquely.";
                if (!string.IsNullOrEmpty(tooltip))
                {
                    secondary = tooltip;
                }
            }
            else if (occ.HasPhonePathDifference)
            {
                changeLabel = "↪ Path Fix";
                changeColor = theme.Accent;
                tooltip = "Updates stale phone playlist path to the current phone media path.";
                secondary = string.IsNullOrEmpty(secondary) ? "Phone path updated" : secondary + " · Path updated";
            }
            else if (occ.Change == PlaylistOccurrenceChange.AddedInMusicBee)
            {
                changeLabel = "+ Added MB";
                changeColor = theme.SuccessColor;
                tooltip = "Added to the MusicBee playlist since the accepted baseline.";
            }
            else if (occ.Change == PlaylistOccurrenceChange.AddedOnPhone)
            {
                changeLabel = "+ Added Phone";
                changeColor = theme.InfoColor;
                tooltip = "Added to the phone playlist since the accepted baseline.";
            }
            else if (occ.Change == PlaylistOccurrenceChange.RemovedFromPhone)
            {
                changeLabel = "− Rem Phone";
                changeColor = theme.WarningColor;
                tooltip = "Removed from the phone playlist since the accepted baseline (excluded by default).";
                secondary = string.IsNullOrEmpty(secondary) ? "Removed on phone" : secondary + " · Removed on phone";
            }
            else if (occ.Change == PlaylistOccurrenceChange.RemovedFromMusicBee)
            {
                changeLabel = "− Rem MB";
                changeColor = theme.WarningColor;
                tooltip = "Removed from the MusicBee playlist since the accepted baseline (excluded by default).";
                secondary = string.IsNullOrEmpty(secondary) ? "Removed in MusicBee" : secondary + " · Removed in MusicBee";
            }
            else
            {
                changeLabel = "Matched";
                changeColor = theme.SuccessColor;
                tooltip = "Present in both playlists.";
            }

            if (!string.IsNullOrWhiteSpace(mbUrl)
                && controller.TryGetPendingAudioSyncItem(mbUrl, out AudioSyncItem? pendingAudio)
                && pendingAudio != null)
            {
                string queuedBadge = pendingAudio.Action == AudioSyncActionKind.Moved
                    ? "Path updated by Music Sync"
                    : "Queued in Music Sync";
                secondary = string.IsNullOrEmpty(secondary)
                    ? queuedBadge
                    : secondary + " · " + queuedBadge;
            }

            string decisionLabel = isUnmatched && occ.PhoneEntry != null
                ? "Match…"
                : isKept
                    ? "Keep"
                    : "Drop";

            return new TrackRowItem(
                occ,
                primary,
                secondary,
                rawPath,
                mbUrl,
                changeLabel,
                changeColor,
                tooltip,
                decisionLabel,
                isKept,
                isUnmatched,
                blockedReason);
        }

        private IEnumerable<TrackRowItem> ApplyTrackSort(IEnumerable<TrackRowItem> items, bool paired)
        {
            if (trackSortColumn == TrackSortColumn.Default)
            {
                // Pin unresolved/unmatched tracks to the top on one-sided playlists!
                return paired
                    ? items
                    : items.OrderByDescending(i => i.IsUnmatched);
            }

            Func<TrackRowItem, string> keySelector = trackSortColumn switch
            {
                TrackSortColumn.Track => item => item.PrimaryText,
                TrackSortColumn.Detail => item => item.SecondaryText,
                TrackSortColumn.Change => item => item.ChangeLabel,
                TrackSortColumn.Decision => item => item.DecisionLabel,
                _ => item => item.PrimaryText
            };

            return trackSortDescending
                ? items.OrderByDescending(keySelector, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(keySelector, StringComparer.OrdinalIgnoreCase);
        }

        private void UpdateCategoryChips(
            bool paired,
            int totalCount,
            int diffCount,
            int addedMb,
            int addedPhone,
            int removed,
            int pathFix,
            int unmatched)
        {
            chipAllButton.Text = paired ? "Diffs (" + diffCount + ")" : "All (" + totalCount + ")";
            chipAddedMbButton.Text = "+ MB (" + addedMb + ")";
            chipAddedPhoneButton.Text = "+ Phone (" + addedPhone + ")";
            chipRemovedButton.Text = "− Removed (" + removed + ")";
            chipPathButton.Text = "↪ Path (" + pathFix + ")";
            chipUnmatchedButton.Text = "⚠ Unmatched (" + unmatched + ")";
            chipAllTracksButton.Text = "All tracks (" + totalCount + ")";

            chipAddedMbButton.Visible = paired && addedMb > 0;
            chipAddedPhoneButton.Visible = paired && addedPhone > 0;
            chipRemovedButton.Visible = paired && removed > 0;
            chipPathButton.Visible = paired && pathFix > 0;
            chipUnmatchedButton.Visible = unmatched > 0;
            chipAllTracksButton.Visible = paired;

            theme.StyleSegmentedButton(chipAllButton, activeCategoryFilter == TrackCategoryFilter.All);
            theme.StyleSegmentedButton(chipAddedMbButton, activeCategoryFilter == TrackCategoryFilter.AddedMusicBee, theme.SuccessColor);
            theme.StyleSegmentedButton(chipAddedPhoneButton, activeCategoryFilter == TrackCategoryFilter.AddedPhone, theme.InfoColor);
            theme.StyleSegmentedButton(chipRemovedButton, activeCategoryFilter == TrackCategoryFilter.Removed, theme.WarningColor);
            theme.StyleSegmentedButton(chipPathButton, activeCategoryFilter == TrackCategoryFilter.PathUpdated, theme.Accent);
            theme.StyleSegmentedButton(chipUnmatchedButton, activeCategoryFilter == TrackCategoryFilter.Unmatched, theme.DangerColor);
            theme.StyleSegmentedButton(chipAllTracksButton, activeCategoryFilter == TrackCategoryFilter.AllTracks);
        }

        private void UpdateSelectionBanner()
        {
            int count = checkedOccurrenceKeys.Count;
            bool pairedEditable = selectedPlaylistRow?.IsPaired == true && !selectedPlaylistRow.IsAutoPlaylist;
            selectionBanner.Visible = count > 0 && pairedEditable;
            if (!selectionBanner.Visible)
            {
                return;
            }

            selectionBannerLabel.Text = count + " track" + (count == 1 ? string.Empty : "s") + " selected";
            keepSelectedButton.Text = "✓ Keep " + count;
            excludeSelectedButton.Text = "✕ Exclude " + count;
            selectAllVisibleButton.Text = "Select all " + visibleTrackItems.Count;

            bool canMatchPair = false;
            if (count == 2 && selectedPlaylistRow?.Diff != null)
            {
                List<PlaylistOccurrence> pair = selectedPlaylistRow.Diff.Occurrences
                    .Where(o => checkedOccurrenceKeys.Contains(o.Key))
                    .ToList();
                canMatchPair = pair.Count == 2
                    && pair.Count(o => o.Membership == OccurrenceMembership.MusicBeeOnly) == 1
                    && pair.Count(o => o.Membership == OccurrenceMembership.PhoneOnly) == 1;
            }

            matchSelectedPairButton.Visible = canMatchPair;
        }

        private void UpdateTrackFooter(
            HarnessPlaylistRow row,
            PlaylistReviewDraft draft,
            int totalCount,
            int shownCount)
        {
            trackFooterLeftLabel.Text = "Showing " + shownCount + " of " + totalCount + " tracks"
                + (row.IsPaired ? "  ·  Shift-click checkboxes for range select · Space toggles decision" : string.Empty);

            if (row.IsPaired && row.Diff != null)
            {
                int kept = row.Diff.Occurrences.Count(o => EffectiveChoiceFor(o, draft, row.IsPaired) != OccurrenceChoice.Exclude);
                string orderName = draft.OrderSide == PlaylistSide.Phone ? "Phone" : "MusicBee";
                trackFooterRightLabel.Text = "Final result: " + kept + " tracks · Order: " + orderName;
            }
            else
            {
                trackFooterRightLabel.Text = row.PhoneBackingName ?? string.Empty;
            }
        }

        private void TrackGridColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.ColumnIndex < 0)
            {
                return;
            }

            string col = trackGrid.Columns[e.ColumnIndex].Name;
            if (col == "Select")
            {
                if (visibleTrackItems.Count > 0
                    && visibleTrackItems.All(item => checkedOccurrenceKeys.Contains(item.Occurrence.Key)))
                {
                    ClearTrackSelection();
                }
                else
                {
                    SelectAllVisibleTracks();
                }

                return;
            }

            TrackSortColumn clicked = col switch
            {
                "Track" => TrackSortColumn.Track,
                "Detail" => TrackSortColumn.Detail,
                "Change" => TrackSortColumn.Change,
                "Decision" => TrackSortColumn.Decision,
                _ => TrackSortColumn.Default
            };

            if (trackSortColumn == clicked)
            {
                trackSortDescending = !trackSortDescending;
            }
            else
            {
                trackSortColumn = clicked;
                trackSortDescending = false;
            }

            lastCheckedTrackRowIndex = -1;
            RenderTrackGrid();
        }

        private void UpdateTrackSortGlyphs()
        {
            foreach (DataGridViewColumn col in trackGrid.Columns)
            {
                col.HeaderCell.SortGlyphDirection = SortOrder.None;
            }

            string? colName = trackSortColumn switch
            {
                TrackSortColumn.Track => "Track",
                TrackSortColumn.Detail => "Detail",
                TrackSortColumn.Change => "Change",
                TrackSortColumn.Decision => "Decision",
                _ => null
            };
            if (colName != null && trackGrid.Columns[colName] != null)
            {
                trackGrid.Columns[colName]!.HeaderCell.SortGlyphDirection =
                    trackSortDescending ? SortOrder.Descending : SortOrder.Ascending;
            }
        }

        private void TrackGridKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && trackGrid.CurrentRow?.Tag is TrackRowItem item && !busy)
            {
                ToggleTrackKeepExclude(item);
                e.Handled = true;
            }
        }

        private void TrackGridCellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || busy)
            {
                return;
            }

            if (!(trackGrid.Rows[e.RowIndex].Tag is TrackRowItem item))
            {
                return;
            }

            if (e.Button == MouseButtons.Right)
            {
                trackGrid.ClearSelection();
                trackGrid.Rows[e.RowIndex].Selected = true;
                trackGrid.CurrentCell = trackGrid.Rows[e.RowIndex].Cells[1];
                ShowTrackContextMenu(item, Cursor.Position);
                return;
            }

            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            string col = trackGrid.Columns[e.ColumnIndex].Name;
            if (col == "Select")
            {
                ToggleRowCheckbox(e.RowIndex, item.Occurrence.Key, ModifierKeys.HasFlag(Keys.Shift));
                return;
            }

            if (col == "Decision")
            {
                if (item.IsUnmatched && item.Occurrence.PhoneEntry != null)
                {
                    int colWidth = trackGrid.Columns[e.ColumnIndex].Width;
                    if (e.X < colWidth - 34)
                    {
                        SafeRunAsync(() => OpenMatchTrackDialogAsync(item.Occurrence));
                    }
                    else
                    {
                        SetSingleTrackDecision(item, keep: false);
                    }
                }
                else
                {
                    int half = trackGrid.Columns[e.ColumnIndex].Width / 2;
                    SetSingleTrackDecision(item, keep: e.X < half);
                }
            }
        }

        private void ToggleRowCheckbox(int rowIndex, string key, bool isShiftRange)
        {
            if (isShiftRange && lastCheckedTrackRowIndex >= 0 && lastCheckedTrackRowIndex < visibleTrackItems.Count)
            {
                int start = Math.Min(lastCheckedTrackRowIndex, rowIndex);
                int end = Math.Max(lastCheckedTrackRowIndex, rowIndex);
                bool targetState = !checkedOccurrenceKeys.Contains(key);
                for (int i = start; i <= end; i++)
                {
                    string rangeKey = visibleTrackItems[i].Occurrence.Key;
                    if (targetState)
                    {
                        checkedOccurrenceKeys.Add(rangeKey);
                    }
                    else
                    {
                        checkedOccurrenceKeys.Remove(rangeKey);
                    }
                }
            }
            else
            {
                if (!checkedOccurrenceKeys.Add(key))
                {
                    checkedOccurrenceKeys.Remove(key);
                }

                lastCheckedTrackRowIndex = rowIndex;
            }

            trackGrid.Invalidate();
            UpdateSelectionBanner();
        }

        private void SelectAllVisibleTracks()
        {
            foreach (TrackRowItem item in visibleTrackItems)
            {
                checkedOccurrenceKeys.Add(item.Occurrence.Key);
            }

            trackGrid.Invalidate();
            UpdateSelectionBanner();
        }

        private void ClearTrackSelection()
        {
            checkedOccurrenceKeys.Clear();
            lastCheckedTrackRowIndex = -1;
            trackGrid.Invalidate();
            UpdateSelectionBanner();
        }

        private void ToggleTrackKeepExclude(TrackRowItem item)
        {
            SetSingleTrackDecision(item, keep: !item.IsKept);
        }

        private void SetSingleTrackDecision(TrackRowItem item, bool keep)
        {
            HarnessPlaylistRow? row = selectedPlaylistRow;
            if (row?.Diff == null || !row.IsPaired || row.IsAutoPlaylist)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(row);
            bool wasActivelyStagedCustom = IsDraftActivelyStaged(row, draft)
                && draft.Action == PlaylistLandingAction.Custom;
            MaterializeMirroredChoicesIfNeeded(row, draft);
            if (!TryApplyKeepChoice(draft, item.Occurrence, keep))
            {
                return;
            }

            MarkDraftCustomAndSave(draft);

            if (wasActivelyStagedCustom && trackSortColumn != TrackSortColumn.Decision)
            {
                int rowIndex = visibleTrackItems.FindIndex(
                    candidate => string.Equals(candidate.Occurrence.Key, item.Occurrence.Key, StringComparison.Ordinal));
                if (rowIndex >= 0 && rowIndex < trackGrid.Rows.Count)
                {
                    TrackRowItem updated = BuildTrackRowItem(
                        item.Occurrence,
                        draft,
                        item.IsUnmatched,
                        row.IsPaired);
                    visibleTrackItems[rowIndex] = updated;
                    DataGridViewRow gridRow = trackGrid.Rows[rowIndex];
                    gridRow.Tag = updated;
                    gridRow.Cells["Decision"].Value = updated.DecisionLabel;
                    gridRow.Cells["Decision"].ToolTipText = updated.BlockedReason ?? string.Empty;
                    trackGrid.InvalidateRow(rowIndex);
                    UpdateTrackFooter(row, draft, row.Diff.Occurrences.Count, visibleTrackItems.Count);
                    UpdateFooterSummary();
                    playlistGrid.Invalidate();
                    return;
                }
            }

            RenderPlaylistList();
            RenderDetailPane();
        }

        private void BulkSetCheckedDecision(bool keep)
        {
            if (selectedPlaylistRow?.Diff == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            MaterializeMirroredChoicesIfNeeded(selectedPlaylistRow, draft);
            bool anyChanged = false;
            foreach (TrackRowItem item in visibleTrackItems)
            {
                if (checkedOccurrenceKeys.Contains(item.Occurrence.Key)
                    && TryApplyKeepChoice(draft, item.Occurrence, keep))
                {
                    anyChanged = true;
                }
            }

            if (anyChanged)
            {
                MarkDraftCustomAndSave(draft);
                RenderPlaylistList();
                RenderDetailPane();
            }
        }

        private static bool TryApplyKeepChoice(
            PlaylistReviewDraft draft,
            PlaylistOccurrence occ,
            bool keep)
        {
            if (!keep)
            {
                draft.SetChoice(occ.Key, OccurrenceChoice.Exclude);
                return true;
            }

            OccurrenceChoice preferred = occ.Membership == OccurrenceMembership.PhoneOnly
                ? OccurrenceChoice.Phone
                : OccurrenceChoice.MusicBee;
            if (!occ.IsChoiceBlocked(preferred, out _))
            {
                draft.SetChoice(occ.Key, preferred);
                return true;
            }

            if (occ.Membership == OccurrenceMembership.Both)
            {
                OccurrenceChoice alternate = preferred == OccurrenceChoice.MusicBee
                    ? OccurrenceChoice.Phone
                    : OccurrenceChoice.MusicBee;
                if (!occ.IsChoiceBlocked(alternate, out _))
                {
                    draft.SetChoice(occ.Key, alternate);
                    return true;
                }
            }

            return false;
        }

        private void MarkDraftCustomAndSave(PlaylistReviewDraft draft)
        {
            draft.Action = PlaylistLandingAction.Custom;
            draft.IsConfirmed = true;
            draft.IsDeletion = false;
            if (!draft.OrderSide.HasValue)
            {
                draft.OrderSide = PlaylistSide.MusicBee;
            }

            SaveReviewDrafts();
        }

        // ---------------- PRESETS & MASS TOGGLE MENU ----------------

        private void ApplySmartDefaultPreset()
        {
            if (selectedPlaylistRow?.Diff == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            foreach (PlaylistOccurrence occ in selectedPlaylistRow.Diff.Occurrences)
            {
                draft.SetChoice(occ.Key, occ.DefaultChoice);
            }

            MarkDraftCustomAndSave(draft);
            RenderPlaylistList();
            RenderTrackGrid();
        }

        private void ApplyKeepAllPreset()
        {
            if (selectedPlaylistRow?.Diff == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            foreach (PlaylistOccurrence occ in selectedPlaylistRow.Diff.Occurrences)
            {
                TryApplyKeepChoice(draft, occ, keep: true);
            }

            MarkDraftCustomAndSave(draft);
            RenderPlaylistList();
            RenderTrackGrid();
        }

        private void ApplyMirrorPreset(PlaylistSide side)
        {
            if (selectedPlaylistRow?.Diff == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            foreach (PlaylistOccurrence occ in selectedPlaylistRow.Diff.Occurrences)
            {
                bool onSide = side == PlaylistSide.MusicBee
                    ? occ.MusicBeeEntry != null
                    : occ.PhoneEntry != null;
                TryApplyKeepChoice(draft, occ, keep: onSide);
            }

            draft.OrderSide = side;
            MarkDraftCustomAndSave(draft);
            RenderPlaylistList();
            RenderTrackGrid();
        }

        private void ShowMassToggleMenu()
        {
            if (selectedPlaylistRow?.Diff == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                return;
            }

            ShmembeeDrawing.ClearAndDisposeMenuItems(massToggleMenu);
            IReadOnlyList<PlaylistOccurrence> all = selectedPlaylistRow.Diff.Occurrences;
            int addedMb = all.Count(o => o.Change == PlaylistOccurrenceChange.AddedInMusicBee);
            int addedPhone = all.Count(o => o.Change == PlaylistOccurrenceChange.AddedOnPhone);
            int removed = all.Count(o =>
                o.Change == PlaylistOccurrenceChange.RemovedFromMusicBee
                || o.Change == PlaylistOccurrenceChange.RemovedFromPhone);

            AddMassMenuItem("✓ Keep all +MB additions (" + addedMb + ")", addedMb > 0,
                o => o.Change == PlaylistOccurrenceChange.AddedInMusicBee, keep: true);
            AddMassMenuItem("✕ Exclude all +MB additions (" + addedMb + ")", addedMb > 0,
                o => o.Change == PlaylistOccurrenceChange.AddedInMusicBee, keep: false);
            AddMassMenuItem("✓ Keep all +Phone additions (" + addedPhone + ")", addedPhone > 0,
                o => o.Change == PlaylistOccurrenceChange.AddedOnPhone, keep: true);
            AddMassMenuItem("✕ Exclude all +Phone additions (" + addedPhone + ")", addedPhone > 0,
                o => o.Change == PlaylistOccurrenceChange.AddedOnPhone, keep: false);
            AddMassMenuItem("✓ Restore all removals (" + removed + ")", removed > 0,
                o => o.Change == PlaylistOccurrenceChange.RemovedFromMusicBee
                    || o.Change == PlaylistOccurrenceChange.RemovedFromPhone, keep: true);
            AddMassMenuItem("✕ Exclude all removals (" + removed + ")", removed > 0,
                o => o.Change == PlaylistOccurrenceChange.RemovedFromMusicBee
                    || o.Change == PlaylistOccurrenceChange.RemovedFromPhone, keep: false);

            massToggleMenu.Items.Add(new ToolStripSeparator());
            var keepVis = new ToolStripMenuItem("✓ Keep all visible (" + visibleTrackItems.Count + ")")
            {
                Enabled = visibleTrackItems.Count > 0
            };
            keepVis.Click += (_, _) => MassSetVisible(keep: true);
            var exclVis = new ToolStripMenuItem("✕ Exclude all visible (" + visibleTrackItems.Count + ")")
            {
                Enabled = visibleTrackItems.Count > 0
            };
            exclVis.Click += (_, _) => MassSetVisible(keep: false);
            massToggleMenu.Items.Add(keepVis);
            massToggleMenu.Items.Add(exclVis);

            massToggleMenu.Show(massToggleButton, new Point(0, massToggleButton.Height + 2));
        }

        private void AddMassMenuItem(string text, bool enabled, Func<PlaylistOccurrence, bool> predicate, bool keep)
        {
            var item = new ToolStripMenuItem(text) { Enabled = enabled };
            item.Click += (_, _) =>
            {
                if (selectedPlaylistRow?.Diff == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
                {
                    return;
                }

                PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
                MaterializeMirroredChoicesIfNeeded(selectedPlaylistRow, draft);
                foreach (PlaylistOccurrence occ in selectedPlaylistRow.Diff.Occurrences)
                {
                    if (predicate(occ))
                    {
                        TryApplyKeepChoice(draft, occ, keep);
                    }
                }

                MarkDraftCustomAndSave(draft);
                RenderPlaylistList();
                RenderDetailPane();
            };
            massToggleMenu.Items.Add(item);
        }

        private void MassSetVisible(bool keep)
        {
            if (selectedPlaylistRow?.Diff == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            MaterializeMirroredChoicesIfNeeded(selectedPlaylistRow, draft);
            foreach (TrackRowItem item in visibleTrackItems)
            {
                TryApplyKeepChoice(draft, item.Occurrence, keep);
            }

            MarkDraftCustomAndSave(draft);
            RenderPlaylistList();
            RenderDetailPane();
        }

        // ---------------- TRACK CONTEXT MENU & MANUAL MATCHING ----------------

        private void ShowTrackContextMenu(TrackRowItem item, Point screenLocation)
        {
            ShmembeeDrawing.ClearAndDisposeMenuItems(trackContextMenu);

            if (!string.IsNullOrWhiteSpace(item.MusicBeeUrl))
            {
                var playItem = new ToolStripMenuItem("▶ Play in MusicBee");
                playItem.Click += (_, _) => controller.PlayTrackInMusicBee(item.MusicBeeUrl!);
                trackContextMenu.Items.Add(playItem);

                if (File.Exists(item.MusicBeeUrl))
                {
                    var revealItem = new ToolStripMenuItem("Reveal file in Explorer");
                    revealItem.Click += (_, _) =>
                    {
                        try
                        {
                            Process.Start("explorer.exe", "/select,\"" + item.MusicBeeUrl + "\"");
                        }
                        catch (Exception)
                        {
                        }
                    };
                    trackContextMenu.Items.Add(revealItem);
                }
            }

            var copyPath = new ToolStripMenuItem("Copy file path");
            copyPath.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(item.RawPath);
                }
                catch (Exception)
                {
                }
            };
            trackContextMenu.Items.Add(copyPath);

            if (item.Occurrence.PhoneEntry != null)
            {
                trackContextMenu.Items.Add(new ToolStripSeparator());
                var matchItem = new ToolStripMenuItem("🔗 Match to MusicBee track…");
                matchItem.Click += (_, _) => SafeRunAsync(() => OpenMatchTrackDialogAsync(item.Occurrence));
                trackContextMenu.Items.Add(matchItem);
            }

            if (selectedPlaylistRow?.IsPaired == true && !selectedPlaylistRow.IsAutoPlaylist)
            {
                trackContextMenu.Items.Add(new ToolStripSeparator());
                var keepItem = new ToolStripMenuItem("✓ Keep in playlist");
                keepItem.Click += (_, _) => SetSingleTrackDecision(item, keep: true);
                var dropItem = new ToolStripMenuItem("✕ Exclude from playlist");
                dropItem.Click += (_, _) => SetSingleTrackDecision(item, keep: false);
                trackContextMenu.Items.Add(keepItem);
                trackContextMenu.Items.Add(dropItem);
            }

            trackContextMenu.Show(screenLocation);
        }

        private async Task OpenMatchTrackDialogAsync(PlaylistOccurrence phoneOccurrence)
        {
            if (busy || selectedPlaylistRow?.Diff == null || phoneOccurrence.PhoneEntry == null)
            {
                return;
            }

            List<TrackDisplayInfo> playlistMbCandidates = selectedPlaylistRow.Diff.Occurrences
                .Where(o => o.Membership == OccurrenceMembership.MusicBeeOnly && o.MusicBeeEntry != null)
                .Select(o =>
                {
                    string url = o.MusicBeeEntry!.MusicBeeValue ?? o.MusicBeeEntry.SourceValue;
                    return controller.TrackMetadata.TryGetValue(url, out TrackDisplayInfo? info)
                        ? info
                        : new TrackDisplayInfo(url, Path.GetFileNameWithoutExtension(url), null, null, null, null);
                })
                .GroupBy(t => t.Url, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            string? chosenUrl;
            using (var dialog = new MatchTrackDialog(
                theme,
                selectedPlaylistRow.DisplayName,
                phoneOccurrence.PhoneEntry.SourceValue,
                playlistMbCandidates,
                controller.LibraryTracks))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedMusicBeeUrl))
                {
                    return;
                }

                chosenUrl = dialog.SelectedMusicBeeUrl;
            }

            await SaveManualMatchAndRecompareAsync(phoneOccurrence.PhoneEntry.SourceValue, chosenUrl!);
        }

        private async Task MatchCheckedPairAsync()
        {
            if (busy || selectedPlaylistRow?.Diff == null || checkedOccurrenceKeys.Count != 2)
            {
                return;
            }

            List<PlaylistOccurrence> pair = selectedPlaylistRow.Diff.Occurrences
                .Where(o => checkedOccurrenceKeys.Contains(o.Key))
                .ToList();
            PlaylistOccurrence? mb = pair.SingleOrDefault(o => o.Membership == OccurrenceMembership.MusicBeeOnly);
            PlaylistOccurrence? phone = pair.SingleOrDefault(o => o.Membership == OccurrenceMembership.PhoneOnly);
            if (mb?.MusicBeeEntry == null || phone?.PhoneEntry == null)
            {
                return;
            }

            string mbUrl = mb.MusicBeeEntry.MusicBeeValue ?? mb.MusicBeeEntry.SourceValue;
            await SaveManualMatchAndRecompareAsync(phone.PhoneEntry.SourceValue, mbUrl);
        }

        private async Task SaveManualMatchAndRecompareAsync(string phonePath, string musicBeeUrl)
        {
            string? currentRowId = selectedPlaylistRow?.RowId;
            IReadOnlyList<HarnessPlaylistRow> previousRows = playlistRows;

            await RunOperationAsync(
                "Saving manual track match…",
                token => Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    controller.MatchPhonePathToLibraryTrack(phonePath, musicBeeUrl);
                    return controller.RefreshPlaylistRows(
                        reloadPhoneSnapshot: false,
                        reloadMusicBeeLibrary: false,
                        cancellationToken: token);
                }, token),
                result =>
                {
                    foreach (HarnessPlaylistRow row in result)
                    {
                        HarnessPlaylistRow? previous = previousRows.FirstOrDefault(
                            item => string.Equals(item.RowId, row.RowId, StringComparison.Ordinal));
                        if (!(previous?.Diff?.Occurrences.Select(item => item.Key) ?? Enumerable.Empty<string>())
                            .SequenceEqual(row.Diff?.Occurrences.Select(item => item.Key) ?? Enumerable.Empty<string>()))
                        {
                            reviewDrafts.Remove(row.RowId);
                        }
                    }

                    playlistRows = result;
                    UpdateDraftFreshness();
                    SaveReviewDrafts();
                    RestoreSelectedPlaylist(currentRowId);
                    RenderPlaylistList();
                    RenderDetailPane();
                },
                completeWhenCancelled: true,
                onFailureOrCancel: () =>
                {
                    playlistRows = controller.LoadedRows;
                    UpdateDraftFreshness();
                    RestoreSelectedPlaylist(currentRowId);
                    RenderPlaylistList();
                    RenderDetailPane();
                },
                pillStatus: "Updating comparison…");
        }

        private void TrackGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex == -1 && e.ColumnIndex == 0)
            {
                e.PaintBackground(e.CellBounds, false);
                bool allChecked = visibleTrackItems.Count > 0
                    && visibleTrackItems.All(i => checkedOccurrenceKeys.Contains(i.Occurrence.Key));
                bool someChecked = !allChecked
                    && visibleTrackItems.Any(i => checkedOccurrenceKeys.Contains(i.Occurrence.Key));
                var box = new Rectangle(
                    e.CellBounds.Left + ((e.CellBounds.Width - 14) / 2),
                    e.CellBounds.Top + ((e.CellBounds.Height - 14) / 2),
                    14,
                    14);
                ShmembeeDrawing.DrawCheckGlyph(e.Graphics, box, allChecked, someChecked, theme);
                e.Handled = true;
                return;
            }

            if (e.RowIndex < 0 || e.ColumnIndex < 0 || !(trackGrid.Rows[e.RowIndex].Tag is TrackRowItem item))
            {
                return;
            }

            bool isChecked = checkedOccurrenceKeys.Contains(item.Occurrence.Key);
            bool isSelected = trackGrid.Rows[e.RowIndex].Selected;
            Color bg = isChecked
                ? theme.SelectionSurface
                : item.IsUnmatched
                    ? theme.WarningSurface
                    : isSelected
                        ? theme.HoverSurface
                        : (e.RowIndex % 2 == 1
                            ? MusicBeeTheme.BlendColours(theme.Surface, theme.Background, 0.14F)
                            : theme.Surface);
            using (var bgBrush = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(bgBrush, e.CellBounds);
            }

            using (var pen = new Pen(theme.SubtleBorder, 1F))
            {
                e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            }

            string col = trackGrid.Columns[e.ColumnIndex].Name;
            if (col == "Select")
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
            else if (col == "Track")
            {
                var rect = new Rectangle(e.CellBounds.Left + 6, e.CellBounds.Top, e.CellBounds.Width - 10, e.CellBounds.Height);
                Color fg = !item.IsKept ? theme.Muted : theme.Foreground;
                TextRenderer.DrawText(
                    e.Graphics,
                    item.PrimaryText,
                    item.IsKept ? theme.BoldFont : theme.Font,
                    rect,
                    fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
            }
            else if (col == "Detail")
            {
                var rect = new Rectangle(e.CellBounds.Left + 6, e.CellBounds.Top, e.CellBounds.Width - 10, e.CellBounds.Height);
                TextRenderer.DrawText(
                    e.Graphics,
                    item.SecondaryText,
                    theme.SmallFont,
                    rect,
                    item.IsUnmatched ? theme.WarningColor : theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
            }
            else if (col == "Change")
            {
                int y = e.CellBounds.Top + ((e.CellBounds.Height - 20) / 2);
                ShmembeeDrawing.DrawPill(
                    e.Graphics,
                    item.ChangeLabel,
                    theme.SmallBoldFont,
                    new Point(e.CellBounds.Left + 4, y),
                    e.CellBounds.Width - 8,
                    20,
                    theme.SoftFill(item.ChangeColor),
                    theme.SoftBorder(item.ChangeColor),
                    item.ChangeColor);
                e.Handled = true;
            }
            else if (col == "Decision")
            {
                int y = e.CellBounds.Top + ((e.CellBounds.Height - 21) / 2);
                if (item.IsUnmatched && item.Occurrence.PhoneEntry != null)
                {
                    ShmembeeDrawing.DrawPill(
                        e.Graphics,
                        "Match…",
                        theme.SmallBoldFont,
                        new Point(e.CellBounds.Left + 4, y),
                        76,
                        21,
                        theme.SoftFill(theme.WarningColor),
                        theme.SoftBorder(theme.WarningColor),
                        theme.WarningColor,
                        radius: 5);
                    if (selectedPlaylistRow?.IsPaired == true)
                    {
                        ShmembeeDrawing.DrawPill(
                            e.Graphics,
                            "✕",
                            theme.SmallBoldFont,
                            new Point(e.CellBounds.Right - 30, y),
                            24,
                            21,
                            theme.RaisedSurface,
                            theme.Border,
                            theme.Muted,
                            radius: 5);
                    }
                }
                else if (selectedPlaylistRow?.IsPaired == true && !selectedPlaylistRow.IsAutoPlaylist)
                {
                    var outer = new Rectangle(e.CellBounds.Left + 6, y, e.CellBounds.Width - 12, 21);
                    ShmembeeDrawing.DrawRoundedRectBox(e.Graphics, outer, 5, theme.Background, theme.Border);
                    int half = outer.Width / 2;
                    var leftRect = new Rectangle(outer.Left + 1, outer.Top + 1, half - 1, outer.Height - 2);
                    var rightRect = new Rectangle(outer.Left + half, outer.Top + 1, outer.Width - half - 1, outer.Height - 2);

                    if (item.IsKept)
                    {
                        using (var fill = new SolidBrush(theme.SoftFill(theme.SuccessColor)))
                        {
                            e.Graphics.FillRectangle(fill, leftRect);
                        }
                    }
                    else
                    {
                        using (var fill = new SolidBrush(theme.RaisedSurface))
                        {
                            e.Graphics.FillRectangle(fill, rightRect);
                        }
                    }

                    TextRenderer.DrawText(
                        e.Graphics,
                        item.IsKept ? "✓ Keep" : "Keep",
                        item.IsKept ? theme.SmallBoldFont : theme.SmallFont,
                        leftRect,
                        item.IsKept ? theme.SuccessColor : theme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    TextRenderer.DrawText(
                        e.Graphics,
                        !item.IsKept ? "✕ Drop" : "Drop",
                        !item.IsKept ? theme.SmallBoldFont : theme.SmallFont,
                        rightRect,
                        !item.IsKept ? theme.Foreground : theme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                else
                {
                    ShmembeeDrawing.DrawPill(
                        e.Graphics,
                        item.IsUnmatched ? "Unresolved" : "Ready",
                        theme.SmallFont,
                        new Point(e.CellBounds.Left + 10, y),
                        e.CellBounds.Width - 16,
                        20,
                        theme.SoftFill(item.IsUnmatched ? theme.WarningColor : theme.SuccessColor),
                        theme.SoftBorder(item.IsUnmatched ? theme.WarningColor : theme.SuccessColor),
                        item.IsUnmatched ? theme.WarningColor : theme.SuccessColor);
                }

                e.Handled = true;
            }
        }

        // ---------------- ORDER TAB ----------------

        private void SyncOrderRadiosFromDraft()
        {
            if (selectedPlaylistRow == null)
            {
                return;
            }

            PlaylistReviewDraft? draft = FindDraft(selectedPlaylistRow.RowId);
            PlaylistSide side = draft?.OrderSide ?? PlaylistSide.MusicBee;
            suppressOrderRadioEvent = true;
            try
            {
                orderMbRadio.Checked = side == PlaylistSide.MusicBee;
                orderPhoneRadio.Checked = side == PlaylistSide.Phone;
            }
            finally
            {
                suppressOrderRadioEvent = false;
            }

            StyleOrderCardVisuals();
        }

        private void SelectOrderSideFromUser(PlaylistSide side)
        {
            if (selectedPlaylistRow == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                StyleOrderCardVisuals();
                return;
            }

            suppressOrderRadioEvent = true;
            try
            {
                orderMbRadio.Checked = side == PlaylistSide.MusicBee;
                orderPhoneRadio.Checked = side == PlaylistSide.Phone;
            }
            finally
            {
                suppressOrderRadioEvent = false;
            }

            SetSelectedOrderSide(side);
        }

        private void SetSelectedOrderSide(PlaylistSide side)
        {
            if (selectedPlaylistRow == null || !selectedPlaylistRow.IsPaired || selectedPlaylistRow.IsAutoPlaylist)
            {
                StyleOrderCardVisuals();
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            MaterializeMirroredChoicesIfNeeded(selectedPlaylistRow, draft);
            if (draft.OrderSide != side || !IsDraftActivelyStaged(selectedPlaylistRow, draft))
            {
                draft.OrderSide = side;
                MarkDraftCustomAndSave(draft);
                RenderPlaylistList();
                RenderDetailPane();
                return;
            }

            StyleOrderCardVisuals();
            RenderOrderGrid();
        }

        private void StyleOrderCardVisuals()
        {
            StyleSingleOrderCard(orderMbCard, orderMbRadio.Checked);
            StyleSingleOrderCard(orderPhoneCard, orderPhoneRadio.Checked);
        }

        private void StyleSingleOrderCard(Panel card, bool active)
        {
            Color fill = active ? theme.SelectionSurface : theme.Surface;
            card.BackColor = fill;
            foreach (Control child in card.Controls)
            {
                child.BackColor = fill;
                if (child.Name == "OrderCardDesc")
                {
                    child.ForeColor = theme.Muted;
                }
            }

            card.Invalidate();
            card.Paint -= OnOrderCardPaint;
            card.Paint += OnOrderCardPaint;
        }

        private void OnOrderCardPaint(object? sender, PaintEventArgs e)
        {
            if (!(sender is Panel card))
            {
                return;
            }

            bool active = (card == orderMbCard && orderMbRadio.Checked)
                || (card == orderPhoneCard && orderPhoneRadio.Checked);
            using (var pen = new Pen(active ? theme.Accent : theme.SubtleBorder, active ? 1.5F : 1F))
            {
                e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            }
        }

        private void RenderOrderGrid()
        {
            HarnessPlaylistRow? row = selectedPlaylistRow;
            if (row?.Diff == null)
            {
                orderGrid.Rows.Clear();
                orderFooterLabel.Text = string.Empty;
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(row);
            PlaylistSide chosenOrder = draft.OrderSide ?? PlaylistSide.MusicBee;
            PlaylistBuildResult built = PlaylistResultBuilder.BuildCustom(
                row.Diff,
                EffectiveDecisionsFor(row.Diff.Occurrences, draft, row.IsPaired),
                chosenOrder);

            var occByMbUrl = new Dictionary<string, Queue<PlaylistOccurrence>>(StringComparer.OrdinalIgnoreCase);
            var occByPhonePath = new Dictionary<string, Queue<PlaylistOccurrence>>(StringComparer.OrdinalIgnoreCase);
            foreach (PlaylistOccurrence occ in row.Diff.Occurrences)
            {
                if (EffectiveChoiceFor(occ, draft, row.IsPaired) == OccurrenceChoice.Exclude)
                {
                    continue;
                }

                string? mb = occ.MusicBeeEntry?.MusicBeeValue ?? occ.MusicBeeEntry?.SourceValue;
                if (mb != null)
                {
                    if (!occByMbUrl.TryGetValue(mb, out Queue<PlaylistOccurrence>? mbQueue))
                    {
                        mbQueue = new Queue<PlaylistOccurrence>();
                        occByMbUrl[mb] = mbQueue;
                    }

                    mbQueue.Enqueue(occ);
                }

                string? ph = occ.PhoneEntry?.SourceValue;
                if (ph != null)
                {
                    if (!occByPhonePath.TryGetValue(ph, out Queue<PlaylistOccurrence>? phQueue))
                    {
                        phQueue = new Queue<PlaylistOccurrence>();
                        occByPhonePath[ph] = phQueue;
                    }

                    phQueue.Enqueue(occ);
                }
            }

            var phonePos = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < row.Diff.PhoneOrder.Count; i++)
            {
                phonePos[row.Diff.PhoneOrder[i]] = i + 1;
            }

            string search = orderSearchBox.Text.Trim();
            int movedCount = 0;
            int shownCount = 0;
            var consumedOccurrences = new HashSet<string>(StringComparer.Ordinal);

            orderGrid.SuspendLayout();
            try
            {
                orderGrid.Rows.Clear();
                for (int i = 0; i < built.Entries.Count; i++)
                {
                    PlaylistSideEntry entry = built.Entries[i];
                    int finalPosition = i + 1;
                    string? mbUrl = entry.ValueFor(PlaylistSide.MusicBee);
                    string display = !showPathsCheck.Checked
                        && mbUrl != null
                        && controller.TrackMetadata.TryGetValue(mbUrl, out TrackDisplayInfo? info)
                        ? info.DisplayTitle
                        : entry.SourceValue;

                    PlaylistOccurrence? occ = DequeueUnconsumed(occByMbUrl, mbUrl, consumedOccurrences)
                        ?? DequeueUnconsumed(occByPhonePath, entry.SourceValue, consumedOccurrences);

                    int? oldPhonePos = occ != null && phonePos.TryGetValue(occ.Key, out int p) ? p : (int?)null;
                    int delta = oldPhonePos.HasValue ? oldPhonePos.Value - finalPosition : 0;
                    bool isNew = occ != null && occ.Membership != OccurrenceMembership.Both;
                    bool isMoved = isNew || (oldPhonePos.HasValue && delta != 0);
                    if (isMoved)
                    {
                        movedCount++;
                    }

                    if (movedOnlyCheck.Checked && !isMoved)
                    {
                        continue;
                    }

                    if (search.Length > 0 && display.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    string posText = oldPhonePos.HasValue
                        ? "#" + oldPhonePos.Value + " → #" + finalPosition
                        : "New → #" + finalPosition;
                    string badgeText;
                    Color badgeColor;
                    if (occ?.Membership == OccurrenceMembership.MusicBeeOnly)
                    {
                        badgeText = "+ Added MB";
                        badgeColor = theme.SuccessColor;
                    }
                    else if (occ?.Membership == OccurrenceMembership.PhoneOnly)
                    {
                        badgeText = "+ Kept Phone";
                        badgeColor = theme.InfoColor;
                    }
                    else if (delta > 0)
                    {
                        badgeText = "↑ " + delta + " up";
                        badgeColor = theme.Accent;
                    }
                    else if (delta < 0)
                    {
                        badgeText = "↓ " + Math.Abs(delta) + " down";
                        badgeColor = theme.Accent;
                    }
                    else
                    {
                        badgeText = "Same";
                        badgeColor = theme.Muted;
                    }

                    int idx = orderGrid.Rows.Add(
                        finalPosition.ToString("000", CultureInfo.InvariantCulture),
                        display,
                        posText,
                        badgeText);
                    orderGrid.Rows[idx].Tag = new OrderPreviewItem(isMoved, badgeText, badgeColor);
                    shownCount++;
                }
            }
            finally
            {
                orderGrid.ResumeLayout();
            }

            movedOnlyCheck.Text = "Moved / added tracks only (" + movedCount + " of " + built.Entries.Count + ")";
            orderFooterLabel.Text = built.IsBlocked
                ? "Resolve unmatched tracks in Track Choices to preview the final merged order."
                : "Showing " + shownCount + " of " + built.Entries.Count + " final tracks · Order: "
                    + (chosenOrder == PlaylistSide.Phone ? "Phone" : "MusicBee");
        }

        private static PlaylistOccurrence? DequeueUnconsumed(
            Dictionary<string, Queue<PlaylistOccurrence>> map,
            string? key,
            HashSet<string> consumed)
        {
            if (key == null || !map.TryGetValue(key, out Queue<PlaylistOccurrence>? queue))
            {
                return null;
            }

            while (queue.Count > 0)
            {
                PlaylistOccurrence candidate = queue.Dequeue();
                if (consumed.Add(candidate.Key))
                {
                    return candidate;
                }
            }

            return null;
        }

        private void OrderGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || !(orderGrid.Rows[e.RowIndex].Tag is OrderPreviewItem item))
            {
                return;
            }

            Color bg = item.IsMoved
                ? theme.SelectionSurface
                : (e.RowIndex % 2 == 1
                    ? MusicBeeTheme.BlendColours(theme.Surface, theme.Background, 0.14F)
                    : theme.Surface);
            using (var brush = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(brush, e.CellBounds);
            }

            using (var pen = new Pen(theme.SubtleBorder, 1F))
            {
                e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            }

            string col = orderGrid.Columns[e.ColumnIndex].Name;
            string text = Convert.ToString(e.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            if (col == "ShiftBadge")
            {
                int y = e.CellBounds.Top + ((e.CellBounds.Height - 20) / 2);
                ShmembeeDrawing.DrawPill(
                    e.Graphics,
                    item.BadgeText,
                    theme.SmallBoldFont,
                    new Point(e.CellBounds.Left + 6, y),
                    e.CellBounds.Width - 12,
                    20,
                    theme.SoftFill(item.BadgeColor),
                    theme.SoftBorder(item.BadgeColor),
                    item.BadgeColor);
                e.Handled = true;
            }
            else if (col == "FinalPos" || col == "MoveRange")
            {
                var rect = new Rectangle(e.CellBounds.Left + 6, e.CellBounds.Top, e.CellBounds.Width - 8, e.CellBounds.Height);
                TextRenderer.DrawText(
                    e.Graphics,
                    text,
                    theme.MonoFont,
                    rect,
                    item.IsMoved ? theme.Accent : theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                e.Handled = true;
            }
            else
            {
                var rect = new Rectangle(e.CellBounds.Left + 6, e.CellBounds.Top, e.CellBounds.Width - 10, e.CellBounds.Height);
                TextRenderer.DrawText(
                    e.Graphics,
                    text,
                    theme.Font,
                    rect,
                    theme.Foreground,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
            }
        }

        // ---------------- FOOTER & HELPERS ----------------

        private void UpdateFooterSummary()
        {
            List<PlaylistReviewDraft> staged = GetConfirmedStagedDrafts();
            List<AudioSyncItem> selectedMusic = GetSelectedMusicItems();
            int adoptableCount = currentMusicPlan?.AdoptableBaselineEntries.Count ?? 0;
            bool hasMusicWork = selectedMusic.Count > 0 || adoptableCount > 0;
            bool hasPlaylistWork = staged.Count > 0;

            syncMusicButton.Enabled = !busy && hasMusicWork && controller.HasAudioSyncTransport;
            syncMusicButton.Text = selectedMusic.Count > 0
                ? "Sync Music (" + selectedMusic.Count + ")…"
                : (adoptableCount > 0 ? "Adopt Baseline…" : "Sync Music…");

            applyAllButton.Enabled = !busy && hasPlaylistWork;
            applyAllButton.Text = hasPlaylistWork
                ? "Apply Playlists (" + staged.Count + ")…"
                : "Apply Playlists…";

            bool canRunBoth = hasMusicWork && controller.HasAudioSyncTransport && hasPlaylistWork;
            syncAllUnifiedButton.Enabled = !busy
                && ((hasMusicWork && controller.HasAudioSyncTransport) || hasPlaylistWork);
            syncAllUnifiedButton.Text = "Sync All (Music → Playlists)";

            if (canRunBoth && syncAllUnifiedButton.Enabled)
            {
                StyleFooterSecondaryButton(syncMusicButton);
                StyleFooterSecondaryButton(applyAllButton);
                theme.StylePrimaryButton(syncAllUnifiedButton);
            }
            else if (syncMusicButton.Enabled)
            {
                theme.StylePrimaryButton(syncMusicButton);
                StyleFooterSecondaryButton(applyAllButton);
                StyleFooterSecondaryButton(syncAllUnifiedButton);
            }
            else if (applyAllButton.Enabled)
            {
                StyleFooterSecondaryButton(syncMusicButton);
                theme.StylePrimaryButton(applyAllButton);
                StyleFooterSecondaryButton(syncAllUnifiedButton);
            }
            else
            {
                StyleFooterSecondaryButton(syncMusicButton);
                StyleFooterSecondaryButton(applyAllButton);
                StyleFooterSecondaryButton(syncAllUnifiedButton);
            }

            UpdateWorkspaceTabChrome();

            long transferBytes = selectedMusic
                .Where(item => item.Action == AudioSyncActionKind.Added
                    || item.Action == AudioSyncActionKind.Updated)
                .Sum(item => item.EstimatedBytes);

            string musicPart = selectedMusic.Count > 0
                ? "Music: " + selectedMusic.Count + " staged (" + FormatByteSize(transferBytes) + ")"
                : (adoptableCount > 0
                    ? "Music: " + adoptableCount.ToString("N0", CultureInfo.CurrentCulture) + " ready to adopt (0 B)"
                    : (currentMusicPlan != null ? "Music: Up to date" : "Music: Not scanned"));

            string playlistPart;
            if (staged.Count == 0)
            {
                playlistPart = playlistRows.Count == 0
                    ? "Playlists: Ready"
                    : "Playlists: 0 staged (" + playlistRows.Count + " loaded)";
            }
            else
            {
                int pushes = staged.Count(d => d.Action == PlaylistLandingAction.TakeMusicBee && !d.IsDeletion);
                int pulls = staged.Count(d => d.Action == PlaylistLandingAction.TakePhone && !d.IsDeletion);
                int custom = staged.Count(d => d.Action == PlaylistLandingAction.Custom);
                int deletes = staged.Count(d => d.IsDeletion);
                var parts = new List<string>();
                if (pushes > 0)
                {
                    parts.Add(pushes + " push");
                }

                if (pulls > 0)
                {
                    parts.Add(pulls + " pull");
                }

                if (custom > 0)
                {
                    parts.Add(custom + " merge");
                }

                if (deletes > 0)
                {
                    parts.Add(deletes + " delete");
                }

                playlistPart = "Playlists: " + staged.Count + " staged (" + string.Join(", ", parts) + ")";
            }

            footerSummaryLabel.Text = musicPart + "  ·  " + playlistPart;
        }

        private void StyleFooterSecondaryButton(Button button)
        {
            if (button.Enabled)
            {
                theme.StyleGhostButton(button, subtleBorder: true);
                button.ForeColor = theme.Foreground;
            }
            else
            {
                theme.StyleGhostButton(button, subtleBorder: true);
                button.BackColor = theme.RaisedSurface;
                button.ForeColor = theme.Disabled;
            }
        }

        private void ConfigureTooltips()
        {
            // Header
            toolTip.SetToolTip(
                historyButton,
                "View Sync History, manage Saved Track Matches, and inspect or remove Manual Playlist Pairings.");
            toolTip.SetToolTip(
                settingsButton,
                "Configure ADB path, device serial, phone playlist/media folders, local backup folder, and test your ADB connection.");
            toolTip.SetToolTip(
                refreshButton,
                "Full Refresh (F5): Re-scans both your MusicBee library and your connected phone over ADB. Requires re-confirming staged drafts.");
            toolTip.SetToolTip(
                refreshMenuButton,
                "Choose between a Full Refresh (MusicBee + Phone ADB) or an instant Re-read MusicBee Only using the cached phone snapshot.");
            toolTip.SetToolTip(
                cancelButton,
                "Cancel the currently running scan or sync operation safely.");

            // Left pane
            toolTip.SetToolTip(
                filterChangedButton,
                "Show playlists that have track differences, order changes, one-sided status, or require attention.");
            toolTip.SetToolTip(
                filterStagedButton,
                "Show only playlists currently staged to be synced when you click Apply.");
            toolTip.SetToolTip(
                filterAllButton,
                "Show all active playlists (including Up to Date playlists), excluding ignored playlists.");
            toolTip.SetToolTip(
                filterIgnoredButton,
                "Show playlists you have hidden from sync. Select one and click Un-ignore to restore it.");
            toolTip.SetToolTip(
                bulkPlaylistsButton,
                "Bulk playlist actions: stage all Auto-Playlists to Phone, apply all phone path fixes, copy all MusicBee-only playlists, or clear all staged items.");
            toolTip.SetToolTip(
                playlistSearchBox,
                "Filter the playlist list by name (Ctrl+F).");

            // Right pane tabs
            toolTip.SetToolTip(
                tracksTabButton,
                "Review which songs are kept or dropped in the final synced playlist.");
            toolTip.SetToolTip(
                orderTabButton,
                "Choose whether the final playlist follows MusicBee's order or your phone's order, and preview which tracks change position.");

            // Strategy presets & mass toggle
            toolTip.SetToolTip(
                presetSmartButton,
                "Smart Merge (3-way default): Keeps newly added tracks from both MusicBee and Phone, and drops tracks removed on either device since your last sync. Automatically stages this playlist.");
            toolTip.SetToolTip(
                presetKeepAllButton,
                "Keep Both (Union): Keeps every track present in either MusicBee or Phone—including tracks removed on one side—so nothing is dropped. Automatically stages this playlist.");
            toolTip.SetToolTip(
                presetMirrorMbButton,
                "Use MusicBee: Sets every MusicBee track to Keep, sets Phone-only tracks to Drop, and picks MusicBee order. You can still tweak individual tracks afterward. Automatically stages this playlist.");
            toolTip.SetToolTip(
                presetMirrorPhoneButton,
                "Use Phone: Sets every Phone track to Keep, sets MusicBee-only tracks to Drop, and picks Phone order. You can still tweak individual tracks afterward. Automatically stages this playlist.");
            toolTip.SetToolTip(
                massToggleButton,
                "Bulk-flip a specific diff category (all +MB additions, all +Phone additions, or all removals) or Keep/Drop every currently filtered track at once.");

            // Filter chips & inputs (display-only)
            toolTip.SetToolTip(
                chipAllButton,
                "Show only tracks that differ between MusicBee and Phone (additions, removals, path updates, and unmatched tracks). Display filter only.");
            toolTip.SetToolTip(
                chipAddedMbButton,
                "Filter view to tracks added in MusicBee since the last sync. Display filter only—does not change decisions.");
            toolTip.SetToolTip(
                chipAddedPhoneButton,
                "Filter view to tracks added on your phone since the last sync. Display filter only—does not change decisions.");
            toolTip.SetToolTip(
                chipRemovedButton,
                "Filter view to tracks removed on one side since the last sync (set to Drop by default). Display filter only.");
            toolTip.SetToolTip(
                chipPathButton,
                "Filter view to matched tracks whose audio file moved on your phone (keeping them updates the phone playlist path). Display filter only.");
            toolTip.SetToolTip(
                chipUnmatchedButton,
                "Filter view to tracks that could not be matched uniquely across devices. Click Match… on a row to link it permanently, or leave it Dropped.");
            toolTip.SetToolTip(
                chipAllTracksButton,
                "Show every track in this playlist, including unchanged tracks already present on both devices. Display filter only.");
            toolTip.SetToolTip(
                trackSearchBox,
                "Filter visible tracks by title, artist, album, or file path (Ctrl+Shift+F).");
            toolTip.SetToolTip(
                showPathsCheck,
                "Toggle between readable 'Title — Artist' metadata and raw MusicBee / Android file paths.");

            // Multi-select bulk bar
            toolTip.SetToolTip(
                keepSelectedButton,
                "Set all checked rows to Keep in the final synced playlist.");
            toolTip.SetToolTip(
                excludeSelectedButton,
                "Set all checked rows to Drop (exclude) from the final synced playlist.");
            toolTip.SetToolTip(
                matchSelectedPairButton,
                "Link the 1 checked MusicBee-only track and 1 checked Phone-only track as the same song (saved permanently across restarts).");
            toolTip.SetToolTip(
                selectAllVisibleButton,
                "Check all rows currently visible in the table (Ctrl+A).");
            toolTip.SetToolTip(
                clearSelectionButton,
                "Uncheck all selected rows (Esc).");

            // Order tab & footer
            toolTip.SetToolTip(
                orderMbRadio,
                "Preserve MusicBee's track order. Any newly kept Phone-only tracks are anchored near matching neighbors.");
            toolTip.SetToolTip(
                orderPhoneRadio,
                "Preserve your phone's (shmemplay) track order. Any newly kept MusicBee-only tracks are anchored near matching neighbors.");
            toolTip.SetToolTip(
                movedOnlyCheck,
                "Show only tracks that are newly added or shift position compared to your phone playlist.");
            toolTip.SetToolTip(
                orderSearchBox,
                "Filter tracks in the live order preview.");
            toolTip.SetToolTip(
                applyAllButton,
                "Open the Confirm Sync Plan dialog to review all staged playlists, create local backups, and apply changes directly to MusicBee and your phone over ADB.");
        }

        private void UpdateDynamicActionTooltips(HarnessPlaylistRow row, bool isIgnored)
        {
            toolTip.SetToolTip(
                stageCustomButton,
                "Stage this playlist using the exact Keep / Drop choices shown in the Decision column and the order chosen in Track Order. Nothing is written until you click Apply.");
            toolTip.SetToolTip(
                stageMbToPhoneButton,
                row.IsPaired && row.IsAutoPlaylist
                    ? "Push this MusicBee Auto-Playlist to your phone. Auto-Playlists are read-only in MusicBee and can only sync one way (MusicBee → Phone)."
                    : "Copy this MusicBee playlist to your phone as a new .m3u file when you click Apply.");
            toolTip.SetToolTip(
                stagePhoneToMbButton,
                "Import this phone playlist into MusicBee as a new static playlist when you click Apply.");
            toolTip.SetToolTip(
                pairPlaylistButton,
                "Manually pair this one-sided playlist with an unpaired playlist on the other device (helpful when names differ slightly).");
            toolTip.SetToolTip(
                deletePlaylistButton,
                row.MusicBeePlaylistId == null
                    ? "Schedule this phone-only playlist for deletion from your phone. A local backup is saved first and you'll confirm in a red warning box before anything is deleted."
                    : "Schedule this MusicBee-only playlist for deletion from MusicBee. A local backup is saved first and you'll confirm in a red warning box before anything is deleted.");
            toolTip.SetToolTip(
                unstagePlaylistButton,
                "Remove this playlist from the staged sync batch so it will not be modified when you click Apply.");
            toolTip.SetToolTip(
                ignorePlaylistButton,
                isIgnored
                    ? "Restore this playlist back into the Changed and All views."
                    : "Hide this playlist from Changed and All so Shmembee stops showing it (you can un-ignore it anytime from the Ignored tab).");
        }

        private static bool IsOccurrenceUnmatched(PlaylistOccurrence occ) =>
            occ.PhoneEntry?.MusicBeeValueUnavailable == true
            || (occ.Membership == OccurrenceMembership.MusicBeeOnly
                && occ.IsChoiceBlocked(OccurrenceChoice.MusicBee, out _))
            || (occ.Membership == OccurrenceMembership.PhoneOnly
                && occ.IsChoiceBlocked(OccurrenceChoice.Phone, out _));

        private static string DescribeCustomDraftSummary(HarnessPlaylistRow row, PlaylistReviewDraft draft)
        {
            if (row.Diff == null)
            {
                return "Custom";
            }

            int kept = row.Diff.Occurrences.Count(o => EffectiveChoiceFor(o, draft, row.IsPaired) != OccurrenceChoice.Exclude);
            string order = draft.OrderSide == PlaylistSide.Phone ? "Phone order" : "MB order";
            return kept + " tracks · " + order;
        }

        // Test hooks for net48 UI regression verification.
        internal void LoadRowsForTesting(IReadOnlyList<HarnessPlaylistRow> rows)
        {
            SwitchWorkspaceTab(WorkspaceTabMode.Playlists);
            playlistRows = rows;
            UpdateDraftFreshness();
            RestoreSelectedPlaylist(rows.Count > 0 ? rows[0].RowId : null);
            RenderPlaylistList();
            RenderDetailPane();
        }

        internal void SwitchToOrderTabForTesting() => SwitchDetailTab(orderTab: true);

        internal void SwitchToTracksTabForTesting() => SwitchDetailTab(orderTab: false);

        internal void ClickOrderSideForTesting(PlaylistSide side) => SelectOrderSideFromUser(side);

        internal bool OrderMbRadioCheckedForTesting => orderMbRadio.Checked;

        internal bool OrderPhoneRadioCheckedForTesting => orderPhoneRadio.Checked;

        internal int StagedCountForTesting => GetConfirmedStagedDrafts().Count;

        internal int OrderGridRowCountForTesting => orderGrid.Rows.Count;

        internal void ApplyMirrorPresetForTesting(PlaylistSide side) => ApplyMirrorPreset(side);

        internal void StageActionForTesting(PlaylistLandingAction action) => StageSelectedAction(action);

        internal void StageCustomDraftForTesting() => StageCustomDraft();

        internal PlaylistReviewDraft? FindDraftForTesting(string rowId) => FindDraft(rowId);

        internal IReadOnlyList<(string Key, bool IsKept)> VisibleTrackChoicesForTesting =>
            visibleTrackItems.Select(item => (item.Occurrence.Key, item.IsKept)).ToList();

        private sealed class TrackRowItem
        {
            public TrackRowItem(
                PlaylistOccurrence occurrence,
                string primaryText,
                string secondaryText,
                string rawPath,
                string? musicBeeUrl,
                string changeLabel,
                Color changeColor,
                string tooltip,
                string decisionLabel,
                bool isKept,
                bool isUnmatched,
                string? blockedReason)
            {
                Occurrence = occurrence;
                PrimaryText = primaryText;
                SecondaryText = secondaryText;
                RawPath = rawPath;
                MusicBeeUrl = musicBeeUrl;
                ChangeLabel = changeLabel;
                ChangeColor = changeColor;
                Tooltip = tooltip;
                DecisionLabel = decisionLabel;
                IsKept = isKept;
                IsUnmatched = isUnmatched;
                BlockedReason = blockedReason;
            }

            public PlaylistOccurrence Occurrence { get; }
            public string PrimaryText { get; }
            public string SecondaryText { get; }
            public string RawPath { get; }
            public string? MusicBeeUrl { get; }
            public string ChangeLabel { get; }
            public Color ChangeColor { get; }
            public string Tooltip { get; }
            public string DecisionLabel { get; }
            public bool IsKept { get; }
            public bool IsUnmatched { get; }
            public string? BlockedReason { get; }
        }

        private sealed class OrderPreviewItem
        {
            public OrderPreviewItem(bool isMoved, string badgeText, Color badgeColor)
            {
                IsMoved = isMoved;
                BadgeText = badgeText;
                BadgeColor = badgeColor;
            }

            public bool IsMoved { get; }
            public string BadgeText { get; }
            public Color BadgeColor { get; }
        }
    }
}
