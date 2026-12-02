// Forms/EmployeeHistoryPanel.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Inventory_Management_System.Helpers;
using Inventory_Management_System.Models;
using Inventory_Management_System.Services;

namespace Inventory_Management_System.Forms
{
    public class EmployeeHistoryPanel : Panel
    {
        public event EventHandler? BackRequested;

        // ── Top bar ──────────────────────────────────────────────────────────
        private Panel    panelTop     = null!;
        private Button   btnBack      = null!;
        private Label    lblTitle     = null!;
        private TextBox  txtSearch    = null!;
        private Panel    searchWrapper = null!;
        private Button   btnExport    = null!;

        // ── Filter row ───────────────────────────────────────────────────────
        private Panel    panelFilters = null!;
        private Button   btnFilterAll      = null!;
        private Button   btnFilterCreated  = null!;
        private Button   btnFilterUpdated  = null!;
        private Button   btnFilterDeleted  = null!;
        private Button   btnFilterPicture  = null!;
        private ComboBox cmbDateRange      = null!;

        // ── Grid ─────────────────────────────────────────────────────────────
        private DataGridView dgv = null!;

        // ── Bottom bar ───────────────────────────────────────────────────────
        private Panel  panelBottom    = null!;
        private ComboBox cmbPageSize  = null!;
        private Label  lblRowCount    = null!;
        private Label  lblPageIndicator = null!;
        private Button btnPrevPage    = null!;
        private Button btnNextPage    = null!;

        // ── State ─────────────────────────────────────────────────────────────
        private List<EmployeeLog> _all = new();
        private string  _activeFilter  = "All";
        private int     _currentPage   = 1;
        private int     _pageSize      = 25;
        private int     _totalPages    = 1;
        private int     _totalMatching = 0;

        private static readonly Color ColorCreated  = Color.FromArgb(56,  142, 60);
        private static readonly Color ColorUpdated  = Color.FromArgb(245, 158, 11);
        private static readonly Color ColorDeleted  = Color.FromArgb(211,  47, 47);
        private static readonly Color ColorPicture  = Color.FromArgb(33,  150, 243);

        private readonly AuditService _audit = new AuditService();

        public EmployeeHistoryPanel()
        {
            Dock      = DockStyle.Fill;
            BackColor = ThemeHelper.DashboardBg;
            BuildUI();
        }

        // ════════════════════════════════════════════════════════════════════
        // UI BUILD
        // ════════════════════════════════════════════════════════════════════
        private void BuildUI()
        {
            // Order matters: DockStyle.Top — the LAST control added gets index 0 → appears topmost.
            // So add bottom, fill, filter-row first; add top bar LAST so it sits at the very top.
            BuildBottomBar();   // DockStyle.Bottom
            BuildGrid();        // DockStyle.Fill
            BuildFilterRow();   // DockStyle.Top  (will be below top bar)
            BuildTopBar();      // DockStyle.Top  (added last → index 0 → appears at very top)
        }

        private void BuildTopBar()
        {
            panelTop = new Panel { Dock = DockStyle.Top, Height = 64 };
            ThemeHelper.StyleToolbarPanel(panelTop);

            btnExport = new Button { Text = "📤  Export", Size = new Size(110, 38) };
            ThemeHelper.StyleSecondaryButton(btnExport);
            btnExport.Click += BtnExport_Click;
            panelTop.Controls.Add(btnExport);

            lblTitle = new Label
            {
                Text      = "🕐  Employee History",
                Font      = new Font("Segoe UI", 12.5f, FontStyle.Bold),
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true
            };
            panelTop.Controls.Add(lblTitle);

            txtSearch = new TextBox { PlaceholderText = "Search employee code, name, changed by…" };
            searchWrapper = RoundedSearchBox.Wrap(txtSearch, new Size(340, 38));
            txtSearch.TextChanged += (s, e) => { _currentPage = 1; Refresh_(); };
            panelTop.Controls.Add(searchWrapper);

            btnBack = new Button { Text = "◀  Back", Size = new Size(96, 38) };
            ThemeHelper.StyleSecondaryButton(btnBack);
            btnBack.Click += (s, e) => BackRequested?.Invoke(this, EventArgs.Empty);
            panelTop.Controls.Add(btnBack);

            void LayoutTop()
            {
                int cy = panelTop.Height / 2;
                btnExport.Location    = new Point(20, cy - btnExport.Height / 2);
                lblTitle.Location     = new Point(btnExport.Right + 16, cy - lblTitle.PreferredHeight / 2);
                btnBack.Location      = new Point(panelTop.ClientSize.Width - btnBack.Width - 20, cy - btnBack.Height / 2);
                int searchLeft        = lblTitle.Right + 24;
                int searchRight       = btnBack.Left - 16;
                searchWrapper.Width   = Math.Max(200, searchRight - searchLeft);
                searchWrapper.Location = new Point(searchLeft, cy - searchWrapper.Height / 2);
            }
            panelTop.Resize += (s, e) => LayoutTop();
            LayoutTop();

            Controls.Add(panelTop);
        }

