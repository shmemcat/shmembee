using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Shmembee.Core.Reconciliation;
using Shmembee.Infrastructure.Persistence;

namespace MusicBeePlugin
{
    internal sealed class ShmembeeForm : Form
    {
        private readonly PlaylistSyncController controller;
        private readonly MusicBeeTheme theme;
        private readonly Font boldFont;
        private readonly Font headingFont;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly Label activityLabel = new Label();
        private readonly ReviewedPlaylistDraftStore? reviewDraftStore;
        private readonly Button refreshButton = new Button();
        private readonly Button cancelButton = new Button();
        private readonly Panel workspace = new Panel();
        private readonly Panel landingPage = new Panel();
        private readonly Panel membershipPage = new Panel();
        private readonly Panel orderPage = new Panel();
        private readonly DataGridView playlistGrid = new DataGridView();
        private readonly DataGridView membershipGrid = new DataGridView();
        private readonly DataGridView orderComparisonGrid = new DataGridView();
        private readonly TextBox playlistSearch = new TextBox();
        private readonly CheckBox showMatchingTracks = new CheckBox();
        private readonly Button matchTracksButton = new Button();
        private readonly Button selectAllMusicBeeTracks = new Button();
        private readonly Button selectExistingMusicBeeTracks = new Button();
        private readonly Button selectAllPhoneTracks = new Button();
        private readonly Button selectExistingPhoneTracks = new Button();
        private readonly RadioButton musicBeeOrder = new RadioButton();
        private readonly RadioButton phoneOrder = new RadioButton();
        private readonly Label modernTitle = new Label();
        private readonly Label modernSubtitle = new Label();
        private readonly Button applyAllButton = new Button();
        private readonly Button detailBackButton = new Button();
        private readonly Button orderBackButton = new Button();
        private readonly Button continueButton = new Button();
        private readonly Button confirmDraftButton = new Button();
        private readonly Dictionary<string, PlaylistReviewDraft> reviewDrafts =
            new Dictionary<string, PlaylistReviewDraft>(StringComparer.Ordinal);
        private IReadOnlyList<HarnessPlaylistRow> playlistRows =
            Array.Empty<HarnessPlaylistRow>();
        private HarnessPlaylistRow? selectedPlaylistRow;
        private CancellationTokenSource? operation;
        private bool updatingMembershipGrid;
        private bool busy;
        private bool closingForHostShutdown;

        public ShmembeeForm(
            PlaylistSyncController controller,
            MusicBeeTheme theme,
            string? storagePath = null)
        {
            this.controller = controller
                ?? throw new ArgumentNullException(nameof(controller));
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
            boldFont = new Font(this.theme.Font, FontStyle.Bold);
            headingFont = new Font(
                this.theme.Font.FontFamily,
                this.theme.Font.Size + 3F,
                FontStyle.Bold);
            string resolvedStorage = storagePath ?? string.Empty;
            reviewDraftStore = string.IsNullOrWhiteSpace(resolvedStorage)
                ? null
                : new ReviewedPlaylistDraftStore(
                    Path.Combine(resolvedStorage, "reviewed-drafts.json"));
            LoadReviewDrafts();
            Text = "Shmembee";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(960, 640);
            Size = new Size(1440, 1000);
            FormBorderStyle = FormBorderStyle.Sizable;
            BuildLayout();
            controller.AttachUiDispatcher(this);
            this.theme.Apply(this);
            BackColor = this.theme.Background;
            ForeColor = this.theme.Foreground;
            this.theme.ApplyDarkTitleBar(this);
            Shown += async (_, _) => await RefreshAsync();
            FormClosing += OnFormClosing;
        }

        public event EventHandler? RefreshCompleted;

        public event EventHandler? ApplyCompleted;

        public bool IsBusy => busy;

        public Task RefreshFromHostAsync() => RefreshAsync();

