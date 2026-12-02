# AssetPilot — Developer Guide

Comprehensive technical reference for **AssetPilot** (`Inventory Management System`), detailing the architecture, every core functionality, and what each file in the repository does.

---

## 1. Project Overview & Tech Stack

| Item | Details |
|---|---|
| **Application Name** | AssetPilot (`AssemblyName`: `AssetPilot.exe`) |
| **Framework** | .NET 8.0 Windows Forms (`net8.0-windows`, `UseWindowsForms`) |
| **Root Namespace** | `Inventory_Management_System` |
| **Database** | MySQL / MariaDB via `Pomelo.EntityFrameworkCore.MySql` (`8.0.2`) & `Microsoft.EntityFrameworkCore` (`8.0.8`) |
| **Exports & Printing** | `ClosedXML` (`0.105.0`, Excel/CSV), `QuestPDF` (`2026.7.1`, PDF reports), `QRCoder` (`1.8.0`, QR labels) |
| **Security** | `BCrypt-Net-Next` (`Libs/BCrypt-Net-Next.dll`) for password hashing; DPAPI-protected DB credentials |
| **User Guide / SOP** | See [`APP_SOP.md`](APP_SOP.md) for detailed feature-by-feature specifications and UI conventions |

---

## 2. Folder Structure

```text
Inventory Management System/
├── Program.cs                        # Application entry point & startup pipeline
├── Inventory Management System.csproj # Project file, NuGet packages, build config
├── inventory_management.sql          # Base MySQL schema & seed script
├── APP_SOP.md                        # Living Standard Operating Procedure & feature spec
├── DEVELOPER_GUIDE.md                # This developer reference
├── Forms/                            # All WinForms screens, dialogs, popups, and panels
├── Services/                         # Business logic, DB queries, auth, audit, reporting
├── Models/                           # EF Core entities & InventoryDbContext
├── Helpers/                          # UI helpers, theming, QR/printing, time, notifications, logging
├── Migrations/                       # EF Core migration snapshots
├── Properties/                       # Embedded resources (Resources.Designer.cs / .resx)
├── Images/                           # App icons, logo, and login illustrations
├── Assets/                           # App icon (logo.ico)
└── Libs/                             # Local third-party DLLs (BCrypt-Net-Next.dll)
```

> **Note:** `bcrypt.net/` is an excluded upstream source folder (`<Compile Remove="bcrypt.net\**\*.cs" />` in the `.csproj`); the app links `Libs/BCrypt-Net-Next.dll` directly.

---

## 3. Application Startup & Lifecycle

1. **`Program.Main()`** (`Program.cs`):
   - Initializes WinForms configuration (`ApplicationConfiguration.Initialize()`).
   - Loads saved Light/Dark theme preference (`ThemeHelper.LoadTheme()`).
   - Seeds default DB connection settings if missing (`DbConnectionSettingsService.SeedIfMissing(...)`).
   - Checks DB connectivity (`CanConnect()`); if unreachable, opens **`DbBootstrapForm`** so the user can configure/test the MySQL server before proceeding.
   - Runs `TransactionService.UpdateStatus()` to mark overdue Check-Outs automatically.
   - Shows **`LoginForm`**; upon `DialogResult.OK`, configures `QuestPDF.Settings.License = LicenseType.Community` and launches **`DashboardForm`**.

