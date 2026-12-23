using System;

namespace DoubleShoter.Models
{
    public class Shift
    {
        public int Id { get; set; }
        public int CashierId { get; set; }
        public DateTime StartTime { get; set; } = DateTime.Now;
        public DateTime? EndTime { get; set; }
        public double StartingCash { get; set; }
        public double? EndingCash { get; set; }
        public double ExpectedCash { get; set; } = 0;
        public double ShortageOverage { get; set; } = 0;
        public string Status { get; set; } = "Open"; // "Open" or "Closed"
    }
}