        internal void CloseForHostShutdown()
        {
            closingForHostShutdown = true;
            lifetime.Cancel();
            operation?.Cancel();
            if (!IsDisposed)
            {
                Close();
                Dispose();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyDarkTitleBar(this);
        }

        private void BuildLayout()
        {
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.Dpi;
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(8)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(BuildToolbar(), 0, 0);
            workspace.Dock = DockStyle.Fill;
            workspace.Controls.Add(BuildLandingPage());
            workspace.Controls.Add(BuildMembershipPage());
            workspace.Controls.Add(BuildOrderPage());
            root.Controls.Add(workspace, 0, 1);
            root.Controls.Add(BuildFooter(), 0, 2);
            Controls.Add(root);
            ShowWorkspacePage(landingPage);
            ResumeLayout();
        }

        private TableLayoutPanel BuildToolbar()
        {
            var toolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 4,
                Padding = new Padding(0, 0, 0, 6)
            };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220F));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            modernTitle.Text = "PLAYLIST DIFF";
            modernTitle.AutoSize = true;
            modernTitle.Font = boldFont;
            modernTitle.Margin = new Padding(2, 8, 18, 0);
            modernSubtitle.Text = "MusicBee  ↔  Phone";
            modernSubtitle.AutoSize = true;
            modernSubtitle.Margin = new Padding(0, 8, 8, 0);
            playlistSearch.AccessibleName = "Search playlists";
            playlistSearch.Dock = DockStyle.Fill;
            playlistSearch.Margin = new Padding(4);
            playlistSearch.TextChanged += (_, _) => RenderPlaylistRows();
            refreshButton.Text = "Refresh";
            refreshButton.AutoSize = true;
            refreshButton.Click += async (_, _) => await RefreshAsync();
            toolbar.Controls.Add(modernTitle, 0, 0);
            toolbar.Controls.Add(modernSubtitle, 1, 0);
            toolbar.Controls.Add(playlistSearch, 2, 0);
            toolbar.Controls.Add(refreshButton, 3, 0);
            return toolbar;
        }

        private Panel BuildLandingPage()
        {
            landingPage.Dock = DockStyle.Fill;
            ConfigurePlaylistGrid();
            playlistGrid.CellContentClick += PlaylistGridCellContentClick;
            playlistGrid.CellDoubleClick += PlaylistGridCellDoubleClick;
            playlistGrid.CellFormatting += PlaylistGridCellFormatting;
            landingPage.Controls.Add(playlistGrid);
            return landingPage;
        }

        private void ConfigurePlaylistGrid()
        {
            playlistGrid.Dock = DockStyle.Fill;
            playlistGrid.AutoGenerateColumns = false;
            playlistGrid.AllowUserToAddRows = false;
            playlistGrid.AllowUserToDeleteRows = false;
            playlistGrid.AllowUserToResizeRows = false;
            playlistGrid.RowHeadersVisible = false;
            playlistGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            playlistGrid.MultiSelect = false;
            playlistGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            playlistGrid.Columns.Add(new DataGridViewCheckBoxColumn
            {
                Name = "TakeMusicBee",
                HeaderText = string.Empty,
                FillWeight = 7
            });
            playlistGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicBee",
                HeaderText = "MusicBee",
                FillWeight = 25,
                ReadOnly = true
            });
            playlistGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Status",
                HeaderText = "Status",
                FillWeight = 36,
                ReadOnly = true
            });
            playlistGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Phone",
                HeaderText = "Phone",
                FillWeight = 25,
                ReadOnly = true
            });
            playlistGrid.Columns.Add(new DataGridViewCheckBoxColumn
            {
                Name = "TakePhone",
                HeaderText = string.Empty,
                FillWeight = 7
            });
        }

        private Panel BuildMembershipPage()
        {
            membershipPage.Dock = DockStyle.Fill;
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var top = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true
            };
            detailBackButton.Text = "Save && return to playlists";
            detailBackButton.AutoSize = true;
            detailBackButton.Click += (_, _) => SaveDetailAndReturn();
            showMatchingTracks.Text = "Show matching tracks";
            showMatchingTracks.AutoSize = true;
            showMatchingTracks.Margin = new Padding(18, 8, 0, 0);
            showMatchingTracks.CheckedChanged += (_, _) => RenderMembershipRows();
            matchTracksButton.Text = "Match selected rows";
            matchTracksButton.AutoSize = true;
            matchTracksButton.Enabled = false;
            matchTracksButton.Click += async (_, _) => await MatchSelectedTracksAsync();
            top.Controls.Add(detailBackButton);
            top.Controls.Add(showMatchingTracks);
            top.Controls.Add(matchTracksButton);
            top.Controls.Add(new Label
            {
                Text = "Ctrl-click one MusicBee-only row and one phone-only row to match them.",
                AutoSize = true,
                Margin = new Padding(8, 8, 0, 0)
            });
            Control bulkChoices = BuildMembershipBulkChoices();
            ConfigureMembershipGrid();
            continueButton.Text = "Choose order (optional) →";
            continueButton.AutoSize = true;
            continueButton.Anchor = AnchorStyles.Right;
            continueButton.Click += (_, _) => ContinueToOrder();
            root.Controls.Add(top, 0, 0);
            root.Controls.Add(bulkChoices, 0, 1);
            root.Controls.Add(membershipGrid, 0, 2);
            root.Controls.Add(continueButton, 0, 3);
            membershipPage.Controls.Add(root);
            return membershipPage;
        }

        private TableLayoutPanel BuildMembershipBulkChoices()
        {
            var choices = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 3,
                Padding = new Padding(0, 6, 0, 6)
            };
            choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));
            choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16F));
            choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));

            var musicBeeChoices = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false
            };
            selectAllMusicBeeTracks.Text = "Select all MusicBee";
            selectAllMusicBeeTracks.AutoSize = true;
            selectAllMusicBeeTracks.Click += (_, _) => SelectMembershipSide(
                PlaylistSide.MusicBee,
                existingOnly: false);
            selectExistingMusicBeeTracks.Text = "Select existing MusicBee";
            selectExistingMusicBeeTracks.AutoSize = true;
            selectExistingMusicBeeTracks.Click += (_, _) => SelectMembershipSide(
                PlaylistSide.MusicBee,
                existingOnly: true);
            musicBeeChoices.Controls.Add(selectAllMusicBeeTracks);
            musicBeeChoices.Controls.Add(selectExistingMusicBeeTracks);

            var phoneChoices = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.RightToLeft
            };
            selectAllPhoneTracks.Text = "Select all phone";
            selectAllPhoneTracks.AutoSize = true;
            selectAllPhoneTracks.Click += (_, _) => SelectMembershipSide(
                PlaylistSide.Phone,
                existingOnly: false);
            selectExistingPhoneTracks.Text = "Select existing phone";
            selectExistingPhoneTracks.AutoSize = true;
            selectExistingPhoneTracks.Click += (_, _) => SelectMembershipSide(
                PlaylistSide.Phone,
                existingOnly: true);
            phoneChoices.Controls.Add(selectAllPhoneTracks);
            phoneChoices.Controls.Add(selectExistingPhoneTracks);

            var selectExistingTracks = new Button
            {
                Text = "Select existing both",
                AutoSize = true,
                Anchor = AnchorStyles.None
            };
            selectExistingTracks.Click += (_, _) => SelectExistingMembershipTracks();

            choices.Controls.Add(musicBeeChoices, 0, 0);
            choices.Controls.Add(selectExistingTracks, 1, 0);
            choices.Controls.Add(phoneChoices, 2, 0);
            return choices;
        }

        private void ConfigureMembershipGrid()
        {
            membershipGrid.Dock = DockStyle.Fill;
            membershipGrid.AutoGenerateColumns = false;
            membershipGrid.AllowUserToAddRows = false;
            membershipGrid.AllowUserToDeleteRows = false;
            membershipGrid.RowHeadersVisible = false;
            membershipGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            membershipGrid.MultiSelect = true;
            membershipGrid.SelectionChanged += (_, _) => UpdateManualMatchButton();
            membershipGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            membershipGrid.Columns.Add(new DataGridViewCheckBoxColumn
            {
                Name = "TakeMusicBee",
                HeaderText = string.Empty,
                FillWeight = 7
            });
            membershipGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicBeeTrack",
                HeaderText = "MusicBee track",
                FillWeight = 39,
                ReadOnly = true
            });
            membershipGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Change",
                HeaderText = string.Empty,
                FillWeight = 8,
                ReadOnly = true
            });
            membershipGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "PhoneTrack",
                HeaderText = "Phone track",
                FillWeight = 39,
                ReadOnly = true
            });
            membershipGrid.Columns.Add(new DataGridViewCheckBoxColumn
            {
                Name = "TakePhone",
                HeaderText = string.Empty,
                FillWeight = 7
            });
            membershipGrid.CellFormatting += MembershipGridCellFormatting;
            membershipGrid.CellValueChanged += MembershipGridCellValueChanged;
            membershipGrid.CurrentCellDirtyStateChanged += MembershipGridDirtyStateChanged;
        }

        private Panel BuildOrderPage()
        {
            orderPage.Dock = DockStyle.Fill;
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(24)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            orderBackButton.Text = "← Track choices";
            orderBackButton.AutoSize = true;
            orderBackButton.Click += (_, _) => ShowWorkspacePage(membershipPage);
            var choices = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 3,
                Padding = new Padding(20)
            };
            choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            choices.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            choices.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            choices.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var heading = new Label
            {
                Text = "Choose the final playlist order",
                AutoSize = true,
                Font = headingFont
            };
            musicBeeOrder.Text = "Preserve MusicBee order";
            musicBeeOrder.AutoSize = true;
            musicBeeOrder.Margin = new Padding(0, 18, 0, 8);
            musicBeeOrder.CheckedChanged += (_, _) => RenderOrderComparison();
            phoneOrder.Text = "Preserve phone order";
            phoneOrder.AutoSize = true;
            phoneOrder.Margin = new Padding(0, 18, 0, 8);
            ConfigureOrderComparisonGrid();
            choices.Controls.Add(heading, 0, 0);
            choices.SetColumnSpan(heading, 2);
            choices.Controls.Add(musicBeeOrder, 0, 1);
            choices.Controls.Add(phoneOrder, 1, 1);
            choices.Controls.Add(orderComparisonGrid, 0, 2);
            choices.SetColumnSpan(orderComparisonGrid, 2);
            confirmDraftButton.Text = "Confirm changes";
            confirmDraftButton.AutoSize = true;
            confirmDraftButton.Anchor = AnchorStyles.Right;
            confirmDraftButton.Click += (_, _) => ConfirmDraft();
            root.Controls.Add(orderBackButton, 0, 0);
            root.Controls.Add(choices, 0, 1);
            root.Controls.Add(confirmDraftButton, 0, 2);
            orderPage.Controls.Add(root);
            return orderPage;
        }

        private void ConfigureOrderComparisonGrid()
        {
            orderComparisonGrid.Dock = DockStyle.Fill;
            orderComparisonGrid.AutoGenerateColumns = false;
            orderComparisonGrid.AllowUserToAddRows = false;
            orderComparisonGrid.AllowUserToDeleteRows = false;
            orderComparisonGrid.ReadOnly = true;
            orderComparisonGrid.RowHeadersVisible = false;
            orderComparisonGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            orderComparisonGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            orderComparisonGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicBeePosition",
                HeaderText = "#",
                FillWeight = 6
            });
            orderComparisonGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MusicBeeOrder",
                HeaderText = "MusicBee order",
                FillWeight = 44
            });
            orderComparisonGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "PhonePosition",
                HeaderText = "#",
                FillWeight = 6
            });
            orderComparisonGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "PhoneOrder",
                HeaderText = "Phone order",
                FillWeight = 44
            });
        }

        private TableLayoutPanel BuildFooter()
        {
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                ColumnCount = 3,
                Padding = new Padding(0, 6, 0, 0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            activityLabel.Text = "Ready";
            activityLabel.AutoSize = true;
            activityLabel.Margin = new Padding(2, 9, 8, 0);
            cancelButton.Text = "Cancel";
            cancelButton.AutoSize = true;
            cancelButton.Enabled = false;
            cancelButton.Click += (_, _) => operation?.Cancel();
            applyAllButton.Text = "Apply All Changes";
            applyAllButton.AutoSize = true;
            applyAllButton.Enabled = false;
            applyAllButton.Click += async (_, _) => await ApplyAllAsync();
            footer.Controls.Add(activityLabel, 0, 0);
            footer.Controls.Add(cancelButton, 1, 0);
            footer.Controls.Add(applyAllButton, 2, 0);
            return footer;
        }

        private void ShowWorkspacePage(Control page)
        {
            landingPage.Visible = page == landingPage;
            membershipPage.Visible = page == membershipPage;
            orderPage.Visible = page == orderPage;
            page.BringToFront();
            playlistSearch.Enabled = page == landingPage;
            applyAllButton.Visible = page == landingPage;
            modernSubtitle.Text = page == landingPage || selectedPlaylistRow == null
                ? "MusicBee  ↔  Phone"
                : selectedPlaylistRow.DisplayName + "  ·  MusicBee  ↔  Phone";
        }

        private async Task RefreshAsync()
        {
            if (busy)
            {
                return;
            }

            selectedPlaylistRow = null;
            membershipGrid.Rows.Clear();
            orderComparisonGrid.Rows.Clear();
            ShowWorkspacePage(landingPage);
            var progress = new Progress<HarnessOperationProgress>(update =>
            {
                if (!IsDisposed)
                {
                    activityLabel.Text = update.Percentage + "% - " + update.Status;
                }
            });
            await RunOperationAsync(
                "0% - Starting",
                token => Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    return controller.RefreshPlaylistRows(progress, cancellationToken: token);
                }, token),
                result =>
                {
                    playlistRows = result;
                    UpdateDraftFreshness(requireConfirmation: true);
                    RenderPlaylistRows();
                    RefreshCompleted?.Invoke(this, EventArgs.Empty);
                },
                onFailureOrCancel: () =>
                {
                    playlistRows = controller.LoadedRows;
                    UpdateDraftFreshness();
                    RenderPlaylistRows();
                });
        }

        private void RenderPlaylistRows()
        {
            string filter = playlistSearch.Text.Trim();
            string? selectedRowId = playlistGrid.CurrentRow?.Tag is HarnessPlaylistRow selected
                ? selected.RowId
                : null;
            string? currentColumnName = playlistGrid.CurrentCell == null
                ? null
                : playlistGrid.Columns[playlistGrid.CurrentCell.ColumnIndex].Name;
            string? firstVisibleRowId = null;
            int horizontalOffset = playlistGrid.HorizontalScrollingOffset;
            if (playlistGrid.FirstDisplayedScrollingRowIndex >= 0)
            {
                firstVisibleRowId =
                    playlistGrid.Rows[playlistGrid.FirstDisplayedScrollingRowIndex].Tag
                        is HarnessPlaylistRow firstVisible
                    ? firstVisible.RowId
                    : null;
            }

            playlistGrid.Rows.Clear();
            foreach (HarnessPlaylistRow row in playlistRows.Where(item =>
                filter.Length == 0
                || item.DisplayName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                PlaylistReviewDraft? draft = reviewDrafts.TryGetValue(
                    row.RowId,
                    out PlaylistReviewDraft value)
                    ? value
                    : null;
                int index = playlistGrid.Rows.Add(
                    draft?.Action == PlaylistLandingAction.TakeMusicBee
                        && draft.IsConfirmed
                        && !draft.IsStale,
                    row.MusicBeeName ?? "(blank — delete from phone)",
                    draft?.IsStale == true
                        ? "REVIEW STALE"
                        : draft != null
                            && draft.Action != PlaylistLandingAction.None
                            && !draft.IsConfirmed
                            ? "REVIEW AGAIN AFTER REFRESH"
                            : draft?.Action == PlaylistLandingAction.Custom
                                ? "CUSTOM"
                                : row.StatusText,
                    row.PhoneName ?? "(blank — delete from MusicBee)",
                    draft?.Action == PlaylistLandingAction.TakePhone
                        && draft.IsConfirmed
                        && !draft.IsStale);
                playlistGrid.Rows[index].Tag = row;
                playlistGrid.Rows[index].ReadOnly = row.Diff == null;
            }

            DataGridViewRow? restoredSelection = playlistGrid.Rows
                .Cast<DataGridViewRow>()
                .FirstOrDefault(item =>
                    item.Tag is HarnessPlaylistRow row
                    && string.Equals(row.RowId, selectedRowId, StringComparison.Ordinal));
            if (restoredSelection != null)
            {
                int columnIndex = currentColumnName == null
                    ? 0
                    : playlistGrid.Columns[currentColumnName]?.Index ?? 0;
                playlistGrid.CurrentCell = restoredSelection.Cells[columnIndex];
                restoredSelection.Selected = true;
            }
            else
            {
                playlistGrid.ClearSelection();
                playlistGrid.CurrentCell = null;
            }

            DataGridViewRow? restoredFirstVisible = playlistGrid.Rows
                .Cast<DataGridViewRow>()
                .FirstOrDefault(item =>
                    item.Tag is HarnessPlaylistRow row
                    && string.Equals(row.RowId, firstVisibleRowId, StringComparison.Ordinal));
            if (restoredFirstVisible != null)
            {
                playlistGrid.FirstDisplayedScrollingRowIndex = restoredFirstVisible.Index;
            }

            playlistGrid.HorizontalScrollingOffset = horizontalOffset;
            SetActionState();
            activityLabel.Text = playlistRows.Count + " playlist pairs";
        }

        private void PlaylistGridCellContentClick(object? sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0)
            {
                return;
            }

            if (!(playlistGrid.Rows[e.RowIndex].Tag is HarnessPlaylistRow row))
            {
                return;
            }

            if (playlistGrid.Columns[e.ColumnIndex].Name == "TakeMusicBee")
            {
                SetLandingAction(row, PlaylistLandingAction.TakeMusicBee);
            }
            else if (playlistGrid.Columns[e.ColumnIndex].Name == "TakePhone")
            {
                SetLandingAction(row, PlaylistLandingAction.TakePhone);
            }
        }

        private void SetLandingAction(HarnessPlaylistRow row, PlaylistLandingAction action)
        {
            if (row.Diff == null)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(row);
            draft.Action = draft.Action == action && draft.IsConfirmed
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
                && ((row.MusicBeePlaylistId != null
                        && draft.Action == PlaylistLandingAction.TakePhone)
                    || (row.MusicBeePlaylistId == null
                        && draft.Action == PlaylistLandingAction.TakeMusicBee));
            SaveReviewDrafts();
            RenderPlaylistRows();
        }

        private void PlaylistGridCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0)
            {
                return;
            }

            string columnName = playlistGrid.Columns[e.ColumnIndex].Name;
            if (columnName == "TakeMusicBee" || columnName == "TakePhone")
            {
                return;
            }

            if (!(playlistGrid.Rows[e.RowIndex].Tag is HarnessPlaylistRow row)
                || !row.IsPaired
                || row.Diff == null)
            {
                return;
            }

            selectedPlaylistRow = row;
            GetOrCreateDraft(row);
            RenderMembershipRows();
            ShowWorkspacePage(membershipPage);
        }

        private PlaylistReviewDraft GetOrCreateDraft(HarnessPlaylistRow row)
        {
            if (reviewDrafts.TryGetValue(row.RowId, out PlaylistReviewDraft draft)
                && string.Equals(draft.MusicBeeChecksum, row.MusicBeeChecksum, StringComparison.Ordinal)
                && string.Equals(draft.PhoneChecksum, row.PhoneChecksum, StringComparison.Ordinal))
            {
                draft.IsStale = false;
                return draft;
            }

            draft = PlaylistReviewDraft.Create(row);
            reviewDrafts[row.RowId] = draft;
            SaveReviewDrafts();
            return draft;
        }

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
                    || !string.Equals(
                        draft.MusicBeeChecksum,
                        row.MusicBeeChecksum,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        draft.PhoneChecksum,
                        row.PhoneChecksum,
                        StringComparison.Ordinal);
            }
        }

        private void SaveReviewDrafts()
        {
            try
            {
                reviewDraftStore?.Save(reviewDrafts.Values.Select(item => item.ToPersisted()));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private void RenderMembershipRows()
        {
            HarnessPlaylistRow? row = selectedPlaylistRow;
            if (row?.Diff == null)
            {
                membershipGrid.Rows.Clear();
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(row);
            updatingMembershipGrid = true;
            try
            {
                membershipGrid.Rows.Clear();
                foreach (PlaylistOccurrence occurrence in row.Diff.Occurrences)
                {
                    OccurrenceChoice choice = draft.ChoiceFor(occurrence);
                    if (!showMatchingTracks.Checked
                        && occurrence.Membership == OccurrenceMembership.Both
                        && !occurrence.HasPhonePathDifference
                        && !occurrence.IsChoiceBlocked(choice, out _))
                    {
                        continue;
                    }
                    string marker = occurrence.HasPhonePathDifference
                        ? "Path →"
                        : occurrence.Change == PlaylistOccurrenceChange.Unchanged
                            ? "="
                            : occurrence.Change == PlaylistOccurrenceChange.AddedInMusicBee
                                ? "MusicBee +"
                                : occurrence.Change == PlaylistOccurrenceChange.AddedOnPhone
                                    ? "Phone +"
                                    : occurrence.Change == PlaylistOccurrenceChange.RemovedFromMusicBee
                                        ? "MusicBee −"
                                        : "Phone −";
                    int index = membershipGrid.Rows.Add(
                        choice == OccurrenceChoice.MusicBee,
                        occurrence.MusicBeeEntry?.SourceValue ?? string.Empty,
                        marker,
                        occurrence.PhoneEntry?.SourceValue ?? string.Empty,
                        choice == OccurrenceChoice.Phone);
                    membershipGrid.Rows[index].Tag = occurrence;
                    bool musicBeeBlocked = occurrence.IsChoiceBlocked(
                        OccurrenceChoice.MusicBee,
                        out string? musicBeeReason);
                    bool phoneBlocked = occurrence.IsChoiceBlocked(
                        OccurrenceChoice.Phone,
                        out string? phoneReason);
                    membershipGrid.Rows[index].Cells["TakeMusicBee"].ReadOnly = musicBeeBlocked;
                    membershipGrid.Rows[index].Cells["TakeMusicBee"].ToolTipText =
                        musicBeeReason ?? string.Empty;
                    membershipGrid.Rows[index].Cells["TakePhone"].ReadOnly = phoneBlocked;
                    membershipGrid.Rows[index].Cells["TakePhone"].ToolTipText =
                        phoneReason ?? string.Empty;
                    string resolutionReason =
                        occurrence.PhoneEntry?.UnavailableReason ?? string.Empty;
                    membershipGrid.Rows[index].Cells["PhoneTrack"].ToolTipText =
                        resolutionReason;
                    membershipGrid.Rows[index].Cells["Change"].ToolTipText =
                        resolutionReason.Length > 0
                            ? resolutionReason
                            : occurrence.HasPhonePathDifference
                                ? "The phone playlist contains an old path. Applying this custom "
                                    + "review writes the current phone media path."
                                : DescribeOccurrenceChange(occurrence.Change);
                }
            }
            finally
            {
                updatingMembershipGrid = false;
            }
        }

        private List<PlaylistOccurrence> SelectedMatchRows() => membershipGrid.SelectedRows
            .Cast<DataGridViewRow>()
            .Select(row => row.Tag)
            .OfType<PlaylistOccurrence>()
            .ToList();

        private void UpdateManualMatchButton()
        {
            List<PlaylistOccurrence> selected = SelectedMatchRows();
            matchTracksButton.Enabled = !busy
                && selected.Count == 2
                && selected.Count(row => row.Membership == OccurrenceMembership.MusicBeeOnly) == 1
                && selected.Count(row => row.Membership == OccurrenceMembership.PhoneOnly) == 1;
        }

        private async Task MatchSelectedTracksAsync()
        {
            List<PlaylistOccurrence> selected = SelectedMatchRows();
            if (busy || selectedPlaylistRow == null || selected.Count != 2)
            {
                return;
            }

            PlaylistOccurrence? musicBee = selected.SingleOrDefault(
                row => row.Membership == OccurrenceMembership.MusicBeeOnly);
            PlaylistOccurrence? phone = selected.SingleOrDefault(
                row => row.Membership == OccurrenceMembership.PhoneOnly);
            if (musicBee == null || phone == null)
            {
                return;
            }

            string rowId = selectedPlaylistRow.RowId;
            IReadOnlyList<HarnessPlaylistRow> previousRows = playlistRows;
            membershipGrid.EndEdit();
            await RunOperationAsync(
                "Saving manual track match",
                token => Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    controller.MatchTracksManually(rowId, musicBee.Key, phone.Key);
                    return controller.RefreshPlaylistRows(
                        reloadPhoneSnapshot: false,
                        cancellationToken: token);
                }, token),
                result =>
                {
                    foreach (HarnessPlaylistRow row in result)
                    {
                        HarnessPlaylistRow? previous = previousRows.FirstOrDefault(
                            item => item.RowId == row.RowId);
                        if (!(previous?.Diff?.Occurrences.Select(item => item.Key)
                                ?? Enumerable.Empty<string>())
                            .SequenceEqual(
                                row.Diff?.Occurrences.Select(item => item.Key)
                                    ?? Enumerable.Empty<string>()))
                        {
                            reviewDrafts.Remove(row.RowId);
                        }
                    }

                    playlistRows = result;
                    UpdateDraftFreshness();
                    SaveReviewDrafts();
                    RenderPlaylistRows();
                    selectedPlaylistRow = result.FirstOrDefault(row => row.RowId == rowId);
                    if (showMatchingTracks.Checked)
                    {
                        RenderMembershipRows();
                    }
                    else
                    {
                        showMatchingTracks.Checked = true;
                    }

                    ShowWorkspacePage(selectedPlaylistRow?.Diff != null ? membershipPage : landingPage);
                },
                completeWhenCancelled: true);
        }

        private static string DescribeOccurrenceChange(PlaylistOccurrenceChange change) =>
            change == PlaylistOccurrenceChange.AddedInMusicBee
                ? "Added to the MusicBee playlist since the accepted baseline."
                : change == PlaylistOccurrenceChange.AddedOnPhone
                    ? "Added to the phone playlist since the accepted baseline."
                    : change == PlaylistOccurrenceChange.RemovedFromMusicBee
                        ? "Removed from the MusicBee playlist since the accepted baseline. "
                            + "It is excluded by default so the phone playlist removal is propagated."
                        : change == PlaylistOccurrenceChange.RemovedFromPhone
                            ? "Removed from the phone playlist since the accepted baseline. "
                                + "It is excluded by default so the MusicBee playlist removal is propagated."
                            : "Present in both playlists.";

        private void MembershipGridDirtyStateChanged(object? sender, EventArgs e)
        {
            if (membershipGrid.IsCurrentCellDirty)
            {
                membershipGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        }

        private void MembershipGridCellValueChanged(object? sender, DataGridViewCellEventArgs e)
        {
            if (updatingMembershipGrid
                || e.RowIndex < 0
                || (membershipGrid.Columns[e.ColumnIndex].Name != "TakeMusicBee"
                    && membershipGrid.Columns[e.ColumnIndex].Name != "TakePhone")
                || selectedPlaylistRow == null)
            {
                return;
            }

            if (!(membershipGrid.Rows[e.RowIndex].Tag is PlaylistOccurrence occurrence))
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            string columnName = membershipGrid.Columns[e.ColumnIndex].Name;
            bool selected = Convert.ToBoolean(
                membershipGrid.Rows[e.RowIndex].Cells[columnName].Value,
                CultureInfo.InvariantCulture);
            OccurrenceChoice choice = columnName == "TakeMusicBee"
                ? OccurrenceChoice.MusicBee
                : OccurrenceChoice.Phone;
            updatingMembershipGrid = true;
            try
            {
                if (selected)
                {
                    if (occurrence.IsChoiceBlocked(choice, out _))
                    {
                        membershipGrid.Rows[e.RowIndex].Cells[columnName].Value = false;
                        return;
                    }

                    draft.SetChoice(occurrence.Key, choice);
                    string otherColumn = columnName == "TakeMusicBee"
                        ? "TakePhone"
                        : "TakeMusicBee";
                    membershipGrid.Rows[e.RowIndex].Cells[otherColumn].Value = false;
                }
                else
                {
                    draft.SetChoice(occurrence.Key, OccurrenceChoice.Exclude);
                }
            }
            finally
            {
                updatingMembershipGrid = false;
            }

            draft.Action = PlaylistLandingAction.Custom;
            draft.IsConfirmed = true;
            draft.IsDeletion = false;
            SaveReviewDrafts();
        }

        private void SelectMembershipSide(PlaylistSide side, bool existingOnly)
        {
            if (selectedPlaylistRow?.Diff == null)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            OccurrenceChoice choice = side == PlaylistSide.MusicBee
                ? OccurrenceChoice.MusicBee
                : OccurrenceChoice.Phone;
            foreach (PlaylistOccurrence occurrence in selectedPlaylistRow.Diff.Occurrences)
            {
                bool exists = side == PlaylistSide.MusicBee
                    ? occurrence.MusicBeeEntry != null
                    : occurrence.PhoneEntry != null;
                if ((!existingOnly || exists) && !occurrence.IsChoiceBlocked(choice, out _))
                {
                    draft.SetChoice(occurrence.Key, choice);
                }
            }

            draft.Action = PlaylistLandingAction.Custom;
            draft.IsConfirmed = true;
            draft.IsDeletion = false;
            SaveReviewDrafts();
            RenderMembershipRows();
        }

        private void SelectExistingMembershipTracks()
        {
            if (selectedPlaylistRow?.Diff == null)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            foreach (PlaylistOccurrence occurrence in selectedPlaylistRow.Diff.Occurrences)
            {
                if (occurrence.Membership == OccurrenceMembership.MusicBeeOnly
                    && !occurrence.IsChoiceBlocked(OccurrenceChoice.MusicBee, out _))
                {
                    draft.SetChoice(occurrence.Key, OccurrenceChoice.MusicBee);
                }
                else if (occurrence.Membership == OccurrenceMembership.PhoneOnly
                    && !occurrence.IsChoiceBlocked(OccurrenceChoice.Phone, out _))
                {
                    draft.SetChoice(occurrence.Key, OccurrenceChoice.Phone);
                }
            }

            draft.Action = PlaylistLandingAction.Custom;
            draft.IsConfirmed = true;
            draft.IsDeletion = false;
            SaveReviewDrafts();
            RenderMembershipRows();
        }

        private void SaveDetailAndReturn()
        {
            membershipGrid.EndEdit();
            if (selectedPlaylistRow != null)
            {
                PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
                draft.Action = PlaylistLandingAction.Custom;
                draft.IsConfirmed = true;
                draft.IsDeletion = false;
                SaveReviewDrafts();
            }

            ShowWorkspacePage(landingPage);
            RenderPlaylistRows();
        }

        private void ContinueToOrder()
        {
            membershipGrid.EndEdit();
            if (selectedPlaylistRow != null)
            {
                PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
                musicBeeOrder.Checked = draft.OrderSide == PlaylistSide.MusicBee;
                phoneOrder.Checked = draft.OrderSide == PlaylistSide.Phone;
            }

            RenderOrderComparison();
            ShowWorkspacePage(orderPage);
        }

        private void RenderOrderComparison()
        {
            orderComparisonGrid.Rows.Clear();
            PlaylistDiff? diff = selectedPlaylistRow?.Diff;
            if (diff == null)
            {
                return;
            }

            var byKey = diff.Occurrences.ToDictionary(
                item => item.Key,
                StringComparer.Ordinal);
            int count = Math.Max(diff.MusicBeeOrder.Count, diff.PhoneOrder.Count);
            for (int index = 0; index < count; index++)
            {
                string musicBeeValue = index < diff.MusicBeeOrder.Count
                    && byKey.TryGetValue(diff.MusicBeeOrder[index], out PlaylistOccurrence? musicBee)
                        ? musicBee.MusicBeeEntry?.SourceValue ?? string.Empty
                        : string.Empty;
                string phoneValue = index < diff.PhoneOrder.Count
                    && byKey.TryGetValue(diff.PhoneOrder[index], out PlaylistOccurrence? phone)
                        ? phone.PhoneEntry?.SourceValue ?? string.Empty
                        : string.Empty;
                orderComparisonGrid.Rows.Add(
                    index < diff.MusicBeeOrder.Count
                        ? (index + 1).ToString(CultureInfo.CurrentCulture)
                        : string.Empty,
                    musicBeeValue,
                    index < diff.PhoneOrder.Count
                        ? (index + 1).ToString(CultureInfo.CurrentCulture)
                        : string.Empty,
                    phoneValue);
            }
        }

        private void ConfirmDraft()
        {
            if (selectedPlaylistRow == null)
            {
                return;
            }

            PlaylistReviewDraft draft = GetOrCreateDraft(selectedPlaylistRow);
            draft.OrderSide = musicBeeOrder.Checked
                ? PlaylistSide.MusicBee
                : phoneOrder.Checked
                    ? PlaylistSide.Phone
                    : (PlaylistSide?)null;
            draft.Action = PlaylistLandingAction.Custom;
            draft.IsConfirmed = true;
            SaveReviewDrafts();
            ShowWorkspacePage(landingPage);
            RenderPlaylistRows();
        }

        private async Task ApplyAllAsync()
        {
            if (busy)
            {
                return;
            }

            List<PlaylistReviewDraft> selected = reviewDrafts.Values
                .Where(item => item.Action != PlaylistLandingAction.None
                    && item.IsConfirmed
                    && !item.IsStale)
                .ToList();
            if (selected.Count == 0)
            {
                return;
            }

            int deletes = selected.Count(item => item.IsDeletion);
            DialogResult answer = MessageBox.Show(
                this,
                "Apply " + selected.Count + " reviewed playlist change(s)?"
                    + (deletes == 0
                        ? string.Empty
                        : "\r\n\r\n" + deletes + " playlist deletion(s) are included.")
                    + "\r\n\r\nShmembee will back up your MusicBee playlists locally, then sync "
                    + "the reviewed changes directly to MusicBee and your phone over ADB. "
                    + "If a later item fails, earlier successful changes remain applied.",
                "Apply all reviewed changes",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning);
            if (answer != DialogResult.OK)
            {
                return;
            }

            var progress = new Progress<HarnessOperationProgress>(update =>
            {
                if (!IsDisposed)
                {
                    activityLabel.Text = update.Percentage + "% — " + update.Status;
                }
            });
            await RunOperationAsync(
                "Applying reviewed playlist changes… 0%",
                token => Task.Run(
                    () => controller.ApplyAll(selected, token, stageProgress: progress),
                    CancellationToken.None),
                result =>
                {
                    foreach (string rowId in result.SucceededRowIds)
                    {
                        reviewDrafts.Remove(rowId);
                    }

                    SaveReviewDrafts();
                    playlistRows = controller.LoadedRows;
                    UpdateDraftFreshness();
                    RenderPlaylistRows();
                    ApplyCompleted?.Invoke(this, EventArgs.Empty);
                    bool needsAttention = result.FailedCount > 0 || result.NotStartedCount > 0;
                    MessageBox.Show(
                        this,
                        result.Summary,
                        result.FailedCount > 0
                            ? "Playlist changes need attention"
                            : result.WasCancelled
                                ? "Playlist changes cancelled"
                                : needsAttention
                                    ? "Playlist changes need attention"
                                    : "Playlist changes complete",
                        MessageBoxButtons.OK,
                        result.FailedCount > 0 || (!result.WasCancelled && needsAttention)
                            ? MessageBoxIcon.Warning
                            : MessageBoxIcon.Information);
                },
                completeWhenCancelled: true);
        }

        private void PlaylistGridCellFormatting(
            object? sender,
            DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0
                || !(playlistGrid.Rows[e.RowIndex].Tag is HarnessPlaylistRow row))
            {
                return;
            }

            e.CellStyle.BackColor = row.VisualState == HarnessPlaylistVisualState.Changed
                || row.VisualState == HarnessPlaylistVisualState.Attention
                ? MusicBeeTheme.BlendColours(theme.Surface, MusicBeeTheme.Danger, 0.18F)
                : row.VisualState == HarnessPlaylistVisualState.OneSided
                    ? MusicBeeTheme.BlendColours(theme.Surface, MusicBeeTheme.Success, 0.17F)
                    : row.VisualState == HarnessPlaylistVisualState.OrderOnly
                        ? MusicBeeTheme.BlendColours(theme.Surface, theme.Accent, 0.14F)
                        : theme.Surface;
        }

        private void MembershipGridCellFormatting(
            object? sender,
            DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0
                || !(membershipGrid.Rows[e.RowIndex].Tag is PlaylistOccurrence occurrence))
            {
                return;
            }

            e.CellStyle.BackColor = occurrence.Membership == OccurrenceMembership.Both
                ? theme.Surface
                : MusicBeeTheme.BlendColours(theme.Surface, MusicBeeTheme.Success, 0.15F);
        }

        private async Task RunOperationAsync<T>(
            string activity,
            Func<CancellationToken, Task<T>> work,
            Action<T> completed,
            bool completeWhenCancelled = false,
            Action? onFailureOrCancel = null)
        {
            operation?.Dispose();
            operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            CancellationToken token = operation.Token;
            bool wasCancelled = false;
            SetBusy(true, activity);
            try
            {
                T result = await work(token);
                if ((!token.IsCancellationRequested || completeWhenCancelled) && !IsDisposed)
                {
                    completed(result);
                }
                else if (!IsDisposed)
                {
                    onFailureOrCancel?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
                if (!IsDisposed)
                {
                    onFailureOrCancel?.Invoke();
                    activityLabel.Text = "Operation cancelled";
                }
            }
            catch (Exception exception)
            {
                if (!IsDisposed)
                {
                    onFailureOrCancel?.Invoke();
                    MessageBox.Show(
                        this,
                        exception.Message,
                        "Shmembee",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }
            finally
            {
                if (!IsDisposed)
                {
                    SetBusy(false, wasCancelled ? "Operation cancelled" : "Ready");
                    SetActionState();
                }
            }
        }

        private void SetBusy(bool value, string activity)
        {
            busy = value;
            activityLabel.Text = activity;
            refreshButton.Enabled = !value;
            playlistSearch.Enabled = !value && landingPage.Visible;
            playlistGrid.Enabled = !value;
            membershipGrid.Enabled = !value;
            detailBackButton.Enabled = !value;
            orderBackButton.Enabled = !value;
            showMatchingTracks.Enabled = !value;
            selectAllMusicBeeTracks.Enabled = !value;
            selectExistingMusicBeeTracks.Enabled = !value;
            selectAllPhoneTracks.Enabled = !value;
            selectExistingPhoneTracks.Enabled = !value;
            musicBeeOrder.Enabled = !value;
            phoneOrder.Enabled = !value;
            UpdateManualMatchButton();
            continueButton.Enabled = !value;
            confirmDraftButton.Enabled = !value;
            cancelButton.Enabled = value;
            UseWaitCursor = value;
            SetActionState();
        }

        private void SetActionState()
        {
            applyAllButton.Enabled = !busy
                && reviewDrafts.Values.Any(item =>
                    item.Action != PlaylistLandingAction.None
                    && item.IsConfirmed
                    && !item.IsStale);
            cancelButton.Enabled = busy;
        }

        private void OnFormClosing(object? sender, FormClosingEventArgs e)
        {
            if (busy && !closingForHostShutdown && e.CloseReason == CloseReason.UserClosing)
            {
                DialogResult answer = MessageBox.Show(
                    this,
                    "An operation is currently running. Cancel it and wait for it to stop before closing?",
                    "Shmembee",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (answer == DialogResult.Yes)
                {
                    operation?.Cancel();
                }

                e.Cancel = true;
                return;
            }

            SaveReviewDrafts();
            lifetime.Cancel();
            operation?.Cancel();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                operation?.Dispose();
                lifetime.Dispose();
                boldFont.Dispose();
                headingFont.Dispose();
                theme.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
