using System;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Shmembee.Infrastructure.Settings;
using Shmembee.Windows;

namespace MusicBeePlugin
{
    internal sealed class SettingsDialog : Form
    {
        private readonly PlaylistSyncController controller;
        private readonly MusicBeeTheme theme;
        private readonly TextBox deviceNameBox = new TextBox();
        private readonly TextBox deviceSerialBox = new TextBox();
        private readonly TextBox adbPathBox = new TextBox();
        private readonly TextBox playlistFolderBox = new TextBox();
        private readonly TextBox mediaFolderBox = new TextBox();
        private readonly TextBox storageRootBox = new TextBox();
        private readonly TextBox backupPathBox = new TextBox();
        private readonly NumericUpDown timeoutBox = new NumericUpDown();
        private readonly TextBox audioTemplateBox = new TextBox();
        private readonly NumericUpDown maxArtworkBox = new NumericUpDown();
        private readonly CheckBox deleteUnlistedAudioCheck = new CheckBox();
        private readonly Label testStatusLabel = new Label();
        private readonly Button testButton = new Button();
        private readonly Button saveButton = new Button();
        private CancellationTokenSource? probeCts;

        public SettingsDialog(PlaylistSyncController controller, MusicBeeTheme theme)
        {
            this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));

            Text = "Shmembee Settings";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Size = new Size(640, 585);
            ShowInTaskbar = false;

