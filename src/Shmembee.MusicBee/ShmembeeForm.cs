using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    internal sealed partial class ShmembeeForm : Form
    {
        private enum PlaylistFilterMode
        {
            Changed,
            Staged,
            All,
            Ignored
        }

        private enum TrackCategoryFilter
        {
            All,
            AddedMusicBee,
            AddedPhone,
            Removed,
            PathUpdated,
            Unmatched,
            AllTracks
        }

        private enum TrackSortColumn
        {
            Default,
            Track,
            Detail,
            Change,
            Decision
        }

        private readonly PlaylistSyncController controller;
        private readonly MusicBeeTheme theme;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly System.Windows.Forms.Timer playlistSearchTimer = new System.Windows.Forms.Timer { Interval = 120 };
        private readonly System.Windows.Forms.Timer trackSearchTimer = new System.Windows.Forms.Timer { Interval = 120 };
        private readonly System.Windows.Forms.Timer orderSearchTimer = new System.Windows.Forms.Timer { Interval = 120 };
        private readonly ToolTip toolTip = new ToolTip
        {
            InitialDelay = 900,
            ReshowDelay = 300,
            AutoPopDelay = 14000,
            ShowAlways = true
        };
        private readonly ReviewedPlaylistDraftStore? reviewDraftStore;
        private readonly Dictionary<string, PlaylistReviewDraft> reviewDrafts =
            new Dictionary<string, PlaylistReviewDraft>(StringComparer.Ordinal);
        private readonly HashSet<string> checkedOccurrenceKeys =
            new HashSet<string>(StringComparer.Ordinal);

        // Top chrome & busy strip
        private readonly Label brandLabel = new Label();
        private readonly Label devicePillLabel = new Label();
        private readonly Button liveRecipesButton = new Button();
        private readonly Button historyButton = new Button();
        private readonly Button settingsButton = new Button();
        private readonly Button refreshButton = new Button();
        private readonly Button refreshMenuButton = new Button();
        private readonly ContextMenuStrip refreshMenu = new ContextMenuStrip();
        private readonly AccentProgressBar progressBar;
        private readonly Panel busyBanner = new Panel();
        private readonly TableLayoutPanel busyBannerRow = new TableLayoutPanel();
        private readonly Label busyLabel = new Label();
        private readonly Button cancelButton = new Button();

        // Main split workspace
        private readonly SplitContainer splitContainer = new SplitContainer();

        // Left pane controls
        private readonly Button filterChangedButton = new Button();
        private readonly Button filterStagedButton = new Button();
        private readonly Button filterAllButton = new Button();
        private readonly Button filterIgnoredButton = new Button();
        private readonly Button bulkPlaylistsButton = new Button();
        private readonly ContextMenuStrip bulkPlaylistsMenu = new ContextMenuStrip();
        private readonly TextBox playlistSearchBox = new TextBox();
        private readonly DataGridView playlistGrid = new DataGridView();
        private readonly ContextMenuStrip playlistContextMenu = new ContextMenuStrip();

        // Right pane controls
        private readonly Panel detailEmptyPanel = new Panel();
        private readonly Label detailEmptyTitle = new Label();
        private readonly Label detailEmptyBody = new Label();
        private readonly Button detailEmptyPairButton = new Button();
        private readonly Panel detailContentPanel = new Panel();
        private readonly Label detailTitleLabel = new Label();
        private readonly Label detailMetaLabel = new Label();
        private readonly FlowLayoutPanel detailActionButtons = new FlowLayoutPanel();
        private readonly Button stageMbToPhoneButton = new Button();
        private readonly Button stagePhoneToMbButton = new Button();
        private readonly Button stageCustomButton = new Button();
        private readonly Button deletePlaylistButton = new Button();
        private readonly Button unstagePlaylistButton = new Button();
        private readonly Button pairPlaylistButton = new Button();
        private readonly Button ignorePlaylistButton = new Button();

        // Right pane tabs
        private readonly Panel detailTabBar = new Panel();
        private readonly Button tracksTabButton = new Button();
        private readonly Button orderTabButton = new Button();
        private readonly Panel detailTabHost = new Panel();
        private readonly Panel tracksTabPanel = new Panel();
        private readonly Panel orderTabPanel = new Panel();

        // Tracks tab controls
        private readonly FlowLayoutPanel presetStrip = new FlowLayoutPanel();
        private readonly Button presetSmartButton = new Button();
        private readonly Button presetKeepAllButton = new Button();
        private readonly Button presetMirrorMbButton = new Button();
        private readonly Button presetMirrorPhoneButton = new Button();
        private readonly Button massToggleButton = new Button();
        private readonly ContextMenuStrip massToggleMenu = new ContextMenuStrip();
        private readonly TextBox trackSearchBox = new TextBox();
        private readonly CheckBox showPathsCheck = new CheckBox();
        private readonly FlowLayoutPanel categoryChipBar = new FlowLayoutPanel();
        private readonly Button chipAllButton = new Button();
        private readonly Button chipAddedMbButton = new Button();
        private readonly Button chipAddedPhoneButton = new Button();
        private readonly Button chipRemovedButton = new Button();
        private readonly Button chipPathButton = new Button();
        private readonly Button chipUnmatchedButton = new Button();
        private readonly Button chipAllTracksButton = new Button();
        private readonly Panel selectionBanner = new Panel();
        private readonly TableLayoutPanel selectionBannerRow = new TableLayoutPanel();
        private readonly Label selectionBannerLabel = new Label();
        private readonly Button keepSelectedButton = new Button();
        private readonly Button excludeSelectedButton = new Button();
        private readonly Button matchSelectedPairButton = new Button();
        private readonly Button selectAllVisibleButton = new Button();
        private readonly Button clearSelectionButton = new Button();
        private readonly DataGridView trackGrid = new DataGridView();
        private readonly ContextMenuStrip trackContextMenu = new ContextMenuStrip();
        private readonly Label trackFooterLeftLabel = new Label();
        private readonly Label trackFooterRightLabel = new Label();

        // Order tab controls
        private readonly Panel orderMbCard = new Panel();
        private readonly Panel orderPhoneCard = new Panel();
        private readonly RadioButton orderMbRadio = new RadioButton();
        private readonly RadioButton orderPhoneRadio = new RadioButton();
        private readonly CheckBox movedOnlyCheck = new CheckBox();
        private readonly TextBox orderSearchBox = new TextBox();
        private readonly DataGridView orderGrid = new DataGridView();
        private readonly Label orderFooterLabel = new Label();

        // Bottom sticky footer
        private readonly Label footerSummaryLabel = new Label();
        private readonly Button applyAllButton = new Button();

        private readonly Panel playlistSearchHost;
        private readonly Panel trackSearchHost;
        private readonly Panel orderSearchHost;
        private readonly TableLayoutPanel tracksPresetRow = new TableLayoutPanel();
        private readonly TableLayoutPanel tracksFilterRow = new TableLayoutPanel();
        private readonly FlowLayoutPanel rightFiltersPanel = new FlowLayoutPanel();

        // View state
        private IReadOnlyList<HarnessPlaylistRow> playlistRows = Array.Empty<HarnessPlaylistRow>();
        private HarnessPlaylistRow? selectedPlaylistRow;
        private List<TrackRowItem> visibleTrackItems = new List<TrackRowItem>();
        private PlaylistFilterMode activePlaylistFilter = PlaylistFilterMode.Changed;
        private TrackCategoryFilter activeCategoryFilter = TrackCategoryFilter.All;
        private TrackSortColumn trackSortColumn = TrackSortColumn.Default;
        private bool trackSortDescending;
        private bool showingOrderTab;
        private int lastCheckedTrackRowIndex = -1;
        private CancellationTokenSource? operation;
        private bool suppressPlaylistSelectionEvent;
        private bool suppressOrderRadioEvent;
        private bool busy;
        private string busyPillStatus = "Scanning over ADB…";
        private bool closingForHostShutdown;
        private bool restoringLayout;

        public ShmembeeForm(
            PlaylistSyncController controller,
            MusicBeeTheme theme,
            string? storagePath = null)
        {
            this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
            progressBar = new AccentProgressBar(this.theme);
            playlistSearchHost = ShmembeeDrawing.CreateSearchBoxHost(playlistSearchBox, "Search playlists…", this.theme);
            trackSearchHost = ShmembeeDrawing.CreateSearchBoxHost(trackSearchBox, "Filter tracks…", this.theme, width: 190);
            orderSearchHost = ShmembeeDrawing.CreateSearchBoxHost(orderSearchBox, "Filter order…", this.theme, width: 195);
            musicSearchHost = ShmembeeDrawing.CreateSearchBoxHost(musicSearchBox, "Filter music…", this.theme, width: 195);

            string resolvedStorage = storagePath ?? string.Empty;
            reviewDraftStore = string.IsNullOrWhiteSpace(resolvedStorage)
                ? null
                : new ReviewedPlaylistDraftStore(
                    Path.Combine(resolvedStorage, "reviewed-drafts.json"));
            LoadReviewDrafts();

            Text = "Shmembee — Music & Playlist Sync";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(1040, 660);
            int savedW = this.controller.Settings.WindowWidth;
            int savedH = this.controller.Settings.WindowHeight;
            Size = new Size(savedW > 0 ? savedW : 1380, savedH > 0 ? savedH : 880);
            FormBorderStyle = FormBorderStyle.Sizable;
            KeyPreview = true;

            BuildLayout();
            ConfigureTooltips();
            this.controller.AttachUiDispatcher(this);
            this.theme.Apply(this);
            ApplyCustomThemeStyles();
            this.theme.ApplyDarkTitleBar(this);

            restoringLayout = true;
            showPathsCheck.Checked = this.controller.Settings.ShowFilePaths;
            restoringLayout = false;

            playlistSearchTimer.Tick += (_, _) =>
            {
                playlistSearchTimer.Stop();
                if (!IsDisposed)
                {
                    RenderPlaylistList();
                }
            };
            trackSearchTimer.Tick += (_, _) =>
            {
                trackSearchTimer.Stop();
                if (!IsDisposed)
                {
                    lastCheckedTrackRowIndex = -1;
                    RenderTrackGrid(pruneHiddenChecks: true);
                }
            };
            orderSearchTimer.Tick += (_, _) =>
            {
                orderSearchTimer.Stop();
                if (!IsDisposed)
                {
                    RenderOrderGrid();
                }
            };
            musicSearchTimer.Tick += (_, _) =>
            {
                musicSearchTimer.Stop();
                if (!IsDisposed)
                {
                    RenderMusicGrid();
                }
            };

            Load += (_, _) => ApplySafeSplitterLayout();
            Shown += (_, _) => SafeRunAsync(async () =>
            {
                if (!string.IsNullOrWhiteSpace(controller.QuarantinedSettingsPath) && !IsDisposed)
                {
                    MessageBox.Show(
                        this,
                        "Your previous settings.json file could not be read and was moved to:\n"
                            + controller.QuarantinedSettingsPath
                            + "\n\nDefault settings have been loaded. Review Settings before syncing.",
                        "Shmembee — Settings Recovered",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }

                await RefreshAsync(reloadPhoneSnapshot: true);
            });
            FormClosing += OnFormClosing;
        }

        internal void ApplySafeSplitterLayout()
        {
            int availableWidth = splitContainer.Width;
            if (availableWidth <= 0)
            {
                return;
            }

            int splitterWidth = Math.Max(1, splitContainer.SplitterWidth);
            int panel1Min = Math.Min(260, Math.Max(120, availableWidth / 4));
            int panel2Min = Math.Min(480, Math.Max(200, availableWidth / 2));
            if (panel1Min + panel2Min + splitterWidth >= availableWidth)
            {
                panel1Min = Math.Max(50, availableWidth / 3);
                panel2Min = Math.Max(50, availableWidth - panel1Min - splitterWidth - 20);
            }

            splitContainer.Panel1MinSize = 0;
            splitContainer.Panel2MinSize = 0;

            int desired = controller.Settings.SplitterDistance > 0
                ? controller.Settings.SplitterDistance
                : 355;
            int maxDistance = Math.Max(panel1Min, availableWidth - panel2Min - splitterWidth);
            int clamped = Math.Max(panel1Min, Math.Min(desired, maxDistance));
            splitContainer.SplitterDistance = clamped;
            splitContainer.Panel1MinSize = panel1Min;
            splitContainer.Panel2MinSize = panel2Min;
        }

        public event EventHandler? RefreshCompleted;

        public event EventHandler? ApplyCompleted;

        public bool IsBusy => busy;

        public Task RefreshFromHostAsync() => RefreshAsync(reloadPhoneSnapshot: true);

        internal void CloseForHostShutdown()
        {
            closingForHostShutdown = true;
            CancelTokenSourceSafely(lifetime);
            CancelTokenSourceSafely(operation);
            if (!IsDisposed)
            {
                Close();
                Dispose();
            }
        }

        private static void CancelTokenSourceSafely(CancellationTokenSource? cts)
        {
            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private async void SafeRunAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                if (!IsDisposed)
                {
                    MessageBox.Show(
                        this,
                        exception.Message,
                        "Shmembee",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyDarkTitleBar(this);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Control && e.Shift && e.KeyCode == Keys.F)
            {
                if (trackSearchBox.Visible && trackSearchBox.Enabled)
                {
                    trackSearchBox.Focus();
                    trackSearchBox.SelectAll();
                    e.Handled = true;
                    return;
                }
            }
            else if (e.Control && e.KeyCode == Keys.F)
            {
                if (activeWorkspaceTab == WorkspaceTabMode.Music)
                {
                    if (musicSearchBox.Enabled)
                    {
                        musicSearchBox.Focus();
                        musicSearchBox.SelectAll();
                        e.Handled = true;
                        return;
                    }
                }
                else if (playlistSearchBox.Enabled)
                {
                    playlistSearchBox.Focus();
                    playlistSearchBox.SelectAll();
                    e.Handled = true;
                    return;
                }
            }
            else if (e.KeyCode == Keys.F5 && !busy)
            {
                SafeRunAsync(() => RefreshAsync(reloadPhoneSnapshot: true));
                e.Handled = true;
                return;
            }
            else if (e.Control && e.KeyCode == Keys.R && !busy && controller.HasPhoneSnapshot)
            {
                SafeRunAsync(() => RefreshAsync(reloadPhoneSnapshot: false));
                e.Handled = true;
                return;
            }
            else if (e.Control && e.KeyCode == Keys.A && trackGrid.Focused && !busy)
            {
                SelectAllVisibleTracks();
                e.Handled = true;
                return;
            }
            else if (e.KeyCode == Keys.Escape && checkedOccurrenceKeys.Count > 0)
            {
                ClearTrackSelection();
                e.Handled = true;
                return;
            }

            base.OnKeyDown(e);
        }

        private void BuildLayout()
        {
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.Dpi;

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(0)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildBusyArea(), 0, 1);
            root.Controls.Add(BuildWorkspaceHost(), 0, 2);
            root.Controls.Add(BuildFooter(), 0, 3);

            Controls.Add(root);
            ResumeLayout();
        }

        private TableLayoutPanel BuildHeader()
        {
            var header = new TableLayoutPanel
            {
                Name = "TopHeader",
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 4,
                Padding = new Padding(14, 9, 14, 9)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            brandLabel.Text = "Shmembee";
            brandLabel.Font = theme.TitleFont;
            brandLabel.AutoSize = true;
            brandLabel.Margin = new Padding(0, 2, 12, 0);

            FlowLayoutPanel workspaceTabs = BuildWorkspaceTabsControl();

            devicePillLabel.Text = "● " + controller.Settings.DeviceName + " · Not scanned yet";
            devicePillLabel.Font = theme.SmallFont;
            devicePillLabel.AutoSize = true;
            devicePillLabel.UseMnemonic = false;
            devicePillLabel.Padding = new Padding(10, 4, 10, 4);
            devicePillLabel.Margin = new Padding(6, 3, 8, 0);

            var rightButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0)
            };

            liveRecipesButton.Text = "Live Recipes";
            liveRecipesButton.AutoSize = true;
            liveRecipesButton.MinimumSize = new Size(96, 28);
            liveRecipesButton.Margin = new Padding(0, 0, 6, 0);
            liveRecipesButton.Click += (_, _) => OpenLiveRecipes();

            historyButton.Text = "History && Matches";
            historyButton.AutoSize = true;
            historyButton.MinimumSize = new Size(124, 28);
            historyButton.Margin = new Padding(0, 0, 6, 0);
            historyButton.Click += (_, _) => OpenHistoryAndMatches();

            settingsButton.Text = "Settings";
            settingsButton.AutoSize = true;
            settingsButton.MinimumSize = new Size(76, 28);
            settingsButton.Margin = new Padding(0, 0, 8, 0);
            settingsButton.Click += (_, _) => OpenSettings();

            refreshButton.Text = "↻ Refresh";
            refreshButton.AutoSize = true;
            refreshButton.MinimumSize = new Size(88, 28);
            refreshButton.Margin = new Padding(0);
            refreshButton.Click += (_, _) => SafeRunAsync(() => RefreshAsync(reloadPhoneSnapshot: true));

            refreshMenuButton.Text = "▾";
            refreshMenuButton.Width = 26;
            refreshMenuButton.Height = 28;
            refreshMenuButton.Margin = new Padding(1, 0, 0, 0);
            refreshMenuButton.Click += (_, _) => ShowRefreshMenu();

            rightButtons.Controls.Add(liveRecipesButton);
            rightButtons.Controls.Add(historyButton);
            rightButtons.Controls.Add(settingsButton);
            rightButtons.Controls.Add(refreshButton);
            rightButtons.Controls.Add(refreshMenuButton);

            header.Controls.Add(brandLabel, 0, 0);
            header.Controls.Add(workspaceTabs, 1, 0);
            header.Controls.Add(devicePillLabel, 2, 0);
            header.Controls.Add(rightButtons, 3, 0);
            return header;
        }

        private Panel BuildBusyArea()
        {
            var container = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true
            };
            progressBar.Visible = false;
            busyBanner.Dock = DockStyle.Top;
            busyBanner.Height = 36;
            busyBanner.Padding = new Padding(14, 4, 14, 4);
            busyBanner.Visible = false;

            busyBannerRow.Dock = DockStyle.Fill;
            busyBannerRow.ColumnCount = 2;
            busyBannerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            busyBannerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            busyLabel.Text = "Ready";
            busyLabel.Font = theme.SmallBoldFont;
            busyLabel.AutoSize = true;
            busyLabel.Anchor = AnchorStyles.Left;

            cancelButton.Text = "Cancel";
            cancelButton.AutoSize = true;
            cancelButton.MinimumSize = new Size(76, 24);
            cancelButton.Anchor = AnchorStyles.Right;
            cancelButton.Click += (_, _) => CancelTokenSourceSafely(operation);

            busyBannerRow.Controls.Add(busyLabel, 0, 0);
            busyBannerRow.Controls.Add(cancelButton, 1, 0);
            busyBanner.Controls.Add(busyBannerRow);

            container.Controls.Add(busyBanner);
            container.Controls.Add(progressBar);
            return container;
        }

        private SplitContainer BuildSplitWorkspace()
        {
            splitContainer.Dock = DockStyle.Fill;
            splitContainer.Orientation = Orientation.Vertical;
            splitContainer.SplitterWidth = 4;
            splitContainer.FixedPanel = FixedPanel.Panel1;

            BuildLeftPane(splitContainer.Panel1);
            BuildRightPane(splitContainer.Panel2);
            return splitContainer;
        }

        private void BuildLeftPane(SplitterPanel panel)
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(10, 8, 8, 8)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var filterTabs = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            ConfigureFilterButton(filterChangedButton, "Changed", PlaylistFilterMode.Changed);
            ConfigureFilterButton(filterStagedButton, "Staged", PlaylistFilterMode.Staged);
            ConfigureFilterButton(filterAllButton, "All", PlaylistFilterMode.All);
            ConfigureFilterButton(filterIgnoredButton, "Ignored", PlaylistFilterMode.Ignored);
            filterIgnoredButton.Visible = false;
            filterTabs.Controls.Add(filterChangedButton);
            filterTabs.Controls.Add(filterStagedButton);
            filterTabs.Controls.Add(filterAllButton);
            filterTabs.Controls.Add(filterIgnoredButton);

            var searchAndBulkRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                Margin = new Padding(0, 0, 0, 8)
            };
            searchAndBulkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            searchAndBulkRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            playlistSearchBox.AccessibleName = "Filter playlists";
            playlistSearchBox.TextChanged += (_, _) =>
            {
                playlistSearchTimer.Stop();
                playlistSearchTimer.Start();
            };
            playlistSearchHost.Dock = DockStyle.Fill;
            playlistSearchHost.Margin = new Padding(0, 0, 6, 0);

            bulkPlaylistsButton.Text = "Bulk ▾";
            bulkPlaylistsButton.AutoSize = true;
            bulkPlaylistsButton.MinimumSize = new Size(64, 28);
            bulkPlaylistsButton.Margin = new Padding(0);
            bulkPlaylistsButton.Click += (_, _) => ShowBulkPlaylistsMenu();

            searchAndBulkRow.Controls.Add(playlistSearchHost, 0, 0);
            searchAndBulkRow.Controls.Add(bulkPlaylistsButton, 1, 0);

            ConfigurePlaylistGrid();

            layout.Controls.Add(filterTabs, 0, 0);
            layout.Controls.Add(searchAndBulkRow, 0, 1);
            layout.Controls.Add(playlistGrid, 0, 2);
            panel.Controls.Add(layout);
        }

        private void ConfigureFilterButton(Button button, string text, PlaylistFilterMode mode)
        {
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(0, 26);
            button.Padding = new Padding(4, 0, 4, 0);
            button.Margin = new Padding(0, 0, 4, 2);
            button.Click += (_, _) =>
            {
                activePlaylistFilter = mode;
                RenderPlaylistList();
            };
        }

        private void ConfigurePlaylistGrid()
        {
            playlistGrid.Dock = DockStyle.Fill;
            playlistGrid.AutoGenerateColumns = false;
            playlistGrid.AllowUserToAddRows = false;
            playlistGrid.AllowUserToDeleteRows = false;
            playlistGrid.AllowUserToResizeRows = false;
            playlistGrid.ReadOnly = true;
            playlistGrid.RowHeadersVisible = false;
            playlistGrid.ColumnHeadersVisible = false;
            playlistGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            playlistGrid.MultiSelect = false;
            playlistGrid.RowTemplate.Height = 44;
            playlistGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            playlistGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "PlaylistInfo",
                FillWeight = 70
            });
            playlistGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "PlaylistBadge",
                FillWeight = 30
            });
            playlistGrid.SelectionChanged += PlaylistGridSelectionChanged;
            playlistGrid.CellPainting += PlaylistGridCellPainting;
            playlistGrid.CellMouseDown += PlaylistGridCellMouseDown;
        }

        private void BuildRightPane(SplitterPanel panel)
        {
            detailEmptyPanel.Dock = DockStyle.Fill;
            detailEmptyPanel.Padding = new Padding(36);
            var emptyStack = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                FlowDirection = FlowDirection.TopDown,
                AutoSize = true,
                WrapContents = false
            };
            detailEmptyTitle.Text = "Select a playlist to inspect";
            detailEmptyTitle.Font = theme.TitleFont;
            detailEmptyTitle.AutoSize = true;
            detailEmptyTitle.UseMnemonic = false;
            detailEmptyBody.Text = "Choose any playlist on the left to review track differences, choose ordering, or stage changes.";
            detailEmptyBody.Font = theme.Font;
            detailEmptyBody.AutoSize = true;
            detailEmptyBody.MaximumSize = new Size(560, 0);
            detailEmptyBody.Margin = new Padding(0, 8, 0, 14);
            detailEmptyPairButton.Text = "Pair Playlist Manually…";
            detailEmptyPairButton.AutoSize = true;
            detailEmptyPairButton.MinimumSize = new Size(165, 30);
            detailEmptyPairButton.Visible = false;
            detailEmptyPairButton.Click += (_, _) => SafeRunAsync(PairSelectedPlaylistAsync);
            emptyStack.Controls.Add(detailEmptyTitle);
            emptyStack.Controls.Add(detailEmptyBody);
            emptyStack.Controls.Add(detailEmptyPairButton);
            detailEmptyPanel.Controls.Add(emptyStack);

            detailContentPanel.Dock = DockStyle.Fill;
            var rightRoot = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(12, 8, 12, 8)
            };
            rightRoot.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightRoot.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rightRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            rightRoot.Controls.Add(BuildDetailHeader(), 0, 0);
            rightRoot.Controls.Add(BuildDetailTabBar(), 0, 1);

            detailTabHost.Dock = DockStyle.Fill;
            BuildTracksTab();
            BuildOrderTab();
            detailTabHost.Controls.Add(tracksTabPanel);
            detailTabHost.Controls.Add(orderTabPanel);
            rightRoot.Controls.Add(detailTabHost, 0, 2);

            detailContentPanel.Controls.Add(rightRoot);
            detailContentPanel.Visible = false;
            detailEmptyPanel.Visible = true;
            detailEmptyTitle.Text = "Scanning playlists…";
            detailEmptyBody.Text = "Reading your MusicBee library and connected phone playlists over ADB.";
            panel.Controls.Add(detailContentPanel);
            panel.Controls.Add(detailEmptyPanel);
            detailEmptyPanel.BringToFront();
        }

        private TableLayoutPanel BuildDetailHeader()
        {
            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                Padding = new Padding(0, 0, 0, 8)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var titleStack = new Panel { Dock = DockStyle.Fill, AutoSize = true };
            detailTitleLabel.Font = theme.SectionFont;
            detailTitleLabel.AutoSize = true;
            detailTitleLabel.UseMnemonic = false;
            detailTitleLabel.Dock = DockStyle.Top;
            detailMetaLabel.Font = theme.SmallFont;
            detailMetaLabel.AutoSize = true;
            detailMetaLabel.Dock = DockStyle.Top;
            detailMetaLabel.Padding = new Padding(0, 2, 0, 0);
            titleStack.Controls.Add(detailMetaLabel);
            titleStack.Controls.Add(detailTitleLabel);

            detailActionButtons.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            detailActionButtons.AutoSize = true;
            detailActionButtons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            detailActionButtons.WrapContents = false;
            detailActionButtons.Margin = new Padding(8, 2, 0, 0);

            stageMbToPhoneButton.Text = "MB → Phone";
            stageMbToPhoneButton.AutoSize = true;
            stageMbToPhoneButton.MinimumSize = new Size(92, 28);
            stageMbToPhoneButton.Margin = new Padding(0, 0, 5, 0);
            stageMbToPhoneButton.Click += (_, _) => StageSelectedAction(PlaylistLandingAction.TakeMusicBee);

            stagePhoneToMbButton.Text = "MB ← Phone";
            stagePhoneToMbButton.AutoSize = true;
            stagePhoneToMbButton.MinimumSize = new Size(92, 28);
            stagePhoneToMbButton.Margin = new Padding(0, 0, 5, 0);
            stagePhoneToMbButton.Click += (_, _) => StageSelectedAction(PlaylistLandingAction.TakePhone);

            stageCustomButton.Text = "Stage Custom";
            stageCustomButton.AutoSize = true;
            stageCustomButton.MinimumSize = new Size(102, 28);
            stageCustomButton.Margin = new Padding(0, 0, 5, 0);
            stageCustomButton.Click += (_, _) => StageCustomDraft();

            pairPlaylistButton.Text = "Pair…";
            pairPlaylistButton.AutoSize = true;
            pairPlaylistButton.MinimumSize = new Size(64, 28);
            pairPlaylistButton.Margin = new Padding(0, 0, 5, 0);
            pairPlaylistButton.Click += (_, _) => SafeRunAsync(PairSelectedPlaylistAsync);

            deletePlaylistButton.Text = "Delete";
            deletePlaylistButton.AutoSize = true;
            deletePlaylistButton.MinimumSize = new Size(112, 28);
            deletePlaylistButton.Margin = new Padding(0, 0, 5, 0);
            deletePlaylistButton.Click += (_, _) => StageOneSidedDelete();

            unstagePlaylistButton.Text = "Unstage";
            unstagePlaylistButton.AutoSize = true;
            unstagePlaylistButton.MinimumSize = new Size(72, 28);
            unstagePlaylistButton.Margin = new Padding(0, 0, 5, 0);
            unstagePlaylistButton.Click += (_, _) => UnstageSelectedPlaylist();

            ignorePlaylistButton.Text = "Ignore";
            ignorePlaylistButton.AutoSize = true;
            ignorePlaylistButton.MinimumSize = new Size(64, 28);
            ignorePlaylistButton.Margin = new Padding(0);
            ignorePlaylistButton.Click += (_, _) => ToggleIgnoreSelectedPlaylist();

            detailActionButtons.Controls.Add(stageMbToPhoneButton);
            detailActionButtons.Controls.Add(stagePhoneToMbButton);
            detailActionButtons.Controls.Add(stageCustomButton);
            detailActionButtons.Controls.Add(pairPlaylistButton);
            detailActionButtons.Controls.Add(deletePlaylistButton);
            detailActionButtons.Controls.Add(unstagePlaylistButton);
            detailActionButtons.Controls.Add(ignorePlaylistButton);

            header.Controls.Add(titleStack, 0, 0);
            header.Controls.Add(detailActionButtons, 1, 0);
            return header;
        }

        private Panel BuildDetailTabBar()
        {
            detailTabBar.Dock = DockStyle.Top;
            detailTabBar.Height = 34;
            detailTabBar.Padding = new Padding(0, 0, 0, 4);

            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false
            };
            tracksTabButton.Text = "Track Choices";
            tracksTabButton.AutoSize = true;
            tracksTabButton.MinimumSize = new Size(120, 26);
            tracksTabButton.Margin = new Padding(0, 0, 6, 0);
            tracksTabButton.Click += (_, _) => SwitchDetailTab(orderTab: false);

            orderTabButton.Text = "Track Order";
            orderTabButton.AutoSize = true;
            orderTabButton.MinimumSize = new Size(120, 26);
            orderTabButton.Margin = new Padding(0);
            orderTabButton.Click += (_, _) => SwitchDetailTab(orderTab: true);

            flow.Controls.Add(tracksTabButton);
            flow.Controls.Add(orderTabButton);
            detailTabBar.Controls.Add(flow);
            return detailTabBar;
        }

        private void BuildTracksTab()
        {
            tracksTabPanel.Dock = DockStyle.Fill;

            // Row 1: Single clear strategy bar (paired editable playlists only)
            tracksPresetRow.Dock = DockStyle.Top;
            tracksPresetRow.Height = 32;
            tracksPresetRow.ColumnCount = 1;
            tracksPresetRow.Padding = new Padding(0, 2, 0, 4);
            tracksPresetRow.Margin = new Padding(0);

            presetStrip.Dock = DockStyle.Fill;
            presetStrip.WrapContents = false;
            presetStrip.Margin = new Padding(0);

            ConfigurePresetButton(presetSmartButton, "Smart Merge", ApplySmartDefaultPreset);
            ConfigurePresetButton(presetKeepAllButton, "Keep Both", ApplyKeepAllPreset);
            ConfigurePresetButton(presetMirrorMbButton, "Use MusicBee", () => ApplyMirrorPreset(PlaylistSide.MusicBee));
            ConfigurePresetButton(presetMirrorPhoneButton, "Use Phone", () => ApplyMirrorPreset(PlaylistSide.Phone));

            massToggleButton.Text = "Mass Toggle ▾";
            massToggleButton.AutoSize = true;
            massToggleButton.MinimumSize = new Size(102, 26);
            massToggleButton.Margin = new Padding(6, 0, 0, 0);
            massToggleButton.Click += (_, _) => ShowMassToggleMenu();

            presetStrip.Controls.Add(presetSmartButton);
            presetStrip.Controls.Add(presetKeepAllButton);
            presetStrip.Controls.Add(presetMirrorMbButton);
            presetStrip.Controls.Add(presetMirrorPhoneButton);
            presetStrip.Controls.Add(massToggleButton);
            tracksPresetRow.Controls.Add(presetStrip, 0, 0);

            // Row 2: Unified Display Filter Chips + Search & Paths
            tracksFilterRow.Dock = DockStyle.Top;
            tracksFilterRow.Height = 36;
            tracksFilterRow.ColumnCount = 2;
            tracksFilterRow.Padding = new Padding(0, 2, 0, 6);
            tracksFilterRow.Margin = new Padding(0);
            tracksFilterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            tracksFilterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            categoryChipBar.Dock = DockStyle.Fill;
            categoryChipBar.WrapContents = false;
            categoryChipBar.Margin = new Padding(0, 2, 0, 0);
            ConfigureCategoryChip(chipAllButton, "Diffs", TrackCategoryFilter.All);
            ConfigureCategoryChip(chipAddedMbButton, "+ MB", TrackCategoryFilter.AddedMusicBee);
            ConfigureCategoryChip(chipAddedPhoneButton, "+ Phone", TrackCategoryFilter.AddedPhone);
            ConfigureCategoryChip(chipRemovedButton, "− Removed", TrackCategoryFilter.Removed);
            ConfigureCategoryChip(chipPathButton, "↪ Path", TrackCategoryFilter.PathUpdated);
            ConfigureCategoryChip(chipUnmatchedButton, "⚠ Unmatched", TrackCategoryFilter.Unmatched);
            ConfigureCategoryChip(chipAllTracksButton, "All tracks", TrackCategoryFilter.AllTracks);
            categoryChipBar.Controls.Add(chipAllButton);
            categoryChipBar.Controls.Add(chipAddedMbButton);
            categoryChipBar.Controls.Add(chipAddedPhoneButton);
            categoryChipBar.Controls.Add(chipRemovedButton);
            categoryChipBar.Controls.Add(chipPathButton);
            categoryChipBar.Controls.Add(chipUnmatchedButton);
            categoryChipBar.Controls.Add(chipAllTracksButton);

            rightFiltersPanel.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            rightFiltersPanel.AutoSize = true;
            rightFiltersPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            rightFiltersPanel.WrapContents = false;
            rightFiltersPanel.Margin = new Padding(8, 0, 0, 0);

            trackSearchBox.AccessibleName = "Filter tracks";
            trackSearchBox.TextChanged += (_, _) =>
            {
                trackSearchTimer.Stop();
                trackSearchTimer.Start();
            };
            trackSearchHost.Margin = new Padding(0, 0, 8, 0);

            showPathsCheck.Text = "Paths";
            showPathsCheck.AutoSize = true;
            showPathsCheck.Margin = new Padding(0, 5, 0, 0);
            showPathsCheck.CheckedChanged += (_, _) =>
            {
                RenderTrackGrid();
                if (showingOrderTab)
                {
                    RenderOrderGrid();
                }

                if (!restoringLayout)
                {
                    controller.UpdateSettings(s => s.ShowFilePaths = showPathsCheck.Checked);
                }
            };

            rightFiltersPanel.Controls.Add(trackSearchHost);
            rightFiltersPanel.Controls.Add(showPathsCheck);

            tracksFilterRow.Controls.Add(categoryChipBar, 0, 0);
            tracksFilterRow.Controls.Add(rightFiltersPanel, 1, 0);

            // Contextual Multi-Select Banner
            selectionBanner.Dock = DockStyle.Top;
            selectionBanner.Height = 36;
            selectionBanner.Padding = new Padding(10, 4, 10, 4);
            selectionBanner.Visible = false;
            selectionBannerRow.Dock = DockStyle.Fill;
            selectionBannerRow.ColumnCount = 2;
            selectionBannerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            selectionBannerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            selectionBannerLabel.AutoSize = true;
            selectionBannerLabel.Font = theme.SmallBoldFont;
            selectionBannerLabel.Anchor = AnchorStyles.Left;

            var selButtons = new FlowLayoutPanel
            {
                Name = "SelectionButtonsFlow",
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0)
            };
            keepSelectedButton.Text = "✓ Keep Selected";
            keepSelectedButton.AutoSize = true;
            keepSelectedButton.MinimumSize = new Size(106, 24);
            keepSelectedButton.Margin = new Padding(0, 1, 5, 0);
            keepSelectedButton.Click += (_, _) => BulkSetCheckedDecision(keep: true);

            excludeSelectedButton.Text = "✕ Exclude Selected";
            excludeSelectedButton.AutoSize = true;
            excludeSelectedButton.MinimumSize = new Size(116, 24);
            excludeSelectedButton.Margin = new Padding(0, 1, 5, 0);
            excludeSelectedButton.Click += (_, _) => BulkSetCheckedDecision(keep: false);

            matchSelectedPairButton.Text = "🔗 Match Pair";
            matchSelectedPairButton.AutoSize = true;
            matchSelectedPairButton.MinimumSize = new Size(92, 24);
            matchSelectedPairButton.Margin = new Padding(0, 1, 5, 0);
            matchSelectedPairButton.Visible = false;
            matchSelectedPairButton.Click += (_, _) => SafeRunAsync(MatchCheckedPairAsync);

            selectAllVisibleButton.Text = "Select all";
            selectAllVisibleButton.AutoSize = true;
            selectAllVisibleButton.MinimumSize = new Size(74, 24);
            selectAllVisibleButton.Margin = new Padding(0, 1, 5, 0);
            selectAllVisibleButton.Click += (_, _) => SelectAllVisibleTracks();

            clearSelectionButton.Text = "Clear";
            clearSelectionButton.AutoSize = true;
            clearSelectionButton.MinimumSize = new Size(54, 24);
            clearSelectionButton.Margin = new Padding(0, 1, 0, 0);
            clearSelectionButton.Click += (_, _) => ClearTrackSelection();

            selButtons.Controls.Add(keepSelectedButton);
            selButtons.Controls.Add(excludeSelectedButton);
            selButtons.Controls.Add(matchSelectedPairButton);
            selButtons.Controls.Add(selectAllVisibleButton);
            selButtons.Controls.Add(clearSelectionButton);

            selectionBannerRow.Controls.Add(selectionBannerLabel, 0, 0);
            selectionBannerRow.Controls.Add(selButtons, 1, 0);
            selectionBanner.Controls.Add(selectionBannerRow);

            ConfigureTrackGrid();

            var trackFooter = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 24,
                ColumnCount = 2,
                Padding = new Padding(2, 4, 2, 0)
            };
            trackFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            trackFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            trackFooterLeftLabel.Font = theme.SmallFont;
            trackFooterLeftLabel.AutoSize = true;
            trackFooterRightLabel.Font = theme.SmallFont;
            trackFooterRightLabel.AutoSize = true;
            trackFooterRightLabel.Anchor = AnchorStyles.Right;
            trackFooter.Controls.Add(trackFooterLeftLabel, 0, 0);
            trackFooter.Controls.Add(trackFooterRightLabel, 1, 0);

            // WinForms dock Z-order: add Fill first, then Bottom, then Top in reverse visual order (bottom-most Top first).
            tracksTabPanel.Controls.Add(trackGrid);
            tracksTabPanel.Controls.Add(trackFooter);
            tracksTabPanel.Controls.Add(selectionBanner);
            tracksTabPanel.Controls.Add(tracksFilterRow);
            tracksTabPanel.Controls.Add(tracksPresetRow);
        }

        private static void ConfigurePresetButton(Button button, string text, Action onClick)
        {
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(76, 26);
            button.Margin = new Padding(0, 0, 4, 2);
            button.Click += (_, _) => onClick();
        }

        private void ConfigureCategoryChip(Button button, string text, TrackCategoryFilter filter)
        {
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(64, 24);
            button.Margin = new Padding(0, 0, 5, 2);
            button.Click += (_, _) =>
            {
                activeCategoryFilter = filter;
                lastCheckedTrackRowIndex = -1;
                RenderTrackGrid(pruneHiddenChecks: true);
            };
        }

        private void ConfigureTrackGrid()
        {
            trackGrid.Dock = DockStyle.Fill;
            trackGrid.AutoGenerateColumns = false;
            trackGrid.AllowUserToAddRows = false;
            trackGrid.AllowUserToDeleteRows = false;
            trackGrid.AllowUserToResizeRows = false;
            trackGrid.ReadOnly = true;
            trackGrid.RowHeadersVisible = false;
            trackGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            trackGrid.MultiSelect = false;
            trackGrid.RowTemplate.Height = 29;
            trackGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            trackGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Select",
                HeaderText = string.Empty,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 30,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            trackGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Track",
                HeaderText = "Track — Artist",
                FillWeight = 42,
                SortMode = DataGridViewColumnSortMode.Programmatic
            });
            trackGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Detail",
                HeaderText = "Album / Detail",
                FillWeight = 24,
                SortMode = DataGridViewColumnSortMode.Programmatic
            });
            trackGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Change",
                HeaderText = "Change",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 114,
                SortMode = DataGridViewColumnSortMode.Programmatic
            });
            trackGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Decision",
                HeaderText = "Decision",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 124,
                SortMode = DataGridViewColumnSortMode.Programmatic
            });
            trackGrid.CellPainting += TrackGridCellPainting;
            trackGrid.CellMouseDown += TrackGridCellMouseDown;
            trackGrid.ColumnHeaderMouseClick += TrackGridColumnHeaderMouseClick;
            trackGrid.KeyDown += TrackGridKeyDown;
        }

        private void BuildOrderTab()
        {
            orderTabPanel.Dock = DockStyle.Fill;
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(0, 6, 0, 0)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var cards = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                Margin = new Padding(0, 0, 0, 8)
            };
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));

            ConfigureOrderCard(
                orderMbCard,
                orderMbRadio,
                "Preserve MusicBee Order",
                "Uses desktop order; newly kept phone tracks are anchored near matching neighbors.",
                PlaylistSide.MusicBee,
                new Padding(0, 0, 6, 0));
            ConfigureOrderCard(
                orderPhoneCard,
                orderPhoneRadio,
                "Preserve Phone Order",
                "Uses shmemplay order; newly kept MusicBee tracks are anchored near matching neighbors.",
                PlaylistSide.Phone,
                new Padding(6, 0, 0, 0));

            cards.Controls.Add(orderMbCard, 0, 0);
            cards.Controls.Add(orderPhoneCard, 1, 0);

            var filterRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                Margin = new Padding(0, 0, 0, 6)
            };
            filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            movedOnlyCheck.Text = "Moved tracks only";
            movedOnlyCheck.AutoSize = true;
            movedOnlyCheck.Checked = true;
            movedOnlyCheck.Margin = new Padding(0, 4, 12, 0);
            movedOnlyCheck.CheckedChanged += (_, _) => RenderOrderGrid();

            orderSearchBox.AccessibleName = "Filter order preview";
            orderSearchBox.TextChanged += (_, _) =>
            {
                orderSearchTimer.Stop();
                orderSearchTimer.Start();
            };

            filterRow.Controls.Add(movedOnlyCheck, 0, 0);
            filterRow.Controls.Add(orderSearchHost, 1, 0);

            orderGrid.Dock = DockStyle.Fill;
            orderGrid.AutoGenerateColumns = false;
            orderGrid.AllowUserToAddRows = false;
            orderGrid.AllowUserToDeleteRows = false;
            orderGrid.AllowUserToResizeRows = false;
            orderGrid.ReadOnly = true;
            orderGrid.RowHeadersVisible = false;
            orderGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            orderGrid.MultiSelect = false;
            orderGrid.RowTemplate.Height = 29;
            orderGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            orderGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "FinalPos",
                HeaderText = "#",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 48
            });
            orderGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "OrderTrack",
                HeaderText = "Final Track — Artist",
                FillWeight = 62
            });
            orderGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "MoveRange",
                HeaderText = "Position",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 104
            });
            orderGrid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "ShiftBadge",
                HeaderText = "Shift",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 114
            });
            orderGrid.CellPainting += OrderGridCellPainting;

            orderFooterLabel.Font = theme.SmallFont;
            orderFooterLabel.AutoSize = true;
            orderFooterLabel.Padding = new Padding(2, 6, 2, 0);

            root.Controls.Add(cards, 0, 0);
            root.Controls.Add(filterRow, 0, 1);
            root.Controls.Add(orderGrid, 0, 2);
            root.Controls.Add(orderFooterLabel, 0, 3);
            orderTabPanel.Controls.Add(root);
        }

        private void ConfigureOrderCard(
            Panel card,
            RadioButton radio,
            string title,
            string description,
            PlaylistSide side,
            Padding margin)
        {
            card.Dock = DockStyle.Fill;
            card.AutoSize = true;
            card.Padding = new Padding(12, 9, 12, 9);
            card.Margin = margin;
            card.Cursor = Cursors.Hand;

            radio.Text = title;
            radio.Font = theme.BoldFont;
            radio.AutoSize = true;
            radio.AutoCheck = false;
            radio.Dock = DockStyle.Top;

            var desc = new Label
            {
                Name = "OrderCardDesc",
                Text = description,
                Font = theme.SmallFont,
                AutoSize = true,
                Dock = DockStyle.Top,
                Padding = new Padding(18, 2, 0, 0)
            };

            void SelectCard(object? sender, EventArgs e)
            {
                if (!busy && radio.Enabled && !suppressOrderRadioEvent)
                {
                    SelectOrderSideFromUser(side);
                }
            }

            radio.Click += SelectCard;
            card.Click += SelectCard;
            desc.Click += SelectCard;
            card.Controls.Add(desc);
            card.Controls.Add(radio);
        }

        private TableLayoutPanel BuildFooter()
        {
            var footer = new TableLayoutPanel
            {
                Name = "AppFooter",
                Dock = DockStyle.Bottom,
                AutoSize = true,
                ColumnCount = 2,
                Padding = new Padding(14, 10, 14, 10)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            footerSummaryLabel.Text = "Ready";
            footerSummaryLabel.AutoSize = true;
            footerSummaryLabel.Anchor = AnchorStyles.Left;

            var footerButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0)
            };

            syncMusicButton.Text = "Sync Music…";
            syncMusicButton.AutoSize = true;
            syncMusicButton.MinimumSize = new Size(110, 32);
            syncMusicButton.Margin = new Padding(0, 0, 6, 0);
            syncMusicButton.Enabled = false;
            syncMusicButton.Click += (_, _) => SafeRunAsync(SyncMusicOnlyAsync);

            applyAllButton.Text = "Apply Playlists…";
            applyAllButton.AutoSize = true;
            applyAllButton.MinimumSize = new Size(126, 32);
            applyAllButton.Margin = new Padding(0, 0, 6, 0);
            applyAllButton.Enabled = false;
            applyAllButton.Click += (_, _) => SafeRunAsync(ApplyAllAsync);

            syncAllUnifiedButton.Text = "Sync All (Music → Playlists)";
            syncAllUnifiedButton.AutoSize = true;
            syncAllUnifiedButton.MinimumSize = new Size(188, 32);
            syncAllUnifiedButton.Margin = new Padding(0);
            syncAllUnifiedButton.Enabled = false;
            syncAllUnifiedButton.Click += (_, _) => SafeRunAsync(SyncAllUnifiedAsync);

            footerButtons.Controls.Add(syncMusicButton);
            footerButtons.Controls.Add(applyAllButton);
            footerButtons.Controls.Add(syncAllUnifiedButton);

            footer.Controls.Add(footerSummaryLabel, 0, 0);
            footer.Controls.Add(footerButtons, 1, 0);
            return footer;
        }

        private void ApplyCustomThemeStyles()
        {
            BackColor = theme.Background;
            ForeColor = theme.Foreground;
            splitContainer.BackColor = theme.SubtleBorder;
            splitContainer.Panel1.BackColor = theme.Background;
            splitContainer.Panel2.BackColor = theme.Background;

            playlistSearchHost.BackColor = theme.Surface;
            playlistSearchBox.BackColor = theme.Surface;
            trackSearchHost.BackColor = theme.Surface;
            trackSearchBox.BackColor = theme.Surface;
            orderSearchHost.BackColor = theme.Surface;
            orderSearchBox.BackColor = theme.Surface;
            ApplyMusicWorkspaceThemeStyles();

            devicePillLabel.BackColor = theme.Surface;
            devicePillLabel.ForeColor = theme.Muted;
            devicePillLabel.Paint += (_, e) =>
            {
                using (var pen = new Pen(theme.SubtleBorder, 1F))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, devicePillLabel.Width - 1, devicePillLabel.Height - 1);
                }
            };

            Color bannerTint = theme.SoftFill(theme.Accent);
            busyBanner.BackColor = bannerTint;
            busyBannerRow.BackColor = bannerTint;
            busyLabel.BackColor = bannerTint;
            busyLabel.ForeColor = theme.Foreground;
            theme.StyleSemanticButton(cancelButton, theme.DangerColor);

            selectionBanner.BackColor = bannerTint;
            selectionBannerRow.BackColor = bannerTint;
            selectionBannerLabel.BackColor = bannerTint;
            selectionBannerLabel.ForeColor = theme.Accent;
            foreach (Control c in Controls.Find("SelectionButtonsFlow", true))
            {
                c.BackColor = bannerTint;
            }
            selectionBanner.Paint += (_, e) =>
            {
                using (var pen = new Pen(theme.SoftBorder(theme.Accent), 1F))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, selectionBanner.Width - 1, selectionBanner.Height - 1);
                }
            };
            theme.StyleSemanticButton(keepSelectedButton, theme.SuccessColor);
            theme.StyleSemanticButton(excludeSelectedButton, theme.DangerColor);
            theme.StyleSemanticButton(matchSelectedPairButton, theme.WarningColor);
            theme.StyleGhostButton(clearSelectionButton, subtleBorder: true);

            theme.StyleGhostButton(liveRecipesButton, subtleBorder: true);
            theme.StyleGhostButton(historyButton, subtleBorder: true);
            theme.StyleGhostButton(settingsButton, subtleBorder: true);
            theme.StylePrimaryButton(applyAllButton);
            theme.StyleSemanticButton(deletePlaylistButton, theme.DangerColor);
            theme.StyleGhostButton(unstagePlaylistButton, subtleBorder: true);
            theme.StyleGhostButton(ignorePlaylistButton, subtleBorder: true);

            detailMetaLabel.ForeColor = theme.Muted;
            detailEmptyBody.ForeColor = theme.Muted;
            trackFooterLeftLabel.ForeColor = theme.Muted;
            trackFooterRightLabel.ForeColor = theme.Muted;
            orderFooterLabel.ForeColor = theme.Muted;
            footerSummaryLabel.ForeColor = theme.Muted;

            Control? appFooter = Controls.Find("AppFooter", true).FirstOrDefault();
            if (appFooter != null)
            {
                appFooter.BackColor = theme.SurfaceAlt;
                footerSummaryLabel.BackColor = theme.SurfaceAlt;
                appFooter.Paint += (_, e) =>
                {
                    using (var pen = new Pen(theme.SubtleBorder, 1F))
                    {
                        e.Graphics.DrawLine(pen, 0, 0, appFooter.Width, 0);
                    }
                };
            }

            Control? topHeader = Controls.Find("TopHeader", true).FirstOrDefault();
            if (topHeader != null)
            {
                topHeader.Paint += (_, e) =>
                {
                    using (var pen = new Pen(theme.SubtleBorder, 1F))
                    {
                        e.Graphics.DrawLine(pen, 0, topHeader.Height - 1, topHeader.Width, topHeader.Height - 1);
                    }
                };
            }

            theme.ApplyContextMenu(refreshMenu);
            theme.ApplyContextMenu(bulkPlaylistsMenu);
            theme.ApplyContextMenu(playlistContextMenu);
            theme.ApplyContextMenu(massToggleMenu);
            theme.ApplyContextMenu(trackContextMenu);

            StyleOrderCardVisuals();
        }

        private async Task RefreshAsync(
            bool reloadPhoneSnapshot,
            bool reloadMusicBeeLibrary = true)
        {
            if (busy)
            {
                return;
            }

            string? previousSelectedId = selectedPlaylistRow?.RowId;
            var progress = new Progress<HarnessOperationProgress>(update =>
            {
                if (!IsDisposed)
                {
                    progressBar.Percentage = update.Percentage;
                    busyLabel.Text = update.Percentage + "% — " + update.Status;
                }
            });

            await RunOperationAsync(
                reloadPhoneSnapshot
                    ? "0% — Scanning MusicBee and phone playlists…"
                    : "0% — Re-reading MusicBee playlists…",
                token => Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    return controller.RefreshPlaylistRows(
                        progress,
                        reloadPhoneSnapshot: reloadPhoneSnapshot,
                        reloadMusicBeeLibrary: reloadMusicBeeLibrary,
                        cancellationToken: token);
                }, token),
                result =>
                {
                    playlistRows = result;
                    SyncMusicPlanFromController(resetSelections: reloadPhoneSnapshot || reloadMusicBeeLibrary);
                    UpdateDraftFreshness(requireConfirmation: reloadPhoneSnapshot);
                    UpdateDevicePill();
                    RestoreSelectedPlaylist(previousSelectedId);
                    RenderPlaylistList();
                    RenderDetailPane();
                    RefreshCompleted?.Invoke(this, EventArgs.Empty);
                },
                onFailureOrCancel: () =>
                {
                    playlistRows = controller.LoadedRows;
                    SyncMusicPlanFromController(resetSelections: false);
                    UpdateDraftFreshness();
                    UpdateDevicePill();
                    RestoreSelectedPlaylist(previousSelectedId);
                    RenderPlaylistList();
                    RenderDetailPane();
                },
                pillStatus: reloadPhoneSnapshot ? "Scanning over ADB…" : "Refreshing MusicBee…");
        }

        private void UpdateDevicePill()
        {
            string device = controller.Settings.DeviceName;
            if (busy)
            {
                devicePillLabel.Text = "● " + device + " · " + busyPillStatus;
                devicePillLabel.ForeColor = theme.Accent;
                return;
            }

            if (controller.LastPhoneSnapshotTime.HasValue)
            {
                string stamp = controller.LastPhoneSnapshotTime.Value
                    .ToLocalTime()
                    .ToString("h:mm tt", CultureInfo.CurrentCulture);
                devicePillLabel.Text = "● " + device + " · Snapshot " + stamp;
                devicePillLabel.ForeColor = theme.Foreground;
            }
            else
            {
                devicePillLabel.Text = "● " + device + " · Not scanned";
                devicePillLabel.ForeColor = theme.Muted;
            }
        }

        private void RestoreSelectedPlaylist(string? rowId)
        {
            selectedPlaylistRow = string.IsNullOrEmpty(rowId)
                ? null
                : playlistRows.FirstOrDefault(item => string.Equals(item.RowId, rowId, StringComparison.Ordinal));
            checkedOccurrenceKeys.Clear();
            lastCheckedTrackRowIndex = -1;
        }

        private void ShowRefreshMenu()
        {
            ShmembeeDrawing.ClearAndDisposeMenuItems(refreshMenu);
            var fullItem = new ToolStripMenuItem("Full Refresh (MusicBee + Phone ADB)   F5");
            fullItem.Click += (_, _) => SafeRunAsync(() => RefreshAsync(reloadPhoneSnapshot: true));
            var localItem = new ToolStripMenuItem("Re-read MusicBee Only (Instant)   Ctrl+R")
            {
                Enabled = controller.HasPhoneSnapshot
            };
            localItem.Click += (_, _) => SafeRunAsync(() => RefreshAsync(reloadPhoneSnapshot: false));
            refreshMenu.Items.Add(fullItem);
            refreshMenu.Items.Add(localItem);
            refreshMenu.Show(refreshButton, new Point(0, refreshButton.Height + 2));
        }

        private void ShowBulkPlaylistsMenu()
        {
            ShmembeeDrawing.ClearAndDisposeMenuItems(bulkPlaylistsMenu);

            int autoCount = playlistRows.Count(row =>
                !controller.IsPlaylistIgnored(row.RowId)
                && row.IsAutoPlaylist
                && row.Diff != null
                && row.VisualState != HarnessPlaylistVisualState.Unchanged);
            var stageAuto = new ToolStripMenuItem(
                "Stage all Auto-Playlists → Phone (" + autoCount + ")")
            {
                Enabled = autoCount > 0
            };
            stageAuto.Click += (_, _) => BulkStagePlaylists(
                row => row.IsAutoPlaylist && row.VisualState != HarnessPlaylistVisualState.Unchanged,
                PlaylistLandingAction.TakeMusicBee);

            int pathCount = playlistRows.Count(row =>
                !controller.IsPlaylistIgnored(row.RowId)
                && row.Diff?.Kind == PlaylistDifferenceKind.PhonePath);
            var stagePaths = new ToolStripMenuItem(
                "Stage all \"Phone path updated\" fixes (" + pathCount + ")")
            {
                Enabled = pathCount > 0
            };
            stagePaths.Click += (_, _) => BulkStagePlaylists(
                row => row.Diff?.Kind == PlaylistDifferenceKind.PhonePath,
                PlaylistLandingAction.TakeMusicBee);

            int mbOnlyCount = playlistRows.Count(row =>
                !controller.IsPlaylistIgnored(row.RowId)
                && !row.IsPaired
                && row.MusicBeePlaylistId != null
                && row.Diff != null);
            var stageMbOnly = new ToolStripMenuItem(
                "Stage all MusicBee-only → Phone (" + mbOnlyCount + ")")
            {
                Enabled = mbOnlyCount > 0
            };
            stageMbOnly.Click += (_, _) => BulkStagePlaylists(
                row => !row.IsPaired && row.MusicBeePlaylistId != null,
                PlaylistLandingAction.TakeMusicBee);

            int stagedCount = GetConfirmedStagedDrafts().Count;
            var clearStaged = new ToolStripMenuItem(
                "Clear all staged (" + stagedCount + ")")
            {
                Enabled = stagedCount > 0
            };
            clearStaged.Click += (_, _) =>
            {
                foreach (PlaylistReviewDraft draft in reviewDrafts.Values)
                {
                    draft.Action = PlaylistLandingAction.None;
                    draft.IsConfirmed = false;
                    draft.IsDeletion = false;
                }

                SaveReviewDrafts();
                RenderPlaylistList();
                RenderDetailPane();
            };

            bulkPlaylistsMenu.Items.Add(stageAuto);
            bulkPlaylistsMenu.Items.Add(stagePaths);
            bulkPlaylistsMenu.Items.Add(stageMbOnly);
            bulkPlaylistsMenu.Items.Add(new ToolStripSeparator());
            bulkPlaylistsMenu.Items.Add(clearStaged);
            bulkPlaylistsMenu.Show(bulkPlaylistsButton, new Point(0, bulkPlaylistsButton.Height + 2));
        }

        private void BulkStagePlaylists(Func<HarnessPlaylistRow, bool> predicate, PlaylistLandingAction action)
        {
            foreach (HarnessPlaylistRow row in playlistRows)
            {
                if (row.Diff == null || controller.IsPlaylistIgnored(row.RowId) || !predicate(row))
                {
                    continue;
                }

                SetPlaylistAction(row, action, toggleOffIfSame: false);
            }

            SaveReviewDrafts();
            RenderPlaylistList();
            RenderDetailPane();
        }

        private void OpenLiveRecipes()
        {
            using (var dialog = new LiveRecipesDialog(controller, theme))
            {
                dialog.ShowDialog(this);
            }
        }

        private void OpenHistoryAndMatches()
        {
            using (var dialog = new HistoryAndMatchesDialog(controller, theme))
            {
                dialog.ShowDialog(this);
                if (dialog.ModifiedSavedState && controller.HasPhoneSnapshot && !busy)
                {
                    SafeRunAsync(() => RefreshAsync(
                        reloadPhoneSnapshot: false,
                        reloadMusicBeeLibrary: false));
                }
            }
        }

        private void OpenSettings()
        {
            using (var dialog = new SettingsDialog(controller, theme))
            {
                dialog.ShowDialog(this);
                if (dialog.SettingsSaved)
                {
                    UpdateDevicePill();
                    if (controller.HasPhoneSnapshot && !busy)
                    {
                        SafeRunAsync(async () =>
                        {
                            await RunOperationAsync(
                                "0% — Recalculating music sync plan…",
                                _ => Task.Run(() =>
                                {
                                    controller.RecomputeAudioSyncPlanFromSnapshot();
                                    return true;
                                }, CancellationToken.None),
                                _ =>
                                {
                                    SyncMusicPlanFromController(resetSelections: true);
                                    pendingMusicSelectionDirty = true;
                                },
                                pillStatus: "Updating music sync plan…");
                        });
                    }
                    else
                    {
                        UpdateWorkspaceTabChrome();
                    }
                }
            }
        }

        private async Task PairSelectedPlaylistAsync()
        {
            if (busy || selectedPlaylistRow == null || selectedPlaylistRow.IsPaired)
            {
                return;
            }

            bool sourceIsMusicBee = selectedPlaylistRow.MusicBeePlaylistId != null;
            List<HarnessPlaylistRow> candidates = playlistRows
                .Where(item => !item.IsPaired
                    && item.RowId != selectedPlaylistRow.RowId
                    && (sourceIsMusicBee
                        ? item.MusicBeePlaylistId == null && item.PhoneBackingName != null
                        : item.MusicBeePlaylistId != null))
                .ToList();

            if (candidates.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "There are no unpaired " + (sourceIsMusicBee ? "phone" : "MusicBee") + " playlists available to pair with.",
                    "Pair Playlist",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            using (var dialog = new PairPlaylistDialog(theme, selectedPlaylistRow, candidates))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedPartner == null)
                {
                    return;
                }

                HarnessPlaylistRow mbRow = sourceIsMusicBee ? selectedPlaylistRow : dialog.SelectedPartner;
                HarnessPlaylistRow phoneRow = sourceIsMusicBee ? dialog.SelectedPartner : selectedPlaylistRow;
                controller.SaveExplicitPairing(
                    mbRow.MusicBeePlaylistId!,
                    mbRow.MusicBeeName ?? mbRow.DisplayName,
                    phoneRow.PhonePlaylistId ?? phoneRow.PhoneBackingName!,
                    phoneRow.PhoneBackingName!);
            }

            if (controller.HasPhoneSnapshot)
            {
                await RefreshAsync(reloadPhoneSnapshot: false, reloadMusicBeeLibrary: false);
            }
        }

        private async Task ApplyAllAsync()
        {
            if (busy)
            {
                return;
            }

            if (pendingMusicSelectionDirty && controller.HasPhoneSnapshot)
            {
                pendingMusicSelectionDirty = false;
                await RefreshAsync(reloadPhoneSnapshot: false, reloadMusicBeeLibrary: false);
                if (IsDisposed)
                {
                    return;
                }
            }

            List<PlaylistReviewDraft> selected = GetConfirmedStagedDrafts();
            if (selected.Count == 0)
            {
                return;
            }

            IReadOnlyList<string> pendingMusicTracks = controller.FindPendingMusicTracksUsedByDrafts(selected);
            if (pendingMusicTracks.Count > 0)
            {
                DialogResult pendingAnswer = MessageBox.Show(
                    this,
                    pendingMusicTracks.Count + " track(s) in your staged playlists are queued in Music Library Sync and have not been copied to your phone yet."
                        + Environment.NewLine + Environment.NewLine
                        + "Use 'Sync All (Music → Playlists)' to push the music files first so playlists don't reference missing files."
                        + Environment.NewLine + Environment.NewLine
                        + "Continue applying playlists alone anyway?",
                    "Shmembee — Music Sync Pending",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (pendingAnswer != DialogResult.Yes)
                {
                    return;
                }
            }

            var planItems = new List<SyncPlanSummaryItem>();
            foreach (PlaylistReviewDraft draft in selected)
            {
                HarnessPlaylistRow? row = playlistRows.FirstOrDefault(item =>
                    string.Equals(item.RowId, draft.RowId, StringComparison.Ordinal));
                if (row == null)
                {
                    continue;
                }

                string category;
                string detail;
                if (draft.IsDeletion)
                {
                    category = "Deletions";
                    detail = row.MusicBeePlaylistId == null
                        ? "Delete from Phone"
                        : "Delete from MusicBee";
                }
                else if (draft.Action == PlaylistLandingAction.TakeMusicBee)
                {
                    category = "Push to Phone";
                    detail = row.IsPaired
                        ? "MB → Phone (" + row.MusicBeeTrackCount + " tracks)"
                        : "Copy to Phone (" + row.MusicBeeTrackCount + " tracks)";
                }
                else if (draft.Action == PlaylistLandingAction.TakePhone)
                {
                    category = "Import / Pull to MusicBee";
                    detail = row.IsPaired
                        ? "MB ← Phone (" + row.PhoneTrackCount + " tracks)"
                        : "Import to MusicBee (" + row.PhoneTrackCount + " tracks)";
                }
                else
                {
                    category = "Custom Merge";
                    detail = DescribeCustomDraftSummary(row, draft);
                }

                planItems.Add(new SyncPlanSummaryItem(
                    row.DisplayName,
                    category,
                    detail,
                    draft.IsDeletion,
                    row.IsAutoPlaylist));
            }

            using (var confirm = new ConfirmSyncDialog(theme, controller.Settings.DeviceName, planItems))
            {
                if (confirm.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
            }

            var progress = new Progress<HarnessOperationProgress>(update =>
            {
                if (!IsDisposed)
                {
                    progressBar.Percentage = update.Percentage;
                    busyLabel.Text = update.Percentage + "% — " + update.Status;
                }
            });

            HarnessBatchApplyResult? applyResult = null;
            await RunOperationAsync(
                "0% — Applying reviewed playlist changes…",
                token => Task.Run(
                    () => controller.ApplyAll(selected, token, stageProgress: progress),
                    CancellationToken.None),
                result =>
                {
                    applyResult = result;
                    foreach (string rowId in result.SucceededRowIds)
                    {
                        reviewDrafts.Remove(rowId);
                    }

                    SaveReviewDrafts();
                    string? prevId = selectedPlaylistRow?.RowId;
                    playlistRows = controller.LoadedRows;
                    UpdateDraftFreshness();
                    RestoreSelectedPlaylist(prevId);
                    RenderPlaylistList();
                    RenderDetailPane();
                    ApplyCompleted?.Invoke(this, EventArgs.Empty);
                },
                completeWhenCancelled: true,
                pillStatus: "Syncing over ADB…");

            if (applyResult != null && !IsDisposed)
            {
                using (var resultsDialog = new SyncResultsDialog(theme, applyResult))
                {
                    resultsDialog.ShowDialog(this);
                }
            }
        }

        private async Task RunOperationAsync<T>(
            string activity,
            Func<CancellationToken, Task<T>> work,
            Action<T> completed,
            bool completeWhenCancelled = false,
            Action? onFailureOrCancel = null,
            string pillStatus = "Scanning over ADB…")
        {
            var currentOperation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            operation = currentOperation;
            CancellationToken token = currentOperation.Token;
            busyPillStatus = pillStatus;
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
                if (!IsDisposed)
                {
                    onFailureOrCancel?.Invoke();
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
                if (ReferenceEquals(operation, currentOperation))
                {
                    operation = null;
                }

                currentOperation.Dispose();
                if (IsDisposed)
                {
                    try
                    {
                        lifetime.Dispose();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
                else
                {
                    SetBusy(false, "Ready");
                }
            }
        }

        private void SetBusy(bool value, string activity)
        {
            busy = value;
            progressBar.Visible = value;
            progressBar.Percentage = value ? 0 : 100;
            busyBanner.Visible = value;
            busyLabel.Text = activity;
            refreshButton.Enabled = !value;
            refreshMenuButton.Enabled = !value;
            liveRecipesButton.Enabled = !value;
            historyButton.Enabled = !value;
            settingsButton.Enabled = !value;
            bulkPlaylistsButton.Enabled = !value;
            playlistSearchBox.Enabled = !value;
            playlistGrid.Enabled = !value;
            trackGrid.Enabled = !value;
            orderGrid.Enabled = !value;
            detailActionButtons.Enabled = !value;
            tracksPresetRow.Enabled = !value;
            tracksFilterRow.Enabled = !value;
            selectionBanner.Enabled = !value;
            orderMbRadio.Enabled = !value;
            orderPhoneRadio.Enabled = !value;
            SetMusicControlsBusy(value);
            cancelButton.Enabled = value;
            UseWaitCursor = value;
            UpdateDevicePill();
            UpdateFooterSummary();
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
                    CancelTokenSourceSafely(operation);
                }

                e.Cancel = true;
                return;
            }

            try
            {
                if (WindowState == FormWindowState.Normal)
                {
                    controller.SaveLayoutSettings(
                        Width,
                        Height,
                        splitContainer.SplitterDistance,
                        showPathsCheck.Checked);
                }
            }
            catch (Exception)
            {
            }

            SaveReviewDrafts();
            CancelTokenSourceSafely(lifetime);
            CancelTokenSourceSafely(operation);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                playlistSearchTimer.Stop();
                trackSearchTimer.Stop();
                orderSearchTimer.Stop();
                musicSearchTimer.Stop();
                CancelTokenSourceSafely(lifetime);
                CancelTokenSourceSafely(operation);
            }

            base.Dispose(disposing);

            if (disposing)
            {
                playlistSearchTimer.Dispose();
                trackSearchTimer.Dispose();
                orderSearchTimer.Dispose();
                musicSearchTimer.Dispose();
                if (!busy)
                {
                    lifetime.Dispose();
                }

                toolTip.Dispose();
                ShmembeeDrawing.ClearAndDisposeMenuItems(refreshMenu);
                ShmembeeDrawing.ClearAndDisposeMenuItems(bulkPlaylistsMenu);
                ShmembeeDrawing.ClearAndDisposeMenuItems(playlistContextMenu);
                ShmembeeDrawing.ClearAndDisposeMenuItems(massToggleMenu);
                ShmembeeDrawing.ClearAndDisposeMenuItems(trackContextMenu);
                refreshMenu.Dispose();
                bulkPlaylistsMenu.Dispose();
                playlistContextMenu.Dispose();
                massToggleMenu.Dispose();
                trackContextMenu.Dispose();
                theme.Dispose();
            }
        }
    }
}
