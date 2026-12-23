using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DoubleShoter.Models
{
    public partial class Order : ObservableObject
    {
        public int Id { get; set; }
        public int TableId { get; set; }
        public int TableNumber { get; set; }
        public int CashierId { get; set; }
        public int? ShiftId { get; set; }
        public string ItemsJson { get; set; } = "[]"; // Serialized OrderItem list

        [ObservableProperty]
        private double _total;

        [ObservableProperty]
        private string _paymentMethod = "Cash"; // "Cash", "Card", "Debt"

        [ObservableProperty]
        private string _status = "Active"; // "Active", "Completed", "Cancelled", "Merged", "SplitClosed"

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? CompletedAt { get; set; }

        [ObservableProperty]
        private double _discount = 0;

        [ObservableProperty]
        private string _notes = string.Empty;

        public int DisplayTableNumber => TableNumber > 0 ? TableNumber : TableId;
    }

    public class OrderItem
    {
        public int ProductId { get; set; }
        public string NameAr { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public double Price { get; set; } // price per unit when ordered
        public string Modifiers { get; set; } = string.Empty; // selected modifiers comma-separated
        public string SelectedSize { get; set; } = string.Empty; // selected size (e.g. "M", "L", "سنجل", "دبل")
        public string Note { get; set; } = string.Empty; // Custom note for this item (e.g. "سكر خفيف")
    }
}
