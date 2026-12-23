using System;

namespace DoubleShoter.Models
{
    public class ShiftReportRow
    {
        public int Id { get; set; }
        public int CashierId { get; set; }
        public string CashierName { get; set; } = string.Empty;
        public DateTime StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public double StartingCash { get; set; }
        public double? EndingCash { get; set; }
        public string Status { get; set; } = "Open";
        public double ShiftSales { get; set; }
        public double CashSales { get; set; }
        public double CardSales { get; set; }
        public double DebtSales { get; set; }
        public double DebtCashPayments { get; set; }
        public double DebtCardPayments { get; set; }
        public double TotalExpenses { get; set; }

        public double StoredExpectedCash { get; set; }
        public double StoredShortageOverage { get; set; }

        public double ComputedExpectedCash => Math.Round(StartingCash + CashSales + DebtCashPayments - TotalExpenses, 2);

        public double ExpectedEndingCash => (Status == "Closed" && EndingCash.HasValue && Math.Abs(StoredExpectedCash) > 0.001)
            ? StoredExpectedCash
            : ComputedExpectedCash;

        public double? Discrepancy => EndingCash.HasValue
            ? Math.Round(EndingCash.Value - ExpectedEndingCash, 2)
            : (double?)null;

        public bool IsDiscrepancyNegative => Discrepancy.HasValue && Discrepancy.Value < -0.01;
        public bool IsDiscrepancyPositive => Discrepancy.HasValue && Discrepancy.Value > 0.01;
        public bool HasDiscrepancy => Discrepancy.HasValue && Math.Abs(Discrepancy.Value) > 0.01;

        public string DurationDisplay
        {
            get
            {
                var end = EndTime ?? DateTime.Now;
                var duration = end - StartTime;
                if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;

                string result = "";
                int hours = (int)duration.TotalHours;
                if (hours > 0)
                {
                    result += $"{hours} ساعة و ";
                }
                result += $"{duration.Minutes} دقيقة و {duration.Seconds} ثانية";
                return result;
            }
        }

        public string DurationSimple
        {
            get
            {
                var end = EndTime ?? DateTime.Now;
                var duration = end - StartTime;
                if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
                string formatted = $"{(int)duration.TotalHours:D2}:{duration.Minutes:D2}:{duration.Seconds:D2}";
                return EndTime != null ? formatted : $"{formatted} (نشطة)";
            }
        }
    }
}
