using System;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Shmembee.Infrastructure.Settings;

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
        private readonly Label testStatusLabel = new Label();
        private readonly Button testButton = new Button();
        private readonly Button saveButton = new Button();

        public SettingsDialog(PlaylistSyncController controller, MusicBeeTheme theme)
        {
            this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));

            Text = "Shmembee Settings";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Size = new Size(600, 490);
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

        private static void AddBrowseField(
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
                        if (dialog.ShowDialog() == DialogResult.OK)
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
                        if (dialog.ShowDialog() == DialogResult.OK)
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
        }

        private async Task TestConnectionAsync()
        {
            testButton.Enabled = false;
            saveButton.Enabled = false;
            testStatusLabel.ForeColor = theme.Muted;
            testStatusLabel.Text = "Probing ADB connection…";
            try
            {
                controller.UpdateSettings(ApplyToSettings);
                SettingsSaved = true;
                string message = await Task.Run(() => controller.TestAdbConnection(CancellationToken.None));
                if (!IsDisposed)
                {
                    testStatusLabel.ForeColor = theme.SuccessColor;
                    testStatusLabel.Text = "✓ " + message;
                }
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
                if (!IsDisposed)
                {
                    testButton.Enabled = true;
                    saveButton.Enabled = true;
                }
            }
        }

        private void SaveAndClose()
        {
            controller.UpdateSettings(ApplyToSettings);
            SettingsSaved = true;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