        private void BuildFilterRow()
        {
            panelFilters = new Panel { Dock = DockStyle.Top, Height = 54 };
            panelFilters.BackColor = ThemeHelper.IsDarkMode
                ? Color.FromArgb(28, 32, 38)
                : Color.FromArgb(248, 249, 250);
            panelFilters.Paint += (s, e) =>
            {
                using var pen = new Pen(ThemeHelper.IsDarkMode ? Color.FromArgb(50,55,65) : Color.FromArgb(226,228,232), 1f);
                e.Graphics.DrawLine(pen, 0, panelFilters.Height - 1, panelFilters.Width, panelFilters.Height - 1);
            };

            // ── Action type pills — auto-sized so text never clips ──
            var pills = new[]
            {
                ("All",     "All"),
                ("Created", "Created"),
                ("Updated", "Updated"),
                ("Deleted", "Deleted"),
                ("Picture", "Picture"),
            };

            int pillX = 16;
            var pillButtons = new Dictionary<string, Button>();
            foreach (var (key, label) in pills)
            {
                var btn = new Button
                {
                    Text      = label,
                    AutoSize  = false,
                    Height    = 34,
                    Location  = new Point(pillX, 10),
                    FlatStyle = FlatStyle.Flat,
                    Font      = ThemeHelper.FontDefault,
                    Cursor    = Cursors.Hand,
                    Tag       = key,
                    Padding   = new Padding(10, 0, 10, 0)
                };
                // Measure text to set width — prevents clipping
                btn.Width = TextRenderer.MeasureText(label, ThemeHelper.FontDefault).Width + 24;
                btn.FlatAppearance.BorderSize = 1;
                SetPillStyle(btn, key == "All");
                btn.Click += (s, e) =>
                {
                    _activeFilter = (string)((Button)s!).Tag!;
                    foreach (var kv in pillButtons) SetPillStyle(kv.Value, kv.Key == _activeFilter);
                    _currentPage = 1;
                    Refresh_();
                };
                panelFilters.Controls.Add(btn);
                pillButtons[key] = btn;
                pillX += btn.Width + 6;
            }

            btnFilterAll     = pillButtons["All"];
            btnFilterCreated = pillButtons["Created"];
            btnFilterUpdated = pillButtons["Updated"];
            btnFilterDeleted = pillButtons["Deleted"];
            btnFilterPicture = pillButtons["Picture"];

            // ── Date range combo ──
            cmbDateRange = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Size          = new Size(150, 34),
                Font          = ThemeHelper.FontDefault,
                Cursor        = Cursors.Hand
            };
            cmbDateRange.Items.AddRange(new object[] { "All time", "Today", "Last 7 days", "Last 30 days", "Custom…" });
            cmbDateRange.SelectedIndex = 0;
            ThemeHelper.StyleComboBox(cmbDateRange);
            cmbDateRange.SelectedIndexChanged += CmbDateRange_SelectedIndexChanged;

            void LayoutFilters()
            {
                cmbDateRange.Location = new Point(panelFilters.ClientSize.Width - cmbDateRange.Width - 16,
                                                   (panelFilters.Height - cmbDateRange.Height) / 2);
            }
            panelFilters.Resize += (s, e) => LayoutFilters();
            LayoutFilters();

            panelFilters.Controls.Add(cmbDateRange);
            Controls.Add(panelFilters);
        }

        // ── Custom date range state ──
        private DateTime? _customFrom;
        private DateTime? _customTo;

