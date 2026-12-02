// Services/AuditService.cs
using Inventory_Management_System.Models;
using Inventory_Management_System.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;

namespace Inventory_Management_System.Services
{
    public class AuditService
    {
        public const string ActionEquipmentCreated = "equipment_created";
        public const string ActionEquipmentUpdated = "equipment_updated";
        public const string ActionLocationChanged = "location_changed";
        public const string ActionAllocationRequested = "allocation_requested";
        public const string ActionAllocationApproved = "allocation_approved";
        public const string ActionAllocationRejected = "allocation_rejected";
        public const string ActionAllocationReturned = "allocation_returned";
        public const string ActionReturnUndone = "return_undone";
        public const string ActionDecommissionRequested = "decommission_requested";
        public const string ActionDecommissionApproved = "decommission_approved";
        public const string ActionDecommissionUndone = "decommission_undone";
        public const string ActionDecommissionRejected = "decommission_rejected";
        public const string ActionTransferred = "transferred";
        public const string ActionEmployeeCreated = "employee_created";
        public const string ActionEmployeeUpdated = "employee_updated";
        public const string ActionEmployeeDeleted = "employee_deleted";
        public const string ActionEmployeePictureAdded = "employee_picture_added";
        public const string ActionEmployeePictureRemoved = "employee_picture_removed";
        public const string ActionEmployeePictureReplaced = "employee_picture_replaced";
        public const string ActionLocationCreated = "location_created";
        public const string ActionLocationUpdated = "location_updated";
        public const string ActionLocationDeleted = "location_deleted";
        public const string ActionCheckedOut = "checked_out";
        public const string ActionCheckedIn = "checked_in";
        public const string ActionEquipmentDeleted = "equipment_deleted";
        public const string ActionEquipmentRestored = "equipment_restored";
        public const string ActionMaintenanceOpened = "maintenance_opened";
        public const string ActionMaintenanceResolved = "maintenance_resolved";

        private readonly int _systemUserId;

        public AuditService(int? systemUserId = null)
        {
            _systemUserId = systemUserId ?? AuthService.CurrentUserId;
        }

        private static bool _schemaEnsured = false;
        private static void EnsureEquipmentLogsNullable(InventoryDbContext db)
        {
            if (_schemaEnsured) return;
            _schemaEnsured = true;
            try
            {
                db.Database.ExecuteSqlRaw("ALTER TABLE equipment_logs MODIFY COLUMN equipment_id INT NULL;");
            }
            catch { /* already nullable or MySQL user lacks ALTER TABLE privilege */ }
        }

        public void Log(int? equipmentId, string actionType, string? oldValue = null, string? newValue = null)
        {
            int? realEqId = (equipmentId.HasValue && equipmentId.Value > 0) ? equipmentId.Value : null;

            try
            {
                using var db = new InventoryDbContext();
                EnsureEquipmentLogsNullable(db);

                var log = new EquipmentLog
                {
                    EquipmentId = realEqId,
                    ActionType = actionType,
                    ChangedByUserId = _systemUserId,
                    OldValue = oldValue,
                    NewValue = newValue,
                    CreatedAt = DateTime.UtcNow
                };
                db.EquipmentLogs.Add(log);
                db.SaveChanges();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "AuditService.Log");
                SecurityAuditLogger.Log($"Audit [{actionType}]",
                    (realEqId.HasValue ? $"EquipmentId: {realEqId.Value} | " : "") +
                    (string.IsNullOrWhiteSpace(oldValue) ? "" : $"Old: {oldValue} | ") +
                    (string.IsNullOrWhiteSpace(newValue) ? "" : $"New: {newValue}"));
            }
        }

