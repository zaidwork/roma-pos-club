using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DoubleShoter.DataAccess;
using DoubleShoter.Helpers;
using DoubleShoter.Models;

namespace DoubleShoter.Services
{
    public sealed class CustomerMenuSettings
    {
        public string WifiSsid { get; set; } = string.Empty;
        public string WifiPassword { get; set; } = string.Empty;
        public string InstagramUrl { get; set; } = string.Empty;
        public string FacebookUrl { get; set; } = string.Empty;
        public string TiktokUrl { get; set; } = string.Empty;
        public string WhatsappUrl { get; set; } = string.Empty;
        public bool ShowRomaClubCard { get; set; } = true;
    }

    public sealed record CustomerMenuPublishResult(
        bool Ok,
        int PublishedCount,
        int HiddenRemovedCount,
        int UploadedImagesCount,
        string MenuVersion,
        string Message);

    /// <summary>
    /// Completely isolated publisher for the Customer Mobile QR Menu Supabase project (pnmarmhocenptzvosyyz).
    /// Shares zero HTTP clients, zero tables, and zero credentials with the POS/Loyalty Supabase project.
    /// </summary>
    public sealed class CustomerMenuService
    {
        private static readonly Lazy<CustomerMenuService> _lazy = new(() => new CustomerMenuService());
        public static CustomerMenuService Instance => _lazy.Value;

        private readonly HttpClient _http;
        private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

        private CustomerMenuService()
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        }

        private static (string Url, string AnonKey) GetEndpoint()
        {
            var s = SettingsHelper.Current;
            string url = (s.CustomerMenuSupabaseUrl ?? string.Empty).Trim().TrimEnd('/');
            string key = (s.CustomerMenuSupabaseAnonKey ?? string.Empty).Trim();
            return (url, key);
        }

        public static string MapPosCategoryToMenuUuid(int posCategoryId) => posCategoryId switch
        {
            1 => "11111111-1111-1111-1111-111111111111", // المشروبات الساخنة
            3 => "22222222-2222-2222-2222-222222222222", // المشروبات الباردة (آيس)
            4 => "33333333-3333-3333-3333-333333333333", // ميلك شيك
            5 => "44444444-4444-4444-4444-444444444444", // موهيتو وصودا
            6 => "55555555-5555-5555-5555-555555555555", // سموذي
            7 => "66666666-6666-6666-6666-666666666666", // كوكتيل
            8 => "77777777-7777-7777-7777-777777777777", // حلويات باردة
            9 => "88888888-8888-8888-8888-888888888888", // مخبوزات روما
            10 => "77777777-7777-7777-7777-777777777778", // حلويات ساخنة
            11 => "99999999-9999-9999-9999-999999999999", // أراجيل روما
            12 => "cccccccc-cccc-cccc-cccc-cccccccccccc", // سلطات روما الصحية (Healthy Food -> salads)
            13 => "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", // مشروبات ثلاجة
            14 => "cccccccc-cccc-cccc-cccc-cccccccccccc", // سندويشات روما (Healthy Food -> sandwiches)
            _ => "11111111-1111-1111-1111-111111111111"
        };

        public static string? ResolveHealthySubcategory(int posCategoryId) => posCategoryId switch
        {
            12 => "salads",
            14 => "sandwiches",
            _ => null
        };

