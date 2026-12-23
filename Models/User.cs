namespace DoubleShoter.Models
{
    public class User
    {
        public int Id { get; set; }
        public string Username { get; set; } = string.Empty;
        public string Pin { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty; // "Admin", "Cashier", or "Waiter"
        public string RoleDisplay => Role switch
        {
            "Admin" or "مدير النظام" => "مدير النظام",
            "Waiter" or "جارسون" or "جرسون" => "جارسون",
            _ => "كاشير"
        };
        public double Rating { get; set; } = 5.0;
        public string? EvaluationNotes { get; set; } = string.Empty;
    }
}
