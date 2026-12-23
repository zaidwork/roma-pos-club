using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace DoubleShoter.Helpers
{
    public class WeatherInfo
    {
        public double Temperature { get; set; }
        public string Description { get; set; } = string.Empty;
        public string Emoji { get; set; } = string.Empty;
        public string City { get; set; } = string.Empty;
    }

    public static class WeatherService
    {
        private static readonly HttpClient HttpClientInstance;

        static WeatherService()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            HttpClientInstance = new HttpClient(handler);
            HttpClientInstance.Timeout = TimeSpan.FromSeconds(8);
            HttpClientInstance.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        }

        // Coordinates of major cities in Palestine & Jordan
        private static readonly (string Name, double Lat, double Lon)[] Cities = new[]
        {
            ("جنين", 32.46, 35.30),
            ("طولكرم", 32.31, 35.02),
            ("نابلس", 32.22, 35.26),
            ("قلقيلية", 32.19, 34.98),
            ("سلفيت", 32.08, 35.18),
            ("رام الله", 31.90, 35.20),
            ("أريحا", 31.86, 35.46),
            ("القدس", 31.77, 35.21),
            ("بيت لحم", 31.70, 35.20),
            ("الخليل", 31.53, 35.09),
            ("غزة", 31.50, 34.46),
            ("عمان", 31.95, 35.91),
            ("الروابي", 32.01, 35.19),
            ("إربد", 32.55, 35.85),
            ("العقبة", 29.53, 35.00),
            ("الزرقاء", 32.08, 36.10),
            ("السلط", 32.03, 35.73),
            ("مأدبا", 31.72, 35.79)
        };

        public static async Task<WeatherInfo?> GetCurrentWeatherAsync(string apiKey, string selectedCity = "تحديد تلقائي")
        {
            double lat = 31.95;
            double lon = 35.91;
            string city = string.Empty;
            bool gotCoords = false;

            // Check if user selected a specific city in settings
            if (!string.IsNullOrEmpty(selectedCity) && selectedCity != "تحديد تلقائي")
            {
                foreach (var c in Cities)
                {
                    if (c.Name.Trim().Equals(selectedCity.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        lat = c.Lat;
                        lon = c.Lon;
                        city = c.Name;
                        gotCoords = true;
                        break;
                    }
                }
            }

            // 1. Try Windows Location Services (Wi-Fi Triangulation / GPS)
            if (!gotCoords)
            {
                try
                {
                    var accessStatus = await Windows.Devices.Geolocation.Geolocator.RequestAccessAsync();
                    if (accessStatus == Windows.Devices.Geolocation.GeolocationAccessStatus.Allowed)
                    {
                        var geolocator = new Windows.Devices.Geolocation.Geolocator
                        {
                            DesiredAccuracyInMeters = 100
                        };
                        var pos = await geolocator.GetGeopositionAsync();
                        if (pos != null && pos.Coordinate != null && pos.Coordinate.Point != null)
                        {
                            lat = pos.Coordinate.Point.Position.Latitude;
                            lon = pos.Coordinate.Point.Position.Longitude;
                            gotCoords = true;
                        }
                    }
                }
                catch
                {
                    // Fallback silently if Windows Location Services are disabled or block access
                }
            }

            // 2. Fallback to IP Geolocation if Windows Location Services failed
            if (!gotCoords)
            {
                try
                {
                    // Secure HTTPS IP geolocation (no plaintext HTTP)
                    string geoJson = await HttpClientInstance.GetStringAsync("https://ipwho.is/?lang=ar");
                    using (var doc = JsonDocument.Parse(geoJson))
                    {
                        var root = doc.RootElement;
                        if (root.TryGetProperty("success", out var status) && status.ValueKind == JsonValueKind.True)
                        {
                            if (root.TryGetProperty("latitude", out var latProp) && root.TryGetProperty("longitude", out var lonProp))
                            {
                                lat = latProp.GetDouble();
                                lon = lonProp.GetDouble();
                                gotCoords = true;
                            }
                            if (root.TryGetProperty("city", out var cityProp))
                            {
                                city = cityProp.GetString() ?? string.Empty;
                            }
                        }
                    }
                }
                catch
                {
                    // Keep default Amman coordinates
                }
            }

            // 3. If city was not determined (e.g. from IP or geolocator), find the closest city center from our Palestinian/Jordanian list
            if (string.IsNullOrEmpty(city))
            {
                city = "عمان";
                double minDistance = double.MaxValue;
                foreach (var c in Cities)
                {
                    double dist = Math.Pow(lat - c.Lat, 2) + Math.Pow(lon - c.Lon, 2);
                    if (dist < minDistance)
                    {
                        minDistance = dist;
                        city = c.Name;
                    }
                }
            }

            string latStr = lat.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string lonStr = lon.ToString(System.Globalization.CultureInfo.InvariantCulture);

            // 4. Try OpenWeatherMap (using configured API key if present)
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                try
                {
                    string owmUrl = $"https://api.openweathermap.org/data/2.5/weather?lat={latStr}&lon={lonStr}&appid={Uri.EscapeDataString(apiKey)}&units=metric&lang=ar";
                    using var response = await HttpClientInstance.GetAsync(owmUrl);
                    if (response.IsSuccessStatusCode)
                    {
                        string json = await response.Content.ReadAsStringAsync();
                        using (var doc = JsonDocument.Parse(json))
                        {
                            var root = doc.RootElement;
                            double temp = 0;
                            if (root.TryGetProperty("main", out var main) && main.TryGetProperty("temp", out var tempProp))
                                temp = tempProp.GetDouble();

                            string desc = "صافي";
                            string emoji = "☀️";
                            if (root.TryGetProperty("weather", out var weather) && weather.GetArrayLength() > 0)
                            {
                                var wObj = weather[0];
                                if (wObj.TryGetProperty("description", out var descProp)) desc = descProp.GetString() ?? desc;
                                if (wObj.TryGetProperty("id", out var idProp)) emoji = MapOpenWeatherMapIcon(idProp.GetInt32());
                            }

                            return new WeatherInfo { Temperature = temp, Description = desc, Emoji = emoji, City = city };
                        }
                    }
                }
                catch { }
            }

            // 5. Fallback to Open-Meteo (keyless, completely free, HTTPS, InvariantCulture coordinates)
            try
            {
                string openMeteoUrl = $"https://api.open-meteo.com/v1/forecast?latitude={latStr}&longitude={lonStr}&current_weather=true";
                string json = await HttpClientInstance.GetStringAsync(openMeteoUrl);
                using (var doc = JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("current_weather", out var current))
                    {
                        double temp = current.TryGetProperty("temperature", out var tempProp) ? tempProp.GetDouble() : 0;
                        int weatherCode = current.TryGetProperty("weathercode", out var codeProp) ? codeProp.GetInt32() : 0;
                        var (desc, emoji) = MapWmoCode(weatherCode);

                        return new WeatherInfo { Temperature = temp, Description = desc, Emoji = emoji, City = city };
                    }
                }
            }
            catch { }

            return null;
        }

        private static string MapOpenWeatherMapIcon(int conditionId)
        {
            if (conditionId >= 200 && conditionId < 300) return "🌩️"; // Thunderstorm
            if (conditionId >= 300 && conditionId < 400) return "🌧️"; // Drizzle
            if (conditionId >= 500 && conditionId < 600) return "🌧️"; // Rain
            if (conditionId >= 600 && conditionId < 700) return "❄️"; // Snow
            if (conditionId >= 700 && conditionId < 800) return "🌫️"; // Atmosphere/Fog
            if (conditionId == 800) return "☀️"; // Clear
            if (conditionId == 801) return "🌤️"; // Few clouds
            if (conditionId == 802 || conditionId == 803) return "☁️"; // Scattered/broken clouds
            return "☁️";
        }

        private static (string Description, string Emoji) MapWmoCode(int code)
        {
            return code switch
            {
                0 => ("صافي", "☀️"),
                1 or 2 or 3 => ("غائم جزئياً", "🌤️"),
                45 or 48 => ("ضباب", "🌫️"),
                51 or 53 or 55 => ("رذاذ خفيف", "🌧️"),
                56 or 57 => ("رذاذ متجمد", "❄️"),
                61 or 63 or 65 => ("أمطار", "🌧️"),
                66 or 67 => ("أمطار متجمدة", "❄️"),
                71 or 73 or 75 => ("ثلوج", "❄️"),
                77 => ("حبات ثلجية", "❄️"),
                80 or 81 or 82 => ("زخات مطرية", "🌧️"),
                85 or 86 => ("زخات ثلجية", "❄️"),
                95 or 96 or 99 => ("عواصف رعدية", "🌩️"),
                _ => ("طقس معتدل", "🌤️")
            };
        }
    }
}
