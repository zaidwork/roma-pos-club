using System;

namespace DoubleShoter.Models
{
    public class Debt
    {
        public int Id { get; set; }
        public int DebtorId { get; set; }
        public string DebtorName { get; set; } = string.Empty;
        public int? OrderId { get; set; }
        public double Amount { get; set; }
        public double RemainingAmount { get; set; }
        public string? Notes { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string Status { get; set; } = "Pending"; // "Pending" or "Paid"

        public string StatusTextAr => Status == "Paid" ? "مسدد بالكامل" : "مستحق";
        public string StatusColor => Status == "Paid" ? "#2E7D32" : "#C62828"; // Dark green / Dark red
        public string StatusBg => Status == "Paid" ? "#E8F5E9" : "#FFEBEE";    // Light green / Light red
    }
}
