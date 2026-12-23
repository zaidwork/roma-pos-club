namespace DoubleShoter.Models
{
    public class InventoryItem
    {
        public int Id { get; set; }
        public string NameAr { get; set; } = string.Empty;
        public double StockLevel { get; set; }
        public string Unit { get; set; } = "Grams"; // "Grams", "ml", "Pieces"
        public double MinStockLevel { get; set; }

        public bool IsLowStock => StockLevel <= MinStockLevel;
    }
}
