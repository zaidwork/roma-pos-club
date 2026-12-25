using System;

namespace DoubleShoter.Models
{
    public class DebtPayment
    {
        public int Id { get; set; }
        public int DebtorId { get; set; }
        public string DebtorName { get; set; } = string.Empty;
        public int? DebtId { get; set; }
        public double AmountPaid { get; set; }
        public string PaymentMethod { get; set; } = "Cash"; // "Cash" or "Card"
        public string? Notes { get; set; }
        public string PaidAt { get; set; } = string.Empty;

        public string PaidAtDisplay => DateTime.TryParse(PaidAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt)
            ? dt.ToString("MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : PaidAt;

        public string PaymentMethodAr => PaymentMethod == "Cash" ? "نقداً (كاش)" : "بطاقة";
    }
}
