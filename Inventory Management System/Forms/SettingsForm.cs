// Forms/SettingsForm.cs
using Inventory_Management_System.Helpers;
using Inventory_Management_System.Models;
using Inventory_Management_System.Services;
using QRCoder;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.EntityFrameworkCore;

namespace Inventory_Management_System.Forms
{
    public partial class SettingsForm : Form, IThemableForm
    {
        private AppSetting? _current;
        private List<User> _users = new();
        private List<Role> _roles = new();
        private List<Category> _categories = new();

        // ── Section panels ─────────────────────────────────────────────
        private Panel _panelGeneral = null!;
        private Panel _panelUsers = null!;
        private Panel _panelPassword = null!;
        private Panel _panelPrinting = null!;
        private Panel _panelCategories = null!;
        private Panel _panelSystemConfig = null!;
        private Button _activeNavBtn = null!;
        private Panel _pwdStrengthTrack = null!;
        // ── Sidebar (distinct styling + slide-in animation) ─────────────
        private Panel _sidebar = null!;
        private System.Windows.Forms.Timer? _sidebarSlideTimer;
        private const int SidebarTargetWidth = 240;

        // ─────────────────────────────────────────────────────────────
        // Modern Fluent-style palette
        // NOTE: SettingsSidebarText is left exactly as-is (already fixed) —
        // everything else (backgrounds, shadows, dividers, page bg) is new.
        // ─────────────────────────────────────────────────────────────

        private static readonly Color CardShadowColor = Color.FromArgb(22, 0, 0, 0);

        private static Color SettingsSidebarColor => ThemeHelper.CardBg;
        private static Color SettingsSidebarHover => ThemeHelper.IsDarkMode ? Color.FromArgb(50, 54, 62) : Color.FromArgb(244, 246, 248);
        private static Color SettingsSidebarText => ThemeHelper.TextPrimary;
        private static Color SettingsSidebarActive => ThemeHelper.Accent;
        private static Color SidebarDivider => ThemeHelper.ChartDivider;
        private static Color PageBackground => ThemeHelper.DashboardBg;
        private static Color SubtitleColor => ThemeHelper.TextSecondary;

        // ── User grid + buttons ────────────────────────────────────────
        private DataGridView dgvUsers = null!;
        private Button btnAddUser = null!;
        private Button btnEditUser = null!;
        private Button btnToggleUser = null!;
        private Button btnDeleteUser = null!;
        private Button btnUserPin = null!;
        private Button btnRecoveryPin = null!;

        // ── Password fields ────────────────────────────────────────────
        private TextBox txtCurrentPwd = null!;
        private TextBox txtNewPwd = null!;
        private TextBox txtConfirmPwd = null!;
        private Label lblPwdStatus = null!;
        private Panel _pwdStrengthBar = null!;
        private Label _lblPwdStrengthText = null!;

        // ── Categories fields ────────────────────────────────────────────
        private TextBox txtNewCategory = null!;
        private ListBox lstCategories = null!;
        private Label lblCategoryMsg = null!;

        // ── General / dirty-check fields ────────────────────────────────
        private string _originalCompanyName = "";
        private string? _originalLogoBase64;
        private bool _originalAutoDailyBackup;
        private Label _lblSavedPill = null!;
        private string? _pendingLogoBase64; // base-64 of logo chosen but not yet saved
        private Button _btnSaveGeneral = null!;
        private Button _btnDiscardGeneral = null!;
        private ToggleSwitch _chkAutoDailyBackup = null!;
        private ToggleSwitch _chkBackupFirst = null!;
        private bool _dangerDeletePermanent = false;
        private readonly ToolTip _settingsToolTip = new ToolTip
        {
            AutoPopDelay = 10000,
            InitialDelay = 250,
            ReshowDelay = 100,
            ShowAlways = true
        };

        // ── System info fields ───────────────────────────────────────────
        private Label _lblDbValue = null!;
        private Label _lblLastBackupValue = null!;
        private DateTime? _lastBackupTime;

        // ── System Configuration (DB connection) fields ──────────────────
        private Label _lblConnStatus = null!;
        private Label _lblConnServer = null!;
        private Label _lblConnLast = null!;

        private static readonly string BackupInfoPath = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
      "AssetPilot", "lastbackup.txt");

        private static readonly string MysqlToolsConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AssetPilot", "mysqltools.txt");

        private string? _mysqldumpPath;
        private string? _mysqlPath;

        public enum InitialSection { General, Users, Password, Printing, Categories, SystemConfiguration }

        private readonly InitialSection _initialSection;

        public SettingsForm() : this(InitialSection.General) { }
        private List<Button> _navButtons = new();
        public SettingsForm(InitialSection initialSection)
        {
            _initialSection = initialSection;
            InitializeComponent();
            LoadLastBackupTime();
            BuildUI();
            LoadSettings();
            LoadUsers();
            LoadCategories();

            Load += (s, e) => AnimateSidebarIn();
        }

        // ── Centralised toast helper for Settings — delete=red, edit=yellow, general=glassy grey ──
        private enum SettingsToastIntent { General, AddUser, Edit, Delete, Toggle }

        private void ShowSettingsToast(string message, ToastType type = ToastType.Success, SettingsToastIntent intent = SettingsToastIntent.General)
        {
            Color? col = intent switch
            {
                SettingsToastIntent.Delete  => Color.FromArgb(211, 47, 47),   // red
                SettingsToastIntent.Edit    => Color.FromArgb(180, 120, 10),  // yellow-amber
                SettingsToastIntent.AddUser => Color.FromArgb(56, 142, 60),   // green
                SettingsToastIntent.Toggle  => Color.FromArgb(33, 150, 243),  // blue
                _                           => Color.FromArgb(70, 75, 85)     // dark glassy grey
            };
            ToastHelper.Show(this, message, type, 3000, col);
        }

        // Writes a permanent, non-deletable audit record into EquipmentLog that
        // is marked in red in the LogsForm. Uses the first available equipment as
        // the FK anchor; if there are no equipment records, falls back to security log only.
        private static void WriteSettingsDeletionAuditLog(string action, string details)
        {
            try
            {
                using var db = new InventoryDbContext();
                var firstEq = db.Equipment.OrderBy(e => e.Id).FirstOrDefault();
                if (firstEq == null) return;  // nothing to anchor to; SecurityAuditLogger already has it

                db.EquipmentLogs.Add(new EquipmentLog
                {
                    EquipmentId      = firstEq.Id,
                    ActionType       = "settings_data_delete",
                    ChangedByUserId  = AuthService.CurrentUserId,
                    OldValue         = action,
                    NewValue         = details,
                    CreatedAt        = DateTime.UtcNow
                });
                db.SaveChanges();
            }
            catch { /* non-critical — primary security log already written */ }
        }

        // Rebuilds the whole form fresh — simplest reliable fix since every
        // control here is created in code (BuildUI) with colors baked in at
        // creation time, rather than read live from ThemeHelper on each paint.
        public void ApplyTheme()
        {
            Controls.Clear();
            BuildUI();
            LoadSettings();
            LoadUsers();
            LoadCategories();
            _sidebar.Width = SidebarTargetWidth; // skip the slide-in animation on a re-theme
        }
            
        // ══════════════════════════════════════════════════════════════
        //  BUILD UI
        // ══════════════════════════════════════════════════════════════
        private void BuildUI()
        {
            BackColor = PageBackground;

            // ── Left nav sidebar — now white, matching every card ───────
            var sidebar = new Panel
            {
                Dock = DockStyle.Left,
                Width = 0,                     // animated in on Load
                BackColor = SettingsSidebarColor
            };
            _sidebar = sidebar;

            // Subtle 1px divider so the white sidebar still reads as a
            // distinct panel against the white cards in the content area.
            sidebar.Paint += (s, e) =>
            {
                using var pen = new Pen(SidebarDivider, 1f);
                e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
            };

            var sideTitle = new Label
            {
                Text = "⚙  SETTINGS",
                Dock = DockStyle.Top,
                Height = 50,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(18, 0, 0, 0),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(74, 85, 104), // muted, not white like an active item
                BackColor = SettingsSidebarColor            // same as the sidebar background, not Header green
            };
            sideTitle.Paint += (s, e) =>
            {
                using var divider = new Pen(SidebarDivider, 1f);
                e.Graphics.DrawLine(divider, 0, sideTitle.Height - 1, sideTitle.Width, sideTitle.Height - 1);
            };
            // Added to the sidebar AFTER the nav buttons below (see comment there) —
            // this is what pins it to the TOP instead of it rendering as a fake
            // 6th nav item under Categories.

            // ── Content area ───────────────────────────────────────────
            var content = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = PageBackground
            };

            // Build all section panels
            _panelGeneral = BuildGeneralPanel();
            _panelUsers = BuildUsersPanel();
            _panelPassword = BuildPasswordPanel();
            _panelPrinting = BuildPrintingPanel();
            _panelCategories = BuildCategoriesPanel();
            _panelSystemConfig = BuildSystemConfigPanel();

            foreach (var p in new[] { _panelGeneral, _panelUsers, _panelPassword, _panelPrinting, _panelCategories, _panelSystemConfig })
            {
                p.Dock = DockStyle.Fill;
                p.Visible = false;
                content.Controls.Add(p);
            }

            // Nav button definitions — System Configuration is Admin-only.
            var navDefsList = new List<(string, Panel)>
            {
                ("⊞  General",         _panelGeneral),
                ("👥  Users",           _panelUsers),
                ("🔒  Change Password", _panelPassword),
                ("🖨  Printing",        _panelPrinting),
                ("🏷  Categories",      _panelCategories),
            };

            if (AuthService.IsAdmin)
                navDefsList.Add(("🔧  System Configuration", _panelSystemConfig));

            var navDefs = navDefsList.ToArray();

            var navBtns = new List<Button>();
            foreach (var (label, panel) in navDefs)
            {
                var capturedPanel = panel;
                var btn = new Button
                {
                    Text = label,
                    Dock = DockStyle.Top,
                    Height = 52,
                    FlatStyle = FlatStyle.Flat,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(22, 0, 0, 0),
                    Font = new Font("Segoe UI", 9.25f),
                    ForeColor = SettingsSidebarText,
                    BackColor = SettingsSidebarColor,
                    Cursor = Cursors.Hand,
                    UseVisualStyleBackColor = false
                };
                btn.FlatAppearance.BorderSize = 0;
                btn.FlatAppearance.MouseOverBackColor = SettingsSidebarColor; // handled manually below instead

                var capturedBtn = btn;
                btn.Click += (s, e) => ShowSection(capturedPanel, capturedBtn, navBtns);

                btn.MouseEnter += (s, e) =>
                {
                    if (btn.Tag as string != "active")
                    {
                        ApplyNavPillRegion(btn);
                        FadeNavButtonColor(btn, btn.BackColor, SettingsSidebarHover);
                    }
                };
                btn.MouseLeave += (s, e) =>
                {
                    if (btn.Tag as string != "active")
                    {
                        FadeNavButtonColor(btn, btn.BackColor, SettingsSidebarColor);
                        btn.Region = null;
                    }
                };
                btn.Resize += (s, e) => { if (btn.Tag as string == "active") ApplyNavPillRegion(btn); };
                _settingsToolTip.SetToolTip(btn, label.Trim());

                navBtns.Add(btn);
            }
            _navButtons = navBtns;
            // Add nav buttons in reverse for DockStyle.Top stacking
            for (int i = navBtns.Count - 1; i >= 0; i--)
                sidebar.Controls.Add(navBtns[i]);

            // Add the title LAST so it docks FIRST (top of the stack).
            sidebar.Controls.Add(sideTitle);

            Controls.Add(content);
            Controls.Add(sidebar);





            // Activate the requested section (General by default, or
            // whatever the caller asked for — e.g. jumping straight to
            // Users from the sidebar profile footer on the dashboard).
            int initialIndex = _initialSection switch
            {
                InitialSection.Users => 1,
                InitialSection.Password => 2,
                InitialSection.Printing => 3,
                InitialSection.Categories => 4,
                InitialSection.SystemConfiguration => 5,
                _ => 0
            };
            // Guard: non-admins have no 6th nav button, so clamp to the last
            // one actually built (avoids an out-of-range click if a caller
            // somehow requests SystemConfiguration for a non-admin session).
            if (initialIndex >= navBtns.Count) initialIndex = 0;

