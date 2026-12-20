using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    internal sealed class MatchTrackDialog : Form
    {
        private static readonly char[] SpaceSeparator = { ' ' };
        private static readonly string[] DashSeparator = { " - " };
        private readonly MusicBeeTheme theme;
        private readonly string phonePath;
        private readonly List<ScoredCandidate> scoredPlaylistCandidates;
        private readonly List<ScoredCandidate> scoredLibraryCandidates;
        private readonly System.Windows.Forms.Timer searchDebounceTimer = new System.Windows.Forms.Timer { Interval = 120 };
        private readonly TextBox searchBox = new TextBox();
        private readonly RadioButton playlistScopeRadio = new RadioButton();
        private readonly RadioButton libraryScopeRadio = new RadioButton();
        private readonly DataGridView grid = new DataGridView();
        private readonly Button saveButton = new Button();
        private readonly Label countLabel = new Label();
        private List<ScoredCandidate> visibleCandidates = new List<ScoredCandidate>();

        public MatchTrackDialog(
            MusicBeeTheme theme,
            string playlistName,
            string phonePath,
            IReadOnlyList<TrackDisplayInfo> playlistCandidates,
            IReadOnlyList<TrackDisplayInfo> libraryCandidates)
        {
            this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
            this.phonePath = phonePath ?? throw new ArgumentNullException(nameof(phonePath));
            IReadOnlyList<TrackDisplayInfo> playlistList = playlistCandidates ?? Array.Empty<TrackDisplayInfo>();
            IReadOnlyList<TrackDisplayInfo> libraryList = libraryCandidates ?? Array.Empty<TrackDisplayInfo>();
            scoredPlaylistCandidates = PreScoreCandidates(this.phonePath, playlistList);
            scoredLibraryCandidates = PreScoreCandidates(this.phonePath, libraryList);
            searchDebounceTimer.Tick += (_, _) =>
            {
                searchDebounceTimer.Stop();
                if (!IsDisposed)
                {
                    RenderCandidates();
                }
            };

            Text = "Match Unmatched Track";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(560, 520);
            Size = new Size(680, 620);
            ShowInTaskbar = false;
            KeyPreview = true;

            BuildUi(playlistName);
            this.theme.Apply(this);
            ApplyCustomStyling();
            this.theme.ApplyDarkTitleBar(this);

            bool defaultLibrary = scoredPlaylistCandidates.Count == 0;
            playlistScopeRadio.Checked = !defaultLibrary;
            playlistScopeRadio.Enabled = scoredPlaylistCandidates.Count > 0;
            libraryScopeRadio.Checked = defaultLibrary;

            string initialSeed = ExtractSearchSeed(phonePath);
            if (!string.IsNullOrWhiteSpace(initialSeed) && defaultLibrary)
            {
                searchBox.Text = initialSeed;
                searchBox.SelectionStart = searchBox.Text.Length;
                searchDebounceTimer.Stop();
            }

            RenderCandidates();
        }

        public string? SelectedMusicBeeUrl { get; private set; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyDarkTitleBar(this);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                e.Handled = true;
                return;
            }

            base.OnKeyDown(e);
        }

        private void BuildUi(string playlistName)
        {
            SuspendLayout();
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 6,
                Padding = new Padding(16)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var headerPanel = new Panel { Dock = DockStyle.Top, AutoSize = true };
            var heading = new Label
            {
                Text = "Link Phone Track to MusicBee",
                Font = theme.SectionFont,
                AutoSize = true,
                Dock = DockStyle.Top
            };
            var sub = new Label
            {
                Text = "Saved permanently across playlists and restarts without modifying audio tags.",
                Font = theme.SmallFont,
                AutoSize = true,
                Dock = DockStyle.Top,
                Padding = new Padding(0, 3, 0, 8)
            };
            headerPanel.Controls.Add(sub);
            headerPanel.Controls.Add(heading);
            root.Controls.Add(headerPanel, 0, 0);

            var sourceCard = new Panel
            {
                Name = "SourceCard",
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(12, 10, 12, 10),
                Margin = new Padding(0, 0, 0, 10)
            };
            var srcTag = new Label
            {
                Name = "SourceTag",
                Text = "UNMATCHED PHONE ENTRY",
                Font = theme.SmallBoldFont,
                AutoSize = true,
                Dock = DockStyle.Top
            };
            var srcFile = new Label
            {
                Text = Path.GetFileName(phonePath),
                Font = theme.BoldFont,
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Top,
                Padding = new Padding(0, 3, 0, 2)
            };
            var srcFull = new Label
            {
                Name = "SourcePath",
                Text = phonePath,
                Font = theme.MonoFont,
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Top
            };
            sourceCard.Controls.Add(srcFull);
            sourceCard.Controls.Add(srcFile);
            sourceCard.Controls.Add(srcTag);
            root.Controls.Add(sourceCard, 0, 1);

            var scopeBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            playlistScopeRadio.Text = "MusicBee-only in \"" + playlistName + "\" (" + scoredPlaylistCandidates.Count + ")";
            playlistScopeRadio.AutoSize = true;
            playlistScopeRadio.UseMnemonic = false;
            playlistScopeRadio.Margin = new Padding(0, 2, 16, 2);
            playlistScopeRadio.CheckedChanged += (_, _) => RenderCandidates();
            libraryScopeRadio.Text = "All MusicBee library tracks (" + scoredLibraryCandidates.Count + ")";
            libraryScopeRadio.AutoSize = true;
            libraryScopeRadio.Margin = new Padding(0, 2, 0, 2);
            libraryScopeRadio.CheckedChanged += (_, _) => RenderCandidates();
            scopeBar.Controls.Add(playlistScopeRadio);
            scopeBar.Controls.Add(libraryScopeRadio);
            root.Controls.Add(scopeBar, 0, 2);

            var searchRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                Margin = new Padding(0, 0, 0, 8)
            };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchBox.Dock = DockStyle.Fill;
            searchBox.AccessibleName = "Filter MusicBee tracks";
            searchBox.TextChanged += (_, _) =>
            {
                searchDebounceTimer.Stop();
                searchDebounceTimer.Start();
            };
            countLabel.AutoSize = true;
            countLabel.Font = theme.SmallFont;
            countLabel.Margin = new Padding(10, 5, 0, 0);
            searchRow.Controls.Add(searchBox, 0, 0);
            searchRow.Controls.Add(countLabel, 1, 0);
            root.Controls.Add(searchRow, 0, 3);

            ConfigureGrid();
            root.Controls.Add(grid, 0, 4);

            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                ColumnCount = 3,
                Padding = new Padding(0, 12, 0, 0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var hint = new Label
            {
                Name = "FooterHint",
                Text = "Comparison updates immediately using the loaded phone snapshot.",
                Font = theme.SmallFont,
                AutoSize = true,
                Margin = new Padding(0, 7, 8, 0)
            };
            var cancelButton = new Button
            {
                Text = "Cancel",
                AutoSize = true,
                MinimumSize = new Size(80, 30),
                DialogResult = DialogResult.Cancel,
                Margin = new Padding(0, 0, 8, 0)
            };
            saveButton.Text = "Save Match";
            saveButton.AutoSize = true;
            saveButton.MinimumSize = new Size(106, 30);
            saveButton.Margin = new Padding(0);
            saveButton.Enabled = false;
            saveButton.Click += (_, _) => CommitSelection();
            footer.Controls.Add(hint, 0, 0);
            footer.Controls.Add(cancelButton, 1, 0);
            footer.Controls.Add(saveButton, 2, 0);
            root.Controls.Add(footer, 0, 5);

            AcceptButton = saveButton;
            CancelButton = cancelButton;
            Controls.Add(root);
            ResumeLayout();
        }

        private void ConfigureGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.AutoGenerateColumns = false;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.ReadOnly = true;
            grid.RowHeadersVisible = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.RowTemplate.Height = 40;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Track",
                HeaderText = "MusicBee Track",
                FillWeight = 62
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Album",
                HeaderText = "Album",
                FillWeight = 24
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Match",
                HeaderText = "Match",
                FillWeight = 14
            });
            grid.SelectionChanged += (_, _) => saveButton.Enabled = grid.CurrentRow?.Tag is ScoredCandidate;
            grid.CellDoubleClick += (_, e) =>
            {
                if (e.RowIndex >= 0)
                {
                    CommitSelection();
                }
            };
            grid.CellPainting += OnGridCellPainting;
        }

        private void ApplyCustomStyling()
        {
            BackColor = theme.Background;
            Control? sourceCard = Controls.Find("SourceCard", true).FirstOrDefault();
            if (sourceCard != null)
            {
                sourceCard.BackColor = theme.WarningSurface;
                sourceCard.Paint += (_, e) =>
                {
                    using (var pen = new Pen(theme.SoftBorder(theme.WarningColor), 1F))
                    {
                        e.Graphics.DrawRectangle(pen, 0, 0, sourceCard.Width - 1, sourceCard.Height - 1);
                    }
                };
                foreach (Control child in sourceCard.Controls)
                {
                    child.BackColor = theme.WarningSurface;
                    if (child.Name == "SourceTag")
                    {
                        child.ForeColor = theme.WarningColor;
                    }
                    else if (child.Name == "SourcePath")
                    {
                        child.ForeColor = theme.Muted;
                    }
                }
            }

            foreach (Control c in Controls.Find("FooterHint", true))
            {
                c.ForeColor = theme.Muted;
            }

            countLabel.ForeColor = theme.Muted;
            theme.StylePrimaryButton(saveButton);
        }

        private void RenderCandidates()
        {
            List<ScoredCandidate> source = libraryScopeRadio.Checked
                ? scoredLibraryCandidates
                : scoredPlaylistCandidates;
            string filter = searchBox.Text.Trim();
            IEnumerable<ScoredCandidate> filtered = source;
            if (filter.Length > 0)
            {
                string[] terms = filter.Split(SpaceSeparator, StringSplitOptions.RemoveEmptyEntries);
                filtered = source.Where(item => terms.All(term =>
                    item.Track.DisplayTitle.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0
                    || item.Track.Album.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0
                    || item.Track.Url.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            visibleCandidates = filtered
                .Take(250)
                .ToList();

            grid.SuspendLayout();
            try
            {
                grid.Rows.Clear();
                foreach (ScoredCandidate item in visibleCandidates)
                {
                    int rowIndex = grid.Rows.Add(
                        item.Track.DisplayTitle,
                        item.Track.Album,
                        item.Score > 0 ? item.Score + "%" : string.Empty);
                    grid.Rows[rowIndex].Tag = item;
                    grid.Rows[rowIndex].Cells["Track"].ToolTipText = item.Track.Url;
                }

                if (grid.Rows.Count > 0)
                {
                    grid.Rows[0].Selected = true;
                    grid.CurrentCell = grid.Rows[0].Cells[0];
                }
            }
            finally
            {
                grid.ResumeLayout();
            }

            countLabel.Text = visibleCandidates.Count + " shown";
            saveButton.Enabled = grid.CurrentRow?.Tag is ScoredCandidate;
        }

        private static List<ScoredCandidate> PreScoreCandidates(
            string sourcePath,
            IReadOnlyList<TrackDisplayInfo> tracks)
        {
            string sourceFileName = Path.GetFileNameWithoutExtension(sourcePath ?? string.Empty);
            HashSet<string> sourceTokens = ShmembeeDrawing.Tokenize(sourceFileName);
            return tracks
                .Select(track => new ScoredCandidate(
                    track,
                    ShmembeeDrawing.ComputeMatchScore(
                        sourcePath ?? string.Empty,
                        sourceFileName,
                        sourceTokens,
                        track)))
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.Track.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                searchDebounceTimer.Stop();
                searchDebounceTimer.Dispose();
            }
        }

        private void OnGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0
                || e.ColumnIndex < 0
                || !(grid.Rows[e.RowIndex].Tag is ScoredCandidate item))
            {
                return;
            }

            e.PaintBackground(e.CellBounds, true);
            string col = grid.Columns[e.ColumnIndex].Name;
            if (col == "Track")
            {
                var topRect = new Rectangle(e.CellBounds.Left + 8, e.CellBounds.Top + 4, e.CellBounds.Width - 14, 18);
                var subRect = new Rectangle(e.CellBounds.Left + 8, e.CellBounds.Top + 21, e.CellBounds.Width - 14, 15);
                TextRenderer.DrawText(
                    e.Graphics,
                    item.Track.DisplayTitle,
                    theme.BoldFont,
                    topRect,
                    theme.Foreground,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(
                    e.Graphics,
                    item.Track.Url,
                    theme.SmallFont,
                    subRect,
                    theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
            }
            else if (col == "Match")
            {
                if (e.RowIndex == 0 && item.Score >= 50)
                {
                    ShmembeeDrawing.DrawPill(
                        e.Graphics,
                        "Best match",
                        theme.SmallBoldFont,
                        new Point(e.CellBounds.Left + 6, e.CellBounds.Top + ((e.CellBounds.Height - 20) / 2)),
                        e.CellBounds.Width - 12,
                        20,
                        theme.SoftFill(theme.SuccessColor),
                        theme.SoftBorder(theme.SuccessColor),
                        theme.SuccessColor);
                }
                else if (item.Score >= 35)
                {
                    ShmembeeDrawing.DrawPill(
                        e.Graphics,
                        "Similar",
                        theme.SmallFont,
                        new Point(e.CellBounds.Left + 6, e.CellBounds.Top + ((e.CellBounds.Height - 20) / 2)),
                        e.CellBounds.Width - 12,
                        20,
                        theme.SoftFill(theme.InfoColor),
                        theme.SoftBorder(theme.InfoColor),
                        theme.InfoColor);
                }

                e.Handled = true;
            }
        }

        private void CommitSelection()
        {
            if (!(grid.CurrentRow?.Tag is ScoredCandidate selected))
            {
                return;
            }

            SelectedMusicBeeUrl = selected.Track.Url;
            DialogResult = DialogResult.OK;
            Close();
        }

        private static string ExtractSearchSeed(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path ?? string.Empty);
            string[] parts = name.Split(DashSeparator, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts[parts.Length - 1].Trim() : name.Trim();
        }

        private sealed class ScoredCandidate
        {
            public ScoredCandidate(TrackDisplayInfo track, int score)
            {
                Track = track;
                Score = score;
            }

            public TrackDisplayInfo Track { get; }
            public int Score { get; }
        }
    }
}
