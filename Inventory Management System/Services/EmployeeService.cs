// Services/EmployeeService.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Inventory_Management_System.Models;
using Inventory_Management_System.Helpers;

namespace Inventory_Management_System.Services
{
    public class EmployeeService
    {
        private readonly AuditService _audit = new AuditService();

        public ServiceResult<PagedResult<Employee>> GetPage(int pageNumber, int pageSize)
        {
            try
            {
                using var db = new InventoryDbContext();
                var total = db.Employees.Count();
                var items = db.Employees
         .OrderBy(e => e.EmployeeCode)
         .Skip((pageNumber - 1) * pageSize)
         .Take(pageSize)
         .ToList();

                return ServiceResult<PagedResult<Employee>>.Ok(new PagedResult<Employee>
                {
                    Items = items,
                    TotalCount = total,
                    PageNumber = pageNumber,
                    PageSize = pageSize
                });
            }
            catch (Exception ex)
            {
                return ServiceResult<PagedResult<Employee>>.Fail($"Error paging employees: {ex.Message}");
            }
        }

        public ServiceResult<List<Employee>> Search(string term)
        {
            try
            {
                using var db = new InventoryDbContext();
                var all = db.Employees.ToList();
                var list = all
                    .Where(e => FuzzySearchHelper.IsFuzzyMatch(e.FullName, term))
                    .OrderByDescending(e => FuzzySearchHelper.FuzzyScore(e.FullName, term))
                    .ToList();

                return ServiceResult<List<Employee>>.Ok(list);
            }
            catch (Exception ex)
            {
                return ServiceResult<List<Employee>>.Fail($"Error searching employees: {ex.Message}");
            }
        }

        public ServiceResult<List<Employee>> GetAll()
        {
            try
            {
                using var db = new InventoryDbContext();
                return ServiceResult<List<Employee>>.Ok(db.Employees.ToList());
            }
            catch (Exception ex)
            {
                return ServiceResult<List<Employee>>.Fail($"Error retrieving employees: {ex.Message}");
            }
        }

        public ServiceResult<Employee> GetById(int id)
        {
            try
            {
                using var db = new InventoryDbContext();
                var emp = db.Employees.FirstOrDefault(e => e.Id == id);
                if (emp == null) return ServiceResult<Employee>.Fail("Employee not found.");
                return ServiceResult<Employee>.Ok(emp);
            }
            catch (Exception ex)
            {
                return ServiceResult<Employee>.Fail($"Error retrieving employee: {ex.Message}");
            }
        }

        private string GenerateEmployeeCode(InventoryDbContext db)
        {
            var codes = db.Employees
                .Select(e => e.EmployeeCode)
                .Where(c => c != null && c.StartsWith("EMP"))
                .ToList();

            int maxNum = 0;
            foreach (var c in codes)
            {
                var digits = new string(c!.Skip(3).TakeWhile(char.IsDigit).ToArray());
                if (int.TryParse(digits, out int n) && n > maxNum) maxNum = n;
            }

            string candidate;
            int next = maxNum + 1;
            do
            {
                candidate = $"EMP{next:000}";
                next++;
            } while (db.Employees.Any(e => e.EmployeeCode == candidate));

            return candidate;
        }

        public ServiceResult<Employee> Add(Employee employee)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(employee.FullName))
                    return ServiceResult<Employee>.Fail("Full Name is required.");

                using var db = new InventoryDbContext();

                if (string.IsNullOrWhiteSpace(employee.EmployeeCode))
                    employee.EmployeeCode = GenerateEmployeeCode(db);
                else
                    employee.EmployeeCode = employee.EmployeeCode.Trim().ToUpper();

                if (db.Employees.Any(e => e.EmployeeCode == employee.EmployeeCode))
                    return ServiceResult<Employee>.Fail($"Employee code '{employee.EmployeeCode}' already exists.");

                if (!string.IsNullOrWhiteSpace(employee.Email))
                {
                    var exists = db.Employees.Any(e => e.Email == employee.Email);
                    if (exists) return ServiceResult<Employee>.Fail("Email must be unique.");
                }

                db.Employees.Add(employee);
                db.SaveChanges();

                // Log creation with all initial field values
                string createdSummary = $"Name: {employee.FullName}" +
                    (string.IsNullOrWhiteSpace(employee.Department) ? "" : $" | Designation: {employee.Department}") +
                    (string.IsNullOrWhiteSpace(employee.Email) ? "" : $" | Email: {employee.Email}") +
                    (string.IsNullOrWhiteSpace(employee.Phone) ? "" : $" | Phone: {employee.Phone}") +
                    $" | Status: {(employee.IsActive ? "Active" : "Inactive")}";
                _audit.LogEmployee(employee.Id, AuditService.ActionEmployeeCreated, null, createdSummary);

                if (!string.IsNullOrWhiteSpace(employee.PicturePath))
                    _audit.LogEmployee(employee.Id, AuditService.ActionEmployeePictureAdded, null, "Picture: added");