        /// Compares two Equipment snapshots and returns short "Field: old" / "Field: new"
        /// summaries containing ONLY the fields that actually changed.
        public static (string? OldSummary, string? NewSummary) BuildEquipmentDiff(Equipment before, Equipment after)
        {
            var oldParts = new List<string>();
            var newParts = new List<string>();

            void Cmp(string label, string? oldVal, string? newVal)
            {
                string o = string.IsNullOrWhiteSpace(oldVal) ? "—" : oldVal;
                string n = string.IsNullOrWhiteSpace(newVal) ? "—" : newVal;
                if (o == n) return;
                oldParts.Add($"{label}: {o}");
                newParts.Add($"{label}: {n}");
            }

            static string FmtStatus(string? s) => s switch
            {
                "in_store" => "In Store",
                "allocated" => "Allocated",
                "decommissioned" => "Decommissioned",
                "under_repair" => "Under Repair",
                _ => s ?? "—"
            };

            Cmp("Name", before.Name, after.Name);
            Cmp("Make", before.Make, after.Make);
            Cmp("Model", before.Model, after.Model);
            Cmp("Serial Number", before.SerialNumber, after.SerialNumber);
            
            if (!(before.CurrentStatus != after.CurrentStatus && 
                 (after.CurrentStatus == "decommissioned" || after.CurrentStatus == "under_repair")))
            {
                Cmp("Status", FmtStatus(before.CurrentStatus), FmtStatus(after.CurrentStatus));
            }

            Cmp("Category", before.Category, after.Category);
            Cmp("Purchase Date", before.PurchaseDate?.ToString("yyyy-MM-dd"), after.PurchaseDate?.ToString("yyyy-MM-dd"));
            Cmp("Price", before.Price?.ToString("N2"), after.Price?.ToString("N2"));
            Cmp("Description", before.Description, after.Description);
            Cmp("Vendor", before.VendorName, after.VendorName);
            Cmp("Condition", before.ConditionGrade, after.ConditionGrade);
            Cmp("Warranty Expiry", before.WarrantyExpiry?.ToString("yyyy-MM-dd"), after.WarrantyExpiry?.ToString("yyyy-MM-dd"));
            Cmp("Notes", before.Notes, after.Notes);

            if (before.PicturePath != after.PicturePath)
            {
                string state = string.IsNullOrEmpty(before.PicturePath) ? "added"
                              : string.IsNullOrEmpty(after.PicturePath) ? "removed"
                              : "replaced";
                oldParts.Add($"Picture: {(string.IsNullOrEmpty(before.PicturePath) ? "none" : "present")}");
                newParts.Add($"Picture: {state}");
            }

            if (oldParts.Count == 0) return (null, "No changes made");
            return (string.Join(" | ", oldParts), string.Join(" | ", newParts));
        }

        public List<EquipmentLog> GetAll()
        {
            try
            {
                using var db = new InventoryDbContext();
                return db.EquipmentLogs
                    .Include(l => l.Equipment)
                    .Include(l => l.ChangedByUser)
                    .OrderByDescending(l => l.CreatedAt)
                    .ToList();
            }
            catch
            {
                return new List<EquipmentLog>();
            }
        }

        public List<EquipmentLog> GetByEquipment(int equipmentId)
        {
            try
            {
                using var db = new InventoryDbContext();
                return db.EquipmentLogs
                    .Include(l => l.ChangedByUser)
                    .Where(l => l.EquipmentId == equipmentId)
                    .OrderByDescending(l => l.CreatedAt)
                    .ToList();
            }
            catch
            {
                return new List<EquipmentLog>();
            }
        }

        // ── Employee-specific audit log methods ────────────────────────────