        public static Dictionary<string, object?> BuildCustomerMenuPayload(
            Product product,
            string? resolvedImageUrl,
            string? existingRowId = null,
            string? preservedName = null,
            double? preservedDiscountPrice = null)
        {
            if (product == null) throw new ArgumentNullException(nameof(product));

            var sizesPayload = (product.Sizes ?? new List<ProductSize>())
                .Where(s => !string.IsNullOrWhiteSpace(s.Name))
                .Select(s => new { name = s.Name.Trim(), price = Math.Round(Math.Max(0, s.Price), 2) })
                .ToList();

            double price = Math.Round(Math.Max(0, product.Price), 2);
            double? validDiscount = (preservedDiscountPrice.HasValue && preservedDiscountPrice.Value > 0 && preservedDiscountPrice.Value < price)
                ? Math.Round(preservedDiscountPrice.Value, 2)
                : null;

            string displayName = !string.IsNullOrWhiteSpace(preservedName) && preservedName.Contains('|')
                ? $"{product.NameAr.Trim()} | {preservedName.Split('|', 2)[1].Trim()}"
                : product.NameAr.Trim();

            var payload = new Dictionary<string, object?>
            {
                ["category_id"] = MapPosCategoryToMenuUuid(product.CategoryId),
                ["name"] = displayName,
                ["description"] = (product.CustomerDescription ?? string.Empty).Trim(),
                ["price"] = price,
                ["discount_price"] = validDiscount,
                ["image_url"] = (resolvedImageUrl ?? string.Empty).Trim(),
                ["is_best_seller"] = product.IsBestSellerOnCustomerMenu,
                ["is_available"] = !product.IsArchived && product.IsVisibleOnCustomerMenu,
                ["sizes"] = sizesPayload,
                ["redeem_points"] = Math.Max(0, product.RedeemPointsCost),
                ["pos_product_id"] = product.Id,
                ["subcategory"] = ResolveHealthySubcategory(product.CategoryId)
            };

            if (!string.IsNullOrWhiteSpace(existingRowId))
            {
                payload["id"] = existingRowId;
            }

            return payload;
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string relativeUrl, string anonKey, HttpContent? content = null)
        {
            var (baseUrl, _) = GetEndpoint();
            var req = new HttpRequestMessage(method, $"{baseUrl}{relativeUrl}");
            req.Headers.TryAddWithoutValidation("apikey", anonKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", anonKey);
            if (content != null) req.Content = content;
            return req;
        }

        private async Task<string?> UploadLocalImageAsync(string localPath, string objectName, string anonKey, CancellationToken ct)
        {
            var (baseUrl, _) = GetEndpoint();
            byte[] bytes = await File.ReadAllBytesAsync(localPath, ct).ConfigureAwait(false);
            string ext = Path.GetExtension(localPath).ToLowerInvariant();
            string contentType = ext switch
            {
                ".webp" => "image/webp",
                ".png" => "image/png",
                ".gif" => "image/gif",
                _ => "image/jpeg"
            };

            using var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            using var req = CreateRequest(HttpMethod.Post, $"/storage/v1/object/menu-media/{objectName}", anonKey, content);
            req.Headers.TryAddWithoutValidation("x-upsert", "true");

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return $"{baseUrl}/storage/v1/object/public/menu-media/{objectName}";
        }

        public static bool ParseJsonSettingBool(JsonElement val, bool defaultValue = true)
        {
            return val.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => val.TryGetInt32(out int n) ? n != 0 : defaultValue,
                JsonValueKind.String => (val.GetString() ?? string.Empty).Trim().ToLowerInvariant() switch
                {
                    "true" or "1" => true,
                    "false" or "0" => false,
                    _ => defaultValue
                },
                _ => defaultValue
            };
        }

        private static string ExtractJsonSettingString(JsonElement val)
        {
            return val.ValueKind switch
            {
                JsonValueKind.String => val.GetString() ?? string.Empty,
                JsonValueKind.Number => val.GetRawText(),
                _ => string.Empty
            };
        }

        public async Task<CustomerMenuSettings?> LoadCustomerMenuSettingsAsync(CancellationToken ct = default)
        {
            var (baseUrl, anonKey) = GetEndpoint();
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(anonKey)) return null;

            using var req = CreateRequest(HttpMethod.Get, "/rest/v1/settings?select=key,value", anonKey);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var settings = new CustomerMenuSettings();
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return settings;

            foreach (var row in doc.RootElement.EnumerateArray())
            {
                string key = row.TryGetProperty("key", out var kEl) ? (kEl.GetString() ?? string.Empty) : string.Empty;
                if (!row.TryGetProperty("value", out var vEl)) continue;
                string v = ExtractJsonSettingString(vEl);

                switch (key)
                {
                    case "wifi_ssid": settings.WifiSsid = v; break;
                    case "wifi_password": settings.WifiPassword = v; break;
                    case "instagram_url": settings.InstagramUrl = v; break;
                    case "facebook_url": settings.FacebookUrl = v; break;
                    case "tiktok_url": settings.TiktokUrl = v; break;
                    case "whatsapp_url": settings.WhatsappUrl = v; break;
                    case "show_roma_club_card": settings.ShowRomaClubCard = ParseJsonSettingBool(vEl, true); break;
                }
            }