            BuildUi();
            LoadFromSettings(controller.Settings);
            this.theme.Apply(this);
            BackColor = this.theme.Background;
            testStatusLabel.ForeColor = this.theme.Muted;
            this.theme.StylePrimaryButton(saveButton);
            this.theme.ApplyDarkTitleBar(this);
        }

        public bool SettingsSaved { get; private set; }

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
                Padding = new Padding(18)
            };
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var fields = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                AutoScroll = true
            };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165F));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            AddField(fields, 0, "Device display name", deviceNameBox);
            AddField(fields, 1, "ADB device serial (optional)", deviceSerialBox);
            AddBrowseField(fields, 2, "ADB executable path", adbPathBox, isFolder: false);
            AddField(fields, 3, "Phone playlist folder", playlistFolderBox);
            AddField(fields, 4, "Phone media folder", mediaFolderBox);
            AddField(fields, 5, "Android storage root", storageRootBox);
            AddBrowseField(fields, 6, "Local backup folder", backupPathBox, isFolder: true);

            timeoutBox.Minimum = 10;
            timeoutBox.Maximum = 1800;
            timeoutBox.Width = 90;
            timeoutBox.Margin = new Padding(0, 5, 0, 5);
            AddField(fields, 7, "ADB timeout (seconds)", timeoutBox);

            AddField(fields, 8, "Music naming template", audioTemplateBox);

            maxArtworkBox.Minimum = 0;
            maxArtworkBox.Maximum = 4096;
            maxArtworkBox.Increment = 50;
            maxArtworkBox.Width = 90;
            maxArtworkBox.Margin = new Padding(0, 5, 0, 5);
            AddField(fields, 9, "Resize artwork to (px, 0=off)", maxArtworkBox);

            deleteUnlistedAudioCheck.Text = "Default-check unlisted phone audio for removal during Music Sync";
            deleteUnlistedAudioCheck.AutoSize = true;
            deleteUnlistedAudioCheck.Margin = new Padding(0, 6, 0, 6);
            AddField(fields, 10, "Unlisted phone files", deleteUnlistedAudioCheck);

            root.Controls.Add(fields, 0, 0);

            var testBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                Padding = new Padding(0, 10, 0, 10)
            };
            testBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            testBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            testButton.Text = "Test ADB Connection";
            testButton.AutoSize = true;
            testButton.MinimumSize = new Size(148, 28);
            testButton.Click += async (_, _) => await TestConnectionAsync();
            testStatusLabel.Text = "Click Test to verify ADB sees your phone.";
            testStatusLabel.Font = theme.SmallFont;
            testStatusLabel.AutoSize = true;
            testStatusLabel.Margin = new Padding(12, 6, 0, 0);
            testBar.Controls.Add(testButton, 0, 0);
            testBar.Controls.Add(testStatusLabel, 1, 0);
            root.Controls.Add(testBar, 0, 1);

            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 6, 0, 0)
            };
            saveButton.Text = "Save Settings";
            saveButton.AutoSize = true;
            saveButton.MinimumSize = new Size(112, 32);
            saveButton.Margin = new Padding(0);
            saveButton.Click += (_, _) => SaveAndClose();
            var cancelButton = new Button
            {
                Text = "Cancel",
                AutoSize = true,
                MinimumSize = new Size(80, 32),
                DialogResult = DialogResult.Cancel,
                Margin = new Padding(0, 0, 8, 0)
            };
            footer.Controls.Add(saveButton);
            footer.Controls.Add(cancelButton);
            root.Controls.Add(footer, 0, 2);

            AcceptButton = saveButton;
            CancelButton = cancelButton;
            Controls.Add(root);
            ResumeLayout();
        }

        private static void AddField(TableLayoutPanel table, int row, string labelText, Control editor)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label = new Label
            {
                Text = labelText,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 8, 8, 6)
            };
            if (editor is TextBox)
            {
                editor.Dock = DockStyle.Fill;
                editor.Margin = new Padding(0, 5, 0, 5);
            }

            table.Controls.Add(label, 0, row);
            table.Controls.Add(editor, 1, row);
            table.SetColumnSpan(editor, 2);
        }

        private void AddBrowseField(
            TableLayoutPanel table,
            int row,
            string labelText,
            TextBox textBox,
            bool isFolder)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label = new Label
            {
                Text = labelText,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 8, 8, 6)
            };
            textBox.Dock = DockStyle.Fill;
            textBox.Margin = new Padding(0, 5, 6, 5);
            var browse = new Button
            {
                Text = "Browse…",
                AutoSize = true,
                MinimumSize = new Size(74, 24),
                Margin = new Padding(0, 4, 0, 4)
            };
            browse.Click += (_, _) =>
            {
                if (isFolder)
                {
                    using (var dialog = new FolderBrowserDialog { SelectedPath = textBox.Text })
                    {
                        if (dialog.ShowDialog(this) == DialogResult.OK)
                        {
                            textBox.Text = dialog.SelectedPath;
                        }
                    }
                }
                else
                {
                    using (var dialog = new OpenFileDialog
                    {
                        Filter = "ADB executable (adb.exe)|adb.exe|All files (*.*)|*.*",
                        FileName = textBox.Text
                    })
                    {
                        if (dialog.ShowDialog(this) == DialogResult.OK)
                        {
                            textBox.Text = dialog.FileName;
                        }
                    }
                }
            };
            table.Controls.Add(label, 0, row);
            table.Controls.Add(textBox, 1, row);
            table.Controls.Add(browse, 2, row);
        }

        private void LoadFromSettings(DesktopSettings settings)
        {
            deviceNameBox.Text = settings.DeviceName;
            deviceSerialBox.Text = settings.DeviceSerial;
            adbPathBox.Text = settings.AdbPath;
            playlistFolderBox.Text = settings.PlaylistFolder;
            mediaFolderBox.Text = settings.PhoneMediaFolder;
            storageRootBox.Text = settings.AndroidStorageRoot;
            backupPathBox.Text = settings.PostSyncBackupPath;
            timeoutBox.Value = Math.Max(10, Math.Min(1800, settings.TimeoutSeconds));
            audioTemplateBox.Text = settings.AudioNamingTemplate;
            maxArtworkBox.Value = Math.Max(0, Math.Min(4096, settings.EffectiveMaxEmbeddedArtworkPixels));
            deleteUnlistedAudioCheck.Checked = settings.EffectiveDeleteUnlistedPhoneAudio;
        }

        private void ApplyToSettings(DesktopSettings current)
        {
            current.DeviceName = deviceNameBox.Text.Trim();
            current.DeviceSerial = deviceSerialBox.Text.Trim();
            current.AdbPath = adbPathBox.Text.Trim();
            current.PlaylistFolder = playlistFolderBox.Text.Trim();
            current.PhoneMediaFolder = mediaFolderBox.Text.Trim();
            current.AndroidStorageRoot = storageRootBox.Text.Trim();
            current.PostSyncBackupPath = backupPathBox.Text.Trim();
            current.TimeoutSeconds = Convert.ToInt32(timeoutBox.Value, CultureInfo.InvariantCulture);
            current.AudioNamingTemplate = audioTemplateBox.Text.Trim();
            current.MaxEmbeddedArtworkPixels = Convert.ToInt32(maxArtworkBox.Value, CultureInfo.InvariantCulture);
            current.DeleteUnlistedPhoneAudio = deleteUnlistedAudioCheck.Checked;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            CancelActiveProbe();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CancelActiveProbe();
            }

            base.Dispose(disposing);
        }

        private void CancelActiveProbe()
        {
            CancellationTokenSource? active = probeCts;
            if (active != null)
            {
                try
                {
                    active.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private async Task TestConnectionAsync()
        {
            testButton.Enabled = false;
            saveButton.Enabled = false;
            testStatusLabel.ForeColor = theme.Muted;
            testStatusLabel.Text = "Probing ADB connection…";
            var cts = new CancellationTokenSource();
            probeCts = cts;
            string deviceName = string.IsNullOrWhiteSpace(deviceNameBox.Text)
                ? controller.Settings.DeviceName
                : deviceNameBox.Text.Trim();
            string deviceSerial = deviceSerialBox.Text.Trim();
            string adbPath = adbPathBox.Text.Trim();
            string playlistFolder = string.IsNullOrWhiteSpace(playlistFolderBox.Text)
                ? controller.Settings.PlaylistFolder
                : playlistFolderBox.Text.Trim();
            string mediaFolder = string.IsNullOrWhiteSpace(mediaFolderBox.Text)
                ? controller.Settings.PhoneMediaFolder
                : mediaFolderBox.Text.Trim();
            string storageRoot = string.IsNullOrWhiteSpace(storageRootBox.Text)
                ? controller.Settings.AndroidStorageRoot
                : storageRootBox.Text.Trim();
            int timeoutSeconds = Convert.ToInt32(timeoutBox.Value, CultureInfo.InvariantCulture);

            try
            {
                string message = await Task.Run(() =>
                {
                    var probeTransport = new AdbPhoneTransport(
                        adbPath,
                        playlistFolder,
                        mediaFolder: mediaFolder,
                        deviceSerial: deviceSerial,
                        androidStorageRoot: storageRoot,
                        timeout: TimeSpan.FromSeconds(timeoutSeconds));
                    probeTransport.Probe(cts.Token);
                    string serialText = string.IsNullOrWhiteSpace(deviceSerial)
                        ? deviceName
                        : deviceName + " (" + deviceSerial + ")";
                    return "Connected to " + serialText + " over ADB.";
                }, cts.Token);
                if (!IsDisposed)
                {
                    testStatusLabel.ForeColor = theme.SuccessColor;
                    testStatusLabel.Text = "✓ " + message;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    testStatusLabel.ForeColor = theme.DangerColor;
                    testStatusLabel.Text = "✕ " + ex.Message;
                }
            }
            finally
            {
                if (ReferenceEquals(probeCts, cts))
                {
                    probeCts = null;
                }

                cts.Dispose();
                if (!IsDisposed)
                {
                    testButton.Enabled = true;
                    saveButton.Enabled = true;
                }
            }
        }

        private void SaveAndClose()
        {
            try
            {
                controller.UpdateSettings(ApplyToSettings);
                SettingsSaved = true;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    ex.Message,
                    "Shmembee Settings",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
    }
}