            var allPanelsInOrder = new[]
                { _panelGeneral, _panelUsers, _panelPassword, _panelPrinting, _panelCategories, _panelSystemConfig };
            var initialPanel = allPanelsInOrder[initialIndex == 5 && navBtns.Count > 5 ? 5 : initialIndex];
            _activeNavBtn = navBtns[initialIndex];
            ShowSection(initialPanel, navBtns[initialIndex], navBtns);
        }

        public void NavigateToSection(InitialSection section)
        {
            int idx = section switch
            {
                InitialSection.General => 0,
                InitialSection.Users => 1,
                InitialSection.Password => 2,
                InitialSection.Printing => 3,
                InitialSection.Categories => 4,
                InitialSection.SystemConfiguration => 5,
                _ => 0
            };
            if (idx >= _navButtons.Count) idx = 0;

            var allPanelsInOrder = new[]
                { _panelGeneral, _panelUsers, _panelPassword, _panelPrinting, _panelCategories, _panelSystemConfig };
            ShowSection(allPanelsInOrder[idx], _navButtons[idx], _navButtons);
        }
        private static void ApplyNavPillRegion(Button btn)
        {
            if (btn.Width <= 0 || btn.Height <= 0) return;
            btn.Parent?.Invalidate(btn.Bounds, true);

            var rect = new Rectangle(10, 4, btn.Width - 20, btn.Height - 8);
            using var path = new GraphicsPath();
            int radius = 14;
            path.AddArc(rect.X, rect.Y, radius, radius, 180, 90);
            path.AddArc(rect.Right - radius, rect.Y, radius, radius, 270, 90);
            path.AddArc(rect.Right - radius, rect.Bottom - radius, radius, radius, 0, 90);
            path.AddArc(rect.X, rect.Bottom - radius, radius, radius, 90, 90);
            path.CloseFigure();
            btn.Region = new Region(path);
            btn.Invalidate();
        }

        private static readonly Dictionary<Button, System.Windows.Forms.Timer> _navFadeTimers = new();

        private static void FadeNavButtonColor(Button btn, Color from, Color to)
        {
            if (_navFadeTimers.TryGetValue(btn, out var existingTimer))
            {
                existingTimer.Stop();
                existingTimer.Dispose();
                _navFadeTimers.Remove(btn);
            }

            const int steps = 8;
            int step = 0;
            var timer = new System.Windows.Forms.Timer { Interval = 12 };
            timer.Tick += (s, e) =>
            {
                step++;
                float t = Math.Min(1f, step / (float)steps);
                btn.BackColor = Color.FromArgb(
                    (int)(from.R + (to.R - from.R) * t),
                    (int)(from.G + (to.G - from.G) * t),
                    (int)(from.B + (to.B - from.B) * t));
                if (t >= 1f)
                {
                    timer.Stop();
                    timer.Dispose();
                    _navFadeTimers.Remove(btn);
                }
            };
            _navFadeTimers[btn] = timer;
            timer.Start();
        }


        private void ShowSection(Panel panel, Button btn, List<Button> allBtns)
        {
            foreach (var p in new[] { _panelGeneral, _panelUsers, _panelPassword, _panelPrinting, _panelCategories, _panelSystemConfig })
                p.Visible = false;
            panel.Visible = true;

            foreach (var b in allBtns)
            {
                b.BackColor = SettingsSidebarColor;
                b.ForeColor = SettingsSidebarText;
                b.Font = new Font("Segoe UI", 9.25f);
                b.Tag = null;
                b.Region = null;
                // Native hover overlay must match each button's actual resting
                // color, or hovering the active item flashes it back to the
                // inactive background — same issue fixed earlier on the main sidebar.
                b.FlatAppearance.MouseOverBackColor = SettingsSidebarColor;
            }
            btn.BackColor = SettingsSidebarActive;
            btn.ForeColor = Color.White;
            btn.Font = new Font("Segoe UI Semibold", 9.5f);
            btn.Tag = "active";
            btn.FlatAppearance.MouseOverBackColor = SettingsSidebarActive;
            ApplyNavPillRegion(btn);
            _activeNavBtn = btn;

            if (panel == _panelUsers) LoadUsers();
            if (panel == _panelCategories) LoadCategories();


        }

        // ══════════════════════════════════════════════════════════════
        //  SIDEBAR SLIDE-IN ANIMATION
        // ══════════════════════════════════════════════════════════════
        private void AnimateSidebarIn()
        {
            const int step = 14;
            _sidebarSlideTimer = new System.Windows.Forms.Timer { Interval = 10 };
            _sidebarSlideTimer.Tick += (s, e) =>
            {
                int newWidth = _sidebar.Width + step;
                if (newWidth >= SidebarTargetWidth)
                {
                    _sidebar.Width = SidebarTargetWidth;
                    _sidebarSlideTimer?.Stop();
                    _sidebarSlideTimer?.Dispose();
                    _sidebarSlideTimer = null;
                }
                else
                {
                    _sidebar.Width = newWidth;
                }
                _sidebar.Invalidate(true);   // forces a full repaint each frame so the old divider line is erased before the new one is drawn

            };
            _sidebarSlideTimer.Start();
        }

        // ══════════════════════════════════════════════════════════════
        //  GENERAL PANEL  — Company + System & Backup + Danger Zone
        // ══════════════════════════════════════════════════════════════
        private Panel BuildGeneralPanel()
        {
            var outer = new Panel { BackColor = PageBackground, AutoScroll = true };

            var (_, _, nextY) = AddSectionHeader(outer, "General Settings",
                "Manage company information and application preferences.", x: 32, titleY: 22);

            // ══════════════════════════════════════════════════════
            //  TOP ROW: Company Info (left) + System & Backup (right)
            // ══════════════════════════════════════════════════════
            int topRowY            = nextY;
            const int leftX        = 32;
            const int companyW     = 455;
            const int sysW         = 465;
            const int gap          = 20;
            int sysX               = leftX + companyW + gap;
            const int topCardH     = 312;

            // ─── Company Information card ─────────────────────────
            var companyCard = new Panel
            {
                Location  = new Point(leftX, topRowY),
                Size      = new Size(companyW, topCardH),
                BackColor = ThemeHelper.CardBg
            };
            ApplyCardStyle(outer, companyCard);
            outer.Controls.Add(companyCard);

            companyCard.Controls.Add(new Label
            {
                Text      = "Company Information",
                Font      = new Font("Segoe UI Semibold", 11f),
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(22, 18),
                BackColor = Color.Transparent
            });

            // Logo area
            var logoPanel = new Panel
            {
                Location  = new Point(22, 54),
                Size      = new Size(58, 58),
                BackColor = ThemeHelper.Accent
            };
            logoPanel.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = RoundedPath(new Rectangle(0, 0, logoPanel.Width - 1, logoPanel.Height - 1), 10);
                logoPanel.Region = new Region(path);
            };
            companyCard.Controls.Add(logoPanel);

            _lblLogoInitial = new Label
            {
                Dock      = DockStyle.Fill,
                Text      = "A",
                TextAlign = ContentAlignment.MiddleCenter,
                Font      = new Font("Segoe UI Semibold", 20f),
                ForeColor = Color.White,
                BackColor = Color.Transparent
            };
            logoPanel.Controls.Add(_lblLogoInitial);

            _logoPictureBox = new PictureBox
            {
                Dock      = DockStyle.Fill,
                SizeMode  = PictureBoxSizeMode.Zoom,
                BackColor = Color.Transparent,
                Visible   = false
            };
            logoPanel.Controls.Add(_logoPictureBox);
            _logoPictureBox.BringToFront();

            var btnUploadLogo = new Button
            {
                Text     = "Upload logo",
                Location = new Point(92, 56),
                Size     = new Size(124, 32)
            };
            StyleGrayBtn(btnUploadLogo);
            btnUploadLogo.Font = new Font("Segoe UI", 8.5f);
            btnUploadLogo.Click += BtnUploadLogo_Click;
            companyCard.Controls.Add(btnUploadLogo);

            companyCard.Controls.Add(new Label
            {
                Text        = "PNG or JPG, shown on labels and reports.",
                Font        = new Font("Segoe UI", 8f),
                ForeColor   = SubtitleColor,
                AutoSize    = true,
                MaximumSize = new Size(companyW - 110, 0),
                Location    = new Point(92, 94),
                BackColor   = Color.Transparent
            });

            // Company name
            companyCard.Controls.Add(new Label
            {
                Text      = "Company name",
                Font      = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(22, 130),
                BackColor = Color.Transparent
            });
            txtCompany = MakeTextBox(companyCard, 22, 154, companyW - 44);
            txtCompany.TextChanged += (s, e) => UpdateSaveButtonState();

            companyCard.Controls.Add(new Label
            {
                Text        = "Appears on printed labels, reports, and exported files.",
                Font        = new Font("Segoe UI", 8.5f),
                ForeColor   = SubtitleColor,
                AutoSize    = true,
                MaximumSize = new Size(companyW - 44, 0),
                Location    = new Point(22, 204),
                BackColor   = Color.Transparent
            });

            // Save / Discard footer bar
            var saveBar = new Panel
            {
                Dock      = DockStyle.Bottom,
                Height    = 54,
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(28, 32, 38) : Color.FromArgb(248, 250, 252)
            };
            saveBar.Paint += (s, e) =>
            {
                using var pen = new Pen(SidebarDivider, 1f);
                e.Graphics.DrawLine(pen, 0, 0, saveBar.Width, 0);
            };
            companyCard.Controls.Add(saveBar);

            _btnSaveGeneral = new Button { Text = "Save changes", Location = new Point(22, 10), Size = new Size(136, 34) };
            StyleGreenBtn(_btnSaveGeneral);
            _btnSaveGeneral.Click += btnSave_Click;
            saveBar.Controls.Add(_btnSaveGeneral);

            _btnDiscardGeneral = new Button { Text = "Discard", Location = new Point(168, 10), Size = new Size(92, 34) };
            StyleGrayBtn(_btnDiscardGeneral);
            _btnDiscardGeneral.Click += btnReset_Click;
            saveBar.Controls.Add(_btnDiscardGeneral);

            _lblSavedPill = new Label
            {
                Text      = "✓ Saved",
                Font      = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.Success,
                AutoSize  = true,
                Location  = new Point(272, 17),
                BackColor = Color.Transparent,
                Visible   = false
            };
            saveBar.Controls.Add(_lblSavedPill);

            // ─── System & Backup card ─────────────────────────────
            var sysCard = new Panel
            {
                Location  = new Point(sysX, topRowY),
                Size      = new Size(sysW, topCardH),
                BackColor = ThemeHelper.CardBg
            };
            ApplyCardStyle(outer, sysCard);
            outer.Controls.Add(sysCard);

            sysCard.Controls.Add(new Label
            {
                Text        = "System & backup",
                UseMnemonic = false,
                Font        = new Font("Segoe UI Semibold", 11f),
                ForeColor   = ThemeHelper.TextPrimary,
                AutoSize    = true,
                Location    = new Point(22, 18),
                BackColor   = Color.Transparent
            });

            _lblConnStatusDot = new Label
            {
                Text      = "● Database connected",
                Font      = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(22, 163, 74),
                AutoSize  = true,
                BackColor = Color.Transparent
            };
            _lblConnStatusDot.Location = new Point(sysW - _lblConnStatusDot.PreferredWidth - 22, 20);
            sysCard.Controls.Add(_lblConnStatusDot);

            // Info rows (left caption, right-aligned value with ellipsis)
            int ry = 54;
            const int valX = 155;
            int valW = sysW - valX - 22;

            Label AddSysRow(string caption, string initialVal, Color? valColor = null)
            {
                sysCard.Controls.Add(new Label
                {
                    Text      = caption,
                    Font      = new Font("Segoe UI", 8.5f),
                    ForeColor = ThemeHelper.TextSecondary,
                    AutoSize  = true,
                    Location  = new Point(22, ry + 2),
                    BackColor = Color.Transparent
                });
                var valLbl = new Label
                {
                    Text         = initialVal,
                    UseMnemonic  = false,
                    Font         = new Font("Segoe UI Semibold", 8.5f),
                    ForeColor    = valColor ?? ThemeHelper.TextPrimary,
                    AutoSize     = false,
                    Location     = new Point(valX, ry),
                    Size         = new Size(valW, 22),
                    TextAlign    = ContentAlignment.MiddleRight,
                    AutoEllipsis = true,
                    BackColor    = Color.Transparent
                };
                sysCard.Controls.Add(valLbl);
                ry += 28;
                return valLbl;
            }

            string appVer = System.Reflection.Assembly.GetExecutingAssembly()
                .GetName().Version?.ToString(3) ?? "1.0.0";
            AddSysRow("Application version", appVer);
            _lblDbValue = AddSysRow("Database", "—");
            _lblLastBackupValue = AddSysRow("Last backup", FormatLastBackup(),
                _lastBackupTime.HasValue ? ThemeHelper.TextPrimary : Color.FromArgb(217, 119, 6));
            _lblRecordCounts = AddSysRow("Records", "Loading...");

            ry += 6;
            sysCard.Controls.Add(new Panel
            {
                Location  = new Point(22, ry),
                Size      = new Size(sysW - 44, 1),
                BackColor = SidebarDivider
            });
            ry += 14;

            var btnBackupNow = new Button
            {
                Text     = "Back up now",
                Location = new Point(22, ry),
                Size     = new Size(136, 36)
            };
            StyleGreenBtn(btnBackupNow);
            btnBackupNow.Click += BtnBackupDb_Click;
            sysCard.Controls.Add(btnBackupNow);

            var btnRestoreFile = new Button
            {
                Text     = "Restore from file",
                Location = new Point(168, ry),
                Size     = new Size(154, 36)
            };
            StyleGrayBtn(btnRestoreFile);
            btnRestoreFile.Click += BtnRestoreDb_Click;
            sysCard.Controls.Add(btnRestoreFile);
            ry += 50;

            sysCard.Controls.Add(new Label
            {
                Text      = "Automatic daily backup",
                Font      = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(22, ry),
                BackColor = Color.Transparent
            });
            sysCard.Controls.Add(new Label
            {
                Text      = "02:00, keep last 7",
                Font      = new Font("Segoe UI", 8f),
                ForeColor = SubtitleColor,
                AutoSize  = true,
                Location  = new Point(22, ry + 19),
                BackColor = Color.Transparent
            });

            _chkAutoDailyBackup = new ToggleSwitch
            {
                Location = new Point(sysW - 68, ry + 4),
                Size     = new Size(46, 24),
                Checked  = false
            };
            _chkAutoDailyBackup.CheckedChanged += (s, e) => UpdateSaveButtonState();
            _settingsToolTip.SetToolTip(_chkAutoDailyBackup, "Toggle automatic daily backup at 02:00 (keeps last 7 backups)");
            sysCard.Controls.Add(_chkAutoDailyBackup);

            // ══════════════════════════════════════════════════════
            //  DANGER ZONE (full-width below both cards)
            // ══════════════════════════════════════════════════════
            int dangerY           = topRowY + topCardH + 22;
            const int dangerW     = companyW + gap + sysW; // 940px
            const int dangerLeftW = 544;
            int dangerRightW      = dangerW - dangerLeftW - 24; // 372px

            var dangerOuter = new Panel
            {
                Location  = new Point(leftX, dangerY),
                Size      = new Size(dangerW, 500),
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(28, 22, 22) : Color.FromArgb(255, 250, 250)
            };
            ApplyCardStyle(outer, dangerOuter, borderColor: Color.FromArgb(254, 202, 202));
            outer.Controls.Add(dangerOuter);

            dangerOuter.Controls.Add(new Label
            {
                Text      = "Danger zone",
                Font      = new Font("Segoe UI Semibold", 11.5f),
                ForeColor = Color.FromArgb(220, 38, 38),
                AutoSize  = true,
                Location  = new Point(22, 18),
                BackColor = Color.Transparent
            });
            dangerOuter.Controls.Add(new Label
            {
                Text      = "Destructive actions. A backup is recommended first.",
                Font      = new Font("Segoe UI", 8.5f),
                ForeColor = SubtitleColor,
                AutoSize  = false,
                Size      = new Size(dangerRightW, 20),
                Location  = new Point(dangerW - dangerRightW - 22, 20),
                TextAlign = ContentAlignment.MiddleRight,
                BackColor = Color.Transparent
            });

            // ── Left side: checkbox grid ──────────────────────────
            dangerOuter.Controls.Add(new Label
            {
                Text      = "Choose what to delete",
                Font      = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(22, 50),
                BackColor = Color.Transparent
            });

            var lnkSelectAll = new Button
            {
                Text      = "Select all",
                Font      = new Font("Segoe UI Semibold", 8f),
                ForeColor = ThemeHelper.Accent,
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(36, 42, 36) : Color.FromArgb(240, 253, 244),
                FlatStyle = FlatStyle.Flat,
                Location  = new Point(dangerLeftW - 160, 44),
                Size      = new Size(86, 28),
                Padding   = new Padding(0),
                Cursor    = Cursors.Hand
            };
            lnkSelectAll.FlatAppearance.BorderSize  = 1;
            lnkSelectAll.FlatAppearance.BorderColor = ThemeHelper.IsDarkMode ? Color.FromArgb(60, 110, 60) : Color.FromArgb(187, 247, 208);
            lnkSelectAll.FlatAppearance.MouseOverBackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(46, 56, 46) : Color.FromArgb(220, 252, 231);
            _settingsToolTip.SetToolTip(lnkSelectAll, "Select all categories for deletion");
            dangerOuter.Controls.Add(lnkSelectAll);

            var lnkClear = new Button
            {
                Text      = "Clear",
                Font      = new Font("Segoe UI Semibold", 8f),
                ForeColor = ThemeHelper.TextSecondary,
                BackColor = ThemeHelper.CardBg,
                FlatStyle = FlatStyle.Flat,
                Location  = new Point(dangerLeftW - 68, 44),
                Size      = new Size(62, 28),
                Padding   = new Padding(0),
                Cursor    = Cursors.Hand
            };
            lnkClear.FlatAppearance.BorderSize  = 1;
            lnkClear.FlatAppearance.BorderColor = ThemeHelper.InputBorder;
            lnkClear.FlatAppearance.MouseOverBackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(50, 54, 62) : Color.FromArgb(241, 245, 249);
            _settingsToolTip.SetToolTip(lnkClear, "Clear all selected categories");
            dangerOuter.Controls.Add(lnkClear);

            int eqCount = 0, empCount = 0, logCount = 0;
            try
            {
                using var db = new InventoryDbContext();
                eqCount  = db.Equipment.Count();
                empCount = db.Employees.Count();
                logCount = db.EquipmentLogs.Count();
            }
            catch { }

            int gx = 22, gy = 78;
            const int cellW = 258, cellH = 74;
            int col = 0;

            CheckBox MakeDangerCheckBox(string title, string subtitle, int count, bool highlight)
            {
                int cx = gx + col * cellW;
                int cardW = cellW - 12;
                int cardH = cellH - 8;

                var itemCard = new Panel
                {
                    Location  = new Point(cx, gy),
                    Size      = new Size(cardW, cardH),
                    BackColor = ThemeHelper.CardBg,
                    Cursor    = Cursors.Hand
                };
                dangerOuter.Controls.Add(itemCard);

                var chk = new CheckBox
                {
                    Text      = "",
                    Location  = new Point(12, (cardH - 16) / 2),
                    Size      = new Size(16, 16),
                    BackColor = Color.Transparent,
                    Cursor    = Cursors.Hand
                };
                itemCard.Controls.Add(chk);

                itemCard.Paint += (s, e) =>
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using var path = RoundedPath(new Rectangle(0, 0, itemCard.Width - 1, itemCard.Height - 1), 8);
                    itemCard.Region = new Region(path);
                    Color borderCol = chk.Checked
                        ? Color.FromArgb(239, 68, 68)
                        : (ThemeHelper.IsDarkMode ? Color.FromArgb(65, 50, 50) : Color.FromArgb(243, 214, 214));
                    using var pen = new Pen(borderCol, chk.Checked ? 1.5f : 1f);
                    e.Graphics.DrawPath(pen, path);
                };

                int badgeReserve = count > 0 ? 48 : 10;
                var lblTitle = new Label
                {
                    Text         = title,
                    UseMnemonic  = false,
                    Font         = ThemeHelper.FontBold,
                    ForeColor    = highlight ? Color.FromArgb(220, 38, 38) : ThemeHelper.TextPrimary,
                    AutoSize     = false,
                    Location     = new Point(34, 7),
                    Size         = new Size(cardW - 34 - badgeReserve, 22),
                    AutoEllipsis = true,
                    BackColor    = Color.Transparent,
                    Cursor       = Cursors.Hand
                };
                itemCard.Controls.Add(lblTitle);

                if (count > 0)
                {
                    var badge = new Label
                    {
                        Text      = count.ToString(),
                        Font      = new Font("Segoe UI", 7.5f, FontStyle.Bold),
                        ForeColor = Color.FromArgb(185, 28, 28),
                        BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(70, 30, 30) : Color.FromArgb(254, 226, 226),
                        AutoSize  = true,
                        Location  = new Point(cardW - 44, 8),
                        Padding   = new Padding(5, 1, 5, 1),
                        Cursor    = Cursors.Hand
                    };
                    itemCard.Controls.Add(badge);
                    badge.Left = cardW - badge.PreferredWidth - 10;
                    badge.Click += (s, e) => chk.Checked = !chk.Checked;
                }

                string fullTip = string.IsNullOrEmpty(subtitle) ? title : $"{title}: {subtitle}";
                _settingsToolTip.SetToolTip(itemCard, fullTip);
                _settingsToolTip.SetToolTip(chk, fullTip);
                _settingsToolTip.SetToolTip(lblTitle, fullTip);

                if (!string.IsNullOrEmpty(subtitle))
                {
                    var lblSub = new Label
                    {
                        Text        = subtitle,
                        UseMnemonic = false,
                        Font        = new Font("Segoe UI", 7.5f),
                        ForeColor   = SubtitleColor,
                        AutoSize    = false,
                        Location    = new Point(34, 28),
                        Size        = new Size(cardW - 42, 32),
                        BackColor   = Color.Transparent,
                        Cursor      = Cursors.Hand
                    };
                    itemCard.Controls.Add(lblSub);
                    _settingsToolTip.SetToolTip(lblSub, fullTip);
                    lblSub.Click += (s, e) => chk.Checked = !chk.Checked;
                }

                itemCard.Click += (s, e) => chk.Checked = !chk.Checked;
                lblTitle.Click += (s, e) => chk.Checked = !chk.Checked;
                chk.CheckedChanged += (s, e) =>
                {
                    itemCard.BackColor = chk.Checked
                        ? (ThemeHelper.IsDarkMode ? Color.FromArgb(55, 28, 28) : Color.FromArgb(254, 242, 242))
                        : ThemeHelper.CardBg;
                    itemCard.Invalidate();
                };

                col++;
                if (col == 2) { col = 0; gy += cellH; }
                return chk;
            }

            _chkDelEquipment    = MakeDangerCheckBox("Equipment",             "Also removes its QR codes, allocations and history", eqCount,  false);
            _chkDelEmployees    = MakeDangerCheckBox("Employees",             "Their allocations become unassigned",                empCount, false);
            _chkDelLocations    = MakeDangerCheckBox("Locations",             "Equipment loses its location",                       0,        false);
            _chkDelAllocations  = MakeDangerCheckBox("Allocations & returns", "All requests, approvals and returns",                0,        false);
            _chkDelTransfers    = MakeDangerCheckBox("Transfers",             "Transfer records only",                              0,        false);
            _chkDelCheckInOut   = MakeDangerCheckBox("Check in/out records",  "Scan history only",                                  0,        false);
            _chkDelMaintenance  = MakeDangerCheckBox("Maintenance records",   "Repair history only",                                0,        false);
            _chkDelLogs         = MakeDangerCheckBox("Logs",                  "Audit trail — cannot be recovered",                  logCount, true);
            _chkDelCategories   = MakeDangerCheckBox("Categories",            "Equipment keeps its category name",                  0,        false);
            _chkDelDeletedItems = MakeDangerCheckBox("Deleted Items",         "Empties the recycle bin",                            0,        false);

            if (col == 1) gy += cellH;

            var allDangerChecks = new[] { _chkDelEquipment, _chkDelEmployees, _chkDelLocations,
                _chkDelAllocations, _chkDelTransfers, _chkDelCheckInOut,
                _chkDelMaintenance, _chkDelLogs, _chkDelCategories, _chkDelDeletedItems };

            lnkSelectAll.Click += (s, e) => { foreach (var c in allDangerChecks) c.Checked = true; };
            lnkClear.Click     += (s, e) => { foreach (var c in allDangerChecks) c.Checked = false; };

            // ── Right side: options panel ─────────────────────────
            int rpX = dangerLeftW + 10;
            int optW = dangerW - rpX - 22;

            var vdivider = new Panel
            {
                Location  = new Point(dangerLeftW, 50),
                Size      = new Size(1, 380),
                BackColor = Color.FromArgb(254, 202, 202)
            };
            dangerOuter.Controls.Add(vdivider);

            dangerOuter.Controls.Add(new Label
            {
                Text      = "Options",
                Font      = new Font("Segoe UI Semibold", 10.5f),
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(rpX, 48),
                BackColor = Color.Transparent
            });

            var backupFirstRow = new Panel
            {
                Location  = new Point(rpX, 78),
                Size      = new Size(optW, 50),
                BackColor = ThemeHelper.CardBg
            };
            backupFirstRow.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = RoundedPath(new Rectangle(0, 0, backupFirstRow.Width - 1, backupFirstRow.Height - 1), 8);
                backupFirstRow.Region = new Region(path);
                using var pen = new Pen(SidebarDivider, 1f);
                e.Graphics.DrawPath(pen, path);
            };
            dangerOuter.Controls.Add(backupFirstRow);

            backupFirstRow.Controls.Add(new Label
            {
                Text      = "Back up first",
                Font      = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(12, 8),
                BackColor = Color.Transparent
            });
            backupFirstRow.Controls.Add(new Label
            {
                Text      = "Saves a restore point before deleting",
                Font      = new Font("Segoe UI", 7.5f),
                ForeColor = SubtitleColor,
                AutoSize  = true,
                Location  = new Point(12, 27),
                BackColor = Color.Transparent
            });

            _chkBackupFirst = new ToggleSwitch
            {
                Location = new Point(optW - 58, 13),
                Size     = new Size(46, 24),
                Checked  = true
            };
            _settingsToolTip.SetToolTip(_chkBackupFirst, "Automatically create a restore point before deleting any data");
            backupFirstRow.Controls.Add(_chkBackupFirst);

            // Segmented slider: Move to Deleted Items | Delete permanently
            int rpy = 138;
            _dangerDeletePermanent = false;
            var segTrack = new Panel
            {
                Location  = new Point(rpX, rpy),
                Size      = new Size(optW, 38),
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(40, 44, 52) : Color.FromArgb(241, 245, 249),
                Padding   = new Padding(3)
            };
            segTrack.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = RoundedPath(new Rectangle(0, 0, segTrack.Width - 1, segTrack.Height - 1), 8);
                segTrack.Region = new Region(path);
                using var pen = new Pen(SidebarDivider, 1f);
                e.Graphics.DrawPath(pen, path);
            };
            dangerOuter.Controls.Add(segTrack);

            int segW = (optW - 8) / 2;
            var btnSegMove = new Button
            {
                Text      = "Move to Deleted Items",
                Location  = new Point(3, 3),
                Size      = new Size(segW, 32),
                FlatStyle = FlatStyle.Flat,
                Font      = new Font("Segoe UI Semibold", 8.25f),
                Cursor    = Cursors.Hand
            };
            btnSegMove.FlatAppearance.BorderSize = 0;
            _settingsToolTip.SetToolTip(btnSegMove, "Soft-delete supported items (Equipment, Employees) so they can be restored from Deleted Items");
            segTrack.Controls.Add(btnSegMove);

            var btnSegPerm = new Button
            {
                Text      = "Delete permanently",
                Location  = new Point(segW + 5, 3),
                Size      = new Size(optW - segW - 8, 32),
                FlatStyle = FlatStyle.Flat,
                Font      = new Font("Segoe UI", 8.25f),
                Cursor    = Cursors.Hand
            };
            btnSegPerm.FlatAppearance.BorderSize = 0;
            _settingsToolTip.SetToolTip(btnSegPerm, "Permanently erase selected records from the database (cannot be undone)");
            segTrack.Controls.Add(btnSegPerm);

            rpy += 44;
            var lblModeNote = new Label
            {
                Text      = "Recoverable for 30 days. Logs and Deleted Items are always permanent.",
                Font      = new Font("Segoe UI", 8f),
                ForeColor = SubtitleColor,
                AutoSize  = false,
                Size      = new Size(optW, 32),
                Location  = new Point(rpX, rpy),
                BackColor = Color.Transparent
            };
            _settingsToolTip.SetToolTip(lblModeNote, lblModeNote.Text);
            dangerOuter.Controls.Add(lblModeNote);

            void UpdateDeleteModeSlider()
            {
                if (!_dangerDeletePermanent)
                {
                    btnSegMove.BackColor = ThemeHelper.CardBg;
                    btnSegMove.ForeColor = ThemeHelper.TextPrimary;
                    btnSegMove.Font      = new Font("Segoe UI Semibold", 8.25f);
                    btnSegPerm.BackColor = Color.Transparent;
                    btnSegPerm.ForeColor = ThemeHelper.TextSecondary;
                    btnSegPerm.Font      = new Font("Segoe UI", 8.25f);
                    lblModeNote.Text     = "Recoverable for 30 days. Logs and Deleted Items are always permanent.";
                    if (_btnDeleteSelected != null) _btnDeleteSelected.Text = "Move selected to Deleted Items...";
                }
                else
                {
                    btnSegMove.BackColor = Color.Transparent;
                    btnSegMove.ForeColor = ThemeHelper.TextSecondary;
                    btnSegMove.Font      = new Font("Segoe UI", 8.25f);
                    btnSegPerm.BackColor = ThemeHelper.Danger;
                    btnSegPerm.ForeColor = Color.White;
                    btnSegPerm.Font      = new Font("Segoe UI Semibold", 8.25f);
                    lblModeNote.Text     = "Permanent erasure: selected records will be wiped immediately and cannot be recovered.";
                    if (_btnDeleteSelected != null) _btnDeleteSelected.Text = "Delete selected permanently...";
                }
                _settingsToolTip.SetToolTip(lblModeNote, lblModeNote.Text);
            }

            btnSegMove.Click += (s, e) => { _dangerDeletePermanent = false; UpdateDeleteModeSlider(); };
            btnSegPerm.Click += (s, e) => { _dangerDeletePermanent = true;  UpdateDeleteModeSlider(); };
            UpdateDeleteModeSlider();

            rpy += 38;

            _lblDangerPreview = new Label
            {
                Text      = "No items selected",
                Font      = new Font("Segoe UI", 8.5f),
                ForeColor = SubtitleColor,
                Location  = new Point(rpX, rpy),
                Size      = new Size(optW, 44),
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(40, 32, 32) : Color.FromArgb(255, 247, 237),
                Padding   = new Padding(10, 6, 10, 6)
            };
            _lblDangerPreview.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = RoundedPath(new Rectangle(0, 0, _lblDangerPreview.Width - 1, _lblDangerPreview.Height - 1), 6);
                _lblDangerPreview.Region = new Region(path);
                using var pen = new Pen(Color.FromArgb(254, 215, 170), 1f);
                e.Graphics.DrawPath(pen, path);
            };
            dangerOuter.Controls.Add(_lblDangerPreview);
            rpy += 54;

            foreach (var c in allDangerChecks)
                c.CheckedChanged += (s, e) => RefreshDangerPreview();

            dangerOuter.Controls.Add(new Label
            {
                Text      = "Type CONFIRM",
                Font      = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(rpX, rpy),
                BackColor = Color.Transparent
            });
            rpy += 20;
            _txtDangerConfirm = MakeTextBox(dangerOuter, rpX, rpy, optW, "CONFIRM");
            rpy += 48;

            dangerOuter.Controls.Add(new Label
            {
                Text      = "Your password",
                Font      = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(rpX, rpy),
                BackColor = Color.Transparent
            });
            rpy += 20;
            _txtDangerPassword = MakeTextBox(dangerOuter, rpX, rpy, optW, "••••••••");
            _txtDangerPassword.UseSystemPasswordChar = true;
            rpy += 50;

            _btnDeleteSelected = new Button
            {
                Text     = "Delete selected...",
                Location = new Point(rpX, rpy),
                Size     = new Size(optW, 38)
            };
            StyleRedBtn(_btnDeleteSelected);
            _btnDeleteSelected.Click += BtnDeleteSelected_Click;
            dangerOuter.Controls.Add(_btnDeleteSelected);

            int dangerH = Math.Max(rpy + 56, gy + 20);
            dangerOuter.Height = dangerH;
            vdivider.Height = dangerH - 70;

            // ── Reset application footer ──────────────────────────
            int resetY = dangerY + dangerH + 20;
            var resetRow = new Panel
            {
                Location  = new Point(leftX, resetY),
                Size      = new Size(dangerW, 64),
                BackColor = ThemeHelper.CardBg
            };
            ApplyCardStyle(outer, resetRow);
            outer.Controls.Add(resetRow);

            resetRow.Controls.Add(new Label
            {
                Text      = "Reset application",
                Font      = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize  = true,
                Location  = new Point(22, 12),
                BackColor = Color.Transparent
            });
            resetRow.Controls.Add(new Label
            {
                Text      = "Restores factory defaults, including users and settings.",
                Font      = new Font("Segoe UI", 8.5f),
                ForeColor = SubtitleColor,
                AutoSize  = true,
                Location  = new Point(22, 34),
                BackColor = Color.Transparent
            });

            var btnResetApp = new Button
            {
                Text     = "Reset application...",
                Location = new Point(dangerW - 214, 14),
                Size     = new Size(192, 36),
                Padding  = new Padding(0)
            };
            StyleDangerOutlineBtn(btnResetApp);
            btnResetApp.Click += BtnResetAppData_Click;
            resetRow.Controls.Add(btnResetApp);

            outer.AutoScrollMinSize = new Size(0, resetY + 86);

            return outer;
        }

        // ── Danger zone helpers ───────────────────────────────────────────
        private void RefreshDangerPreview()
        {
            var selected = new List<string>();
            if (_chkDelEquipment?.Checked == true)    selected.Add("Equipment");
            if (_chkDelEmployees?.Checked == true)    selected.Add("Employees");
            if (_chkDelLocations?.Checked == true)    selected.Add("Locations");
            if (_chkDelAllocations?.Checked == true)  selected.Add("Allocations");
            if (_chkDelTransfers?.Checked == true)    selected.Add("Transfers");
            if (_chkDelCheckInOut?.Checked == true)   selected.Add("Check in/out");
            if (_chkDelMaintenance?.Checked == true)  selected.Add("Maintenance");
            if (_chkDelLogs?.Checked == true)         selected.Add("Logs");
            if (_chkDelCategories?.Checked == true)   selected.Add("Categories");
            if (_chkDelDeletedItems?.Checked == true) selected.Add("Deleted Items");

            if (_lblDangerPreview == null) return;

            if (selected.Count == 0)
            {
                _lblDangerPreview.Text      = "No items selected";
                _lblDangerPreview.ForeColor = SubtitleColor;
            }
            else
            {
                _lblDangerPreview.Text = $"{selected.Count} selected: {string.Join(", ", selected)}";
                bool hasLogs = _chkDelLogs?.Checked == true;
                _lblDangerPreview.ForeColor = hasLogs
                    ? Color.FromArgb(185, 28, 28)
                    : Color.FromArgb(146, 64, 14);
            }
            _settingsToolTip.SetToolTip(_lblDangerPreview, _lblDangerPreview.Text);
        }

        private void BtnUploadLogo_Click(object? sender, EventArgs e)
        {
            using var ofd = new OpenFileDialog
            {
                Title  = "Select Company Logo",
                Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.gif|PNG|*.png|JPG|*.jpg;*.jpeg"
            };
            if (ofd.ShowDialog() != DialogResult.OK) return;
            try
            {
                var img = Image.FromFile(ofd.FileName);
                _logoPictureBox.Image   = img;
                _logoPictureBox.Visible = true;
                _lblLogoInitial.Visible = false;

                using var ms = new MemoryStream();
                img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                _pendingLogoBase64 = Convert.ToBase64String(ms.ToArray());
                UpdateSaveButtonState();
            }
            catch (Exception ex)
            {
                ShowSettingsToast("Could not load image: " + ex.Message, ToastType.Error);
            }
        }

        private void BtnDeleteSelected_Click(object? sender, EventArgs e)
        {
            ExecuteDangerZoneDelete(permanent: _dangerDeletePermanent);
        }

        private void ExecuteDangerZoneDelete(bool permanent)
        {
            var selected = new List<(string Name, CheckBox Chk)>
            {
                ("Equipment",          _chkDelEquipment),
                ("Employees",          _chkDelEmployees),
                ("Locations",          _chkDelLocations),
                ("Allocations",        _chkDelAllocations),
                ("Transfers",          _chkDelTransfers),
                ("Check in/out",       _chkDelCheckInOut),
                ("Maintenance",        _chkDelMaintenance),
                ("Logs",               _chkDelLogs),
                ("Categories",         _chkDelCategories),
                ("Deleted Items",      _chkDelDeletedItems),
            }.Where(x => x.Chk?.Checked == true).ToList();

            if (selected.Count == 0)
            {
                ShowSettingsToast("No categories selected.", ToastType.Warning);
                return;
            }

            // Validate CONFIRM
            if (_txtDangerConfirm?.Text?.Trim() != "CONFIRM")
            {
                ShowSettingsToast("Type CONFIRM in the confirmation box to proceed.", ToastType.Warning);
                return;
            }

            // Validate password
            string enteredPwd = _txtDangerPassword?.Text ?? "";
            if (string.IsNullOrWhiteSpace(enteredPwd))
            {
                ShowSettingsToast("Enter your password to confirm.", ToastType.Warning);
                return;
            }
            if (!AuthService.VerifyCurrentPassword(enteredPwd))
            {
                ShowSettingsToast("Incorrect password.", ToastType.Error);
                return;
            }

            string action = permanent ? "permanently deleted" : "moved to Deleted Items";
            var names = string.Join(", ", selected.Select(x => x.Name));
            if (!ShowTypedConfirm(
                $"The following data will be {action}:\n{names}\n\nThis cannot be undone. Continue?",
                "CONFIRM")) return;

            // Optionally backup first
            if (_chkBackupFirst?.Checked == true)
                PerformAutomaticPreResetBackup();

            var errors = new List<string>();
            var counts = new Dictionary<string, int>();

            try
            {
                using var db = new InventoryDbContext();
                using var tx = db.Database.BeginTransaction();
                try
                {
                    if (_chkDelLogs?.Checked == true)
                    {
                        var eqLogRows = db.EquipmentLogs.ToList();
                        int empLogCount = 0;
                        try
                        {
                            var empLogRows = db.EmployeeLogs.ToList();
                            empLogCount = empLogRows.Count;
                            db.EmployeeLogs.RemoveRange(empLogRows);
                        }
                        catch { }
                        counts["Logs"] = eqLogRows.Count + empLogCount;
                        db.EquipmentLogs.RemoveRange(eqLogRows);
                        db.SaveChanges();
                    }
                    if (_chkDelTransfers?.Checked == true)
                    {
                        var rows = db.EquipmentLocationHistories.ToList();
                        counts["Transfers"] = rows.Count;
                        db.EquipmentLocationHistories.RemoveRange(rows);
                        db.SaveChanges();
                    }
                    if (_chkDelCheckInOut?.Checked == true)
                    {
                        var rows = db.Transactions.ToList();
                        counts["Check in/out"] = rows.Count;
                        db.Transactions.RemoveRange(rows);
                        db.SaveChanges();
                    }
                    if (_chkDelMaintenance?.Checked == true)
                    {
                        var rows = db.MaintenanceRecords.ToList();
                        counts["Maintenance"] = rows.Count;
                        db.MaintenanceRecords.RemoveRange(rows);
                        db.SaveChanges();
                    }
                    if (_chkDelAllocations?.Checked == true)
                    {
                        var rows = db.Allocations.ToList();
                        counts["Allocations"] = rows.Count;
                        db.Allocations.RemoveRange(rows);
                        db.SaveChanges();
                    }
                    if (_chkDelEquipment?.Checked == true)
                    {
                        if (permanent)
                        {
                            // Remove dependent rows first so FK constraints never fail when only Equipment is selected
                            if (_chkDelLogs?.Checked != true)
                            {
                                db.EquipmentLogs.RemoveRange(db.EquipmentLogs.ToList());
                                db.SaveChanges();
                            }
                            if (_chkDelTransfers?.Checked != true)
                            {
                                db.EquipmentLocationHistories.RemoveRange(db.EquipmentLocationHistories.ToList());
                                db.SaveChanges();
                            }
                            if (_chkDelMaintenance?.Checked != true)
                            {
                                db.MaintenanceRecords.RemoveRange(db.MaintenanceRecords.ToList());
                                db.SaveChanges();
                            }
                            if (_chkDelCheckInOut?.Checked != true)
                            {
                                db.Transactions.RemoveRange(db.Transactions.ToList());
                                db.SaveChanges();
                            }
                            if (_chkDelAllocations?.Checked != true)
                            {
                                db.Allocations.RemoveRange(db.Allocations.ToList());
                                db.SaveChanges();
                            }

                            var rows = db.Equipment.ToList();
                            counts["Equipment"] = rows.Count;
                            db.Equipment.RemoveRange(rows);
                        }
                        else
                        {
                            var rows = db.Equipment.Where(eq => !eq.IsDeleted).ToList();
                            foreach (var eq in rows)
                            {
                                eq.IsDeleted = true;
                            }
                            counts["Equipment"] = rows.Count;
                        }
                        db.SaveChanges();
                    }
                    else if (_chkDelDeletedItems?.Checked == true)
                    {
                        var deletedEqIds = db.Equipment.Where(eq => eq.IsDeleted).Select(eq => eq.Id).ToList();
                        if (deletedEqIds.Count > 0)
                        {
                            db.EquipmentLogs.RemoveRange(db.EquipmentLogs.Where(l => l.EquipmentId.HasValue && deletedEqIds.Contains(l.EquipmentId.Value)).ToList());
                            db.EquipmentLocationHistories.RemoveRange(db.EquipmentLocationHistories.Where(h => deletedEqIds.Contains(h.EquipmentId)).ToList());
                            db.MaintenanceRecords.RemoveRange(db.MaintenanceRecords.Where(m => deletedEqIds.Contains(m.EquipmentId)).ToList());
                            db.Transactions.RemoveRange(db.Transactions.Where(t => deletedEqIds.Contains(t.EquipmentId)).ToList());
                            db.Allocations.RemoveRange(db.Allocations.Where(a => deletedEqIds.Contains(a.EquipmentId)).ToList());
                            db.SaveChanges();
                        }
                        var rows = db.Equipment.Where(eq => eq.IsDeleted).ToList();
                        counts["Deleted Items"] = rows.Count;
                        db.Equipment.RemoveRange(rows);
                        db.SaveChanges();
                    }
                    if (_chkDelEmployees?.Checked == true)
                    {
                        // Also delete Employee History (employee_logs) and employee entries in Logs screen (equipment_logs)
                        try
                        {
                            var empHistory = db.EmployeeLogs.ToList();
                            if (empHistory.Count > 0)
                            {
                                db.EmployeeLogs.RemoveRange(empHistory);
                                counts["Employee History"] = empHistory.Count;
                            }
                        }
                        catch { }

                        var empScreenLogs = db.EquipmentLogs
                            .Where(l => l.ActionType != null && l.ActionType.StartsWith("employee_"))
                            .ToList();
                        if (empScreenLogs.Count > 0)
                        {
                            db.EquipmentLogs.RemoveRange(empScreenLogs);
                            counts["Employee Logs"] = empScreenLogs.Count;
                        }

                        if (permanent)
                        {
                            // Unassign allocations referencing employees if Allocations wasn't also deleted
                            if (_chkDelAllocations?.Checked != true)
                            {
                                var empAllocs = db.Allocations.Where(a => a.EmployeeId != null).ToList();
                                foreach (var a in empAllocs) a.EmployeeId = null;
                            }
                            var rows = db.Employees.ToList();
                            counts["Employees"] = rows.Count;
                            db.Employees.RemoveRange(rows);
                        }
                        else
                        {
                            var rows = db.Employees.Where(emp => emp.IsActive).ToList();
                            foreach (var emp in rows) emp.IsActive = false;
                            counts["Employees"] = rows.Count;
                        }
                        db.SaveChanges();
                    }
                    if (_chkDelLocations?.Checked == true)
                    {
                        // Clear non-nullable and nullable FKs referencing Locations so delete succeeds cleanly
                        if (_chkDelTransfers?.Checked != true)
                        {
                            db.EquipmentLocationHistories.RemoveRange(db.EquipmentLocationHistories.ToList());
                            db.SaveChanges();
                        }
                        foreach (var emp in db.Employees.Where(emp => emp.DefaultLocationId != null).ToList())
                            emp.DefaultLocationId = null;
                        foreach (var alloc in db.Allocations.Where(a => a.LocationId != null).ToList())
                            alloc.LocationId = null;
                        db.SaveChanges();

                        var rows = db.Locations.ToList();
                        counts["Locations"] = rows.Count;
                        db.Locations.RemoveRange(rows);
                        db.SaveChanges();
                    }
                    if (_chkDelCategories?.Checked == true)
                    {
                        var rows = db.Categories.ToList();
                        counts["Categories"] = rows.Count;
                        db.Categories.RemoveRange(rows);
                        db.SaveChanges();
                    }

                    tx.Commit();
                }
                catch (Exception ex)
                {
                    try { tx.Rollback(); } catch { }
                    errors.Add("Rolled back: " + (ex.InnerException?.Message ?? ex.Message));
                }
            }
            catch (Exception ex) { errors.Add(ex.Message); }

            string auditDetails = $"By: {AuthService.CurrentUsername} • " +
                string.Join(", ", counts.Select(kv => $"{kv.Key}: {kv.Value}")) +
                $" • {DateTime.Now:dd MMM yyyy HH:mm}";
            WriteSettingsDeletionAuditLog($"DANGER ZONE: {action}", auditDetails);
            SecurityAuditLogger.Log($"Danger Zone Delete ({action})", auditDetails);

            var summary = $"Done. Deleted: {string.Join(", ", counts.Select(kv => $"{kv.Key} ({kv.Value})"))}";
            if (errors.Count > 0) summary += "\nErrors: " + string.Join("; ", errors);

            ShowSettingsToast(summary, errors.Count > 0 ? ToastType.Warning : ToastType.Success, SettingsToastIntent.Delete);

            // Reset checkboxes + confirm fields
            foreach (var c in new[] { _chkDelEquipment, _chkDelEmployees, _chkDelLocations,
                _chkDelAllocations, _chkDelTransfers, _chkDelCheckInOut,
                _chkDelMaintenance, _chkDelLogs, _chkDelCategories, _chkDelDeletedItems })
                if (c != null) c.Checked = false;
            if (_txtDangerConfirm  != null) _txtDangerConfirm.Text  = "";
            if (_txtDangerPassword != null) _txtDangerPassword.Text = "";

            LoadSettings();
            LoadCategories();
        }

        private static Label MakeSysInfoLabel(string caption, string value, int x, int y, int width = 180, bool hideValue = false)
        {
            var lbl = new Label
            {
                Text = caption,
                Font = ThemeHelper.FontSmall,
                ForeColor = ThemeHelper.TextSecondary,
                AutoSize = true,
                Location = new Point(x, y),
                BackColor = Color.Transparent
            };
            if (!hideValue)
            {
                var container = new Panel { Location = new Point(x, y), Size = new Size(width, 34), BackColor = Color.Transparent };
                lbl.Location = new Point(0, 0);
                container.Controls.Add(lbl);
                var valLbl = new Label
                {
                    Text = value,
                    Font = ThemeHelper.FontDefault,
                    ForeColor = ThemeHelper.TextPrimary,
                    AutoSize = true,
                    Location = new Point(0, 16),
                    BackColor = Color.Transparent
                };
                container.Controls.Add(valLbl);
                return CreateWrapperLabel(container);
            }
            return lbl;
        }

        // Small helper: some sysinfo rows need a caption label + separate updatable value label
        private static Label CreateWrapperLabel(Panel container)
        {
            // Returning a zero-size invisible label just so callers can add "container" via
            // sysCard.Controls.Add — simplified by directly adding container instead below.
            var placeholder = new Label { Visible = false, Size = Size.Empty };
            container.Tag = placeholder;
            return placeholder;
        }

        private static Label MakeSysInfoValueLabel(string value, int x, int y, int width)
        {
            return new Label
            {
                Text = value,
                Font = ThemeHelper.FontDefault,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = false,
                Size = new Size(width, 18),
                Location = new Point(x, y + 16),
                BackColor = Color.Transparent
            };
        }

        private void UpdateSaveButtonState()
        {
            if (txtCompany == null) return;
            bool nameDirty = txtCompany.Text.Trim() != _originalCompanyName;
            bool logoDirty = _pendingLogoBase64 != null && _pendingLogoBase64 != _originalLogoBase64;
            bool backupDirty = _chkAutoDailyBackup != null && _chkAutoDailyBackup.Checked != _originalAutoDailyBackup;
            bool dirty = nameDirty || logoDirty || backupDirty;

            if (_btnSaveGeneral != null) _btnSaveGeneral.Enabled = dirty;
            if (_btnDiscardGeneral != null) _btnDiscardGeneral.Enabled = dirty;
            if (dirty && _lblSavedPill != null) _lblSavedPill.Visible = false;

            // Update letter avatar initial when no custom logo is loaded
            if (_lblLogoInitial != null && (_logoPictureBox == null || !_logoPictureBox.Visible))
            {
                string t = txtCompany.Text.Trim();
                _lblLogoInitial.Text = t.Length > 0 ? char.ToUpperInvariant(t[0]).ToString() : "A";
            }
        }

        private string FormatLastBackup() =>
            _lastBackupTime.HasValue ? _lastBackupTime.Value.ToString("MMM dd, yyyy · h:mm tt") : "Never";

        private void LoadLastBackupTime()
        {
            try
            {
                if (File.Exists(BackupInfoPath))
                {
                    var text = File.ReadAllText(BackupInfoPath);
                    if (DateTime.TryParse(text, out var dt)) _lastBackupTime = dt;
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "SettingsForm.LoadLastBackupTime");
            }
        }

        private void SaveLastBackupTimeNow()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(BackupInfoPath)!);
                File.WriteAllText(BackupInfoPath, DateTime.Now.ToString("o"));
                _lastBackupTime = DateTime.Now;
                if (_lblLastBackupValue != null)
                    _lblLastBackupValue.Text = FormatLastBackup();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "SettingsForm.SaveLastBackupTimeNow");
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  BACKUP / RESTORE  (MySQL via mysqldump / mysql CLI)
        // ══════════════════════════════════════════════════════════════
        private string? LocateMySqlTool(string exeName, bool promptIfMissing = true)
        {
            if (exeName == "mysqldump.exe" && _mysqldumpPath != null && File.Exists(_mysqldumpPath))
                return _mysqldumpPath;
            if (exeName == "mysql.exe" && _mysqlPath != null && File.Exists(_mysqlPath))
                return _mysqlPath;

            try
            {
                if (File.Exists(MysqlToolsConfigPath))
                {
                    foreach (var line in File.ReadAllLines(MysqlToolsConfigPath))
                    {
                        if (line.EndsWith(exeName, StringComparison.OrdinalIgnoreCase) && File.Exists(line))
                        {
                            CacheToolPath(exeName, line);
                            return line;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "SettingsForm.LocateMySqlTool (Config read)");
            }

            string[] commonDirs =
            {
                @"C:\xampp\mysql\bin",
                @"C:\Program Files\MySQL\MySQL Server 8.0\bin",
                @"C:\Program Files\MySQL\MySQL Server 8.4\bin",
                @"C:\wamp64\bin\mysql\mysql8.0.31\bin",
            };
            foreach (var dir in commonDirs)
            {
                var candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                {
                    CacheToolPath(exeName, candidate);
                    return candidate;
                }
            }

            if (!promptIfMissing) return null;

            using var ofd = new OpenFileDialog
            {
                Title = $"Locate {exeName}",
                Filter = "Executable|*.exe"
            };
            if (ofd.ShowDialog() == DialogResult.OK && Path.GetFileName(ofd.FileName)
                    .Equals(exeName, StringComparison.OrdinalIgnoreCase))
            {
                CacheToolPath(exeName, ofd.FileName);
                return ofd.FileName;
            }

            return null;
        }

        private void CacheToolPath(string exeName, string fullPath)
        {
            if (exeName == "mysqldump.exe") _mysqldumpPath = fullPath;
            if (exeName == "mysql.exe") _mysqlPath = fullPath;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(MysqlToolsConfigPath)!);
                var lines = File.Exists(MysqlToolsConfigPath)
                    ? File.ReadAllLines(MysqlToolsConfigPath).Where(l => !l.EndsWith(exeName, StringComparison.OrdinalIgnoreCase)).ToList()
                    : new List<string>();
                lines.Add(fullPath);
                File.WriteAllLines(MysqlToolsConfigPath, lines);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "SettingsForm.CacheToolPath");
            }
        }
        private (string host, string db, string user, string pass)? PromptDbCredentials()
        {
            using var frm = new Form
            {
                Text = "Database Credentials",
                Size = new Size(360, 300),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent,
                BackColor = ThemeHelper.CardBg
            };

            int y = 20;
            var txtHost = MakeCredField(frm, "Host", _current?.DbServer ?? "localhost", ref y);
            var txtDb = MakeCredField(frm, "Database", _current?.DbName ?? "inventory_management", ref y);
            var txtUser = MakeCredField(frm, "Username", "root", ref y);
            var txtPass = MakeCredField(frm, "Password", "", ref y);
            txtPass.UseSystemPasswordChar = true;

            var btnOk = new Button
            {
                Text = "Continue",
                Location = new Point(60, y + 10),
                Size = new Size(110, 32)
            };
            StyleGreenBtn(btnOk);
            btnOk.Click += (s, e) => frm.DialogResult = DialogResult.OK;
            frm.Controls.Add(btnOk);

            var btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(180, y + 10),
                Size = new Size(90, 32)
            };
            StyleGrayBtn(btnCancel);
            btnCancel.Click += (s, e) => frm.DialogResult = DialogResult.Cancel;
            frm.Controls.Add(btnCancel);

            frm.AcceptButton = btnOk;
            frm.CancelButton = btnCancel;
            frm.ClientSize = new Size(340, y + 60);

            if (frm.ShowDialog() != DialogResult.OK) return null;
            return (txtHost.Text.Trim(), txtDb.Text.Trim(), txtUser.Text.Trim(), txtPass.Text);
        }

        private static TextBox MakeCredField(Form frm, string label, string defaultVal, ref int y)
        {
            frm.Controls.Add(new Label
            {
                Text = label,
                Location = new Point(20, y),
                AutoSize = true,
                Font = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary
            });
            y += 20;
            var txt = new TextBox { Location = new Point(20, y), Size = new Size(300, 26), Text = defaultVal };
            ThemeHelper.StyleTextBox(txt);
            frm.Controls.Add(txt);
            y += 36;
            return txt;
        }

        private static string CreateTempMySqlConfigFile(string host, int port, string user, string password)
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"mysql_opt_{Guid.NewGuid():N}.cnf");
            string content = $"[client]\r\nhost=\"{host}\"\r\nport={port}\r\nuser=\"{user}\"\r\npassword=\"{password}\"\r\n";
            File.WriteAllText(tempFile, content);
            return tempFile;
        }

        private void BtnBackupDb_Click(object? sender, EventArgs e)
        {
            using var sfd = new SaveFileDialog
            {
                Filter = "SQL Files|*.sql",
                Title = "Save Database Backup",
                FileName = $"assetpilot_backup_{DateTime.Now:yyyyMMdd_HHmm}.sql"
            };
            if (sfd.ShowDialog() != DialogResult.OK) return;

            var creds = PromptDbCredentials();
            if (creds == null) return;
            var (host, db, user, pass) = creds.Value;

            string? cnfFile = null;
            try
            {
                cnfFile = CreateTempMySqlConfigFile(host, 3306, user, pass);
                var psi = new ProcessStartInfo
                {
                    FileName = LocateMySqlTool("mysqldump.exe") ?? "mysqldump",
                    Arguments = $"--defaults-extra-file=\"{cnfFile}\" {db}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi)!;
                string output = proc.StandardOutput.ReadToEnd();
                string errors = proc.StandardError.ReadToEnd();
                proc.WaitForExit();

                if (proc.ExitCode == 0 && output.Length > 0)
                {
                    File.WriteAllText(sfd.FileName, output);
                    SaveLastBackupTimeNow();
                    ShowSettingsToast("Backup completed successfully.");

                }
                else
                {
                    ShowSettingsToast("mysqldump did not complete successfully:\n\n" + errors, ToastType.Error);

                }
            }
            catch (Exception ex)
            {
                ShowSettingsToast("Backup failed: " + ex.Message + "\n\nMake sure mysqldump.exe is installed and available on your system PATH (it ships with MySQL Server / XAMPP under the bin folder).", ToastType.Error);

            }
            finally
            {
                if (cnfFile != null && File.Exists(cnfFile))
                    try { File.Delete(cnfFile); } catch { }
            }
        }

        private void BtnRestoreDb_Click(object? sender, EventArgs e)
        {
            using var ofd = new OpenFileDialog { Filter = "SQL Files|*.sql", Title = "Select Backup File" };
            if (ofd.ShowDialog() != DialogResult.OK) return;

            if (MessageBox.Show(
                "Restoring will OVERWRITE existing data in the target database with the contents " +
                "of this backup file. This cannot be undone. Continue?",
                "Confirm Restore", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            var creds = PromptDbCredentials();
            if (creds == null) return;
            var (host, db, user, pass) = creds.Value;

            string? cnfFile = null;
            try
            {
                cnfFile = CreateTempMySqlConfigFile(host, 3306, user, pass);
                var psi = new ProcessStartInfo
                {
                    FileName = LocateMySqlTool("mysql.exe") ?? "mysql",
                    Arguments = $"--defaults-extra-file=\"{cnfFile}\" {db}",
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi)!;
                string sqlText = File.ReadAllText(ofd.FileName);
                proc.StandardInput.Write(sqlText);
                proc.StandardInput.Close();
                string errors = proc.StandardError.ReadToEnd();
                proc.WaitForExit();

                if (proc.ExitCode == 0)
                {
                    ShowSettingsToast("Database restored successfully. Please restart the application.");

                }
                else
                {
                    ShowSettingsToast("mysql restore failed:\n\n" + errors, ToastType.Error);

                }
            }
            catch (Exception ex)
            {
                ShowSettingsToast("Restore failed: " + ex.Message, ToastType.Error);

            }
            finally
            {
                if (cnfFile != null && File.Exists(cnfFile))
                    try { File.Delete(cnfFile); } catch { }
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  DANGER ZONE
        // ══════════════════════════════════════════════════════════════
        private void BtnClearLogs_Click(object? sender, EventArgs e)
        {
            if (MessageBox.Show(
                "This will permanently delete ALL entries in the activity log. This cannot be undone.\n\n" +
                "Note: this action will be recorded in a separate, non-deletable security audit log (who did it, when).",
                "Confirm Clear Logs", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            try
            {
                int deletedCount;
                using (var db = new InventoryDbContext())
                {
                    var logs = db.EquipmentLogs.ToList();
                    deletedCount = logs.Count;
                    db.EquipmentLogs.RemoveRange(logs);
                    db.SaveChanges();
                }

                SecurityAuditLogger.Log("Cleared all activity logs", $"{deletedCount} entries deleted");

                // Write permanent, non-deletable red-highlighted audit entry AFTER the bulk delete
                string auditDetails = $"Performed by: {AuthService.CurrentUsername} • {deletedCount} log entries permanently deleted • {DateTime.Now:dd MMM yyyy HH:mm}";
                WriteSettingsDeletionAuditLog("SETTINGS: All Activity Logs Cleared", auditDetails);

                ShowSettingsToast($"{deletedCount} log entries deleted.", ToastType.Success, SettingsToastIntent.Delete);
            }
            catch (Exception ex)
            {
                ShowSettingsToast("Could not clear logs: " + ex.Message, ToastType.Error, SettingsToastIntent.Delete);
            }
        }

        private string? PerformAutomaticPreResetBackup()
        {
            try
            {
                var settings = DbConnectionSettingsService.Load();
                string plainPassword = DbConnectionSettingsService.DecryptPassword(settings);
                string host = settings.Server;
                string dbName = settings.Database;
                string user = settings.Username;

                string backupDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AssetPilot", "Backups");
                Directory.CreateDirectory(backupDir);
                string backupPath = Path.Combine(backupDir, $"pre_reset_backup_{DateTime.Now:yyyyMMdd_HHmmss}.sql");

                string? tool = LocateMySqlTool("mysqldump.exe", promptIfMissing: false);
                if (!string.IsNullOrWhiteSpace(tool))
                {
                    string? cnfFile = null;
                    try
                    {
                        cnfFile = CreateTempMySqlConfigFile(host, settings.Port, user, plainPassword);
                        var psi = new ProcessStartInfo
                        {
                            FileName = tool,
                            Arguments = $"--defaults-extra-file=\"{cnfFile}\" {dbName}",
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };

                        using var proc = Process.Start(psi);
                        if (proc != null)
                        {
                            string output = proc.StandardOutput.ReadToEnd();
                            proc.WaitForExit();
                            if (proc.ExitCode == 0 && output.Length > 0)
                            {
                                File.WriteAllText(backupPath, output);
                                SaveLastBackupTimeNow();
                                SecurityAuditLogger.Log("Automatic Pre-Reset Safety Backup (SQL)", $"Saved to {backupPath}");
                                return backupPath;
                            }
                        }
                    }
                    catch { /* fall back to JSON snapshot below */ }
                    finally
                    {
                        if (cnfFile != null && File.Exists(cnfFile))
                            try { File.Delete(cnfFile); } catch { }
                    }
                }

                // ── Fallback: If mysqldump is unavailable or failed, create an EF Core JSON snapshot ──
                using var db = new InventoryDbContext();
                List<EmployeeLog> empLogs = new();
                try { empLogs = db.EmployeeLogs.AsNoTracking().ToList(); } catch { }
                var snapshot = new
                {
                    ExportedAt = DateTime.UtcNow,
                    ExportedBy = AuthService.CurrentUsername,
                    Equipment = db.Equipment.AsNoTracking().ToList(),
                    Allocations = db.Allocations.AsNoTracking().ToList(),
                    Transactions = db.Transactions.AsNoTracking().ToList(),
                    Employees = db.Employees.AsNoTracking().ToList(),
                    Locations = db.Locations.AsNoTracking().ToList(),
                    Categories = db.Categories.AsNoTracking().ToList(),
                    MaintenanceRecords = db.MaintenanceRecords.AsNoTracking().ToList(),
                    EquipmentLogs = db.EquipmentLogs.AsNoTracking().ToList(),
                    EmployeeLogs = empLogs,
                    LocationHistories = db.EquipmentLocationHistories.AsNoTracking().ToList()
                };

                string jsonPath = Path.Combine(backupDir, $"pre_reset_backup_{DateTime.Now:yyyyMMdd_HHmmss}.json");
                string json = System.Text.Json.JsonSerializer.Serialize(snapshot, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(jsonPath, json);
                SaveLastBackupTimeNow();
                SecurityAuditLogger.Log("Automatic Pre-Reset Safety Backup (JSON Snapshot)", $"Saved to {jsonPath}");
                return jsonPath;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "PerformAutomaticPreResetBackup");
            }
            return null;
        }

        private void BtnResetAppData_Click(object? sender, EventArgs e)
        {
            if (!ShowTypedConfirm(
                "Will permanently erase all operational records:\n" +
                "  • Equipment, Allocations, Returns & Transfers\n" +
                "  • Employees, Employee History & Locations\n" +
                "  • Equipment Logs, Check-In/Out & Maintenance records\n" +
                "  • Decommissioned & Deleted items\n\n" +
                "Preserved: Users, Roles, Categories, and Settings.\n" +
                "Safety backup: Created automatically before clearing data.",
                "RESET",
                "Reset Application Data",
                requirePassword: true))
                return;

            string? backupPath = PerformAutomaticPreResetBackup();

            var errors = new List<string>();
            var counts = new Dictionary<string, int>();
            if (!string.IsNullOrWhiteSpace(backupPath))
                counts["Pre-Reset Safety Backup"] = 1;

            try
            {
                using var db = new InventoryDbContext();
                using var tx = db.Database.BeginTransaction();

                try
                {
                    // ── 1. Equipment & Employee Logs ──────────────────────────────
                    var logRows = db.EquipmentLogs.ToList();
                    db.EquipmentLogs.RemoveRange(logRows);
                    int empLogCount = 0;
                    try
                    {
                        var empLogs = db.EmployeeLogs.ToList();
                        empLogCount = empLogs.Count;
                        db.EmployeeLogs.RemoveRange(empLogs);
                    }
                    catch { }
                    db.SaveChanges();
                    counts["Logs"] = logRows.Count + empLogCount;

                    // ── 2. Equipment Location Histories (FK → Equipment, Location) ──
                    var histRows = db.EquipmentLocationHistories.ToList();
                    db.EquipmentLocationHistories.RemoveRange(histRows);
                    db.SaveChanges();
                    counts["Location Histories"] = histRows.Count;

                    // ── 3. Maintenance Records (FK → Equipment) ───────────────────
                    var maintRows = db.MaintenanceRecords.ToList();
                    db.MaintenanceRecords.RemoveRange(maintRows);
                    db.SaveChanges();
                    counts["Maintenance Records"] = maintRows.Count;

                    // ── 4. Transactions / Check-In-Out history (FK → Equipment) ──
                    var txRows = db.Transactions.ToList();
                    db.Transactions.RemoveRange(txRows);
                    db.SaveChanges();
                    counts["Transactions (Check-In/Out)"] = txRows.Count;

                    // ── 5. Allocations (FK → Equipment, Employee, Location) ───────
                    var allocRows = db.Allocations.ToList();
                    db.Allocations.RemoveRange(allocRows);
                    db.SaveChanges();
                    counts["Allocations"] = allocRows.Count;

                    // ── 6. Equipment ──────────────────────────────────────────────
                    var eqRows = db.Equipment.ToList();
                    db.Equipment.RemoveRange(eqRows);
                    db.SaveChanges();
                    counts["Equipment"] = eqRows.Count;

                    // ── 7. Employees (FK → Location via DefaultLocationId) ────────
                    var empRows = db.Employees.ToList();
                    db.Employees.RemoveRange(empRows);
                    db.SaveChanges();
                    counts["Employees"] = empRows.Count;

                    // ── 8. Locations ──────────────────────────────────────────────
                    var locRows = db.Locations.ToList();
                    db.Locations.RemoveRange(locRows);
                    db.SaveChanges();
                    counts["Locations"] = locRows.Count;

                    tx.Commit();
                }
                catch (Exception ex)
                {
                    try { tx.Rollback(); } catch { /* already rolled back */ }
                    errors.Add("Transaction rolled back — no data was deleted: " + (ex.InnerException?.Message ?? ex.Message));
                }
            }
            catch (Exception ex)
            {
                errors.Add("Database connection: " + ex.Message);
            }

            // Build summary
            var summary = "Reset complete. Records deleted:\n" +
                string.Join("\n", counts.Select(kv => $"  • {kv.Key}: {kv.Value}"));

            if (errors.Count > 0)
                summary += "\n\nSome tables could not be cleared:\n" + string.Join("\n", errors);

            if (!string.IsNullOrWhiteSpace(backupPath))
                summary += $"\n\n🛡 Safety backup automatically archived at:\n{backupPath}";


            SecurityAuditLogger.Log("Reset application data",
    string.Join(", ", counts.Select(kv => $"{kv.Key}: {kv.Value}")) +
    (errors.Count > 0 ? $" | Errors: {errors.Count}" : ""));

            // Write permanent red-highlighted audit entry for this catastrophic delete
            string resetDetails = $"Performed by: {AuthService.CurrentUsername} • " +
                string.Join(", ", counts.Select(kv => $"{kv.Key}: {kv.Value} deleted")) +
                $" • {DateTime.Now:dd MMM yyyy HH:mm}";
            WriteSettingsDeletionAuditLog("SETTINGS: Full Application Data Reset", resetDetails);

            ShowSettingsToast(summary, errors.Count > 0 ? ToastType.Warning : ToastType.Success, SettingsToastIntent.Delete);
            LoadSettings();
            LoadCategories();
        }

        /// Modal requiring the user to type an exact confirmation word (and optionally their password) before proceeding.
        private bool ShowTypedConfirm(string message, string requiredWord, string? titleText = null, bool requirePassword = false)
        {
            const int dlgW = 480;
            const int pad  = 24;

            using var frm = new Form
            {
                Text            = titleText ?? "Confirm Destructive Action",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox     = false,
                MinimizeBox     = false,
                StartPosition   = FormStartPosition.CenterParent,
                BackColor       = ThemeHelper.CardBg,
                ClientSize      = new Size(dlgW, 380)
            };

            // Red-tinted warning header
            var hdr = new Panel
            {
                Dock      = DockStyle.Top,
                Height    = 54,
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(52, 24, 24) : Color.FromArgb(254, 242, 242)
            };
            hdr.Paint += (s, e) =>
            {
                using var pen = new Pen(Color.FromArgb(254, 202, 202), 1f);
                e.Graphics.DrawLine(pen, 0, hdr.Height - 1, hdr.Width, hdr.Height - 1);
            };
            frm.Controls.Add(hdr);

            hdr.Controls.Add(new Label
            {
                Text        = "⚠  " + (titleText ?? "Confirm Destructive Action"),
                UseMnemonic = false,
                Font        = new Font("Segoe UI Semibold", 11f),
                ForeColor   = Color.FromArgb(220, 38, 38),
                AutoSize    = true,
                Location    = new Point(pad, 16),
                BackColor   = Color.Transparent
            });

            var body = new Panel
            {
                Location  = new Point(0, 54),
                Width     = dlgW,
                BackColor = ThemeHelper.CardBg
            };
            frm.Controls.Add(body);

            var lblMsg = new Label
            {
                Text        = message,
                UseMnemonic = false,
                Location    = new Point(pad, 18),
                AutoSize    = true,
                MaximumSize = new Size(dlgW - pad * 2, 0),
                Font        = new Font("Segoe UI", 9.25f),
                ForeColor   = ThemeHelper.TextPrimary,
                BackColor   = Color.Transparent
            };
            body.Controls.Add(lblMsg);

            int y = lblMsg.Bottom + 18;

            var lblPrompt = new Label
            {
                Text        = $"Type {requiredWord} below to confirm:",
                UseMnemonic = false,
                Font        = ThemeHelper.FontBold,
                ForeColor   = ThemeHelper.TextPrimary,
                AutoSize    = true,
                Location    = new Point(pad, y),
                BackColor   = Color.Transparent
            };
            body.Controls.Add(lblPrompt);
            y += 24;

            var txtConfirm = MakeTextBox(body, pad, y, dlgW - pad * 2, requiredWord);
            y += 50;

            TextBox? txtPwd = null;
            if (requirePassword)
            {
                body.Controls.Add(new Label
                {
                    Text        = "Your password:",
                    UseMnemonic = false,
                    Font        = ThemeHelper.FontBold,
                    ForeColor   = ThemeHelper.TextPrimary,
                    AutoSize    = true,
                    Location    = new Point(pad, y),
                    BackColor   = Color.Transparent
                });
                y += 24;

                txtPwd = MakeTextBox(body, pad, y, dlgW - pad * 2, "••••••••");
                txtPwd.UseSystemPasswordChar = true;
                y += 48;
            }

            var lblError = new Label
            {
                Text        = "",
                Font        = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor   = ThemeHelper.Danger,
                AutoSize    = true,
                Location    = new Point(pad, y),
                BackColor   = Color.Transparent,
                Visible     = false
            };
            body.Controls.Add(lblError);
            if (requirePassword) y += 24;

            var btnCancel = new Button
            {
                Text         = "Cancel",
                Location     = new Point(pad, y),
                Size         = new Size(120, 38),
                DialogResult = DialogResult.Cancel
            };
            StyleGrayBtn(btnCancel);
            body.Controls.Add(btnCancel);

            var btnConfirm = new Button
            {
                Text      = $"Confirm {requiredWord}",
                Location  = new Point(pad + 132, y),
                Size      = new Size(dlgW - pad * 2 - 132, 38),
                Enabled   = false
            };
            StyleRedBtn(btnConfirm);
            body.Controls.Add(btnConfirm);

            void UpdateConfirmReady()
            {
                bool wordMatch = txtConfirm.Text.Trim() == requiredWord;
                bool pwdReady  = !requirePassword || (txtPwd != null && !string.IsNullOrWhiteSpace(txtPwd.Text));
                bool ready     = wordMatch && pwdReady;
                btnConfirm.Enabled   = ready;
                btnConfirm.BackColor = ready
                    ? ThemeHelper.Danger
                    : (ThemeHelper.IsDarkMode ? Color.FromArgb(80, 45, 45) : Color.FromArgb(248, 180, 180));
                if (lblError.Visible) lblError.Visible = false;
            }

            txtConfirm.TextChanged += (s, e) => UpdateConfirmReady();
            if (txtPwd != null) txtPwd.TextChanged += (s, e) => UpdateConfirmReady();
            btnConfirm.BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(80, 45, 45) : Color.FromArgb(248, 180, 180);

            btnConfirm.Click += (s, e) =>
            {
                if (requirePassword && (txtPwd == null || !AuthService.VerifyCurrentPassword(txtPwd.Text)))
                {
                    lblError.Text    = "Incorrect password. Please try again.";
                    lblError.Visible = true;
                    txtPwd?.Focus();
                    txtPwd?.SelectAll();
                    return;
                }
                frm.DialogResult = DialogResult.OK;
            };

            int bodyH = y + 58;
            body.Height    = bodyH;
            frm.ClientSize = new Size(dlgW, 54 + bodyH);
            frm.AcceptButton = btnConfirm;
            frm.CancelButton = btnCancel;
            return frm.ShowDialog(this) == DialogResult.OK;
        }

        // ══════════════════════════════════════════════════════════════
        //  USERS PANEL
        // ══════════════════════════════════════════════════════════════
        private Panel BuildUsersPanel()
        {
            var outer = new Panel
            {
                BackColor = PageBackground,
                AutoScroll = true
            };

            var (title, subtitle, nextY) = AddSectionHeader(outer, "User Management",
             "Manage application users and permissions.");
            int headerDelta = nextY - 96;

            var toolbar = new Panel
            {
                Location = new Point(40, nextY),
                Size = new Size(1000, 50),
                BackColor = Color.Transparent
            };

            btnAddUser = new Button
            {
                Text = "✛ Add User",
                Location = new Point(0, 0),
                Size = new Size(125, 38)
            };
            StyleGreenBtn(btnAddUser);
            btnAddUser.Click += BtnAddUser_Click;

            btnEditUser = new Button
            {
                Text = "✏  Edit",
                Location = new Point(135, 0),
                Size = new Size(100, 38)
            };
            ThemeHelper.StyleButton(btnEditUser, Color.FromArgb(245, 158, 11));
            btnEditUser.Click += BtnEditUser_Click;

            btnToggleUser = new Button
            {
                Text = "⇄ Toggle Active",
                Location = new Point(245, 0),
                Size = new Size(130, 38)
            };
            ThemeHelper.StyleButton(btnToggleUser, Color.FromArgb(33, 150, 243));
            btnToggleUser.Click += BtnToggleUser_Click;

            btnDeleteUser = new Button
            {
                Text = "🗑  Delete",
                Location = new Point(385, 0),
                Size = new Size(110, 38)
            };
            StyleRedBtn(btnDeleteUser);
            btnDeleteUser.Click += BtnDeleteUser_Click;

            btnUserPin = new Button
            {
                Text = "🔒 User PIN",
                Location = new Point(505, 0),
                Size = new Size(125, 38)
            };
            ThemeHelper.StyleButton(btnUserPin, Color.FromArgb(124, 58, 237));
            btnUserPin.Click += BtnUserPin_Click;

            btnRecoveryPin = new Button
            {
                Text = "🔑 Master PIN",
                Location = new Point(640, 0),
                Size = new Size(135, 38)
            };
            ThemeHelper.StyleButton(btnRecoveryPin, Color.FromArgb(109, 40, 217));
            btnRecoveryPin.Click += BtnRecoveryPin_Click;

            toolbar.Controls.Add(btnAddUser);
            toolbar.Controls.Add(btnEditUser);
            toolbar.Controls.Add(btnToggleUser);
            toolbar.Controls.Add(btnDeleteUser);
            toolbar.Controls.Add(btnUserPin);
            toolbar.Controls.Add(btnRecoveryPin);
            outer.Controls.Add(toolbar);

            dgvUsers = new DataGridView
            {
                Location = new Point(40, 156 + headerDelta),
                Size = new Size(1100, 460),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                AllowUserToAddRows = false,
                ReadOnly = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                RowTemplate = { Height = 36 }
            };
            ThemeHelper.StyleDataGridView(dgvUsers);

            // Commercial-app grid polish: dark header w/ white text, soft
            // hover highlight, accent selection, subtle zebra striping.
            dgvUsers.EnableHeadersVisualStyles = false;
            dgvUsers.ColumnHeadersDefaultCellStyle.BackColor = ThemeHelper.Header;
            dgvUsers.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
            dgvUsers.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
            dgvUsers.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            dgvUsers.ColumnHeadersHeight = 40;
            dgvUsers.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            dgvUsers.DefaultCellStyle.SelectionBackColor = ThemeHelper.Accent;
            dgvUsers.DefaultCellStyle.SelectionForeColor = Color.White;
            dgvUsers.AlternatingRowsDefaultCellStyle.BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(20, 22, 27) : Color.FromArgb(250, 250, 250);
            dgvUsers.GridColor = ThemeHelper.IsDarkMode ? Color.FromArgb(45, 48, 55) : SidebarDivider;
            dgvUsers.RowHeadersVisible = false;

            dgvUsers.Columns.Add("ID", "ID");
            dgvUsers.Columns.Add("Username", "Username");
            dgvUsers.Columns.Add("FullName", "Full Name");
            dgvUsers.Columns.Add("Email", "Email");
            dgvUsers.Columns.Add("Role", "Role");
            dgvUsers.Columns.Add("RecoveryPin", "Recovery PIN");
            dgvUsers.Columns.Add("PasswordChanged", "Password Changed");
            dgvUsers.Columns.Add("Status", "Status");

            dgvUsers.Columns["ID"].Visible = false;

            dgvUsers.Columns["Username"].FillWeight = 100;
            dgvUsers.Columns["FullName"].FillWeight = 120;
            dgvUsers.Columns["Email"].FillWeight = 150;
            dgvUsers.Columns["Role"].FillWeight = 80;
            dgvUsers.Columns["Role"].MinimumWidth = 80;
            dgvUsers.Columns["RecoveryPin"].FillWeight = 120;
            dgvUsers.Columns["RecoveryPin"].MinimumWidth = 120;
            dgvUsers.Columns["PasswordChanged"].FillWeight = 120;
            dgvUsers.Columns["PasswordChanged"].MinimumWidth = 130;
            dgvUsers.Columns["Status"].FillWeight = 80;
            dgvUsers.Columns["Status"].MinimumWidth = 90;
            outer.Controls.Add(dgvUsers);
            dgvUsers.CellDoubleClick += DgvUsers_CellDoubleClick;

            return outer;
        }

        private void LoadUsers()
        {
            if (dgvUsers == null) return;
            dgvUsers.Rows.Clear();
            try
            {
                using var db = new InventoryDbContext();
                _users = db.Users.ToList();
                _roles = db.Roles.ToList();
                var userRoles = db.UserRoles.ToList();

                foreach (var u in _users)
                {
                    var roleId = userRoles.FirstOrDefault(ur => ur.UserId == u.Id)?.RoleId;
                    var roleName = _roles.FirstOrDefault(r => r.Id == roleId)?.RoleName ?? "—";
                    bool active = u.IsActive == true;

                    var uPin = RecoveryPinHelper.GetUserPin(u.Username);
                    string pinText = !string.IsNullOrWhiteSpace(uPin) ? $"🔑 {uPin}" : "— (Default Master PIN)";

                    int idx = dgvUsers.Rows.Add(
                        u.Id,
                        u.Username,
                        u.FullName,
                        u.Email ?? "—",
                        roleName,
                        pinText,
                        u.PasswordChangedAt.HasValue
                            ? TimeHelper.ToPakistanTime(u.PasswordChangedAt.Value).ToString("dd MMM yyyy")
                            : "Never",
                        active ? "🟢 Active" : "🔴 Inactive");

                    var row = dgvUsers.Rows[idx];

                    row.Cells["RecoveryPin"].Style.ForeColor = !string.IsNullOrWhiteSpace(uPin) ? Color.FromArgb(124, 58, 237) : Color.FromArgb(140, 140, 140);
                    row.Cells["RecoveryPin"].Style.Font = ThemeHelper.FontBold;

                    // Mute non-status columns for inactive users, but keep Status itself
                    // always clearly colored (green = active, red = inactive) regardless.
                    if (!active)
                    {
                        row.DefaultCellStyle.ForeColor = ThemeHelper.IsDarkMode
                            ? Color.FromArgb(120, 128, 140)
                            : Color.FromArgb(180, 180, 180);
                    }

                    row.Cells["Status"].Style.ForeColor = active ? ThemeHelper.Success : ThemeHelper.Danger;
                    row.Cells["Status"].Style.Font = ThemeHelper.FontBold;
                    row.Cells["Status"].Style.SelectionForeColor = active ? ThemeHelper.Success : ThemeHelper.Danger;
                }

                dgvUsers.ClearSelection();     // ← add these two lines
                dgvUsers.CurrentCell = null;
            }
            catch (Exception ex)
            {
                ToastHelper.Show(this, "Error loading users: " + ex.Message, ToastType.Error);

            }
        }

        private void BtnAddUser_Click(object? sender, EventArgs e)
        {
            using var form = new AddEditUserForm();
            if (form.ShowDialog() == DialogResult.OK)
            {
                LoadUsers();
                ShowSettingsToast("User added successfully.", ToastType.Success, SettingsToastIntent.AddUser);
            }
        }

        private void DgvUsers_CellDoubleClick(object? sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;

            int id = Convert.ToInt32(dgvUsers.Rows[e.RowIndex].Cells["ID"].Value);
            var user = _users.FirstOrDefault(u => u.Id == id);
            if (user == null) return;

            string roleName = "—";
            try
            {
                using var db = new InventoryDbContext();
                var roleId = db.UserRoles.FirstOrDefault(ur => ur.UserId == user.Id)?.RoleId;
                roleName = _roles.FirstOrDefault(r => r.Id == roleId)?.RoleName ?? "—";
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "SettingsForm.DgvUsers_CellDoubleClick");
            }

            using var popup = new UserDetailPopup(user, roleName);
            popup.ShowDialog(this);
        }

        private void BtnEditUser_Click(object? sender, EventArgs e)
        {
            if (dgvUsers.SelectedRows.Count == 0)
            {
                ShowSettingsToast("Please select a user to edit.", ToastType.Info, SettingsToastIntent.Edit);
                return;
            }
            int id = Convert.ToInt32(dgvUsers.SelectedRows[0].Cells["ID"].Value);
            var user = _users.FirstOrDefault(u => u.Id == id);
            if (user == null) return;

            using var form = new AddEditUserForm(user);
            var result = form.ShowDialog();

            if (result == DialogResult.OK)
            {
                LoadUsers();
                ShowSettingsToast("User updated successfully.", ToastType.Success, SettingsToastIntent.Edit);
            }
            else if (form.NavigateToChangePassword)
            {
                NavigateToSection(InitialSection.Password);
            }
        }

        private void BtnToggleUser_Click(object? sender, EventArgs e)
        {
            if (dgvUsers.SelectedRows.Count == 0)
            {
                ShowSettingsToast("Please select a user.", ToastType.Info, SettingsToastIntent.Toggle);
                return;
            }
            int id = Convert.ToInt32(dgvUsers.SelectedRows[0].Cells["ID"].Value);
            var user = _users.FirstOrDefault(u => u.Id == id);
            if (user == null) return;

            if (id == AuthService.CurrentUserId)
            {
                MessageBox.Show("You cannot deactivate your own account.", "Not Allowed",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string action = (user.IsActive == true) ? "deactivate" : "activate";
            if (MessageBox.Show($"Are you sure you want to {action} '{user.Username}'?",
                "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            try
            {
                using var db = new InventoryDbContext();
                var entity = db.Users.FirstOrDefault(u => u.Id == id);
                if (entity == null) return;
                entity.IsActive = !(user.IsActive == true);
                db.SaveChanges();
                LoadUsers();

                SecurityAuditLogger.Log(
                    entity.IsActive == true ? "Activated user" : "Deactivated user",
                    $"Target: {user.Username} (ID {id})");

                ShowSettingsToast(
                    $"'{user.Username}' {(entity.IsActive == true ? "activated" : "deactivated")} successfully.",
                    ToastType.Success, SettingsToastIntent.Toggle);
            }
            catch (Exception ex)
            {
                ShowSettingsToast("Error: " + ex.Message, ToastType.Error, SettingsToastIntent.Toggle);
            }
        }

        private void BtnDeleteUser_Click(object? sender, EventArgs e)
        {
            if (dgvUsers.SelectedRows.Count == 0)
            {
                ShowSettingsToast("Please select a user to delete.", ToastType.Info, SettingsToastIntent.Delete);
                return;
            }

            int id = Convert.ToInt32(dgvUsers.SelectedRows[0].Cells["ID"].Value);
            var user = _users.FirstOrDefault(u => u.Id == id);
            if (user == null) return;

            if (id == AuthService.CurrentUserId)
            {
                ToastHelper.Show(this, "You cannot delete your own account.", ToastType.Warning);
                return;
            }

            if (MessageBox.Show(
                $"Are you sure you want to PERMANENTLY delete '{user.Username}'?\n" +
                "This cannot be undone.\n\n" +
                "This action will be recorded in a separate, non-deletable security audit log.",
                "Confirm Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            try
            {
                using var db = new InventoryDbContext();
                var entity = db.Users.FirstOrDefault(u => u.Id == id);
                if (entity == null) return;

                var userRoles = db.UserRoles.Where(ur => ur.UserId == id).ToList();
                if (userRoles.Count > 0)
                    db.UserRoles.RemoveRange(userRoles);

                db.Users.Remove(entity);
                db.SaveChanges();
                LoadUsers();

                SecurityAuditLogger.Log("Deleted user", $"Target: {user.Username} (ID {id})");

                ShowSettingsToast($"'{user.Username}' was deleted.", ToastType.Success, SettingsToastIntent.Delete);
            }
            catch (Exception ex)
            {
                ShowSettingsToast("Could not delete this user — they may still be referenced elsewhere " + ex.Message, ToastType.Error, SettingsToastIntent.Delete);
            }
        }

        private void BtnUserPin_Click(object? sender, EventArgs e)
        {
            if (dgvUsers.SelectedRows.Count == 0)
            {
                ShowSettingsToast("Please select a user to view or change their recovery PIN.", ToastType.Info, SettingsToastIntent.Edit);
                return;
            }
            int id = Convert.ToInt32(dgvUsers.SelectedRows[0].Cells["ID"].Value);
            var user = _users.FirstOrDefault(u => u.Id == id);
            if (user == null) return;

            string? currentPin = RecoveryPinHelper.GetUserPin(user.Username);

            using var frm = new Form
            {
                Text = $"Recovery PIN — @{user.Username}",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(520, 320),
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(28, 30, 36) : Color.White,
                Font = new Font("Segoe UI", 9f)
            };

            var pnlHdr = new Panel { Dock = DockStyle.Top, Height = 60, BackColor = Color.FromArgb(124, 58, 237) };
            pnlHdr.Controls.Add(new Label
            {
                Text = $"🔒  Recovery PIN for {user.FullName}",
                Font = new Font("Segoe UI", 12f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(16, 10)
            });
            pnlHdr.Controls.Add(new Label
            {
                Text = $"Username: @{user.Username} | Email: {user.Email ?? "None"}",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(237, 233, 254),
                AutoSize = true,
                Location = new Point(18, 34)
            });
            frm.Controls.Add(pnlHdr);

            int y = 74;
            int margin = 22;
            int contentW = frm.ClientSize.Width - margin * 2;

            var pnlNotice = new Panel
            {
                Location = new Point(margin, y),
                Width = contentW,
                Height = 30,
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(45, 38, 25) : Color.FromArgb(254, 243, 199)
            };
            var lblNotice = new Label
            {
                Text = "⚠️ Either PIN or Email (or both) is mandatory for user recovery",
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                ForeColor = ThemeHelper.IsDarkMode ? Color.FromArgb(251, 191, 36) : Color.FromArgb(180, 83, 9),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter
            };
            pnlNotice.Controls.Add(lblNotice);
            frm.Controls.Add(pnlNotice);
            y += pnlNotice.Height + 10;

            frm.Controls.Add(new Label
            {
                Text = "Recovery PIN:",
                Font = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = true,
                Location = new Point(margin, y)
            });
            y += 20;

            var txtPin = new TextBox
            {
                Location = new Point(margin, y),
                Width = contentW,
                Font = new Font("Segoe UI", 10.5f),
                Text = currentPin ?? ""
            };
            ThemeHelper.StyleTextBox(txtPin);
            frm.Controls.Add(txtPin);
            y += 36;

            var lblHint = new Label
            {
                Text = string.IsNullOrWhiteSpace(currentPin) ? "ℹ No custom PIN set (user falls back to Organization Master PIN)" : $"Current PIN: {currentPin}",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                ForeColor = Color.FromArgb(107, 114, 128),
                AutoSize = true,
                Location = new Point(margin, y)
            };
            frm.Controls.Add(lblHint);
            y += 32;

            var btnSave = new Button { Text = "✓ Save PIN", Size = new Size(115, 36), Location = new Point(margin, y), Cursor = Cursors.Hand };
            ThemeHelper.StyleButton(btnSave, Color.FromArgb(124, 58, 237));

            var btnClear = new Button { Text = "Clear PIN", Size = new Size(105, 36), Location = new Point(margin + 125, y), Cursor = Cursors.Hand };
            ThemeHelper.StyleSecondaryButton(btnClear);

            var btnCancel = new Button { Text = "Cancel", Size = new Size(95, 36), Location = new Point(frm.ClientSize.Width - margin - 95, y), Cursor = Cursors.Hand };
            ThemeHelper.StyleSecondaryButton(btnCancel);
            btnCancel.Click += (s, e) => frm.DialogResult = DialogResult.Cancel;

            btnSave.Click += (s, e) =>
            {
                string p = txtPin.Text.Trim();
                if (string.IsNullOrWhiteSpace(p) && string.IsNullOrWhiteSpace(user.Email))
                {
                    ToastHelper.Show(frm, "User has no email. Either Email or Recovery PIN is mandatory.", ToastType.Warning);
                    return;
                }
                if (!string.IsNullOrWhiteSpace(p) && p.Length < 4)
                {
                    ToastHelper.Show(frm, "Recovery PIN must be at least 4 characters.", ToastType.Warning);
                    return;
                }

                RecoveryPinHelper.SetUserPin(user.Username, string.IsNullOrWhiteSpace(p) ? null : p);
                SecurityAuditLogger.Log("Updated user recovery PIN", $"Target: {user.Username} by {AuthService.CurrentUsername}");
                ShowSettingsToast($"Recovery PIN updated for @{user.Username}.");
                frm.DialogResult = DialogResult.OK;
            };

            btnClear.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(user.Email))
                {
                    ToastHelper.Show(frm, "Cannot clear PIN: user has no email! Either Email or PIN is mandatory.", ToastType.Warning);
                    return;
                }
                RecoveryPinHelper.RemoveUserPin(user.Username);
                SecurityAuditLogger.Log("Cleared user recovery PIN", $"Target: {user.Username} by {AuthService.CurrentUsername}");
                ShowSettingsToast($"Recovery PIN cleared for @{user.Username}.");
                frm.DialogResult = DialogResult.OK;
            };

            frm.Controls.Add(btnSave);
            frm.Controls.Add(btnClear);
            frm.Controls.Add(btnCancel);

            if (frm.ShowDialog(this) == DialogResult.OK)
            {
                LoadUsers();
            }
        }

        private void BtnRecoveryPin_Click(object? sender, EventArgs e)
        {
            using var frm = new Form
            {
                Text = "Organization Recovery PIN",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(540, 395),
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(28, 30, 36) : Color.White,
                Font = new Font("Segoe UI", 9f)
            };

            var pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 65,
                BackColor = Color.FromArgb(124, 58, 237)
            };
            var lblTitle = new Label
            {
                Text = "🔑  Organization Recovery PIN",
                Font = new Font("Segoe UI", 13f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(20, 12)
            };
            var lblSubtitle = new Label
            {
                Text = "Set or change the master PIN used for offline password resets",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(237, 233, 254),
                AutoSize = true,
                Location = new Point(22, 38)
            };
            pnlHeader.Controls.Add(lblTitle);
            pnlHeader.Controls.Add(lblSubtitle);
            frm.Controls.Add(pnlHeader);

            int y = 80;
            int margin = 24;
            int contentW = frm.ClientSize.Width - margin * 2;

            bool hasCustom = RecoveryPinHelper.IsCustomPinSet();
            string statusText = hasCustom ? "Current Status: Custom PIN is active" : $"Current Status: Default PIN is active (\"{RecoveryPinHelper.DefaultPin}\")";
            Color statusColor = hasCustom ? Color.FromArgb(124, 58, 237) : Color.FromArgb(107, 114, 128);

            var lblStatus = new Label
            {
                Text = statusText,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = statusColor,
                AutoSize = true,
                Location = new Point(margin, y)
            };
            frm.Controls.Add(lblStatus);
            y += 28;

            var lblNewPin = new Label
            {
                Text = "New Recovery PIN *",
                Font = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = true,
                Location = new Point(margin, y)
            };
            frm.Controls.Add(lblNewPin);
            y += 20;

            var txtNewPin = new TextBox
            {
                Location = new Point(margin, y),
                Width = contentW,
                Font = new Font("Segoe UI", 10.5f),
                UseSystemPasswordChar = true
            };
            ThemeHelper.StyleTextBox(txtNewPin);
            frm.Controls.Add(txtNewPin);
            y += 36;

            var lblConfirmPin = new Label
            {
                Text = "Confirm Recovery PIN *",
                Font = ThemeHelper.FontBold,
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = true,
                Location = new Point(margin, y)
            };
            frm.Controls.Add(lblConfirmPin);
            y += 20;

            var txtConfirmPin = new TextBox
            {
                Location = new Point(margin, y),
                Width = contentW,
                Font = new Font("Segoe UI", 10.5f),
                UseSystemPasswordChar = true
            };
            ThemeHelper.StyleTextBox(txtConfirmPin);
            frm.Controls.Add(txtConfirmPin);
            y += 42;

            var btnSavePin = new Button
            {
                Text = "✓  Save PIN",
                Size = new Size(130, 38),
                Location = new Point(margin, y),
                Cursor = Cursors.Hand
            };
            ThemeHelper.StyleButton(btnSavePin, Color.FromArgb(124, 58, 237));

            var btnResetDefault = new Button
            {
                Text = "↺ Reset Default",
                Size = new Size(145, 38),
                Location = new Point(margin + 140, y),
                Cursor = Cursors.Hand,
                Enabled = hasCustom
            };
            ThemeHelper.StyleSecondaryButton(btnResetDefault);

            var btnCancel = new Button
            {
                Text = "Cancel",
                Size = new Size(100, 38),
                Location = new Point(frm.ClientSize.Width - margin - 100, y),
                Cursor = Cursors.Hand
            };
            ThemeHelper.StyleSecondaryButton(btnCancel);
            btnCancel.Click += (s, e) => frm.DialogResult = DialogResult.Cancel;

            btnSavePin.Click += (s, e) =>
            {
                string pin = txtNewPin.Text.Trim();
                string confirm = txtConfirmPin.Text.Trim();

                if (string.IsNullOrWhiteSpace(pin))
                {
                    ToastHelper.Show(frm, "Please enter a recovery PIN.", ToastType.Warning);
                    txtNewPin.Focus();
                    return;
                }
                if (pin.Length < 4)
                {
                    ToastHelper.Show(frm, "Recovery PIN must be at least 4 characters.", ToastType.Warning);
                    txtNewPin.Focus();
                    return;
                }
                if (pin != confirm)
                {
                    ToastHelper.Show(frm, "PINs do not match.", ToastType.Warning);
                    txtConfirmPin.Focus();
                    return;
                }

                if (RecoveryPinHelper.SetPin(pin))
                {
                    SecurityAuditLogger.Log("Changed Organization Recovery PIN", $"Updated by {AuthService.CurrentUsername}");
                    ShowSettingsToast("Organization Recovery PIN updated successfully!");
                    frm.DialogResult = DialogResult.OK;
                }
                else
                {
                    ToastHelper.Show(frm, "Could not save recovery PIN.", ToastType.Error);
                }
            };

            btnResetDefault.Click += (s, e) =>
            {
                if (MessageBox.Show($"Reset the recovery PIN to the default ('{RecoveryPinHelper.DefaultPin}')?", "Confirm Reset",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    RecoveryPinHelper.ResetToDefault();
                    SecurityAuditLogger.Log("Reset Organization Recovery PIN to Default", $"Reset by {AuthService.CurrentUsername}");
                    ShowSettingsToast($"Recovery PIN reset to default ('{RecoveryPinHelper.DefaultPin}').");
                    frm.DialogResult = DialogResult.OK;
                }
            };

            frm.Controls.Add(btnSavePin);
            frm.Controls.Add(btnResetDefault);
            frm.Controls.Add(btnCancel);

            frm.ShowDialog(this);
        }

        // ══════════════════════════════════════════════════════════════
        //  CHANGE PASSWORD PANEL
        // ══════════════════════════════════════════════════════════════
        // ── Placeholder tracking for password fields (Tag holds placeholder text) ──
        private static bool IsShowingPlaceholder(TextBox txt) =>
            txt.Tag is string ph && txt.Text == ph;

        private static GraphicsPath RoundedRectPath(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private Panel BuildPasswordPanel()
        {
            // ── Light-theme palette (white card, dark text) ──
            Color cardBg = ThemeHelper.CardBg;
            Color inputBg = ThemeHelper.IsDarkMode ? Color.FromArgb(45, 48, 55) : Color.White;
            Color inputBorder = ThemeHelper.InputBorder;
            Color textWhite = ThemeHelper.TextPrimary;
            Color textMuted = ThemeHelper.TextSecondary;
            Color placeholder = ThemeHelper.IsDarkMode ? Color.FromArgb(110, 118, 130) : Color.FromArgb(156, 163, 175); 
            Color accentGreen = Color.FromArgb(0x52, 0xA2, 0x3F);

            var outer = new Panel
            {
                BackColor = PageBackground,
                AutoScroll = true
            };

            var (title, subtitle, nextY) = AddSectionHeader(outer, "Change Password",
                "Update your account password securely.");

            // Container for both left form and right tips card
            var container = new Panel
            {
                Location = new Point(40, nextY),
                Size = new Size(1000, 460),
                BackColor = Color.Transparent
            };
            outer.Controls.Add(container);

            // ══════════════════════════════════════════════════════════════
            //  LEFT SIDE — dark "Change Password" card
            // ══════════════════════════════════════════════════════════════
            var formCard = new Panel
            {
                Location = new Point(0, 0),
                Size = new Size(560, 440),
                BackColor = cardBg
            };
            container.Controls.Add(formCard);

            void RoundCard(object? s, EventArgs e)
            {
                if (formCard.Width <= 0 || formCard.Height <= 0) return;
                using var path = RoundedRectPath(new RectangleF(0, 0, formCard.Width, formCard.Height), 16f);
                formCard.Region = new Region(path);
            }
            formCard.Resize += RoundCard;
            RoundCard(null, EventArgs.Empty);

            formCard.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = RoundedRectPath(new RectangleF(0.5f, 0.5f, formCard.Width - 1, formCard.Height - 1), 16f);
                using var pen = new Pen(ThemeHelper.CardBorder, 1f); e.Graphics.DrawPath(pen, path);
            };

            int cardPadX = 28;
            int cy = 24;

            // Title row — lock icon + "Change Password"
            var lblIcon = new Label
            {
                Text = "🔒",
                Font = new Font("Segoe UI Emoji", 12f),
                ForeColor = textWhite,
                AutoSize = true,
                Location = new Point(cardPadX, cy),
                BackColor = Color.Transparent
            };
            formCard.Controls.Add(lblIcon);

            var lblCardTitle = new Label
            {
                Text = "Change Password",
                Font = new Font("Segoe UI Semibold", 12.5f),
                ForeColor = textWhite,
                AutoSize = true,
                Location = new Point(cardPadX + 30, cy + 1),
                BackColor = Color.Transparent
            };
            formCard.Controls.Add(lblCardTitle);
            cy += 30;

            var lblCardSubtitle = new Label
            {
                Text = "Update your account password securely.",
                Font = ThemeHelper.FontSmall,
                ForeColor = textMuted,
                AutoSize = true,
                Location = new Point(cardPadX, cy),
                BackColor = Color.Transparent
            };
            formCard.Controls.Add(lblCardSubtitle);
            cy += 34;

            int fieldWidth = formCard.Width - cardPadX * 2;

            // Local function: builds one dark, rounded, placeholder-driven
            // password field with an eye-toggle icon on the right.
            TextBox BuildPwdField(string labelText, string placeholderText, ref int yPos)
            {
                var lbl = new Label
                {
                    Text = labelText,
                    Font = ThemeHelper.FontBold,
                    ForeColor = textWhite,
                    AutoSize = true,
                    Location = new Point(cardPadX, yPos),
                    BackColor = Color.Transparent
                };
                formCard.Controls.Add(lbl);
                yPos += 22;

                var inputPanel = new Panel
                {
                    Location = new Point(cardPadX, yPos),
                    Size = new Size(fieldWidth, 40),
                    BackColor = inputBg
                };
                formCard.Controls.Add(inputPanel);

                void RoundInput(object? s, EventArgs e)
                {
                    if (inputPanel.Width <= 0 || inputPanel.Height <= 0) return;
                    using var path = RoundedRectPath(new RectangleF(0, 0, inputPanel.Width, inputPanel.Height), 8f);
                    inputPanel.Region = new Region(path);
                }
                inputPanel.Resize += RoundInput;
                RoundInput(null, EventArgs.Empty);

                inputPanel.Paint += (s, e) =>
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using var path = RoundedRectPath(new RectangleF(0.5f, 0.5f, inputPanel.Width - 1, inputPanel.Height - 1), 8f);
                    using var pen = new Pen(inputBorder, 1f);
                    e.Graphics.DrawPath(pen, path);
                };

                var eyeIcon = new Label
                {
                    Text = "👁",
                    Font = new Font("Segoe UI Emoji", 9.5f),
                    ForeColor = textMuted,
                    AutoSize = false,
                    Size = new Size(28, 40),
                    Location = new Point(inputPanel.Width - 34, 0),
                    TextAlign = ContentAlignment.MiddleCenter,
                    BackColor = Color.Transparent,
                    Cursor = Cursors.Hand,
                    Anchor = AnchorStyles.Top | AnchorStyles.Right
                };
                inputPanel.Controls.Add(eyeIcon);

                var txt = new TextBox
                {
                    Text = placeholderText,
                    Tag = placeholderText,
                    Font = ThemeHelper.FontDefault,
                    ForeColor = placeholder,
                    BackColor = inputBg,
                    BorderStyle = BorderStyle.None,
                    Location = new Point(14, 11),
                    Size = new Size(inputPanel.Width - 54, 20),
                    UseSystemPasswordChar = false,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                };
                inputPanel.Controls.Add(txt);
                eyeIcon.BringToFront();

                txt.Enter += (s, e) =>
                {
                    if (IsShowingPlaceholder(txt))
                    {
                        txt.Text = "";
                        txt.ForeColor = textWhite;
                        txt.UseSystemPasswordChar = true;
                    }
                };
                txt.Leave += (s, e) =>
                {
                    if (string.IsNullOrEmpty(txt.Text))
                    {
                        txt.UseSystemPasswordChar = false;
                        txt.ForeColor = placeholder;
                        txt.Text = placeholderText;
                    }
                };
                eyeIcon.Click += (s, e) =>
                {
                    if (IsShowingPlaceholder(txt)) return; // nothing real to reveal yet
                    txt.UseSystemPasswordChar = !txt.UseSystemPasswordChar;
                    eyeIcon.ForeColor = txt.UseSystemPasswordChar ? textMuted : accentGreen;
                };

                yPos += 54;
                return txt;
            }

            txtCurrentPwd = BuildPwdField("Current Password", "Enter current password", ref cy);

            txtNewPwd = BuildPwdField("New Password", "Enter new password", ref cy);
            txtNewPwd.TextChanged += (s, e) =>
            {
                if (!IsShowingPlaceholder(txtNewPwd)) UpdatePasswordStrength();
            };

            // Strength bar sits just under the New Password field
            cy -= 30;
            _pwdStrengthTrack = new Panel
            {
                Location = new Point(cardPadX, cy),
                Size = new Size(fieldWidth - 90, 5),
                BackColor = Color.FromArgb(229, 231, 235),
                Visible = false
            };
            _pwdStrengthBar = new Panel
            {
                Location = new Point(0, 0),
                Size = new Size(0, 5),
                BackColor = Color.FromArgb(55, 61, 78)
            };
            _pwdStrengthTrack.Controls.Add(_pwdStrengthBar);
            formCard.Controls.Add(_pwdStrengthTrack);

            _lblPwdStrengthText = new Label
            {
                Location = new Point(cardPadX + fieldWidth - 84, cy - 8),
                AutoSize = true,
                Font = new Font("Segoe UI", 8f),
                ForeColor = textMuted,
                BackColor = Color.Transparent,
                Text = ""
            };
            formCard.Controls.Add(_lblPwdStrengthText);
            cy += 30;

            txtConfirmPwd = BuildPwdField("Confirm New Password", "Confirm new password", ref cy);

            lblPwdStatus = new Label
            {
                Location = new Point(cardPadX, cy),
                AutoSize = false,
                Size = new Size(fieldWidth, 22),
                Font = ThemeHelper.FontSmall,
                ForeColor = ThemeHelper.Danger,
                BackColor = Color.Transparent,
                Text = ""
            };
            formCard.Controls.Add(lblPwdStatus);
            cy += 26;

            // ── Rounded green "Update Password" button ──
            var btnChange = new Button
            {
                Text = "🔄  Update Password",
                Location = new Point(cardPadX, cy),
                Size = new Size(fieldWidth, 44),
                FlatStyle = FlatStyle.Flat,
                BackColor = accentGreen,
                ForeColor = Color.White,
                Font = ThemeHelper.FontBold,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            btnChange.FlatAppearance.BorderSize = 0;
            btnChange.FlatAppearance.MouseOverBackColor = ControlPaint.Light(accentGreen, 0.1f);
            btnChange.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(accentGreen, 0.1f);

            void RoundButton(object? s, EventArgs e)
            {
                if (btnChange.Width <= 0 || btnChange.Height <= 0) return;
                using var path = RoundedRectPath(new RectangleF(0, 0, btnChange.Width, btnChange.Height), 10f);
                btnChange.Region = new Region(path);
            }
            btnChange.Resize += RoundButton;
            RoundButton(null, EventArgs.Empty);

            btnChange.Click += BtnChangePwd_Click;
            formCard.Controls.Add(btnChange);

            // ══════════════════════════════════════════════════════════════
            //  RIGHT SIDE — Security Tips (unchanged, light card)
            // ══════════════════════════════════════════════════════════════
            var tipsCard = new Panel
            {
                Location = new Point(590, 0),
                Size = new Size(350, 240),
                BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(25, 40, 30) : Color.FromArgb(240, 253, 244)
            };
            ApplyCardStyle(container, tipsCard, borderColor: Color.FromArgb(187, 247, 208));
            container.Controls.Add(tipsCard);

            var lblTipsTitle = new Label
            {
                Text = "Security Tips",
                Font = new Font("Segoe UI Semibold", 11f),
                ForeColor = ThemeHelper.Header,
                AutoSize = true,
                Location = new Point(24, 24),
                BackColor = Color.Transparent
            };
            tipsCard.Controls.Add(lblTipsTitle);

            string[] tips = {
            "Minimum 8 characters long",
            "Include numbers and symbols",
            "Use uppercase letters",
            "Don't reuse old passwords"
        };

            int ty = 60;
            foreach (var tip in tips)
            {
                var tipIcon = new Label
                {
                    Text = "✓",
                    Font = ThemeHelper.FontBold,
                    ForeColor = ThemeHelper.Success,
                    AutoSize = true,
                    Location = new Point(24, ty),
                    BackColor = Color.Transparent
                };
                tipsCard.Controls.Add(tipIcon);

                var lblTip = new Label
                {
                    Text = tip,
                    Font = ThemeHelper.FontDefault,
                    ForeColor = Color.FromArgb(55, 65, 81),
                    AutoSize = true,
                    Location = new Point(48, ty),
                    BackColor = Color.Transparent
                };
                tipsCard.Controls.Add(lblTip);
                ty += 32;
            }

            return outer;
        }

        /// Live strength meter: weak (red, short) / medium (amber) / strong (green, full).
        private void UpdatePasswordStrength()
        {
            if (_pwdStrengthBar == null) return;
            string pwd = txtNewPwd.Text;
            _pwdStrengthTrack.Visible = pwd.Length > 0;


            int score = 0;
            if (pwd.Length >= 4) score++;
            if (pwd.Length >= 8) score++;
            if (pwd.Any(char.IsUpper) && pwd.Any(char.IsLower)) score++;
            if (pwd.Any(char.IsDigit)) score++;
            if (pwd.Any(c => !char.IsLetterOrDigit(c))) score++;

            string label;
            Color color;
            int widthPct;

            if (pwd.Length == 0)
            {
                label = "";
                color = Color.FromArgb(229, 231, 235);
                widthPct = 0;
            }
            else if (score <= 1)
            {
                label = "Weak";
                color = ThemeHelper.Danger;
                widthPct = 33;
            }
            else if (score <= 3)
            {
                label = "Medium";
                color = Color.FromArgb(217, 119, 6);
                widthPct = 66;
            }
            else
            {
                label = "Strong";
                color = ThemeHelper.Success;
                widthPct = 100;
            }

            _lblPwdStrengthText.Text = label;
            _lblPwdStrengthText.ForeColor = color;
            _pwdStrengthBar.BackColor = color;
            _pwdStrengthBar.Size = new Size((int)(300 * widthPct / 100f), 5);
        }

        private void BtnChangePwd_Click(object? sender, EventArgs e)
        {
            lblPwdStatus.ForeColor = ThemeHelper.Danger;
            lblPwdStatus.Text = "";

            string cur = txtCurrentPwd.Text;
            string nw = txtNewPwd.Text;
            string conf = txtConfirmPwd.Text;

            if (IsShowingPlaceholder(txtCurrentPwd) || IsShowingPlaceholder(txtNewPwd) || IsShowingPlaceholder(txtConfirmPwd) ||
                string.IsNullOrWhiteSpace(cur) || string.IsNullOrWhiteSpace(nw) || string.IsNullOrWhiteSpace(conf))
            { lblPwdStatus.Text = "All fields are required."; return; }

            if (nw != conf)
            { lblPwdStatus.Text = "New password and confirmation do not match."; return; }

            string? strengthError = ValidatePasswordStrength(nw);
            if (strengthError != null)
            { lblPwdStatus.Text = strengthError; return; }

            try
            {
                using var db = new InventoryDbContext();
                var user = db.Users.FirstOrDefault(u => u.Id == AuthService.CurrentUserId);
                if (user == null) { lblPwdStatus.Text = "User not found."; return; }

                if (!PasswordHelper.Verify(cur, user.PasswordHash))
                { lblPwdStatus.Text = "Current password is incorrect."; return; }

                if (PasswordHelper.Verify(nw, user.PasswordHash))
                { lblPwdStatus.Text = "New password must be different from your current password."; return; }

                user.PasswordHash = PasswordHelper.Hash(nw);
                user.PasswordChangedAt = DateTime.UtcNow;
                db.SaveChanges();

                SecurityAuditLogger.Log("Changed own password", $"User: {user.Username} (ID {user.Id})");

                txtCurrentPwd.Text = "";
                txtNewPwd.Text = "";
                txtConfirmPwd.Text = "";
                UpdatePasswordStrength();

                lblPwdStatus.ForeColor = ThemeHelper.Success;
                lblPwdStatus.Text = "✅ Password changed successfully.";
            }
            catch (Exception ex)
            {
                lblPwdStatus.Text = "Error: " + ex.Message;
            }
        }

        private static string? ValidatePasswordStrength(string pwd)
        {
            if (pwd.Length < 8)
                return "Password must be at least 8 characters long.";
            if (!pwd.Any(char.IsUpper))
                return "Password must include at least one uppercase letter.";
            if (!pwd.Any(char.IsDigit))
                return "Password must include at least one number.";
            if (!pwd.Any(c => !char.IsLetterOrDigit(c)))
                return "Password must include at least one symbol.";
            return null;
        }

        // ══════════════════════════════════════════════════════════════
        //  PRINTING PANEL
        // ══════════════════════════════════════════════════════════════
        private Panel BuildPrintingPanel()
        {
            var outer = new Panel
            {
                BackColor = PageBackground,
                AutoScroll = true
            };

            var (title, subtitle, nextY) = AddSectionHeader(outer, "Barcode Label Printing",
    "Configure printers and barcode labels.");

            var card = new Panel
            {
                Location = new Point(40, nextY),
                Size = new Size(560, 500), // temporary — recalculated below once content is laid out
                BackColor = ThemeHelper.CardBg
            };
            outer.Controls.Add(card); // add first, style applied after final height is known

            var cardTitle = new Label
            {
                Text = "Printer",
                Font = new Font("Segoe UI Semibold", 11f),
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = true,
                Location = new Point(24, 20),
                BackColor = Color.Transparent
            };
            card.Controls.Add(cardTitle);

            int y = 54;

            card.Controls.Add(MakeLabel("Printer Name", 24, y));
            y += 26;
            txtPrinterName = MakeTextBox(card, 24, y, 490, "Leave blank to use default printer");
            y += 54;

            var labelSizeTitle = new Label
            {
                Text = "Label Size",
                Font = new Font("Segoe UI Semibold", 11f),
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = true,
                Location = new Point(24, y),
                BackColor = Color.Transparent
            };
            card.Controls.Add(labelSizeTitle);
            y += 30;

            card.Controls.Add(MakeLabel("Width (mm)", 24, y));
            card.Controls.Add(MakeLabel("Height (mm)", 260, y));
            y += 26;

            txtLabelWidth = MakeTextBox(card, 24, y, 200);
            txtLabelWidth.Text = "62";

            txtLabelHeight = MakeTextBox(card, 260, y, 200);
            txtLabelHeight.Text = "29";
            y += 66;

            var actionsDivider = new Panel
            {
                Location = new Point(24, y),
                Size = new Size(512, 1),
                BackColor = SidebarDivider
            };
            card.Controls.Add(actionsDivider);
            y += 16;

            btnTestPrint = new Button
            {
                Text = "🖨  Test Print Label",
                Location = new Point(24, y),
                Size = new Size(168, 38)
            };
            StyleGrayBtn(btnTestPrint);
            btnTestPrint.Click += btnTestPrint_Click;
            card.Controls.Add(btnTestPrint);

            btnSave = new Button
            {
                Text = "💾  Save",
                Location = new Point(202, y),
                Size = new Size(150, 38)
            };
            StyleGreenBtn(btnSave);
            btnSave.Click += btnSave_Click;
            card.Controls.Add(btnSave);


            // Auto-size the card to whatever the last control actually needs, plus padding —
            // so it can never silently clip content again if a field gets added later.
            int cardBottom = 0;
            foreach (Control c in card.Controls)
                cardBottom = Math.Max(cardBottom, c.Bottom);
            card.Height = cardBottom + 24;
            ApplyCardStyle(outer, card);

            return outer;
        }

        // ══════════════════════════════════════════════════════════════
        //  CATEGORIES PANEL  — backed by CategoryStore (shared)
        // ══════════════════════════════════════════════════════════════
        private Panel BuildCategoriesPanel()
        {
            var outer = new Panel
            {
                BackColor = PageBackground,
                AutoScroll = true
            };

            var (title, subtitle, nextY) = AddSectionHeader(outer, "Manage Categories",
    "Organise equipment categories.");

            var card = new Panel
            {
                Location = new Point(40, nextY),
                Size = new Size(560, 450),
                BackColor = ThemeHelper.CardBg
            };
            ApplyCardStyle(outer, card);
            outer.Controls.Add(card);

            card.Controls.Add(MakeLabel("New Category Name", 24, 22));

            txtNewCategory = MakeTextBox(card, 24, 48, 360);
            txtNewCategory.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    BtnAddCategory_Click(s, EventArgs.Empty);
                }
            };

            var btnAdd = new Button
            {
                Text = "➕  Add",
                Location = new Point(394, 48),
                Size = new Size(120, 40)
            };
            StyleGreenBtn(btnAdd);
            btnAdd.Click += BtnAddCategory_Click;
            card.Controls.Add(btnAdd);

            lblCategoryMsg = new Label
            {
                Location = new Point(24, 98),
                AutoSize = false,
                Size = new Size(490, 20),
                Font = ThemeHelper.FontSmall,
                ForeColor = ThemeHelper.Danger,
                BackColor = Color.Transparent,
                Text = ""
            };
            card.Controls.Add(lblCategoryMsg);

            card.Controls.Add(MakeLabel("Existing Categories", 24, 130));

            lstCategories = new ListBox
            {
                Location = new Point(24, 158),
                Size = new Size(490, 210),
                Font = ThemeHelper.FontDefault,
                BorderStyle = BorderStyle.FixedSingle,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 32,
                IntegralHeight = false
            };
            lstCategories.DrawItem += LstCategories_DrawItem;
            card.Controls.Add(lstCategories);

            var btnDelete = new Button
            {
                Text = "🗑  Delete Selected",
                Location = new Point(24, 382),
                Size = new Size(170, 36)
            };
            StyleGrayBtn(btnDelete);
            btnDelete.Click += BtnDeleteCategory_Click;
            card.Controls.Add(btnDelete);

            return outer;
        }

        private void LoadCategories()
        {
            var result = new CategoryService().GetAll();
            _categories = result.Success ? (result.Data ?? new List<Category>()) : new List<Category>();

            if (lstCategories == null) return;
            lstCategories.Items.Clear();
            foreach (var c in _categories)
                lstCategories.Items.Add(c.Name);
        }

        private void BtnAddCategory_Click(object? sender, EventArgs e)
        {
            lblCategoryMsg.Text = "";
            string name = txtNewCategory.Text.Trim();

            var result = new CategoryService().Add(name);
            if (!result.Success)
            {
                lblCategoryMsg.ForeColor = ThemeHelper.Danger;
                lblCategoryMsg.Text = result.ErrorMessage ?? "Could not add category.";
                return;
            }

            txtNewCategory.Text = "";
            lblCategoryMsg.ForeColor = ThemeHelper.Success;
            lblCategoryMsg.Text = $"✅ '{name}' added.";
            LoadCategories();
        }

        private void BtnDeleteCategory_Click(object? sender, EventArgs e)
        {
            if (lstCategories.SelectedIndex < 0)
            {
                lblCategoryMsg.ForeColor = ThemeHelper.Danger;
                lblCategoryMsg.Text = "Select a category to delete.";
                return;
            }

            int index = lstCategories.SelectedIndex;
            if (index >= _categories.Count) return;
            var selected = _categories[index];

            int usageCount = 0;
            try
            {
                using var db = new InventoryDbContext();
                usageCount = db.Equipment.Count(e => e.Category != null && e.Category.ToLower() == selected.Name.ToLower());
            }
            catch { }

            bool reassign = false;
            if (usageCount > 0)
            {
                var choice = MessageBox.Show(
                    $"Category '{selected.Name}' is currently assigned to {usageCount} equipment item(s).\n\n" +
                    $"Would you like to reassign these {usageCount} item(s) to 'Uncategorized' and delete '{selected.Name}'?\n\n" +
                    "(Click Yes to reassign to Uncategorized and delete, or No to cancel)",
                    "Category In Use",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                if (choice != DialogResult.Yes) return;
                reassign = true;
            }
            else
            {
                if (MessageBox.Show($"Delete category '{selected.Name}'?", "Confirm Delete",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            }

            var result = new CategoryService().Delete(selected.Id, reassignOrphanedToUncategorized: reassign);
            if (!result.Success)
            {
                lblCategoryMsg.ForeColor = ThemeHelper.Danger;
                lblCategoryMsg.Text = result.ErrorMessage ?? "Could not delete category.";
                return;
            }

            lblCategoryMsg.ForeColor = ThemeHelper.Success;
            lblCategoryMsg.Text = reassign
                ? $"🗑 '{selected.Name}' deleted. {usageCount} item(s) reassigned to 'Uncategorized'."
                : $"🗑 '{selected.Name}' deleted.";
            LoadCategories();
        }

        private void LstCategories_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;

            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

            using var bg = new SolidBrush(selected ? ThemeHelper.Accent : ThemeHelper.CardBg);
            e.Graphics.FillRectangle(bg, e.Bounds);

            string text = lstCategories.Items[e.Index]?.ToString() ?? "";

            using var numFont = new Font("Segoe UI", 9f, FontStyle.Bold);
            using var numBrush = new SolidBrush(selected ? Color.White : ThemeHelper.TextSecondary);
            e.Graphics.DrawString($"{e.Index + 1}.", numFont, numBrush, e.Bounds.X + 12, e.Bounds.Y + 8);

            using var txtBrush = new SolidBrush(selected ? Color.White : ThemeHelper.TextPrimary);
            e.Graphics.DrawString(text, ThemeHelper.FontDefault, txtBrush, e.Bounds.X + 42, e.Bounds.Y + 8);

            using var linePen = new Pen(SidebarDivider, 1f);
            e.Graphics.DrawLine(linePen, e.Bounds.X, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            e.DrawFocusRectangle();
        }

        // ══════════════════════════════════════════════════════════════
        //  SYSTEM CONFIGURATION PANEL  — Admin-only DB connection settings
        // ══════════════════════════════════════════════════════════════
        private Panel BuildSystemConfigPanel()
        {
            var outer = new Panel
            {
                BackColor = PageBackground,
                AutoScroll = true
            };

            var (title, subtitle, nextY) = AddSectionHeader(outer, "System Configuration (Admin)",
                "Manage database connection and application updates.");

            // ═══ Database Connection Details card ═══
            var card = new Panel
            {
                Location = new Point(40, nextY),
                Size = new Size(560, 500), // temporary — recalculated below once content is laid out
                BackColor = ThemeHelper.CardBg
            };
            outer.Controls.Add(card);

            card.Controls.Add(new Label
            {
                Text = "Database Connection Details",
                Font = new Font("Segoe UI Semibold", 11f),
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = true,
                Location = new Point(24, 20),
                BackColor = Color.Transparent
            });

            int y = 54;
            card.Controls.Add(MakeLabel("Database Server (IP)", 24, y)); y += 26;
            var txtDbServer = MakeTextBox(card, 24, y, 490); y += 54;

            card.Controls.Add(MakeLabel("Database Name", 24, y)); y += 26;
            var txtDbName = MakeTextBox(card, 24, y, 490); y += 54;

            card.Controls.Add(MakeLabel("Database Username", 24, y)); y += 26;
            var txtDbUser = MakeTextBox(card, 24, y, 490); y += 54;

            card.Controls.Add(MakeLabel("Database Password", 24, y)); y += 26;
            var txtDbPass = MakeTextBox(card, 24, y, 490);
            txtDbPass.UseSystemPasswordChar = true;

            // Eye icon to toggle password visibility — sits inside the same
            // rounded input panel that MakeTextBox created (txtDbPass.Parent).
            var dbPassInputPanel = (Panel)txtDbPass.Parent!;
            var eyeIconDbPass = new Label
            {
                Text = "👁",
                Font = new Font("Segoe UI Emoji", 9.5f),
                ForeColor = ThemeHelper.TextSecondary,
                AutoSize = false,
                Size = new Size(28, 40),
                Location = new Point(dbPassInputPanel.Width - 34, 0),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            dbPassInputPanel.Controls.Add(eyeIconDbPass);
            eyeIconDbPass.BringToFront();
            txtDbPass.Width -= 26; // make room so typed text doesn't sit under the icon

            eyeIconDbPass.Click += (s, e) =>
            {
                txtDbPass.UseSystemPasswordChar = !txtDbPass.UseSystemPasswordChar;
                eyeIconDbPass.ForeColor = txtDbPass.UseSystemPasswordChar
                    ? ThemeHelper.TextSecondary
                    : ThemeHelper.Accent;
            };

            y += 60;

            var lblDbMsg = new Label
            {
                Location = new Point(24, y),
                Size = new Size(490, 20),
                Font = ThemeHelper.FontSmall,
                ForeColor = ThemeHelper.Danger,
                BackColor = Color.Transparent,
                Text = ""
            };
            card.Controls.Add(lblDbMsg);
            y += 26;

            var btnTest = new Button
            {
                Text = "✔  Test Connection",
                Location = new Point(24, y),
                Size = new Size(170, 38)
            };
            StyleGreenBtn(btnTest);
            card.Controls.Add(btnTest);

            var btnSaveConn = new Button
            {
                Text = "💾  Save Connection",
                Location = new Point(202, y),
                Size = new Size(170, 38),
                Enabled = false
            };
            StyleGrayBtn(btnSaveConn);
            card.Controls.Add(btnSaveConn);

            // ═══ Connection Status card ═══
            var statusCard = new Panel
            {
                Location = new Point(620, nextY),
                Size = new Size(340, 200),
                BackColor = ThemeHelper.CardBg
            };
            ApplyCardStyle(outer, statusCard);
            outer.Controls.Add(statusCard);

            statusCard.Controls.Add(new Label
            {
                Text = "Connection Status",
                Font = new Font("Segoe UI Semibold", 11f),
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = true,
                Location = new Point(24, 20),
                BackColor = Color.Transparent
            });

            statusCard.Controls.Add(MakeLabel("Current Status", 24, 56));
            _lblConnStatus = new Label
            {
                Location = new Point(24, 74),
                AutoSize = true,
                Font = ThemeHelper.FontDefault,
                BackColor = Color.Transparent
            };
            statusCard.Controls.Add(_lblConnStatus);

            statusCard.Controls.Add(MakeLabel("Active Server", 24, 104));
            _lblConnServer = new Label
            {
                Location = new Point(24, 122),
                AutoSize = true,
                Font = ThemeHelper.FontDefault,
                ForeColor = ThemeHelper.TextPrimary,
                BackColor = Color.Transparent
            };
            statusCard.Controls.Add(_lblConnServer);

            statusCard.Controls.Add(MakeLabel("Last Successful Connection", 24, 148));
            _lblConnLast = new Label
            {
                Location = new Point(24, 166),
                AutoSize = true,
                Font = ThemeHelper.FontDefault,
                ForeColor = ThemeHelper.TextPrimary,
                BackColor = Color.Transparent
            };
            statusCard.Controls.Add(_lblConnLast);

            // ── Load current saved values into the fields ──
            void RefreshFromSaved()
            {
                try
                {
                    var s = Services.DbConnectionSettingsService.Load();
                    txtDbServer.Text = s.Server;
                    txtDbName.Text = s.Database;
                    txtDbUser.Text = s.Username;
                    txtDbPass.Text = "";
                    _lblConnServer.Text = $"{s.Database} · {s.Server}";

                    var pwd = Services.DbConnectionSettingsService.DecryptPassword(s);
                    bool ok = Services.DbConnectionSettingsService.TestConnection(s, pwd, out _);
                    _lblConnStatus.Text = ok ? "🟢 Connected" : "🔴 Disconnected";
                    _lblConnStatus.ForeColor = ok ? ThemeHelper.Success : ThemeHelper.Danger;
                    _lblConnLast.Text = ok ? DateTime.Now.ToString("yyyy-MM-dd · h:mm tt") : "—";
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "SettingsForm.BuildSystemConfigPanel.RefreshFromSaved");
                }
            }
            RefreshFromSaved();

            btnTest.Click += (s, e) =>
            {
                var settings = new Models.DbConnectionSettings
                {
                    Server = txtDbServer.Text.Trim(),
                    Port = 3306,
                    Database = txtDbName.Text.Trim(),
                    Username = txtDbUser.Text.Trim(),
                    ServerVersion = "11.8.6-mariadb"
                };
                if (Services.DbConnectionSettingsService.TestConnection(settings, txtDbPass.Text, out var err))
                {
                    lblDbMsg.ForeColor = ThemeHelper.Success;
                    lblDbMsg.Text = "✅ Connection successful.";
                    btnSaveConn.Enabled = true;
                }
                else
                {
                    lblDbMsg.ForeColor = ThemeHelper.Danger;
                    lblDbMsg.Text = "❌ " + err;
                    btnSaveConn.Enabled = false;
                }
            };

            btnSaveConn.Click += (s, e) =>
            {
                var settings = new Models.DbConnectionSettings
                {
                    Server = txtDbServer.Text.Trim(),
                    Port = 3306,
                    Database = txtDbName.Text.Trim(),
                    Username = txtDbUser.Text.Trim(),
                    ServerVersion = "11.8.6-mariadb"
                };
                Services.DbConnectionSettingsService.Save(settings, txtDbPass.Text);
                ToastHelper.Show(this, "Connection saved. New connections will use this immediately.", ToastType.Success);
                RefreshFromSaved();
                btnSaveConn.Enabled = false;
            };

            // Auto-size the card to whatever the last control actually needs, plus padding.
            int cardBottom = 0;
            foreach (Control c in card.Controls)
                cardBottom = Math.Max(cardBottom, c.Bottom);
            card.Height = cardBottom + 24;
            ApplyCardStyle(outer, card);

            return outer;
        }

        // ══════════════════════════════════════════════════════════════
        //  LOAD / SAVE SETTINGS
        // ══════════════════════════════════════════════════════════════
        private static bool _appSettingsColumnsEnsured = false;

        private static void EnsureAppSettingsColumns(InventoryDbContext db)
        {
            if (_appSettingsColumnsEnsured) return;
            try
            {
                try { db.Database.ExecuteSqlRaw("ALTER TABLE app_settings ADD COLUMN company_logo_base64 LONGTEXT NULL"); } catch { }
                try { db.Database.ExecuteSqlRaw("ALTER TABLE app_settings ADD COLUMN auto_daily_backup TINYINT(1) NOT NULL DEFAULT 0"); } catch { }
                _appSettingsColumnsEnsured = true;
            }
            catch { }
        }

        private void ApplyLogoPreview(string? base64)
        {
            if (_logoPictureBox == null || _lblLogoInitial == null) return;
            if (!string.IsNullOrWhiteSpace(base64))
            {
                try
                {
                    byte[] bytes = Convert.FromBase64String(base64);
                    using var ms = new MemoryStream(bytes);
                    _logoPictureBox.Image?.Dispose();
                    _logoPictureBox.Image = Image.FromStream(ms);
                    _logoPictureBox.Visible = true;
                    _lblLogoInitial.Visible = false;
                    return;
                }
                catch { }
            }
            _logoPictureBox.Image?.Dispose();
            _logoPictureBox.Image = null;
            _logoPictureBox.Visible = false;
            _lblLogoInitial.Visible = true;
            string t = txtCompany?.Text?.Trim() ?? "";
            _lblLogoInitial.Text = t.Length > 0 ? char.ToUpperInvariant(t[0]).ToString() : "A";
        }

        private void LoadSettings()
        {
            try
            {
                using var db = new InventoryDbContext();
                EnsureAppSettingsColumns(db);
                _current = db.AppSettings.FirstOrDefault();

                if (_current == null)
                {
                    _current = new AppSetting
                    {
                        CompanyName = "AssetPilot",
                        Theme = "Light",
                        DbServer = "localhost",
                        DbName = "inventory_management",
                        PrinterName = "",
                        LabelWidthMm = 62,
                        LabelHeightMm = 29
                    };
                    db.AppSettings.Add(_current);
                    db.SaveChanges();
                }

                txtCompany.Text = _current.CompanyName;
                txtPrinterName.Text = _current.PrinterName ?? "";
                txtLabelWidth.Text = (_current.LabelWidthMm ?? 62).ToString();
                txtLabelHeight.Text = (_current.LabelHeightMm ?? 29).ToString();

                _originalCompanyName = txtCompany.Text.Trim();
                _originalLogoBase64 = _current.CompanyLogoBase64;
                _pendingLogoBase64 = _current.CompanyLogoBase64;
                _originalAutoDailyBackup = _current.AutoDailyBackup;

                ApplyLogoPreview(_current.CompanyLogoBase64);

                if (_chkAutoDailyBackup != null)
                    _chkAutoDailyBackup.Checked = _current.AutoDailyBackup;

                if (_btnSaveGeneral != null) _btnSaveGeneral.Enabled = false;
                if (_btnDiscardGeneral != null) _btnDiscardGeneral.Enabled = false;
                if (btnSave != null) btnSave.Enabled = false;
                if (_lblSavedPill != null) _lblSavedPill.Visible = false;

                var dbConn = Services.DbConnectionSettingsService.Load();
                if (_lblDbValue != null)
                {
                    _lblDbValue.Text = $"{dbConn.Database} · {dbConn.Server}";
                    _settingsToolTip.SetToolTip(_lblDbValue, _lblDbValue.Text);
                }
                if (_lblLastBackupValue != null)
                    _settingsToolTip.SetToolTip(_lblLastBackupValue, _lblLastBackupValue.Text);
                if (_lblConnStatusDot != null)
                {
                    _lblConnStatusDot.Text = "● Database connected";
                    _lblConnStatusDot.ForeColor = Color.FromArgb(34, 197, 94);
                }

                if (_lblRecordCounts != null)
                {
                    int eqCount = db.Equipment.Count();
                    int empCount = db.Employees.Count();
                    int logCount = db.EquipmentLogs.Count();
                    _lblRecordCounts.Text = $"{eqCount} equipment · {empCount} employees · {logCount} logs";
                    _settingsToolTip.SetToolTip(_lblRecordCounts, _lblRecordCounts.Text);
                }
            }
            catch (Exception ex)
            {
                if (_lblConnStatusDot != null)
                {
                    _lblConnStatusDot.Text = "● Database disconnected";
                    _lblConnStatusDot.ForeColor = ThemeHelper.Danger;
                }
                MessageBox.Show("Could not load settings: " + ex.Message,
                    "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void btnSave_Click(object? sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtCompany.Text))
            {
                MessageBox.Show("Company name cannot be empty.", "Validation",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!int.TryParse(txtLabelWidth.Text, out int lw) || lw <= 0 ||
                !int.TryParse(txtLabelHeight.Text, out int lh) || lh <= 0)
            {
                MessageBox.Show("Label width and height must be positive numbers.", "Validation",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                using var db = new InventoryDbContext();
                EnsureAppSettingsColumns(db);
                var entity = db.AppSettings.FirstOrDefault() ?? new AppSetting();
                bool isNew = entity.Id == 0;

                entity.CompanyName = txtCompany.Text.Trim();
                entity.Theme = "Light";
                entity.PrinterName = txtPrinterName.Text.Trim();
                entity.LabelWidthMm = lw;
                entity.LabelHeightMm = lh;
                entity.CompanyLogoBase64 = _pendingLogoBase64;
                if (_chkAutoDailyBackup != null)
                    entity.AutoDailyBackup = _chkAutoDailyBackup.Checked;
                entity.UpdatedAt = DateTime.Now;

                if (isNew) db.AppSettings.Add(entity);
                db.SaveChanges();
                _current = entity;

                _originalCompanyName = txtCompany.Text.Trim();
                _originalLogoBase64 = entity.CompanyLogoBase64;
                _originalAutoDailyBackup = entity.AutoDailyBackup;
                if (_btnSaveGeneral != null) _btnSaveGeneral.Enabled = false;
                if (_btnDiscardGeneral != null) _btnDiscardGeneral.Enabled = false;
                if (btnSave != null) btnSave.Enabled = false;

                // From the General/Company card: inline "✓ Saved" confirmation instead of a popup.
                if (_lblSavedPill != null && _panelGeneral.Visible)
                {
                    _lblSavedPill.Visible = true;
                    ShowSettingsToast("General settings saved.");
                }
                else
                {
                    MessageBox.Show("Settings saved successfully.", "Saved",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }

                if (_lblDbValue != null)
                {
                    var dbConn = Services.DbConnectionSettingsService.Load();
                    _lblDbValue.Text = $"{dbConn.Database} · {dbConn.Server}";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to save: " + ex.Message, "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void btnReset_Click(object? sender, EventArgs e)
        {
            if (_current == null) { LoadSettings(); return; }
            txtCompany.Text = _current.CompanyName;
            txtPrinterName.Text = _current.PrinterName ?? "";
            txtLabelWidth.Text = (_current.LabelWidthMm ?? 62).ToString();
            txtLabelHeight.Text = (_current.LabelHeightMm ?? 29).ToString();

            _originalCompanyName = txtCompany.Text.Trim();
            _pendingLogoBase64 = _current.CompanyLogoBase64;
            ApplyLogoPreview(_current.CompanyLogoBase64);

            if (_chkAutoDailyBackup != null)
                _chkAutoDailyBackup.Checked = _current.AutoDailyBackup;

            if (_btnSaveGeneral != null) _btnSaveGeneral.Enabled = false;
            if (_btnDiscardGeneral != null) _btnDiscardGeneral.Enabled = false;
            if (btnSave != null) btnSave.Enabled = false;
            if (_lblSavedPill != null) _lblSavedPill.Visible = false;
        }

        private void btnTestPrint_Click(object? sender, EventArgs e)
        {
            if (!int.TryParse(txtLabelWidth.Text, out int lw) || lw <= 0) lw = 62;
            if (!int.TryParse(txtLabelHeight.Text, out int lh) || lh <= 0) lh = 29;

            string printerName = txtPrinterName.Text.Trim();
            string companyName = txtCompany.Text.Trim().Length > 0
                ? txtCompany.Text.Trim() : "AssetPilot";

            try
            {
                var gen = new QRCodeGenerator();
                var data = gen.CreateQrCode("TEST-LABEL-001", QRCodeGenerator.ECCLevel.Q);
                var qr = new QRCode(data);
                using var bmp = qr.GetGraphic(4);

                var pd = new PrintDocument();
                if (!string.IsNullOrWhiteSpace(printerName))
                    pd.PrinterSettings.PrinterName = printerName;

                pd.DefaultPageSettings.PaperSize =
                    new PaperSize("Label", (int)(lw * 3.937), (int)(lh * 3.937));
                pd.DefaultPageSettings.Margins = new Margins(10, 10, 10, 10);

                pd.PrintPage += (s, ev) =>
                {
                    var g = ev.Graphics!;
                    var bounds = ev.PageBounds;
                    int qrSz = Math.Min(bounds.Height - 20, 80);
                    g.DrawImage(bmp, new Rectangle(
                        bounds.X + 5, bounds.Y + (bounds.Height - qrSz) / 2, qrSz, qrSz));
                    int tx = bounds.X + qrSz + 12;
                    int tw = bounds.Width - qrSz - 20;
                    using var bf = new Font("Segoe UI", 8f, FontStyle.Bold);
                    using var sf = new Font("Segoe UI", 6.5f);
                    g.DrawString(companyName, bf, Brushes.Black,
                        new RectangleF(tx, bounds.Y + 6, tw, 18));
                    g.DrawString("TEST-LABEL-001", bf, Brushes.Black,
                        new RectangleF(tx, bounds.Y + 22, tw, 18));
                    g.DrawString("Status: In Store", sf, Brushes.DimGray,
                        new RectangleF(tx, bounds.Y + 38, tw, 16));
                    g.DrawString(DateTime.Now.ToString("yyyy-MM-dd"), sf, Brushes.DimGray,
                        new RectangleF(tx, bounds.Y + 52, tw, 16));
                    ev.HasMorePages = false;
                };

                using var ppd = new PrintPreviewDialog
                {
                    Document = pd,
                    Width = 600,
                    Height = 400,
                    StartPosition = FormStartPosition.CenterParent,
                    Text = "Label Preview"
                };
                ppd.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Test print failed: " + ex.Message, "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  UI HELPERS
        // ══════════════════════════════════════════════════════════════

        /// Builds a section title + subtitle pair with the subtitle positioned
        /// relative to the title's ACTUAL rendered height — not a fixed offset.
        /// Fixes overlap at non-100% DPI/font scaling, where a fixed pixel gap
        /// no longer matches the title's real height.
        private static (Label title, Label subtitle, int nextY) AddSectionHeader(
            Panel outer, string titleText, string subtitleText, int x = 40, int titleY = 32)
        {
            var title = new Label
            {
                Text = titleText,
                Font = new Font("Segoe UI Semibold", 16f),
                ForeColor = ThemeHelper.TextPrimary,
                AutoSize = true,
                Location = new Point(x, titleY)
            };
            outer.Controls.Add(title);

            var subtitle = MakeSubtitle(subtitleText, x, title.Bottom + 6);
            outer.Controls.Add(subtitle);

            return (title, subtitle, subtitle.Bottom + 28);
        }

        private static Label MakeSubtitle(string text, int x, int y) => new Label
        {
            Text = text,
            Font = new Font("Segoe UI", 9f),
            ForeColor = SubtitleColor,
            AutoSize = true,
            Location = new Point(x, y),
            BackColor = Color.Transparent
        };

        /// Rounded card with a 1px border and a soft drop-shadow painted on
        /// the parent panel behind it (native WinForms controls can't cast
        /// their own shadow, so the shadow is drawn on `parent` just before
        /// the card's location, then the card sits on top of it).
        private static void ApplyCardStyle(Panel parent, Panel card, Color? borderColor = null)
        {
            parent.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var shadowRect = new Rectangle(card.Left + 2, card.Top + 3, card.Width - 1, card.Height - 1);
                using var shadowPath = RoundedPath(shadowRect, 14);
                using var shadowBrush = new SolidBrush(CardShadowColor);
                g.FillPath(shadowBrush, shadowPath);
            };

            card.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = RoundedPath(
                    new Rectangle(0, 0, card.Width - 1, card.Height - 1), 14);
                card.Region = new Region(path);
                using var pen = new Pen(borderColor ?? SidebarDivider, 1f);
                g.DrawPath(pen, path);
            };
        }

        private static Label MakeLabel(string text, int x, int y) => new Label
        {
            Text = text,
            AutoSize = true,
            Location = new Point(x, y),
            Font = ThemeHelper.FontBold,
            ForeColor = ThemeHelper.TextPrimary,
            BackColor = Color.Transparent
        };

        private static TextBox MakeTextBox(Panel parent, int x, int y, int width, string placeholder = "")
        {
            Color inputBorder = Color.FromArgb(209, 213, 219);
            Color focusBorder = Color.FromArgb(0x52, 0xA2, 0x3F);
            Color currentBorder = inputBorder;

            var inputPanel = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(width, 40),
                BackColor = ThemeHelper.CardBg
            };
            parent.Controls.Add(inputPanel);

            void RoundInput(object? s, EventArgs e)
            {
                if (inputPanel.Width <= 0 || inputPanel.Height <= 0) return;
                using var path = RoundedRectPath(new RectangleF(0, 0, inputPanel.Width, inputPanel.Height), 8f);
                inputPanel.Region = new Region(path);
            }
            inputPanel.Resize += RoundInput;
            RoundInput(null, EventArgs.Empty);

            inputPanel.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = RoundedRectPath(new RectangleF(0.5f, 0.5f, inputPanel.Width - 1, inputPanel.Height - 1), 8f);
                using var pen = new Pen(currentBorder, 1f);
                e.Graphics.DrawPath(pen, path);
            };

            var txt = new TextBox
            {
                Font = ThemeHelper.FontDefault,
                ForeColor = ThemeHelper.TextPrimary,
                BackColor = ThemeHelper.CardBg,
                BorderStyle = BorderStyle.None,
                Location = new Point(14, 11),
                Size = new Size(inputPanel.Width - 28, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            if (!string.IsNullOrEmpty(placeholder))
                txt.PlaceholderText = placeholder;
            inputPanel.Controls.Add(txt);

            // Green focus ring — same accent as the Change Password fields
            txt.Enter += (s, e) => { currentBorder = focusBorder; inputPanel.Invalidate(); };
            txt.Leave += (s, e) => { currentBorder = inputBorder; inputPanel.Invalidate(); };

            return txt;
        }

        private static void StyleGreenBtn(Button btn)
        {
            btn.BackColor = ThemeHelper.Accent;
            btn.ForeColor = Color.White;
            btn.FlatStyle = FlatStyle.Flat;
            btn.Font = new Font("Segoe UI Semibold", 9f);
            btn.Cursor = Cursors.Hand;
            btn.UseVisualStyleBackColor = false;
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = ThemeHelper.Header;
        }

        private static void StyleGrayBtn(Button btn)
        {
            btn.BackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(50, 54, 62) : Color.FromArgb(243, 244, 246);
            btn.ForeColor = ThemeHelper.TextPrimary;
            btn.FlatStyle = FlatStyle.Flat;
            btn.Font = new Font("Segoe UI", 9f);
            btn.Cursor = Cursors.Hand;
            btn.UseVisualStyleBackColor = false;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = ThemeHelper.InputBorder;
            btn.FlatAppearance.MouseOverBackColor = ThemeHelper.IsDarkMode ? Color.FromArgb(65, 68, 76) : Color.FromArgb(229, 231, 235);
        }

        private static void StyleRedBtn(Button btn)
        {
            btn.BackColor = ThemeHelper.Danger;
            btn.ForeColor = Color.White;
            btn.FlatStyle = FlatStyle.Flat;
            btn.Font = new Font("Segoe UI Semibold", 9f);
            btn.Cursor = Cursors.Hand;
            btn.UseVisualStyleBackColor = false;
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(185, 28, 28);
        }

        private static void StyleDangerOutlineBtn(Button btn)
        {
            btn.BackColor = ThemeHelper.CardBg;
            btn.ForeColor = ThemeHelper.Danger;
            btn.FlatStyle = FlatStyle.Flat;
            btn.Font = new Font("Segoe UI Semibold", 9f);
            btn.Cursor = Cursors.Hand;
            btn.UseVisualStyleBackColor = false;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = Color.FromArgb(252, 165, 165);
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(254, 226, 226);
        }

        private static GraphicsPath RoundedPath(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private sealed class ToggleSwitch : Control
        {
            private bool _checked;
            public bool Checked
            {
                get => _checked;
                set
                {
                    if (_checked == value) return;
                    _checked = value;
                    Invalidate();
                    CheckedChanged?.Invoke(this, EventArgs.Empty);
                }
            }

            public event EventHandler? CheckedChanged;

            public ToggleSwitch()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.ResizeRedraw |
                         ControlStyles.UserPaint |
                         ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
                Cursor    = Cursors.Hand;
                Size      = new Size(46, 24);
            }

            protected override void OnClick(EventArgs e)
            {
                base.OnClick(e);
                Checked = !Checked;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                int w = Width - 1;
                int h = Height - 1;
                int r = h / 2;

                Color trackColor = _checked
                    ? ThemeHelper.Accent
                    : (ThemeHelper.IsDarkMode ? Color.FromArgb(71, 85, 105) : Color.FromArgb(203, 213, 225));

                using (var trackPath = new GraphicsPath())
                {
                    trackPath.AddArc(0, 0, h, h, 90, 180);
                    trackPath.AddArc(w - h, 0, h, h, 270, 180);
                    trackPath.CloseFigure();
                    using var trackBrush = new SolidBrush(trackColor);
                    g.FillPath(trackBrush, trackPath);
                }

                int thumbD = h - 4;
                int thumbX = _checked ? (w - thumbD - 2) : 2;
                int thumbY = 2;

                using (var shadowBrush = new SolidBrush(Color.FromArgb(35, 0, 0, 0)))
                    g.FillEllipse(shadowBrush, thumbX, thumbY + 1, thumbD, thumbD);

                g.FillEllipse(Brushes.White, thumbX, thumbY, thumbD, thumbD);
            }
        }
    }
}