        private void CmbDateRange_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (cmbDateRange.SelectedItem?.ToString() == "Custom…")
            {
                ShowCustomDateDialog();
                return;
            }
            _customFrom = null;
            _customTo   = null;
            _currentPage = 1;
            Refresh_();
        }

        private void ShowCustomDateDialog()
        {
            using var dlg = new Form
            {
                Text            = "Custom Date Range",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox     = false,
                MinimizeBox     = false,
                StartPosition   = FormStartPosition.CenterParent,
                ClientSize      = new Size(320, 170),
                Font            = ThemeHelper.FontDefault
            };
            ThemeHelper.ApplyFormBackground(dlg);

            var lblFrom = new Label { Text = "From:", Location = new Point(20, 20), AutoSize = true };
            var dtpFrom = new DateTimePicker
            {
                Format   = DateTimePickerFormat.Short,
                Value    = _customFrom ?? DateTime.Today.AddDays(-30),
                Location = new Point(80, 16),
                Width    = 200
            };

            var lblTo = new Label { Text = "To:", Location = new Point(20, 60), AutoSize = true };
            var dtpTo = new DateTimePicker
            {
                Format   = DateTimePickerFormat.Short,
                Value    = _customTo ?? DateTime.Today,
                Location = new Point(80, 56),
                Width    = 200
            };

            var btnOk = new Button
            {
                Text     = "✔ Apply",
                Size     = new Size(100, 34),
                Location = new Point(100, 110),
                DialogResult = DialogResult.OK
            };
            ThemeHelper.StyleButton(btnOk);

            var btnCancel = new Button
            {
                Text     = "Cancel",
                Size     = new Size(80, 34),
                Location = new Point(210, 110),
                DialogResult = DialogResult.Cancel
            };
            ThemeHelper.StyleSecondaryButton(btnCancel);

            dlg.Controls.AddRange(new Control[] { lblFrom, dtpFrom, lblTo, dtpTo, btnOk, btnCancel });
            dlg.AcceptButton = btnOk;
            dlg.CancelButton = btnCancel;

            var result = dlg.ShowDialog(FindForm());
            if (result == DialogResult.OK)
            {
                _customFrom  = dtpFrom.Value.Date;
                _customTo    = dtpTo.Value.Date.AddDays(1).AddTicks(-1); // include full end day
                _currentPage = 1;
                Refresh_();
            }
            else
            {
                // Revert combo to previous selection without re-triggering the event
                cmbDateRange.SelectedIndexChanged -= CmbDateRange_SelectedIndexChanged;
                cmbDateRange.SelectedIndex = 0;
                cmbDateRange.SelectedIndexChanged += CmbDateRange_SelectedIndexChanged;
            }
        }

        private void SetPillStyle(Button btn, bool active)
        {
            string key = (string)btn.Tag!;
            Color activeColor = key switch
            {
                "Created" => ColorCreated,
                "Updated" => ColorUpdated,
                "Deleted" => ColorDeleted,
                "Picture" => ColorPicture,
                _         => Color.FromArgb(33, 150, 243)
            };

            if (active)
            {
                btn.BackColor = activeColor;
                btn.ForeColor = Color.White;
                btn.FlatAppearance.BorderColor = activeColor;
                btn.Font = ThemeHelper.FontBold;
            }
            else
            {
                btn.BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(40, 44, 52) : Color.White;
                btn.ForeColor = ThemeHelper.TextSecondary;
                btn.FlatAppearance.BorderColor = ThemeHelper.IsDarkMode ? Color.FromArgb(70, 75, 85) : Color.FromArgb(209, 213, 219);
                btn.Font = ThemeHelper.FontDefault;
            }
        }

        private void BuildGrid()
        {
            dgv = new DataGridView
            {
                Dock                  = DockStyle.Fill,
                ReadOnly              = true,
                AllowUserToAddRows    = false,
                AllowUserToDeleteRows = false,
                SelectionMode         = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode   = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible     = false,
                MultiSelect           = false
            };

            dgv.Columns.Add(new DataGridViewTextBoxColumn { Name = "EmpCode",   HeaderText = "Emp Code",      FillWeight = 70 });
            dgv.Columns.Add(new DataGridViewTextBoxColumn { Name = "EmpName",   HeaderText = "Name",          FillWeight = 110 });
            dgv.Columns.Add(new DataGridViewTextBoxColumn { Name = "Action",    HeaderText = "Action",        FillWeight = 110 });
            dgv.Columns.Add(new DataGridViewTextBoxColumn { Name = "ChangedBy", HeaderText = "Changed By",    FillWeight = 90 });
            dgv.Columns.Add(new DataGridViewTextBoxColumn { Name = "OldValue",  HeaderText = "Previous Value",FillWeight = 180 });
            dgv.Columns.Add(new DataGridViewTextBoxColumn { Name = "NewValue",  HeaderText = "New Value",     FillWeight = 180 });
            dgv.Columns.Add(new DataGridViewTextBoxColumn { Name = "Timestamp", HeaderText = "Timestamp",     FillWeight = 100 });

            ThemeHelper.StyleDataGridView(dgv);
            Controls.Add(dgv);
            dgv.BringToFront();

            // Prevent any row being auto-selected when focus first lands on the grid
            dgv.SelectionChanged += (s, e) => { /* handled in Refresh_ */ };
            dgv.GotFocus += (s, e) =>
            {
                if (dgv.SelectedRows.Count > 0 && _suppressAutoSelect)
                {
                    dgv.ClearSelection();
                    dgv.CurrentCell = null;
                }
                _suppressAutoSelect = false;
            };
        }

        private bool _suppressAutoSelect = false;

        private void BuildBottomBar()
        {
            panelBottom = new Panel { Dock = DockStyle.Bottom, Height = 44 };
            panelBottom.BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(28, 32, 38) : Color.White;
            panelBottom.Paint += (s, e) =>
            {
                using var pen = new Pen(ThemeHelper.IsDarkMode ? Color.FromArgb(50,55,65) : Color.FromArgb(226,228,232), 1f);
                e.Graphics.DrawLine(pen, 0, 0, panelBottom.Width, 0);
            };

            lblRowCount = new Label
            {
                Dock      = DockStyle.Left,
                Width     = 280,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = ThemeHelper.TextSecondary,
                Font      = ThemeHelper.FontDefault,
                Padding   = new Padding(12, 0, 0, 0),
                Text      = "Showing 0 records"
            };

            cmbPageSize = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Size          = new Size(70, 28),
                Font          = ThemeHelper.FontDefault
            };
            cmbPageSize.Items.AddRange(new object[] { "25", "50", "100", "250", "500" });
            cmbPageSize.SelectedItem = "25";
            ThemeHelper.StyleComboBox(cmbPageSize);
            cmbPageSize.SelectedIndexChanged += (s, e) =>
            {
                if (int.TryParse(cmbPageSize.SelectedItem?.ToString(), out int sz))
                { _pageSize = sz; _currentPage = 1; Refresh_(); }
            };

            lblPageIndicator = new Label
            {
                AutoSize  = false,
                Width     = 100,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = ThemeHelper.TextPrimary,
                Font      = ThemeHelper.FontDefault,
                Text      = "Page 1 of 1"
            };

            btnPrevPage = new Button { Text = "◀ Prev", Size = new Size(72, 28) };
            btnNextPage = new Button { Text = "Next ▶", Size = new Size(72, 28) };
            ThemeHelper.StyleSecondaryButton(btnPrevPage);
            ThemeHelper.StyleSecondaryButton(btnNextPage);
            btnPrevPage.Click += (s, e) => { if (_currentPage > 1) { _currentPage--; Refresh_(); } };
            btnNextPage.Click += (s, e) => { if (_currentPage < _totalPages) { _currentPage++; Refresh_(); } };

            void LayoutBottom()
            {
                int cy = panelBottom.Height / 2;
                btnNextPage.Location      = new Point(panelBottom.ClientSize.Width - btnNextPage.Width - 12, cy - btnNextPage.Height / 2);
                lblPageIndicator.Location  = new Point(btnNextPage.Left - lblPageIndicator.Width - 4, cy - lblPageIndicator.Height / 2);
                btnPrevPage.Location      = new Point(lblPageIndicator.Left - btnPrevPage.Width - 4, cy - btnPrevPage.Height / 2);
                cmbPageSize.Location      = new Point(btnPrevPage.Left - cmbPageSize.Width - 24, cy - cmbPageSize.Height / 2);
            }
            panelBottom.Resize += (s, e) => LayoutBottom();
            LayoutBottom();

            panelBottom.Controls.Add(lblRowCount);
            panelBottom.Controls.Add(cmbPageSize);
            panelBottom.Controls.Add(lblPageIndicator);
            panelBottom.Controls.Add(btnPrevPage);
            panelBottom.Controls.Add(btnNextPage);
            Controls.Add(panelBottom);
        }

        // ════════════════════════════════════════════════════════════════════
        // DATA
        // ════════════════════════════════════════════════════════════════════
        public void RefreshData()
        {
            try
            {
                _all = _audit.GetAllEmployeeLogs();
            }
            catch
            {
                _all = new List<EmployeeLog>();
            }
            Refresh_();
        }

        private void Refresh_()
        {
            dgv.Rows.Clear();

            var query = _all.AsEnumerable();

            // ── Action type filter ──
            query = _activeFilter switch
            {
                "Created" => query.Where(l => l.ActionType == AuditService.ActionEmployeeCreated),
                "Updated" => query.Where(l => l.ActionType == AuditService.ActionEmployeeUpdated),
                "Deleted" => query.Where(l => l.ActionType == AuditService.ActionEmployeeDeleted),
                "Picture" => query.Where(l =>
                    l.ActionType == AuditService.ActionEmployeePictureAdded   ||
                    l.ActionType == AuditService.ActionEmployeePictureRemoved ||
                    l.ActionType == AuditService.ActionEmployeePictureReplaced),
                _ => query
            };

            // ── Date range filter ──
            var now = DateTime.Now;
            query = cmbDateRange.SelectedItem?.ToString() switch
            {
                "Today"        => query.Where(l => l.CreatedAt.HasValue && l.CreatedAt.Value.Date == now.Date),
                "Last 7 days"  => query.Where(l => l.CreatedAt.HasValue && l.CreatedAt.Value >= now.AddDays(-7)),
                "Last 30 days" => query.Where(l => l.CreatedAt.HasValue && l.CreatedAt.Value >= now.AddDays(-30)),
                "Custom…"      => (_customFrom.HasValue && _customTo.HasValue)
                                    ? query.Where(l => l.CreatedAt.HasValue && l.CreatedAt.Value >= _customFrom.Value && l.CreatedAt.Value <= _customTo.Value)
                                    : query,
                _              => query
            };

            // ── Text search ──
            var term = txtSearch.Text.Trim().ToLower();
            if (!string.IsNullOrEmpty(term))
            {
                query = query.Where(l =>
                    (l.Employee?.EmployeeCode?.ToLower().Contains(term) == true) ||
                    (l.Employee?.FullName?.ToLower().Contains(term) == true) ||
                    (l.ChangedByUser?.Username?.ToLower().Contains(term) == true) ||
                    (l.OldValue?.ToLower().Contains(term) == true) ||
                    (l.NewValue?.ToLower().Contains(term) == true));
            }

            var matched = query.OrderByDescending(l => l.CreatedAt).ToList();

            _totalMatching = matched.Count;
            _totalPages    = Math.Max(1, (int)Math.Ceiling(_totalMatching / (double)_pageSize));
            if (_currentPage > _totalPages) _currentPage = _totalPages;

            var page = matched.Skip((_currentPage - 1) * _pageSize).Take(_pageSize).ToList();

            foreach (var log in page)
            {
                string empCode  = log.Employee?.EmployeeCode ?? "—";
                string empName  = log.Employee?.FullName      ?? "—";
                string changedBy = log.ChangedByUser?.Username ?? $"User #{log.ChangedByUserId}";
                string action   = FormatAction(log.ActionType);
                string ts       = log.CreatedAt.HasValue
                    ? PktTimeHelper.Format(log.CreatedAt.Value)
                    : "—";

                int idx = dgv.Rows.Add(
                    empCode, empName, action, changedBy,
                    log.OldValue ?? "—",
                    log.NewValue ?? "—",
                    ts);

                // Color the Action cell
                var actionCell = dgv.Rows[idx].Cells["Action"];
                actionCell.Style.Font      = ThemeHelper.FontBold;
                actionCell.Style.ForeColor = ActionColor(log.ActionType);
            }

            lblRowCount.Text     = $"Showing {page.Count} of {_totalMatching} records";
            lblPageIndicator.Text = $"Page {_currentPage} of {Math.Max(1, _totalPages)}";
            btnPrevPage.Enabled  = _currentPage > 1;
            btnNextPage.Enabled  = _currentPage < _totalPages;

            // No row should be selected by default
            dgv.ClearSelection();
            if (dgv.Rows.Count > 0) dgv.CurrentCell = null;
        }

        // ════════════════════════════════════════════════════════════════════
        // HELPERS
        // ════════════════════════════════════════════════════════════════════
        private static string FormatAction(string actionType) => actionType switch
        {
            AuditService.ActionEmployeeCreated        => "Employee Created",
            AuditService.ActionEmployeeUpdated        => "Employee Updated",
            AuditService.ActionEmployeeDeleted        => "Employee Deleted",
            AuditService.ActionEmployeePictureAdded   => "Picture Added",
            AuditService.ActionEmployeePictureRemoved => "Picture Removed",
            AuditService.ActionEmployeePictureReplaced=> "Picture Replaced",
            _ => actionType
        };

        private static Color ActionColor(string actionType) => actionType switch
        {
            AuditService.ActionEmployeeCreated         => ColorCreated,
            AuditService.ActionEmployeeUpdated         => ColorUpdated,
            AuditService.ActionEmployeeDeleted         => ColorDeleted,
            AuditService.ActionEmployeePictureAdded    => ColorPicture,
            AuditService.ActionEmployeePictureRemoved  => Color.FromArgb(230, 81, 0),
            AuditService.ActionEmployeePictureReplaced => Color.FromArgb(123, 31, 162),
            _ => ThemeHelper.TextPrimary
        };

        // ════════════════════════════════════════════════════════════════════
        // EXPORT
        // ════════════════════════════════════════════════════════════════════
        private void BtnExport_Click(object? sender, EventArgs e)
        {
            try
            {
                using var sfd = new SaveFileDialog
                {
                    Filter   = "CSV files|*.csv",
                    FileName = $"EmployeeHistory_{DateTime.Now:yyyyMMdd_HHmm}.csv"
                };
                if (sfd.ShowDialog() != DialogResult.OK) return;

                var sb = new StringBuilder();
                sb.AppendLine("Employee Code,Name,Action,Changed By,Previous Value,New Value,Timestamp");
                foreach (DataGridViewRow row in dgv.Rows)
                {
                    string E(object? v) => $"\"{v?.ToString()?.Replace("\"", "\"\"") ?? ""}\"";
                    sb.AppendLine(string.Join(",",
                        E(row.Cells["EmpCode"].Value),
                        E(row.Cells["EmpName"].Value),
                        E(row.Cells["Action"].Value),
                        E(row.Cells["ChangedBy"].Value),
                        E(row.Cells["OldValue"].Value),
                        E(row.Cells["NewValue"].Value),
                        E(row.Cells["Timestamp"].Value)));
                }
                System.IO.File.WriteAllText(sfd.FileName, sb.ToString());
                ToastHelper.Show(FindForm()!, "Exported successfully.", ToastType.Success);
            }
            catch (Exception ex)
            {
                ToastHelper.Show(FindForm()!, "Export failed: " + ex.Message, ToastType.Error);
            }
        }

        // ════════════════════════════════════════════════════════════════════
        // THEME
        // ════════════════════════════════════════════════════════════════════
        public void ApplyTheme()
        {
            BackColor = ThemeHelper.DashboardBg;
            ThemeHelper.StyleToolbarPanel(panelTop);
            ThemeHelper.StyleSecondaryButton(btnBack);
            ThemeHelper.StyleSecondaryButton(btnExport);
            ThemeHelper.StyleDataGridView(dgv);
            ThemeHelper.StyleComboBox(cmbDateRange);
            ThemeHelper.StyleComboBox(cmbPageSize);
            ThemeHelper.StyleSecondaryButton(btnPrevPage);
            ThemeHelper.StyleSecondaryButton(btnNextPage);
            lblTitle.ForeColor    = ThemeHelper.TextPrimary;
            lblRowCount.ForeColor = ThemeHelper.TextSecondary;

            // Re-apply pill styles
            SetPillStyle(btnFilterAll,     _activeFilter == "All");
            SetPillStyle(btnFilterCreated, _activeFilter == "Created");
            SetPillStyle(btnFilterUpdated, _activeFilter == "Updated");
            SetPillStyle(btnFilterDeleted, _activeFilter == "Deleted");
            SetPillStyle(btnFilterPicture, _activeFilter == "Picture");

            panelFilters.BackColor = ThemeHelper.IsDarkMode
                ? Color.FromArgb(28, 32, 38)
                : Color.FromArgb(248, 249, 250);
            panelFilters.Invalidate();

            panelBottom.BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(28, 32, 38) : Color.White;
            panelBottom.Invalidate();
        }
    }
}
