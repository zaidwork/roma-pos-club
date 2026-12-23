using System;

namespace DoubleShoter.Models
{
    public class Debtor
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Phone { get; set; }
        public string CreatedAt { get; set; } = string.Empty;

        // Helper property calculated from pending debts
        public double TotalOutstanding { get; set; }
    }
}
