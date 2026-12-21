using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Shmembee.Core.Recipes;
using Shmembee.Infrastructure.Recipes;

namespace MusicBeePlugin
{
    internal sealed class LiveRecipesDialog : Form
    {
        private readonly PlaylistSyncController controller;
        private readonly MusicBeeTheme theme;
        private readonly Button phoneTabButton = new Button();
        private readonly Button autoTabButton = new Button();
        private readonly Panel contentHost = new Panel();
        private readonly Panel phonePage = new Panel();
        private readonly Panel autoPage = new Panel();
        private readonly Label statusLabel = new Label();
        private readonly DataGridView phoneRecipesGrid = new DataGridView();
        private readonly DataGridView backupsGrid = new DataGridView();
        private readonly Button refreshPhoneButton = new Button();
        private readonly Button backupNowButton = new Button();
        private readonly Button restoreBackupButton = new Button();
        private readonly DataGridView autoPlaylistsGrid = new DataGridView();
        private readonly Button pushSelectedButton = new Button();
        private readonly Button closeButton = new Button();

        private IReadOnlyList<LiveRecipeBackupEntry> loadedBackups = Array.Empty<LiveRecipeBackupEntry>();
        private IReadOnlyList<AutoPlaylistTranslationResult> loadedAutoResults = Array.Empty<AutoPlaylistTranslationResult>();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private bool busy;

        public LiveRecipesDialog(
            PlaylistSyncController controller,
            MusicBeeTheme theme)
        {
            this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));

            Text = "Live Playlist Recipes (shmemplay ↔ MusicBee)";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(740, 520);
            Size = new Size(920, 620);
            ShowInTaskbar = false;

            BuildUi();
            this.theme.Apply(this);
            ApplyCustomStyling();
            this.theme.ApplyDarkTitleBar(this);

            ShowPage(phonePage);
            Shown += async (_, _) => await RefreshAllAsync();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyDarkTitleBar(this);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            try
            {
                lifetime.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    lifetime.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                lifetime.Dispose();
            }