                return ServiceResult<Employee>.Ok(employee);
            }
            catch (Exception ex)
            {
                return ServiceResult<Employee>.Fail($"Error adding employee: {ex.Message}");
            }
        }

        public ServiceResult<Employee> Update(Employee employee)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(employee.FullName))
                    return ServiceResult<Employee>.Fail("Full Name is required.");

                using var db = new InventoryDbContext();

                if (!string.IsNullOrWhiteSpace(employee.Email))
                {
                    var exists = db.Employees.Any(e => e.Email == employee.Email && e.Id != employee.Id);
                    if (exists) return ServiceResult<Employee>.Fail("Email must be unique.");
                }

                var existing = db.Employees.FirstOrDefault(e => e.Id == employee.Id);
                if (existing == null) return ServiceResult<Employee>.Fail("Employee not found.");

                // ── Snapshot before changes ──
                var before = new Employee
                {
                    Id = existing.Id,
                    EmployeeCode = existing.EmployeeCode,
                    FullName = existing.FullName,
                    Department = existing.Department,
                    Email = existing.Email,
                    Phone = existing.Phone,
                    DefaultLocationId = existing.DefaultLocationId,
                    IsActive = existing.IsActive,
                    PicturePath = existing.PicturePath
                };

                // ── Apply changes ──
                existing.FullName = employee.FullName;
                existing.EmployeeCode = employee.EmployeeCode;
                existing.Email = employee.Email;
                existing.Department = employee.Department;
                existing.Phone = employee.Phone;
                existing.DefaultLocationId = employee.DefaultLocationId;
                existing.IsActive = employee.IsActive;
                existing.PicturePath = employee.PicturePath;
                existing.UpdatedAt = DateTime.Now;

                db.SaveChanges();

                // ── Log field-level diff ──
                var (oldSummary, newSummary) = AuditService.BuildEmployeeDiff(before, existing);
                if (oldSummary != null || newSummary != "No changes made")
                    _audit.LogEmployee(existing.Id, AuditService.ActionEmployeeUpdated, oldSummary, newSummary);

                // ── Log picture changes separately ──
                bool hadPicture = !string.IsNullOrWhiteSpace(before.PicturePath);
                bool hasPicture  = !string.IsNullOrWhiteSpace(existing.PicturePath);
                if (!hadPicture && hasPicture)
                    _audit.LogEmployee(existing.Id, AuditService.ActionEmployeePictureAdded, "Picture: none", "Picture: added");
                else if (hadPicture && !hasPicture)
                    _audit.LogEmployee(existing.Id, AuditService.ActionEmployeePictureRemoved, "Picture: present", "Picture: removed");
                else if (hadPicture && hasPicture && before.PicturePath != existing.PicturePath)
                    _audit.LogEmployee(existing.Id, AuditService.ActionEmployeePictureReplaced, "Picture: present", "Picture: replaced");

                // Legacy equipment_logs entry for the global Logs screen
                _audit.Log(0, AuditService.ActionEmployeeUpdated, $"{before.EmployeeCode} - {before.FullName}", $"{existing.EmployeeCode} - {existing.FullName}");

                return ServiceResult<Employee>.Ok(existing);
            }
            catch (Exception ex)
            {
                return ServiceResult<Employee>.Fail($"Error updating employee: {ex.Message}");
            }
        }

        public ServiceResult<bool> Delete(int id)
        {
            try
            {
                using var db = new InventoryDbContext();
                var existing = db.Employees.FirstOrDefault(e => e.Id == id);
                if (existing == null) return ServiceResult<bool>.Fail("Employee not found.");

                var hasActiveAllocations = db.Allocations.Any(a => a.EmployeeId == id && a.Status == "approved");
                if (hasActiveAllocations)
                {
                    return ServiceResult<bool>.Fail("Cannot delete employee with active allocations. Please return or reassign equipment first.");
                }

                string deletedInfo = $"{existing.EmployeeCode} - {existing.FullName}";

                // Soft-delete: mark inactive to preserve historical allocation and check-out foreign keys
                existing.IsActive = false;
                existing.UpdatedAt = DateTime.UtcNow;
                db.SaveChanges();

                _audit.LogEmployee(existing.Id, AuditService.ActionEmployeeDeleted,
                    $"Name: {existing.FullName} | Code: {existing.EmployeeCode} | Designation: {existing.Department ?? "—"} | Email: {existing.Email ?? "—"}",
                    "Employee deactivated (soft-deleted)");
                _audit.Log(null, AuditService.ActionEmployeeDeleted, deletedInfo, "Employee deactivated (soft-deleted)");

                return ServiceResult<bool>.Ok(true);
            }
            catch (Exception ex)
            {
                return ServiceResult<bool>.Fail($"Error deleting employee: {ex.Message}");
            }
        }
    }
}