        private static bool _employeeSchemaEnsured = false;
        private static void EnsureEmployeeLogsTable(InventoryDbContext db)
        {
            if (_employeeSchemaEnsured) return;
            _employeeSchemaEnsured = true;
            try
            {
                db.Database.ExecuteSqlRaw(@"
                    CREATE TABLE IF NOT EXISTS employee_logs (
                        id INT AUTO_INCREMENT PRIMARY KEY,
                        employee_id INT NULL,
                        action_type VARCHAR(50) NOT NULL,
                        changed_by_user_id INT NOT NULL,
                        old_value TEXT NULL,
                        new_value TEXT NULL,
                        ip_address VARCHAR(45) NULL,
                        created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                        INDEX idx_employee_logs_employee (employee_id),
                        INDEX idx_employee_logs_created (created_at),
                        INDEX emp_log_changed_by_user_id (changed_by_user_id),
                        CONSTRAINT employee_logs_ibfk_1 FOREIGN KEY (employee_id) REFERENCES employees(id) ON DELETE SET NULL,
                        CONSTRAINT employee_logs_ibfk_2 FOREIGN KEY (changed_by_user_id) REFERENCES users(id)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;");
            }
            catch { /* table already exists or insufficient privileges */ }
        }

        public void LogEmployee(int? employeeId, string actionType, string? oldValue = null, string? newValue = null)
        {
            int? realEmpId = (employeeId.HasValue && employeeId.Value > 0) ? employeeId.Value : null;
            try
            {
                using var db = new InventoryDbContext();
                EnsureEmployeeLogsTable(db);
                var log = new EmployeeLog
                {
                    EmployeeId   = realEmpId,
                    ActionType   = actionType,
                    ChangedByUserId = _systemUserId,
                    OldValue     = oldValue,
                    NewValue     = newValue,
                    CreatedAt    = DateTime.UtcNow
                };
                db.EmployeeLogs.Add(log);
                db.SaveChanges();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "AuditService.LogEmployee");
            }
        }

        /// <summary>
        /// Builds a field-level diff for two Employee snapshots. Returns only changed fields.
        /// </summary>
        public static (string? OldSummary, string? NewSummary) BuildEmployeeDiff(Employee before, Employee after)
        {
            var oldParts = new List<string>();
            var newParts = new List<string>();

            void Cmp(string label, string? oldVal, string? newVal)
            {
                string o = string.IsNullOrWhiteSpace(oldVal) ? "—" : oldVal;
                string n = string.IsNullOrWhiteSpace(newVal) ? "—" : newVal;
                if (o == n) return;
                oldParts.Add($"{label}: {o}");
                newParts.Add($"{label}: {n}");
            }

            Cmp("Name",        before.FullName,   after.FullName);
            Cmp("Designation", before.Department, after.Department);
            Cmp("Email",       before.Email,      after.Email);
            Cmp("Phone",       before.Phone,      after.Phone);
            Cmp("Status",
                before.IsActive ? "Active" : "Inactive",
                after.IsActive  ? "Active" : "Inactive");

            if ((before.DefaultLocationId ?? 0) != (after.DefaultLocationId ?? 0))
            {
                oldParts.Add($"Default Location: {(before.DefaultLocationId.HasValue ? $"ID {before.DefaultLocationId}" : "—")}");
                newParts.Add($"Default Location: {(after.DefaultLocationId.HasValue  ? $"ID {after.DefaultLocationId}"  : "—")}");
            }

            // Picture is handled separately by the caller (logs as its own action type)
            if (oldParts.Count == 0) return (null, "No changes made");
            return (string.Join(" | ", oldParts), string.Join(" | ", newParts));
        }

        public List<EmployeeLog> GetAllEmployeeLogs()
        {
            try
            {
                using var db = new InventoryDbContext();
                EnsureEmployeeLogsTable(db);
                return db.EmployeeLogs
                    .Include(l => l.Employee)
                    .Include(l => l.ChangedByUser)
                    .OrderByDescending(l => l.CreatedAt)
                    .ToList();
            }
            catch { return new List<EmployeeLog>(); }
        }

        public List<EmployeeLog> GetEmployeeLogsByEmployee(int employeeId)
        {
            try
            {
                using var db = new InventoryDbContext();
                EnsureEmployeeLogsTable(db);
                return db.EmployeeLogs
                    .Include(l => l.ChangedByUser)
                    .Where(l => l.EmployeeId == employeeId)
                    .OrderByDescending(l => l.CreatedAt)
                    .ToList();
            }
            catch { return new List<EmployeeLog>(); }
        }
    }
}