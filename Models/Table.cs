using CommunityToolkit.Mvvm.ComponentModel;

namespace DoubleShoter.Models
{
    public partial class Table : ObservableObject
    {
        public int Id { get; set; }
        public int Number { get; set; }

        [ObservableProperty]
        private string _status = "Free"; // "Free" or "Occupied"

        [ObservableProperty]
        private int? _currentOrderId;

        public bool IsTakeaway => Number == 0;

        public string DisplayName => IsTakeaway ? "طلب سفري" : $"طاولة {Number}";

        public string ZoneName => Number switch
        {
            0 => "سفري",
            <= 20 => "الطابق العلوي",
            <= 25 => "الطابق السفلي",
            _ => "برا"
        };

        public string ZoneShortName => Number switch
        {
            0 => "سفري",
            <= 20 => "علوي",
            <= 25 => "سفلي",
            _ => "برا"
        };

        public string ZoneIconKind => Number switch
        {
            0 => "BagChecked",
            <= 20 => "ArrowTopRightThick",
            <= 25 => "ArrowBottomRightThick",
            _ => "WeatherSunny"
        };
    }
}