            base.Dispose(disposing);
        }

        private void BuildUi()
        {
            SuspendLayout();
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(16)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var tabs = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 8)
            };
            phoneTabButton.Text = "Phone Live Recipes && Backups";
            phoneTabButton.AutoSize = true;
            phoneTabButton.MinimumSize = new Size(190, 30);
            phoneTabButton.Margin = new Padding(0, 0, 6, 0);
            phoneTabButton.Click += (_, _) => ShowPage(phonePage);

            autoTabButton.Text = "MusicBee Auto-Playlists → Live";
            autoTabButton.AutoSize = true;
            autoTabButton.MinimumSize = new Size(210, 30);
            autoTabButton.Click += (_, _) => ShowPage(autoPage);

            tabs.Controls.Add(phoneTabButton);
            tabs.Controls.Add(autoTabButton);

            statusLabel.AutoSize = true;
            statusLabel.Dock = DockStyle.Fill;
            statusLabel.Margin = new Padding(0, 0, 0, 8);
            statusLabel.Text = "Ready.";

            contentHost.Dock = DockStyle.Fill;
            BuildPhonePage();
            BuildAutoPlaylistsPage();
            contentHost.Controls.Add(phonePage);
            contentHost.Controls.Add(autoPage);

            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Margin = new Padding(0, 10, 0, 0)
            };
            closeButton.Text = "Close";
            closeButton.AutoSize = true;
            closeButton.MinimumSize = new Size(88, 30);
            closeButton.Click += (_, _) => Close();
            footer.Controls.Add(closeButton);

            root.Controls.Add(tabs, 0, 0);
            root.Controls.Add(statusLabel, 0, 1);
            root.Controls.Add(contentHost, 0, 2);
            root.Controls.Add(footer, 0, 3);
            Controls.Add(root);
            ResumeLayout(performLayout: true);
        }

        private void BuildPhonePage()
        {
            phonePage.Dock = DockStyle.Fill;
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42F));

            var topActions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 6)
            };
            refreshPhoneButton.Text = "↻ Read from Phone";
            refreshPhoneButton.AutoSize = true;
            refreshPhoneButton.MinimumSize = new Size(138, 28);
            refreshPhoneButton.Margin = new Padding(0, 0, 8, 0);
            refreshPhoneButton.Click += async (_, _) => await RefreshAllAsync();

            backupNowButton.Text = "Back Up Phone Recipes Now";
            backupNowButton.AutoSize = true;
            backupNowButton.MinimumSize = new Size(184, 28);
            backupNowButton.Click += async (_, _) => await BackupPhoneRecipesAsync();

            topActions.Controls.Add(refreshPhoneButton);
            topActions.Controls.Add(backupNowButton);

            ConfigureReadOnlyGrid(phoneRecipesGrid);
            phoneRecipesGrid.Columns.Add("Name", "Live Playlist");
            phoneRecipesGrid.Columns.Add("Origin", "Origin");
            phoneRecipesGrid.Columns.Add("Rules", "Rule Summary");
            phoneRecipesGrid.Columns[0].FillWeight = 24;
            phoneRecipesGrid.Columns[1].FillWeight = 16;
            phoneRecipesGrid.Columns[2].FillWeight = 60;

            var backupHeader = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 10, 0, 6)
            };
            var backupsTitle = new Label
            {
                Text = "Saved Live Recipe Backups (stored separately from M3U backups):",
                AutoSize = true,
                Margin = new Padding(0, 6, 12, 0)
            };
            restoreBackupButton.Text = "Restore Selected Backup to Phone";
            restoreBackupButton.AutoSize = true;
            restoreBackupButton.MinimumSize = new Size(216, 28);
            restoreBackupButton.Click += async (_, _) => await RestoreSelectedBackupAsync();

            backupHeader.Controls.Add(backupsTitle);
            backupHeader.Controls.Add(restoreBackupButton);

            ConfigureReadOnlyGrid(backupsGrid);
            backupsGrid.Columns.Add("Timestamp", "Backup Snapshot");
            backupsGrid.Columns.Add("Path", "File Path");
            backupsGrid.Columns[0].FillWeight = 28;
            backupsGrid.Columns[1].FillWeight = 72;
            backupsGrid.SelectionChanged += (_, _) =>
                restoreBackupButton.Enabled = !busy && backupsGrid.SelectedRows.Count > 0;

            layout.Controls.Add(topActions, 0, 0);
            layout.Controls.Add(phoneRecipesGrid, 0, 1);
            layout.Controls.Add(backupHeader, 0, 2);
            layout.Controls.Add(backupsGrid, 0, 3);
            phonePage.Controls.Add(layout);
        }

        private void BuildAutoPlaylistsPage()
        {
            autoPage.Dock = DockStyle.Fill;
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
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 8)
            };
            pushSelectedButton.Text = "Push Checked Auto-Playlists as Live Recipes";
            pushSelectedButton.AutoSize = true;
            pushSelectedButton.MinimumSize = new Size(270, 28);
            pushSelectedButton.Click += async (_, _) => await PushSelectedAutoPlaylistsAsync();

            var note = new Label
            {
                Text = "Simple rules (Artist, Genre, Title, Playlist) translate cleanly. Existing M3U backups are untouched.",
                AutoSize = true,
                Margin = new Padding(10, 6, 0, 0)
            };
            bar.Controls.Add(pushSelectedButton);
            bar.Controls.Add(note);

            autoPlaylistsGrid.Dock = DockStyle.Fill;
            autoPlaylistsGrid.AllowUserToAddRows = false;
            autoPlaylistsGrid.AllowUserToDeleteRows = false;
            autoPlaylistsGrid.AllowUserToResizeRows = false;
            autoPlaylistsGrid.RowHeadersVisible = false;
            autoPlaylistsGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            autoPlaylistsGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            autoPlaylistsGrid.MultiSelect = false;

            var checkCol = new DataGridViewCheckBoxColumn
            {
                Name = "Selected",
                HeaderText = "Push",
                FillWeight = 8
            };
            var nameCol = new DataGridViewTextBoxColumn
            {
                Name = "Name",
                HeaderText = "MusicBee Auto-Playlist",
                ReadOnly = true,
                FillWeight = 24
            };
            var statusCol = new DataGridViewTextBoxColumn
            {
                Name = "Status",
                HeaderText = "Status",
                ReadOnly = true,
                FillWeight = 16
            };
            var detailCol = new DataGridViewTextBoxColumn
            {
                Name = "Detail",
                HeaderText = "Translated Rule / Reason",
                ReadOnly = true,
                FillWeight = 52
            };
            autoPlaylistsGrid.Columns.AddRange(checkCol, nameCol, statusCol, detailCol);
            autoPlaylistsGrid.CurrentCellDirtyStateChanged += (_, _) =>
            {
                if (autoPlaylistsGrid.IsCurrentCellDirty)
                {
                    autoPlaylistsGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                }
            };

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(autoPlaylistsGrid, 0, 1);
            autoPage.Controls.Add(layout);
        }

        private static void ConfigureReadOnlyGrid(DataGridView grid)
        {
            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.MultiSelect = false;
        }

        private void ApplyCustomStyling()
        {
            theme.StyleGhostButton(phoneTabButton, subtleBorder: true);
            theme.StyleGhostButton(autoTabButton, subtleBorder: true);
            theme.StyleGhostButton(refreshPhoneButton, subtleBorder: true);
            theme.StyleGhostButton(backupNowButton, subtleBorder: true);
            theme.StyleGhostButton(restoreBackupButton, subtleBorder: true);
            theme.StylePrimaryButton(pushSelectedButton);
            theme.StyleGhostButton(closeButton, subtleBorder: true);
        }

        private void ShowPage(Panel target)
        {
            phonePage.Visible = ReferenceEquals(target, phonePage);
            autoPage.Visible = ReferenceEquals(target, autoPage);
            if (phonePage.Visible)
            {
                theme.StylePrimaryButton(phoneTabButton);
                theme.StyleGhostButton(autoTabButton, subtleBorder: true);
            }
            else
            {
                theme.StylePrimaryButton(autoTabButton);
                theme.StyleGhostButton(phoneTabButton, subtleBorder: true);
            }
        }

        private void SetBusy(bool value, string message)
        {
            busy = value;
            statusLabel.Text = message;
            refreshPhoneButton.Enabled = !value;
            backupNowButton.Enabled = !value;
            restoreBackupButton.Enabled = !value && backupsGrid.SelectedRows.Count > 0;
            pushSelectedButton.Enabled = !value;
            phoneTabButton.Enabled = !value;
            autoTabButton.Enabled = !value;
        }

        private async Task RefreshAllAsync()
        {
            if (busy || IsDisposed || Disposing)
            {
                return;
            }

            CancellationToken token = lifetime.Token;
            SetBusy(true, "Reading live recipes from phone and MusicBee Auto-Playlists…");
            try
            {
                LiveRecipeDocument? phoneDoc = null;
                string? phoneReadWarning = null;
                await Task.Run(() =>
                {
                    try
                    {
                        phoneDoc = controller.ReadPhoneLiveRecipes(token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        phoneReadWarning = ex.Message;
                    }
                }, token);

                if (IsDisposed || Disposing || token.IsCancellationRequested)
                {
                    return;
                }

                loadedBackups = controller.ListLiveRecipeBackups();
                loadedAutoResults = await Task.Run(() => controller.InspectMusicBeeAutoPlaylists(), token);

                if (IsDisposed || Disposing || token.IsCancellationRequested)
                {
                    return;
                }

                PopulatePhoneGrid(phoneDoc);
                PopulateBackupsGrid();
                PopulateAutoPlaylistsGrid();

                int phoneCount = phoneDoc?.Recipes.Count ?? 0;
                int translatableCount = loadedAutoResults.Count(r => r.IsTranslatable);
                string summary = phoneReadWarning != null
                    ? "Could not read phone recipes over ADB (" + phoneReadWarning + "). MusicBee Auto-Playlists: "
                        + translatableCount + "/" + loadedAutoResults.Count + " translatable."
                    : "Phone live recipes: " + phoneCount + " · Saved backups: " + loadedBackups.Count
                        + " · Translatable MusicBee Auto-Playlists: " + translatableCount + "/" + loadedAutoResults.Count + ".";
                SetBusy(false, summary);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    SetBusy(false, "Failed: " + ex.Message);
                }
            }
        }

        private void PopulatePhoneGrid(LiveRecipeDocument? doc)
        {
            phoneRecipesGrid.Rows.Clear();
            if (doc == null)
            {
                return;
            }

            foreach (LiveRecipe recipe in doc.Recipes)
            {
                phoneRecipesGrid.Rows.Add(
                    recipe.Name,
                    recipe.Origin,
                    recipe.Rule.FormatSummary());
            }
        }

        private void PopulateBackupsGrid()
        {
            backupsGrid.Rows.Clear();
            foreach (LiveRecipeBackupEntry entry in loadedBackups)
            {
                backupsGrid.Rows.Add(entry.FolderName, entry.FilePath);
            }

            restoreBackupButton.Enabled = !busy && backupsGrid.Rows.Count > 0;
        }

        private void PopulateAutoPlaylistsGrid()
        {
            autoPlaylistsGrid.Rows.Clear();
            for (int i = 0; i < loadedAutoResults.Count; i++)
            {
                AutoPlaylistTranslationResult item = loadedAutoResults[i];
                int rowIndex = autoPlaylistsGrid.Rows.Add(
                    false,
                    item.PlaylistName,
                    item.IsTranslatable ? "Translatable" : "Not translatable",
                    item.IsTranslatable ? item.Recipe!.Rule.FormatSummary() : (item.UnsupportedReason ?? string.Empty));
                DataGridViewRow row = autoPlaylistsGrid.Rows[rowIndex];
                row.Cells[0].ReadOnly = !item.IsTranslatable;
                if (!item.IsTranslatable)
                {
                    row.DefaultCellStyle.ForeColor = theme.Muted;
                }
            }
        }

        private async Task BackupPhoneRecipesAsync()
        {
            if (busy || IsDisposed || Disposing)
            {
                return;
            }

            CancellationToken token = lifetime.Token;
            SetBusy(true, "Backing up phone live recipes over ADB…");
            try
            {
                string path = await Task.Run(() => controller.BackupPhoneLiveRecipes(token), token);
                if (IsDisposed || Disposing || token.IsCancellationRequested)
                {
                    return;
                }

                loadedBackups = controller.ListLiveRecipeBackups();
                PopulateBackupsGrid();
                SetBusy(false, "Backed up phone live recipes to: " + path);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    SetBusy(false, "Backup failed: " + ex.Message);
                    MessageBox.Show(this, ex.Message, "Live Recipe Backup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private async Task RestoreSelectedBackupAsync()
        {
            if (busy || IsDisposed || Disposing || backupsGrid.SelectedRows.Count == 0)
            {
                return;
            }

            int idx = backupsGrid.SelectedRows[0].Index;
            if (idx < 0 || idx >= loadedBackups.Count)
            {
                return;
            }

            LiveRecipeBackupEntry entry = loadedBackups[idx];
            DialogResult confirm = MessageBox.Show(
                this,
                "Restore live recipe backup '" + entry.FolderName + "' to the phone?\n\n"
                    + "The phone's current shmemplay-recipes.json will be backed up first. M3U playlists are not touched.",
                "Restore Live Recipes",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes)
            {
                return;
            }

            CancellationToken token = lifetime.Token;
            SetBusy(true, "Restoring live recipe backup to phone…");
            try
            {
                string msg = await Task.Run(() => controller.RestoreLiveRecipeBackup(entry.FilePath, token), token);
                if (IsDisposed || Disposing || token.IsCancellationRequested)
                {
                    return;
                }

                SetBusy(false, msg);
                MessageBox.Show(this, msg, "Live Recipes Restored", MessageBoxButtons.OK, MessageBoxIcon.Information);
                await RefreshAllAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    SetBusy(false, "Restore failed: " + ex.Message);
                    MessageBox.Show(this, ex.Message, "Restore Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private async Task PushSelectedAutoPlaylistsAsync()
        {
            if (busy || IsDisposed || Disposing)
            {
                return;
            }

            autoPlaylistsGrid.EndEdit();
            var selected = new List<LiveRecipe>();
            for (int i = 0; i < autoPlaylistsGrid.Rows.Count && i < loadedAutoResults.Count; i++)
            {
                bool isChecked = autoPlaylistsGrid.Rows[i].Cells[0].Value is bool checkedFlag && checkedFlag;
                if (isChecked && loadedAutoResults[i].IsTranslatable)
                {
                    selected.Add(loadedAutoResults[i].Recipe!);
                }
            }

            if (selected.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "Check one or more translatable MusicBee Auto-Playlists first.",
                    "Push Live Recipes",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            CancellationToken token = lifetime.Token;
            SetBusy(true, "Backing up current phone recipes and pushing " + selected.Count + " translated Auto-Playlist(s)…");
            try
            {
                string msg = await Task.Run(() => controller.PushTranslatedAutoPlaylists(selected, token), token);
                if (IsDisposed || Disposing || token.IsCancellationRequested)
                {
                    return;
                }

                SetBusy(false, msg);
                MessageBox.Show(this, msg, "Live Recipes Pushed", MessageBoxButtons.OK, MessageBoxIcon.Information);
                await RefreshAllAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    SetBusy(false, "Push failed: " + ex.Message);
                    MessageBox.Show(this, ex.Message, "Push Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }
}
