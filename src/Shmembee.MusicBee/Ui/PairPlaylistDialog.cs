using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    internal sealed class PairPlaylistDialog : Form
    {
        private readonly MusicBeeTheme theme;
        private readonly ListBox candidateList = new ListBox();
        private readonly Button pairButton = new Button();

        public PairPlaylistDialog(
            MusicBeeTheme theme,
            HarnessPlaylistRow sourceRow,
            IReadOnlyList<HarnessPlaylistRow> oppositeCandidates)
        {
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
            if (sourceRow == null)
            {
                throw new ArgumentNullException(nameof(sourceRow));
            }

            bool sourceIsMusicBee = sourceRow.MusicBeePlaylistId != null;
            Text = "Pair Playlist Manually";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(440, 360);
            Size = new Size(500, 420);
            ShowInTaskbar = false;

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

            var heading = new Label
            {
                Text = "Pair \"" + sourceRow.DisplayName + "\" with a "
                    + (sourceIsMusicBee ? "Phone" : "MusicBee") + " playlist:",
                Font = theme.BoldFont,
                AutoSize = true,
                UseMnemonic = false,
                Padding = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(heading, 0, 0);

            candidateList.Dock = DockStyle.Fill;
            candidateList.IntegralHeight = false;
            candidateList.ItemHeight = 24;
            foreach (HarnessPlaylistRow candidate in oppositeCandidates.OrderBy(
                item => item.DisplayName,
                StringComparer.OrdinalIgnoreCase))
            {
                candidateList.Items.Add(new CandidateItem(candidate));
            }

            candidateList.SelectedIndexChanged += (_, _) =>
                pairButton.Enabled = candidateList.SelectedItem is CandidateItem;
            candidateList.DoubleClick += (_, _) => CommitSelection();
            root.Controls.Add(candidateList, 0, 1);

            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 12, 0, 0)
            };
            pairButton.Text = "Save Pairing";
            pairButton.AutoSize = true;
            pairButton.MinimumSize = new Size(105, 30);
            pairButton.Margin = new Padding(0);
            pairButton.Enabled = false;
            pairButton.Click += (_, _) => CommitSelection();
            var cancelButton = new Button
            {
                Text = "Cancel",
                AutoSize = true,
                MinimumSize = new Size(80, 30),
                DialogResult = DialogResult.Cancel,
                Margin = new Padding(0, 0, 8, 0)
            };
            footer.Controls.Add(pairButton);
            footer.Controls.Add(cancelButton);
            root.Controls.Add(footer, 0, 2);

            AcceptButton = pairButton;
            CancelButton = cancelButton;
            Controls.Add(root);

            this.theme.Apply(this);
            BackColor = this.theme.Background;
            this.theme.StylePrimaryButton(pairButton);
            this.theme.ApplyDarkTitleBar(this);
        }

        public HarnessPlaylistRow? SelectedPartner { get; private set; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyDarkTitleBar(this);
        }

        private void CommitSelection()
        {
            if (!(candidateList.SelectedItem is CandidateItem item))
            {
                return;
            }

            SelectedPartner = item.Row;
            DialogResult = DialogResult.OK;
            Close();
        }

        private sealed class CandidateItem
        {
            public CandidateItem(HarnessPlaylistRow row)
            {
                Row = row;
            }

            public HarnessPlaylistRow Row { get; }

            public override string ToString()
            {
                int count = Row.MusicBeePlaylistId != null
                    ? Row.MusicBeeTrackCount
                    : Row.PhoneTrackCount;
                return Row.DisplayName + " (" + count + " tracks)";
            }
        }
    }
}
