using System;

namespace DoubleShoter.Models
{
    public class Expense
    {
        public int Id { get; set; }
        public int ShiftId { get; set; }
        public double Amount { get; set; }
        public string Description { get; set; } = string.Empty;
        public int? InventoryItemId { get; set; }
        public double Quantity { get; set; }
        public DateTime CreatedAt { get; set; }

        // Relational fields
        public int CashierId { get; set; }
        public string CashierName { get; set; } = string.Empty;
        public string InventoryItemName { get; set; } = string.Empty;
        public string InventoryUnit { get; set; } = string.Empty;

        // UI Helpers
        public string ShiftDisplay => $"وردية #{ShiftId}";
        public string FormattedTime => CreatedAt.ToString("yyyy-MM-dd hh:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        public bool IsInventoryLinked => InventoryItemId.HasValue && InventoryItemId.Value > 0;
        public string CategoryDisplay => IsInventoryLinked
            ? $"مستودع: {InventoryItemName} ({Quantity:F1} {InventoryUnit})"
            : "مصروف عام";
    }
}
