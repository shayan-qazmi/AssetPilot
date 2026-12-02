// Models/EmployeeLog.cs
using System;

namespace Inventory_Management_System.Models;

public partial class EmployeeLog
{
    public int Id { get; set; }

    public int? EmployeeId { get; set; }

    public string ActionType { get; set; } = null!;

    public int ChangedByUserId { get; set; }

    public string? OldValue { get; set; }

    public string? NewValue { get; set; }

    public string? IpAddress { get; set; }

    public DateTime? CreatedAt { get; set; }

    public virtual User ChangedByUser { get; set; } = null!;

    public virtual Employee? Employee { get; set; }
}