2. **Navigation Shell (`DashboardForm`)**:
   - Hosts a collapsible/animated left sidebar, top header bar (global search, theme toggle, notification bell, profile menu), and a central `panelContent` container where child forms (`EquipmentForm`, `AllocationForm`, etc.) are embedded (`TopLevel = false`, `Dock = DockStyle.Fill`).
   - Role-based access control (`AuthService.IsAdmin`) gates Admin-only screens (`DecommissionForm`, `DeletedItemsForm`, and `SettingsForm`'s `System Configuration` tab).

---

## 4. Core Functionalities

- **Authentication & RBAC (`LoginForm`, `AuthService`, `PasswordHelper`, `RecoveryPinHelper`)**:
  - Username/password login with BCrypt verification (and transparent upgrade from legacy hashes), user active-status checks, forgot-password / Master Recovery PIN flow, and `Admin` vs `Operator` roles via `UserRole`.
- **Equipment Management (`EquipmentForm`, `AddEditEquipmentForm`, `EquipmentDetailPopup`, `EquipmentService`)**:
  - Full CRUD, category/status/location filtering, fuzzy search, picture upload, Excel import/export + template download (`ExcelHelper`), QR label printing (`LabelPrinter`), and soft-delete (`IsDeleted`) to the recycle bin (`DeletedItemsForm`).
- **Allocations & Approvals (`AllocationForm`, `AllocationDetailPopup`, `AllocationService`)**:
  - Assign equipment to employees or locations with `pending` → `approved` / `rejected` workflow. Active pending allocations trigger urgent notifications in `NotificationHelper`.
- **Returns & Maintenance (`ReturnsForm`, `ReturnDetailPopup`, `MaintenanceService`)**:
  - Process equipment returns (condition assessment, return date, notes) and open/close repair/maintenance records (`under_repair` status).
- **Transfers (`TransferForm`, `EquipmentLocationHistory`)**:
  - Move equipment between locations while recording `EquipmentLocationHistory` audit trails.
- **Check-In / Check-Out & History (`CheckInOutForm`, `CheckInOutHistoryPanel`, `TransactionService`)**:
  - Fast check-out and check-in workflow (with expected return dates and automatic `Overdue` status detection) plus a dedicated history panel with filters and CSV export.
- **QR Code Generation & Scanner (`QRHelper`, `QrHelperWrapper`, `QRScannerForm`, `LabelPrinter`)**:
  - Generate QR codes for equipment codes, print physical labels with company branding and configurable dimensions (`mm`), and scan/lookup equipment via `QRScannerForm`.
- **Employees & Employee History (`EmployeesForm`, `AddEditEmployeeForm`, `EmployeeDetailPopup`, `EmployeeHistoryPanel`, `EmployeeService`)**:
  - Employee CRUD, picture upload/replace/remove, Excel import/export, and a dedicated **History** button opening `EmployeeHistoryPanel` to track creation, field-level diffs, picture changes, and soft-deletes with timestamps, action pills, date filters (including Custom range), and CSV export.
- **Locations & Categories (`LocationsForm`, `AddEditLocationForm`, `LocationService`, `CategoryStore`, `CategoryService`)**:
  - Manage physical locations and equipment categories (synced across dropdowns and Settings).
- **Reports & Exports (`ReportsForm`, `ReportService`)**:
  - Tabbed reports for **Equipment**, **Employee**, **Allocation**, **Returns**, and **Check In/Out** with date presets (`All time`, `Today`, `7 days`, `30 days`, `This year`, `Custom...`), column/sort controls, KPI summary cards, Print, PDF (`QuestPDF`), Excel (`ClosedXML`), and CSV export.
- **Audit Logs & Decommissioning (`LogsForm`, `LogDetailPopup`, `AuditService`, `DecommissionForm`, `DecommissionDetailPopup`, `SecurityAuditLogger`)**:
  - Comprehensive `equipment_logs` and `employee_logs` audit trail, plus permanent decommissioning workflow and non-deletable file-based `SecurityAuditLogger` entries for destructive admin actions.
- **Notifications (`NotificationHelper`)**:
  - Top-bar bell icon with live count badge (`RefreshNow()` every 60s) and scrollable dropdown (`520px` max height, unlimited items) surfacing **Urgent** (overdue allocations, overdue check-outs, pending allocation approvals) and **Info** (under repair, recently decommissioned) alerts with click/keyboard navigation directly to the item.
- **Settings, Backup & Danger Zone (`SettingsForm`)**:
  - **General:** Company logo & name, live DB status & record counts, manual SQL backup/restore (`mysqldump.exe` / `mysql.exe`), automatic daily backup toggle, **Danger Zone** multi-category deletion (with `Move to Deleted Items` / `Delete permanently` slider, `Back up first` toggle, `CONFIRM` + password verification, and automatic FK/history cleanup), and **Reset application** (with `RESET` + password verification and automatic pre-reset SQL/JSON backup).
  - **Users, Change Password, Printing, Categories, System Configuration:** User & PIN management, password strength & update, label printer & dimension settings, category management, and DB connection configuration.

---

## 5. Complete File-by-File Reference

### 5.1 Root Files

| File | Responsibility |
|---|---|
| `Program.cs` | Entry point (`Main`). Loads theme, seeds DB config, runs `DbBootstrapForm` if DB is unreachable, updates overdue transactions, shows `LoginForm`, and starts `DashboardForm`. |
| `Inventory Management System.csproj` | .NET 8 WinForms project definition, NuGet dependencies (`ClosedXML`, `EF Core`, `Pomelo.MySql`, `QRCoder`, `QuestPDF`), `AssetPilot` assembly metadata, and `BCrypt-Net-Next.dll` reference. |
| `inventory_management.sql` | Base SQL script defining tables, enums, foreign keys, and initial seed data for MySQL/MariaDB. |
| `APP_SOP.md` | Detailed Standard Operating Procedure documenting UI specs, color tokens, and feature behavior. |
| `DEVELOPER_GUIDE.md` | This technical file-by-file developer guide. |

---

### 5.2 Models (`Models/`)

| File | Responsibility |
|---|---|
| `InventoryDbContext.cs` | EF Core `DbContext` configuring all `DbSet<T>` properties, MySQL column mappings, relationships, and dynamic connection string from `DbConnectionSettingsService`. |
| `Equipment.cs` | Equipment asset entity (`EquipmentCode`, `Name`, `Category`, `CurrentStatus`, `IsDeleted`, `PicturePath`, navigation properties to `Allocations`, `EquipmentLocationHistories`, etc.). |
| `Allocation.cs` | Equipment allocation/assignment entity (`EquipmentId`, `EmployeeId`, `LocationId`, `Status`, `AllocationDate`, `ExpectedReturnDate`, `ActualReturnDate`, `PreviousAllocationId`). |
| `Transaction.cs` | Check-In / Check-Out transaction entity (`TransactionType`, `Status`, `IssuedTo`, `ExpectedReturn`, `condition_before`, `condition_after`). |
| `MaintenanceRecord.cs` | Repair/maintenance tracking entity linked to `Equipment`. |
| `EquipmentLocationHistory.cs` | Location transfer history entity linking `Equipment` and `Location` (`LocationId`). |
| `EquipmentLog.cs` | Audit log entity for equipment, allocation, settings, and mirrored employee actions (`equipment_logs`). |
| `Employee.cs` | Employee entity (`EmployeeCode`, `FullName`, `Designation`, `Email`, `Phone`, `IsActive`, `DefaultLocationId`, `PicturePath`). |
| `EmployeeLog.cs` | Dedicated audit log entity for employee CRUD and picture changes (`employee_logs`). |
| `Location.cs` | Physical location entity (`LocationName`, address/details). |
| `Category.cs` | Equipment category entity (`CategoryName`). |
| `ProcurementType.cs` | Procurement type lookup entity. |
| `User.cs` | Application user account entity (`Username`, `FullName`, `Email`, `PasswordHash`, `IsActive`, `PicturePath`, PIN fields). |
| `Role.cs` | Role lookup entity (`Admin`, `Operator`). |
| `UserRole.cs` | Junction entity mapping `User` ↔ `Role`. |
| `AppSetting.cs` | Application settings entity (`CompanyName`, `Theme`, `DbServer`, `DbName`, `PrinterName`, `LabelWidthMm`, `LabelHeightMm`, `CompanyLogoBase64`, `AutoDailyBackup`). |
| `Dbconnectionsettings.cs` | Serializable POCO (`DbConnectionSettings`) for storing MySQL server, port, database, username, encrypted password, and server version locally. |

---

### 5.3 Services (`Services/`)

| File | Responsibility |
|---|---|
| `AuthService.cs` | Static session state (`CurrentUserId`, `CurrentUsername`, `CurrentRole`, `IsAdmin`), role resolution (`SetCurrentUser`), logout (`ClearCurrentUser`), and current-user password verification (`VerifyCurrentPassword`). |
| `Dbconnectionsettingsservice.cs` | Loads, saves, seeds, and DPAPI-encrypts/decrypts `DbConnectionSettings` in `%AppData%\AssetPilot\`. |
| `EquipmentService.cs` | Equipment CRUD, paginated/filtered queries, soft-delete/restore, permanent delete, and audit logging. |
| `AllocationService.cs` | Creates, approves, rejects, and completes equipment allocations and returns. |
| `TransactionService.cs` | Check-Out / Check-In processing, history queries, and `UpdateStatus()` to mark expired Check-Outs as `Overdue`. |
| `EmployeeService.cs` | Employee CRUD, soft-delete, and automatic field-level diff + picture change logging to `AuditService`. |
| `LocationService.cs` | Location CRUD and lookup queries. |
| `CategoryService.cs` | Category CRUD and usage checks against `Equipment`. |
| `MaintenanceService.cs` | Opens, updates, and closes `MaintenanceRecord` entries and syncs equipment repair status. |
| `AuditService.cs` | Central audit logger for `EquipmentLogs` and `EmployeeLogs`, including `EnsureEmployeeLogsTable()`, `BuildEmployeeDiff()`, and action constants. |
| `ReportService.cs` | Aggregates data for Equipment, Employee, Allocation, Returns, and Check In/Out reports with date/location/status filtering. |

---

### 5.4 Helpers (`Helpers/`)

| File | Responsibility |
|---|---|
| `ThemeHelper.cs` | Global Light/Dark mode palette, fonts, form/control styling (`StyleDataGridView`, `StyleButton`, `StyleSecondaryButton`, `StyleTextBox`, `StyleComboBox`), and theme persistence. |
| `IThemableForm.cs` | Interface (`ApplyTheme()`) implemented by child forms so `DashboardForm` can re-theme all open screens live. |
| `NotificationHelper.cs` | Attaches the top-bar notification bell & badge (`AttachBell`), queries urgent/info alerts (`GetNotifications`), and renders the scrollable keyboard-navigable dropdown (`BuildDropdown`). |
| `Audit` / `Logger.cs` | General application error/exception logger writing to local log files. |
| `SecurityAuditLogger.cs` | Append-only local security audit log for sensitive admin operations (Danger Zone deletes, resets, log clears). |
| `PasswordHelper.cs` | BCrypt password hashing (`Hash`), verification (`Verify`), and hash format detection (`IsBcryptHash`). |
| `RecoveryPinHelper.cs` | Manages user PINs and Master Recovery PINs for password resets and admin recovery. |
| `QRHelper.cs` | Core QR bitmap generation using `QRCoder`. |
| `QrHelperWrapper.cs` | Convenience wrapper (`QrHelper`) for generating QR codes across forms. |
| `LabelPrinter.cs` | Formats and prints equipment QR labels using configured printer name and `LabelWidthMm`/`LabelHeightMm`. |
| `ExcelHelper.cs` | ClosedXML-based Excel/CSV import & export helpers, template generation, and status normalization. |
| `PictureStorageHelper.cs` | Saves, loads, and resolves equipment/employee/user profile images (including network share support). |
| `NetworkPaths.cs` | Resolves shared network folder paths for pictures/assets. |
| `NetworkShareHelper.cs` | Windows `WNetAddConnection2` P/Invoke wrapper for authenticating to UNC network shares. |
| `AvatarHelper.cs` | Renders circular/letter-initial avatars when no user/employee photo is present. |
| `CategoryStore.cs` | In-memory/DB-synced cache of categories shared across forms. |
| `ConfigurationHelper.cs` | App configuration reading utilities. |
| `EntitySuggestHelper.cs` | Generic floating autocomplete suggestion popup (`EntitySuggestHelper<T>`) for search/input boxes. |
| `EquipmentSuggestHelper.cs` | Specialized equipment autocomplete popup for quick code/name selection. |
| `FuzzySearchHelper.cs` | Fuzzy/subsequence string matching used by global search and filters. |
| `RoundedPanel.cs` | Custom `Panel` subclass with rounded corners and border painting. |
| `RoundedSearchBox.cs` | Helper to style rounded search inputs with placeholder and icon. |
| `ToastHelper.cs` | Non-blocking animated toast notifications (`Success`, `Info`, `Warning`, `Error`). |
| `TimeHelper.cs` | General date/time formatting helpers. |
| `PktTimeHelper.cs` | Pakistan Standard Time (PKT, UTC+5) conversion and display formatting helpers. |
| `PagedResult.cs` | Generic `PagedResult<T>` container (`Items`, `TotalCount`, `Page`, `PageSize`). |
| `ServiceResult.cs` | Generic `ServiceResult<T>` operation wrapper (`Success`, `Message`, `Data`). |

---

### 5.5 Forms (`Forms/`)

> **Convention:** Forms with a `.Designer.cs` pair split WinForms designer/field declarations (`*Form.Designer.cs`) from UI logic and event handlers (`*Form.cs`). Popups and custom panels are pure `.cs` files.

| File(s) | Responsibility |
|---|---|
| `DbBootstrapForm.cs` | First-run / fallback database connection setup dialog when MySQL cannot be reached at startup. |
| `LoginForm.cs` / `.Designer.cs` | User authentication screen, password visibility toggle, and Forgot Password / Master PIN recovery flow. |
| `DashboardForm.cs` / `.Designer.cs` | Main MDI-like shell: animated sidebar, top header bar, global search, theme switcher, notification bell, profile menu, and home dashboard KPIs/charts. |
| `EquipmentForm.cs` / `.Designer.cs` | Main equipment inventory grid with search, category/status filters, pagination, bulk import/export, QR label print, and CRUD actions. |
| `AddEditEquipmentForm.cs` | Modal dialog to create or edit an equipment item and upload its photo. |
| `EquipmentDetailPopup.cs` | Read-only detail popup showing full equipment metadata, QR code, and current status/location. |
| `AllocationForm.cs` / `.Designer.cs` | Manage equipment allocations, pending approval queue, and assignment history. |
| `AllocationDetailPopup.cs` | Detail popup for inspecting an allocation record. |
| `ReturnsForm.cs` / `.Designer.cs` | Process equipment returns and manage items needing inspection/maintenance. |
| `ReturnDetailPopup.cs` | Detail popup for inspecting a return record. |
| `TransferForm.cs` / `.Designer.cs` | Transfer equipment between locations and view transfer history. |
| `CheckInOutForm.cs` / `.Designer.cs` | Quick Check-Out / Check-In operations with overdue tracking and toggleable `CheckInOutHistoryPanel`. |
| `CheckInOutHistoryPanel.cs` | Embedded history panel for Check-In/Out transactions with filtering and export. |
| `QRScannerForm.cs` / `.Designer.cs` | Scan or enter QR/equipment codes to quickly inspect or act on an asset. |
| `EmployeesForm.cs` / `.Designer.cs` | Employee directory with search, status/holding pills, designation filter, Excel import/export, CRUD, and **History** button. |
| `AddEditEmployeeForm.cs` | Modal dialog to add or edit an employee and manage their profile picture. |
| `EmployeeDetailPopup.cs` | Detail popup showing employee info and currently held equipment. |
| `EmployeeHistoryPanel.cs` | Embedded audit history panel (`employee_logs`) with action filter pills, date range selector (including Custom dialog), pagination, and CSV export. |
| `LocationsForm.cs` / `.Designer.cs` | Manage physical locations and view assets assigned per location. |
| `AddEditLocationForm.cs` | Modal dialog to add or edit a location. |
| `LogsForm.cs` / `.Designer.cs` | System-wide audit log viewer (`equipment_logs`) with search, user/action/date filters, and color-coded entries. |
| `LogDetailPopup.cs` | Detail popup showing full `OldValue` / `NewValue` diffs for a log entry. |
| `ReportsForm.cs` / `.Designer.cs` | Multi-tab reporting screen (Equipment, Employee, Allocation, Returns, Check In/Out) with date pills, KPI cards, Print, PDF, Excel, and CSV export. |
| `DecommissionForm.cs` / `.Designer.cs` | Admin-only screen to view and approve/manage decommissioned equipment. |
| `DecommissionDetailPopup.cs` | Detail popup for inspecting a decommissioned asset. |
| `DeletedItemsForm.cs` | Admin-only recycle bin to restore soft-deleted equipment or permanently purge items. |
| `SettingsForm.cs` / `.Designer.cs` | Multi-section settings screen: **General** (Company Info + Logo, System & Backup, Danger Zone, Reset Application), **Users**, **Change Password**, **Printing**, **Categories**, and **System Configuration** (Admin-only). |
| `AddEditUserForm.cs` | Modal dialog to create or edit application users and assign roles. |
| `UserDetailPopup.cs` | Detail popup for inspecting user account details. |

---

### 5.6 Migrations (`Migrations/`)

| File | Responsibility |
|---|---|
| `20260813062054_AddReturnProcessedAt.cs` / `.Designer.cs` | EF Core migration adding return processing timestamp support. |
| `InventoryDbContextModelSnapshot.cs` | EF Core model snapshot used by EF Core tooling. |

> **Runtime Schema Guards:** In addition to EF Migrations, `AuditService.EnsureEmployeeLogsTable()` and `SettingsForm.EnsureAppSettingsColumns()` safely auto-create newly added tables/columns (`employee_logs`, `app_settings.company_logo_base64`, `app_settings.auto_daily_backup`) at runtime if an older MySQL database hasn't been migrated manually.

---

## 6. Build, Configuration & Developer Gotchas

- **Build & Run:**
  ```powershell
  dotnet build "Inventory Management System.csproj"
  ```
  Output binary: `bin/Debug/net8.0-windows/AssetPilot.exe`.
- **Local AppData Files (`%AppData%\AssetPilot\`):**
  - DB connection config (DPAPI-encrypted), `lastbackup.txt`, `mysqltools.txt` (cached paths to `mysqldump.exe` / `mysql.exe`), and `Backups/` (pre-reset/pre-delete `.sql` or `.json` safety backups).
- **WinForms `DockStyle.Top` Stacking Rule:**
  - When adding multiple `Dock = DockStyle.Top` controls in code, the **last** control added to `Controls` sits at the **very top** (z-index `0`). Always add top-docked panels/bars in **bottom-to-top** order (e.g., `Fill` grid first, then filter bar, then top bar last).
- **Labels with `&`:**
  - Always set `UseMnemonic = false` on dynamic or literal labels containing `&` (e.g., `"System & backup"`, `"Allocations & returns"`) so WinForms does not turn `&` into an underscore mnemonic.
- **DPI Scaling:**
  - Avoid fixed small heights/widths on buttons (`Height >= 28` with `Padding = 0` for pill buttons) and prefer `AutoSize = true` with `MaximumSize` for multi-line labels so text does not clip at 125%/150% Windows display scaling.