            return settings;
        }

        public async Task<bool> SaveCustomerMenuSettingsAsync(CustomerMenuSettings settings, CancellationToken ct = default)
        {
            var (baseUrl, anonKey) = GetEndpoint();
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(anonKey) || settings == null) return false;

            var pairs = new object[]
            {
                new { key = "wifi_ssid", value = (object)(settings.WifiSsid ?? string.Empty).Trim() },
                new { key = "wifi_password", value = (object)(settings.WifiPassword ?? string.Empty).Trim() },
                new { key = "instagram_url", value = (object)(settings.InstagramUrl ?? string.Empty).Trim() },
                new { key = "facebook_url", value = (object)(settings.FacebookUrl ?? string.Empty).Trim() },
                new { key = "tiktok_url", value = (object)(settings.TiktokUrl ?? string.Empty).Trim() },
                new { key = "whatsapp_url", value = (object)(settings.WhatsappUrl ?? string.Empty).Trim() },
                new { key = "show_roma_club_card", value = (object)settings.ShowRomaClubCard }
            };

            string payload = JsonSerializer.Serialize(pairs);
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var req = CreateRequest(HttpMethod.Post, "/rest/v1/settings?on_conflict=key", anonKey, content);
            req.Headers.TryAddWithoutValidation("Prefer", "resolution=merge-duplicates,return=minimal");

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;

            await BumpMenuVersionAsync(anonKey, ct).ConfigureAwait(false);
            return true;
        }

        private async Task<string> BumpMenuVersionAsync(string anonKey, CancellationToken ct)
        {
            string version = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
            string payload = JsonSerializer.Serialize(new[] { new { key = "menu_version", value = version } });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var req = CreateRequest(HttpMethod.Post, "/rest/v1/settings?on_conflict=key", anonKey, content);
            req.Headers.TryAddWithoutValidation("Prefer", "resolution=merge-duplicates,return=minimal");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            return version;
        }

        private sealed class ExistingMenuItemDto
        {
            public string id { get; set; } = string.Empty;
            public int? pos_product_id { get; set; }
            public string? name { get; set; }
            public string? image_url { get; set; }
            public double? discount_price { get; set; }
        }

        public async Task<(bool Ok, string Message)> PublishSingleProductToCustomerMenuAsync(Product prod, CancellationToken ct = default)
        {
            var (baseUrl, anonKey) = GetEndpoint();
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(anonKey))
            {
                return (false, "إعدادات سحابة منيو الزبائن غير مكتملة.");
            }
            if (prod == null || prod.Id <= 0)
            {
                return (false, "معرف المنتج غير صالح للنشر.");
            }

            try
            {
                if (prod.IsArchived || !prod.IsVisibleOnCustomerMenu)
                {
                    using var delReq = CreateRequest(HttpMethod.Delete, $"/rest/v1/menu_items?pos_product_id=eq.{prod.Id}", anonKey);
                    using var delResp = await _http.SendAsync(delReq, ct).ConfigureAwait(false);
                    if (!delResp.IsSuccessStatusCode)
                    {
                        string err = await delResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        return (false, $"تعذر إخفاء «{prod.NameAr}» من منيو الزبائن: {err}");
                    }
                    await BumpMenuVersionAsync(anonKey, ct).ConfigureAwait(false);
                    return (true, $"تم إخفاء «{prod.NameAr}» من منيو الزبائن فوراً.");
                }

                ExistingMenuItemDto? existing = null;
                using (var getReq = CreateRequest(HttpMethod.Get, $"/rest/v1/menu_items?pos_product_id=eq.{prod.Id}&select=id,pos_product_id,name,image_url,discount_price&limit=1", anonKey))
                using (var getResp = await _http.SendAsync(getReq, ct).ConfigureAwait(false))
                {
                    if (getResp.IsSuccessStatusCode)
                    {
                        string raw = await getResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        existing = (JsonSerializer.Deserialize<List<ExistingMenuItemDto>>(raw, JsonOpts) ?? new()).FirstOrDefault();
                    }
                }

                string? imageUrl = null;
                string existingImg = (existing?.image_url ?? string.Empty).Trim();
                string localRaw = (prod.ImagePath ?? string.Empty).Trim();

                if (localRaw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    localRaw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    imageUrl = localRaw;
                }
                else if (existingImg.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase) ||
                         existingImg.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         existingImg.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    imageUrl = existingImg;
                }
                else if (!string.IsNullOrWhiteSpace(localRaw))
                {
                    string? resolvedLocal = ImageCacheHelper.ResolveLocalFilePath(localRaw);
                    if (resolvedLocal != null && File.Exists(resolvedLocal))
                    {
                        string ext = Path.GetExtension(resolvedLocal).ToLowerInvariant();
                        if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
                        string objName = $"pos_images/{Path.GetFileNameWithoutExtension(resolvedLocal)}{ext}";
                        imageUrl = await UploadLocalImageAsync(resolvedLocal, objName, anonKey, ct).ConfigureAwait(false);
                    }
                }

                var payload = BuildCustomerMenuPayload(
                    prod,
                    imageUrl,
                    existing?.id,
                    existing?.name,
                    existing?.discount_price);

                if (existing != null && !string.IsNullOrWhiteSpace(existing.id))
                {
                    payload.Remove("id");
                    using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                    using var patchReq = CreateRequest(new HttpMethod("PATCH"), $"/rest/v1/menu_items?id=eq.{Uri.EscapeDataString(existing.id)}", anonKey, content);
                    patchReq.Headers.TryAddWithoutValidation("Prefer", "return=minimal");
                    using var patchResp = await _http.SendAsync(patchReq, ct).ConfigureAwait(false);
                    if (!patchResp.IsSuccessStatusCode)
                    {
                        string err = await patchResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        return (false, $"فشل تحديث «{prod.NameAr}» في منيو الزبائن: {err}");
                    }
                }
                else
                {
                    using var content = new StringContent(JsonSerializer.Serialize(new[] { payload }), Encoding.UTF8, "application/json");
                    using var postReq = CreateRequest(HttpMethod.Post, "/rest/v1/menu_items?on_conflict=pos_product_id", anonKey, content);
                    postReq.Headers.TryAddWithoutValidation("Prefer", "resolution=merge-duplicates,return=minimal");
                    using var postResp = await _http.SendAsync(postReq, ct).ConfigureAwait(false);
                    if (!postResp.IsSuccessStatusCode)
                    {
                        string err = await postResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        return (false, $"فشل إضافة «{prod.NameAr}» إلى منيو الزبائن: {err}");
                    }
                }

                await BumpMenuVersionAsync(anonKey, ct).ConfigureAwait(false);
                return (true, $"تم تحديث «{prod.NameAr}» في منيو الزبائن فوراً!");
            }
            catch (Exception ex)
            {
                return (false, $"تعذر مزامنة «{prod.NameAr}» مع منيو الزبائن: {ex.Message}");
            }
        }

        public async Task<CustomerMenuPublishResult> PublishPosMenuToCustomerMenuAsync(CancellationToken ct = default)
        {
            var (baseUrl, anonKey) = GetEndpoint();
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(anonKey))
            {
                return new CustomerMenuPublishResult(false, 0, 0, 0, string.Empty, "إعدادات سحابة منيو الزبائن غير مكتملة.");
            }

            try
            {
                // 1. Fetch existing remote items keyed by pos_product_id to preserve branded /assets/*.webp & names
                var existingByPosId = new Dictionary<int, ExistingMenuItemDto>();
                using (var getReq = CreateRequest(HttpMethod.Get, "/rest/v1/menu_items?select=id,pos_product_id,name,image_url,discount_price", anonKey))
                using (var getResp = await _http.SendAsync(getReq, ct).ConfigureAwait(false))
                {
                    if (getResp.IsSuccessStatusCode)
                    {
                        string raw = await getResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        var existing = JsonSerializer.Deserialize<List<ExistingMenuItemDto>>(raw, JsonOpts) ?? new();
                        foreach (var item in existing)
                        {
                            if (item.pos_product_id.HasValue && item.pos_product_id.Value > 0)
                            {
                                existingByPosId[item.pos_product_id.Value] = item;
                            }
                        }
                    }
                }

                // 2. Ensure Hot Desserts category exists (id=10)
                var hotDessertCat = JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        id = MapPosCategoryToMenuUuid(10),
                        name = "🧇 حلويات ساخنة | Hot Desserts",
                        display_order = 7,
                        pos_category_id = 10
                    }
                });
                using (var catContent = new StringContent(hotDessertCat, Encoding.UTF8, "application/json"))
                using (var catReq = CreateRequest(HttpMethod.Post, "/rest/v1/categories?on_conflict=id", anonKey, catContent))
                {
                    catReq.Headers.TryAddWithoutValidation("Prefer", "resolution=merge-duplicates,return=minimal");
                    using var _ = await _http.SendAsync(catReq, ct).ConfigureAwait(false);
                }

                // 3. Build upsert payloads for visible active POS products
                var allProducts = DatabaseHelper.GetProducts(includeArchived: true);
                var visibleProducts = allProducts.Where(p => !p.IsArchived && p.IsVisibleOnCustomerMenu).ToList();
                var hiddenOrArchivedIds = allProducts.Where(p => p.IsArchived || !p.IsVisibleOnCustomerMenu).Select(p => p.Id).ToHashSet();

                var uploadedCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int uploadedImages = 0;
                var toInsert = new List<Dictionary<string, object?>>();
                var toUpdate = new List<Dictionary<string, object?>>();

                foreach (var prod in visibleProducts)
                {
                    existingByPosId.TryGetValue(prod.Id, out var existing);
                    string? imageUrl = null;

                    string existingImg = (existing?.image_url ?? string.Empty).Trim();
                    string localRaw = (prod.ImagePath ?? string.Empty).Trim();

                    // Prefer explicit web URL typed by admin, otherwise keep existing branded webp/remote URL
                    if (localRaw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        localRaw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        imageUrl = localRaw;
                    }
                    else if (existingImg.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase) ||
                             existingImg.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             existingImg.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        imageUrl = existingImg;
                    }
                    else if (!string.IsNullOrWhiteSpace(localRaw))
                    {
                        string? resolvedLocal = ImageCacheHelper.ResolveLocalFilePath(localRaw);
                        if (resolvedLocal != null && File.Exists(resolvedLocal))
                        {
                            if (uploadedCache.TryGetValue(resolvedLocal, out string? cachedUrl))
                            {
                                imageUrl = cachedUrl;
                            }
                            else
                            {
                                string ext = Path.GetExtension(resolvedLocal).ToLowerInvariant();
                                if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
                                string objName = $"pos_images/{Path.GetFileNameWithoutExtension(resolvedLocal)}{ext}";
                                string? uploaded = await UploadLocalImageAsync(resolvedLocal, objName, anonKey, ct).ConfigureAwait(false);
                                if (!string.IsNullOrWhiteSpace(uploaded))
                                {
                                    imageUrl = uploaded;
                                    uploadedCache[resolvedLocal] = uploaded;
                                    uploadedImages++;
                                }
                            }
                        }
                    }

                    var payload = BuildCustomerMenuPayload(
                        prod,
                        imageUrl,
                        existing?.id,
                        existing?.name,
                        existing?.discount_price);

                    if (existing != null && !string.IsNullOrWhiteSpace(existing.id))
                        toUpdate.Add(payload);
                    else
                        toInsert.Add(payload);
                }

                // 4. Push updates (by id) & inserts (by pos_product_id) in batches
                for (int i = 0; i < toUpdate.Count; i += 40)
                {
                    var batch = toUpdate.Skip(i).Take(40).ToList();
                    using var content = new StringContent(JsonSerializer.Serialize(batch), Encoding.UTF8, "application/json");
                    using var req = CreateRequest(HttpMethod.Post, "/rest/v1/menu_items?on_conflict=id", anonKey, content);
                    req.Headers.TryAddWithoutValidation("Prefer", "resolution=merge-duplicates,return=minimal");
                    using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        string err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        return new CustomerMenuPublishResult(false, 0, 0, uploadedImages, string.Empty, $"فشل تحديث الأصناف: {err}");
                    }
                }

                for (int i = 0; i < toInsert.Count; i += 40)
                {
                    var batch = toInsert.Skip(i).Take(40).ToList();
                    using var content = new StringContent(JsonSerializer.Serialize(batch), Encoding.UTF8, "application/json");
                    using var req = CreateRequest(HttpMethod.Post, "/rest/v1/menu_items?on_conflict=pos_product_id", anonKey, content);
                    req.Headers.TryAddWithoutValidation("Prefer", "resolution=merge-duplicates,return=minimal");
                    using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        string err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        return new CustomerMenuPublishResult(false, 0, 0, uploadedImages, string.Empty, $"فشل إضافة الأصناف الجديدة: {err}");
                    }
                }

                // 5. Remove hidden or archived POS items from the customer menu
                int removedCount = 0;
                var toRemove = existingByPosId.Where(kv => hiddenOrArchivedIds.Contains(kv.Key)).Select(kv => kv.Key).ToList();
                if (toRemove.Count > 0)
                {
                    string inList = string.Join(",", toRemove);
                    using var delReq = CreateRequest(HttpMethod.Delete, $"/rest/v1/menu_items?pos_product_id=in.({inList})", anonKey);
                    using var delResp = await _http.SendAsync(delReq, ct).ConfigureAwait(false);
                    if (delResp.IsSuccessStatusCode) removedCount = toRemove.Count;
                }

                // 6. Bump settings.menu_version so customer phones refresh live via Realtime!
                string newVer = await BumpMenuVersionAsync(anonKey, ct).ConfigureAwait(false);

                return new CustomerMenuPublishResult(
                    true,
                    visibleProducts.Count,
                    removedCount,
                    uploadedImages,
                    newVer,
                    $"تم نشر وتحديث منيو الزبائن بنجاح! ({visibleProducts.Count} صنف ظاهر • تم حذف {removedCount} صنف مخفي • صور جديدة مرفوعة: {uploadedImages})");
            }
            catch (Exception ex)
            {
                return new CustomerMenuPublishResult(false, 0, 0, 0, string.Empty, $"تعذر نشر منيو الزبائن: {ex.Message}");
            }
        }
    }
}
