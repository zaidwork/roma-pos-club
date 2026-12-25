using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DoubleShoter.Models
{
    public class ProductSize
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty; // e.g. "M", "L", "سنجل", "دبل"

        [JsonPropertyName("price")]
        public double Price { get; set; }
    }

    public class Product
    {
        public int Id { get; set; }

        private string _nameAr = string.Empty;
        public string NameAr
        {
            get => _nameAr;
            set
            {
                if (_nameAr != value)
                {
                    _nameAr = value ?? string.Empty;
                    _normalizedSearchText = null;
                }
            }
        }

        public int CategoryId { get; set; }
        public double Price { get; set; }
        public string Unit { get; set; } = "Pieces"; // "Grams", "ml", "Pieces"
        public string ModifiersJson { get; set; } = "[]"; // List of modifiers, e.g. ["سكر وسط", "بدون سكر", "حليب إضافي"]

        private string _sizesJson = "[]";
        private string? _cachedSizesSource;
        private List<ProductSize>? _cachedSizes;

        public string SizesJson
        {
            get => _sizesJson;
            set
            {
                _sizesJson = value ?? "[]";
                _cachedSizes = null;
                _cachedSizesSource = null;
            }
        }

        public bool IsArchived { get; set; }
        public string RecipeJson { get; set; } = "{}"; // JSON dictionary mapping ingredientId (int) to double quantity
        public string? ImagePath { get; set; }

        // Customer Mobile Menu & Per-Product Loyalty Redemption (isolated from POS sales logic)
        public int RedeemPointsCost { get; set; } = 0; // 0 = hidden on customer menu & not redeemable directly
        public bool IsVisibleOnCustomerMenu { get; set; } = true;
        public bool IsBestSellerOnCustomerMenu { get; set; } = false;
        public string CustomerDescription { get; set; } = string.Empty;

        [JsonIgnore]
        public bool HasRedeemPoints => RedeemPointsCost > 0;

        [JsonIgnore]
        public string RedeemPointsDisplay => RedeemPointsCost > 0 ? $"🎁 {RedeemPointsCost} نقطة" : "—";

        [JsonIgnore]
        public List<ProductSize> Sizes
        {
            get
            {
                if (_cachedSizes != null && _cachedSizesSource == _sizesJson)
                    return _cachedSizes;

                if (string.IsNullOrWhiteSpace(_sizesJson))
                {
                    _cachedSizes = new List<ProductSize>();
                    _cachedSizesSource = _sizesJson;
                    return _cachedSizes;
                }
                try
                {
                    _cachedSizes = JsonSerializer.Deserialize<List<ProductSize>>(_sizesJson) ?? new List<ProductSize>();
                }
                catch
                {
                    _cachedSizes = new List<ProductSize>();
                }
                _cachedSizesSource = _sizesJson;
                return _cachedSizes;
            }
            set
            {
                _cachedSizes = value ?? new List<ProductSize>();
                _sizesJson = JsonSerializer.Serialize(_cachedSizes);
                _cachedSizesSource = _sizesJson;
            }
        }

        [JsonIgnore]
        public bool HasSizes => Sizes != null && Sizes.Count > 0;

        public string? AbsoluteImagePath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(ImagePath)) return null;
                if (ImagePath.StartsWith("http://", System.StringComparison.OrdinalIgnoreCase) || 
                    ImagePath.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase) ||
                    ImagePath.StartsWith("pack://", System.StringComparison.OrdinalIgnoreCase))
                    return ImagePath;

                string? resolved = DoubleShoter.Helpers.ImageCacheHelper.ResolveLocalFilePath(ImagePath);
                if (resolved != null) return resolved;

                if (System.IO.Path.IsPathRooted(ImagePath)) return ImagePath;
                return System.IO.Path.Combine(DoubleShoter.Helpers.AppPaths.AppDataFolder, ImagePath);
            }
        }

        private string? _normalizedSearchText;
        [JsonIgnore]
        public string NormalizedSearchText
        {
            get
            {
                if (_normalizedSearchText == null)
                {
                    _normalizedSearchText = DoubleShoter.Helpers.ArabicSearchHelper.Normalize(NameAr);
                }
                return _normalizedSearchText;
            }
        }
    }
}

