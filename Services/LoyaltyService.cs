using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DoubleShoter.Helpers;
using DoubleShoter.Models;

namespace DoubleShoter.Services
{
    /// <summary>
    /// Zero-Trust ROMA Club Loyalty &amp; Customer Card Service backed by the authenticated
    /// roma-pos-api Edge Function (x-roma-pos-secret) + 0ms in-memory fast-scan cache + real Web Push.
    /// </summary>
    public sealed class LoyaltyService
    {
        public static LoyaltyService Instance { get; } = new LoyaltyService();

        private readonly HttpClient _http;
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly Regex DigitsOnlyRegex = new(@"[^0-9]", RegexOptions.Compiled);
        private static readonly Regex ExplicitCardCodeRegex = new(
            @"(?:RM|قة|قـة|قل|ٌ’|ٌ'|ٌ‘|ٌ/|ٌة|ق’|ق'|ق/|R’|R'|Rة|قM|ٌM|لإ’|لإ'|لإ/|لإة)[-_\s]?(\d{6,10})(?!\d)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // 0ms In-Memory Fast-Scan Cache (warmed at startup & refreshed on every scan/CRM sync)
        private readonly ConcurrentDictionary<string, LoyaltyCustomer> _cacheByCardCode = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, LoyaltyCustomer> _cacheByPhone = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<long, List<CustomerReward>> _cacheRewardsByCustomerId = new();
        private readonly ConcurrentDictionary<long, LoyaltyCustomerDetail> _cacheDetailByCustomerId = new();
        private volatile List<LoyaltyCustomer>? _cachedCrmCustomers;
        private volatile List<LoyaltyNotification>? _cachedCrmNotifications;
        private readonly SemaphoreSlim _queueFlushLock = new(1, 1);
        private volatile LoyaltySettings _cachedSettings = new();

        private LoyaltyService()
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
                EnableMultipleHttp2Connections = true
            };
            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(12)
            };
        }

        public bool IsConfigured()
        {
            var url = SettingsHelper.Current.SupabaseUrl;
            var key = SettingsHelper.Current.SupabaseAnonKey;
            return !string.IsNullOrWhiteSpace(url) &&
                   !string.IsNullOrWhiteSpace(key) &&
                   !url.Contains("YOUR-PROJECT", StringComparison.OrdinalIgnoreCase) &&
                   SettingsHelper.HasPosApiSecret();
        }

        // =========================================================================
        // 0ms IN-MEMORY FAST-SCAN CACHE
        // =========================================================================

        public void ClearCache()
        {
            _cacheByCardCode.Clear();
            _cacheByPhone.Clear();
            _cacheRewardsByCustomerId.Clear();
            _cacheDetailByCustomerId.Clear();
            _cachedCrmCustomers = null;
            _cachedCrmNotifications = null;
            _cachedSettings = new LoyaltySettings();
        }

        public bool TryGetCachedCrmSnapshot(
            out List<LoyaltyCustomer> customers,
            out LoyaltySettings settings,
            out List<LoyaltyNotification> notifications)
        {
            settings = _cachedSettings;
            var cachedCusts = _cachedCrmCustomers;
            if (cachedCusts != null)
            {
                customers = cachedCusts.ToList();
                notifications = _cachedCrmNotifications?.ToList() ?? new List<LoyaltyNotification>();
                return true;
            }
            if (!_cacheByCardCode.IsEmpty)
            {
                customers = _cacheByCardCode.Values.ToList();
                notifications = _cachedCrmNotifications?.ToList() ?? new List<LoyaltyNotification>();
                return true;
            }
            customers = new List<LoyaltyCustomer>();
            notifications = new List<LoyaltyNotification>();
            return false;
        }

        public LoyaltyCustomerDetail? TryGetCachedCustomerDetail(long customerId)
        {
            if (customerId <= 0) return null;
            return _cacheDetailByCustomerId.TryGetValue(customerId, out var detail) ? detail : null;
        }

        public void SeedCrmSnapshotCacheForTests(
            List<LoyaltyCustomer> customers,
            LoyaltySettings settings,
            List<LoyaltyNotification> notifications)
        {
            _cachedCrmCustomers = customers?.ToList() ?? new List<LoyaltyCustomer>();
            _cachedSettings = settings ?? new LoyaltySettings();
            _cachedCrmNotifications = notifications?.ToList() ?? new List<LoyaltyNotification>();
            foreach (var c in _cachedCrmCustomers)
            {
                UpsertCustomerCache(c);
            }
        }

        public static string FormatNotificationTitleWithType(string? notifType, string? rawTitle, bool includeTypePrefix = true)
        {
            string cleanTitle = (rawTitle ?? string.Empty).Trim();
            if (!includeTypePrefix) return cleanTitle;

            (string Prefix, string PlainLabel) = (notifType ?? string.Empty).Trim() switch
            {
                "Offer" => ("🔥 عرض خاص", "عرض خاص"),
                "Promos" => ("✨ عروضات روما", "عروضات روما"),
                "Reward" => ("🎁 هدية ومكافأة", "هدية ومكافأة"),
                "General" => ("📢 إعلان عام", "إعلان عام"),
                "Reminder" => ("👋 تذكير", "تذكير"),
                "Birthday" => ("🎂 عيد ميلاد", "عيد ميلاد"),
                _ => (string.Empty, string.Empty)
            };

            if (string.IsNullOrEmpty(Prefix)) return cleanTitle;
            if (string.IsNullOrEmpty(cleanTitle)) return Prefix;

            if (cleanTitle.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ||
                cleanTitle.StartsWith(PlainLabel + ":", StringComparison.OrdinalIgnoreCase) ||
                cleanTitle.StartsWith(PlainLabel + " :", StringComparison.OrdinalIgnoreCase) ||
                cleanTitle.StartsWith(PlainLabel + " -", StringComparison.OrdinalIgnoreCase))
            {
                return cleanTitle;
            }

            return $"{Prefix}: {cleanTitle}";
        }

        public static List<LoyaltyCustomer> FilterCustomersForCampaign(
            IEnumerable<LoyaltyCustomer>? customers,
            LoyaltyAudienceFilter? filter,
            DateTimeOffset? nowUtc = null)
        {
            if (customers == null) return new List<LoyaltyCustomer>();
            if (filter == null) return customers.Where(c => c != null).ToList();

            var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
            var localToday = now.ToLocalTime().Date;
            int currentMonth = now.Month;

            IEnumerable<LoyaltyCustomer> query = customers.Where(c => c != null);

            if (!string.IsNullOrWhiteSpace(filter.SearchQuery))
            {
                string q = filter.SearchQuery.Trim();
                string normPhone = NormalizePhone(q);
                string normCard = NormalizeCardCode(q);
                query = query.Where(c =>
                    (!string.IsNullOrEmpty(normCard) && c.CardCode.Equals(normCard, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(normPhone) && (c.Phone ?? string.Empty).Contains(normPhone, StringComparison.OrdinalIgnoreCase)) ||
                    c.CardCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (c.Phone ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (c.Email ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    ArabicSearchHelper.IsMatch(c.FullName, q));
            }

            if (filter.MinSpent.HasValue && double.IsFinite(filter.MinSpent.Value))
            {
                double min = filter.MinSpent.Value;
                query = query.Where(c => c.TotalSpent >= min);
            }
            if (filter.MaxSpent.HasValue && double.IsFinite(filter.MaxSpent.Value))
            {
                double max = filter.MaxSpent.Value;
                query = query.Where(c => c.TotalSpent <= max);
            }
            if (filter.MinPoints.HasValue)
            {
                int minPts = filter.MinPoints.Value;
                query = query.Where(c => c.Points >= minPts);
            }
            if (!string.IsNullOrWhiteSpace(filter.Tier) && !string.Equals(filter.Tier, "All", StringComparison.OrdinalIgnoreCase))
            {
                string tier = filter.Tier.Trim();
                query = query.Where(c => string.Equals(c.Tier, tier, StringComparison.OrdinalIgnoreCase));
            }

            string recency = (filter.RecencyMode ?? "All").Trim();
            query = recency switch
            {
                "Today" => query.Where(c => c.LastVisitAt.HasValue && c.LastVisitAt.Value.ToUniversalTime() >= now.AddHours(-24)),
                "Last7Days" => query.Where(c => c.LastVisitAt.HasValue && c.LastVisitAt.Value.ToUniversalTime() >= now.AddDays(-7)),
                "Last30Days" => query.Where(c => c.LastVisitAt.HasValue && c.LastVisitAt.Value.ToUniversalTime() >= now.AddDays(-30)),
                "Inactive7" => query.Where(c => c.LastVisitAt.HasValue && c.LastVisitAt.Value.ToUniversalTime() <= now.AddDays(-7)),
                "Inactive14" => query.Where(c => c.LastVisitAt.HasValue && c.LastVisitAt.Value.ToUniversalTime() <= now.AddDays(-14)),
                "Inactive30" => query.Where(c => c.LastVisitAt.HasValue && c.LastVisitAt.Value.ToUniversalTime() <= now.AddDays(-30)),
                "NeverVisited" => query.Where(c => !c.LastVisitAt.HasValue),
                _ => query
            };

            if (filter.LastVisitFrom.HasValue)
            {
                var from = filter.LastVisitFrom.Value.Date;
                query = query.Where(c => c.LastVisitAt.HasValue && c.LastVisitAt.Value.ToLocalTime().Date >= from);
            }
            if (filter.LastVisitTo.HasValue)
            {
                var to = filter.LastVisitTo.Value.Date;
                query = query.Where(c => c.LastVisitAt.HasValue && c.LastVisitAt.Value.ToLocalTime().Date <= to);
            }
            if (filter.JoinedFrom.HasValue)
            {
                var jFrom = filter.JoinedFrom.Value.Date;
                query = query.Where(c => c.CreatedAt.HasValue && c.CreatedAt.Value.ToLocalTime().Date >= jFrom);
            }
            if (filter.JoinedTo.HasValue)
            {
                var jTo = filter.JoinedTo.Value.Date;
                query = query.Where(c => c.CreatedAt.HasValue && c.CreatedAt.Value.ToLocalTime().Date <= jTo);
            }
            if (filter.BirthdayThisMonthOnly)
            {
                query = query.Where(c =>
                    !string.IsNullOrWhiteSpace(c.BirthDate) &&
                    DateTime.TryParse(c.BirthDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var bd) &&
                    bd.Month == currentMonth);
            }

            _ = localToday;
            return query.ToList();
        }

        public void UpsertCustomerCache(LoyaltyCustomer? customer, LoyaltySettings? settings = null, List<CustomerReward>? rewards = null)
        {
            if (settings != null) _cachedSettings = settings;
            if (customer == null) return;

            if (!string.IsNullOrWhiteSpace(customer.CardCode))
            {
                _cacheByCardCode[customer.CardCode.Trim().ToUpperInvariant()] = customer;
            }
            string phone = NormalizePhone(customer.Phone);
            if (!string.IsNullOrEmpty(phone))
            {
                _cacheByPhone[phone] = customer;
            }
            if (rewards != null && customer.Id > 0)
            {
                _cacheRewardsByCustomerId[customer.Id] = rewards;
            }
        }

        public LoyaltyCustomerDetail? TryGetCachedScanDetail(string? rawQuery)
        {
            if (string.IsNullOrWhiteSpace(rawQuery)) return null;

            LoyaltyCustomer? customer = null;
            string cardCode = NormalizeCardCode(rawQuery);
            if (!string.IsNullOrEmpty(cardCode))
            {
                _cacheByCardCode.TryGetValue(cardCode, out customer);
            }

            if (customer == null)
            {
                string phone = NormalizePhone(rawQuery);
                if (phone.Length >= 8)
                {
                    _cacheByPhone.TryGetValue(phone, out customer);
                }
            }

            if (customer == null) return null;

            var rewards = _cacheRewardsByCustomerId.TryGetValue(customer.Id, out var r)
                ? r
                : new List<CustomerReward>();

            return new LoyaltyCustomerDetail(customer, _cachedSettings, rewards, new List<LoyaltyTransaction>());
        }

        public async Task WarmCacheAsync(CancellationToken ct = default)
        {
            if (!IsConfigured()) return;
            try
            {
                var (customers, settings, _) = await GetCrmSnapshotAsync(10, ct).ConfigureAwait(false);
                _cachedSettings = settings;
                foreach (var c in customers)
                {
                    UpsertCustomerCache(c);
                }
            }
            catch { }
        }

        // =========================================================================
        // PURE BUSINESS & NORMALIZATION HELPERS (100% Unit-Testable)
        // =========================================================================

        public static string NormalizePhone(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string digits = DigitsOnlyRegex.Replace(NumberParser.NormalizeDigits(raw.Trim()), string.Empty);

            if (digits.StartsWith("00970", StringComparison.Ordinal) || digits.StartsWith("00972", StringComparison.Ordinal))
            {
                digits = "0" + digits[5..];
            }
            else if (digits.StartsWith("970", StringComparison.Ordinal) || digits.StartsWith("972", StringComparison.Ordinal))
            {
                digits = "0" + digits[3..];
            }

            return digits;
        }

        /// <summary>
        /// Extracts an explicit ROMA Club card code (RM-XXXXXX) from raw scanner or text input,
        /// supporting English, Arabic 101/102 lowercase &amp; Shift-modified layouts (قة-, ٌ’-, ٌ/-, etc.),
        /// Arabic/Persian numerals, underscore/space separators, and Code 128 AIM ID prefixes (]C0, ]C1).
        /// Never matches bare digits or phone numbers (safe for automatic no-Enter scanner flush).
        /// </summary>
        public static string ExtractExplicitCardCode(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            var sb = new StringBuilder(raw.Length);
            foreach (char ch in NumberParser.NormalizeDigits(raw))
            {
                if (char.IsControl(ch) || ch == '\u200E' || ch == '\u200F' || (ch >= '\u202A' && ch <= '\u202E'))
                    continue;
                sb.Append(ch);
            }

            string cleaned = sb.ToString().Trim();
            if (string.IsNullOrEmpty(cleaned)) return string.Empty;

            var match = ExplicitCardCodeRegex.Match(cleaned);
            if (match.Success)
            {
                return $"RM-{match.Groups[1].Value}";
            }

            return string.Empty;
        }

        public static string NormalizeCardCode(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            string explicitCode = ExtractExplicitCardCode(raw);
            if (!string.IsNullOrEmpty(explicitCode))
            {
                return explicitCode;
            }

            string cleaned = NumberParser.NormalizeDigits(raw.Trim())
                .Replace(" ", string.Empty, StringComparison.Ordinal);

            if (cleaned.Length >= 6 && cleaned.Length <= 8 && cleaned.All(char.IsDigit) && !cleaned.StartsWith("05", StringComparison.Ordinal))
            {
                return $"RM-{cleaned}";
            }

            return string.Empty;
        }

        public static LoyaltyEarnCalculation CalculateEarnedLoyalty(LoyaltySettings settings, double orderTotal)
        {
            if (settings == null || !double.IsFinite(orderTotal) || orderTotal <= 0)
            {
                return new LoyaltyEarnCalculation(0, 0);
            }

            string mode = (settings.Mode ?? "Points").Trim();
            int points = 0;
            int stamps = 0;

            if ((mode.Equals("Points", StringComparison.OrdinalIgnoreCase) || mode.Equals("Both", StringComparison.OrdinalIgnoreCase))
                && settings.CurrencyUnit > 0 && settings.PointsPerCurrency > 0)
            {
                points = Math.Max(0, (int)Math.Floor((orderTotal / settings.CurrencyUnit) * settings.PointsPerCurrency));
            }

            if ((mode.Equals("Stamps", StringComparison.OrdinalIgnoreCase) || mode.Equals("Both", StringComparison.OrdinalIgnoreCase))
                && orderTotal >= Math.Max(0, settings.StampMinOrder))
            {
                stamps = 1;
            }

            return new LoyaltyEarnCalculation(points, stamps);
        }

        public static double CalculateRewardDiscount(CustomerReward? reward, double orderSubtotal)
        {
            if (reward == null || !double.IsFinite(orderSubtotal) || orderSubtotal <= 0) return 0;
            double val = Math.Max(0, reward.RewardValue);

            return (reward.RewardType ?? string.Empty).Trim() switch
            {
                "PercentDiscount" => Math.Round(Math.Min(orderSubtotal, orderSubtotal * Math.Min(100.0, val) / 100.0), 2),
                "FixedDiscount" => Math.Round(Math.Min(orderSubtotal, val), 2),
                "FreeDrink" => Math.Round(Math.Min(orderSubtotal, val > 0 ? val : orderSubtotal), 2),
                "CustomGift" => Math.Round(Math.Min(orderSubtotal, val), 2),
                _ => 0
            };
        }

        public static double CalculateCustomerAutoDiscount(LoyaltyCustomer? customer, double orderSubtotal)
        {
            if (customer == null || !double.IsFinite(orderSubtotal) || orderSubtotal <= 0) return 0;
            double val = customer.AutoDiscountValue;
            if (!double.IsFinite(val) || val <= 0) return 0;

            return (customer.AutoDiscountType ?? "None").Trim() switch
            {
                "Percent" => Math.Round(Math.Min(orderSubtotal, orderSubtotal * Math.Min(100.0, val) / 100.0), 2),
                "Fixed" => Math.Round(Math.Min(orderSubtotal, val), 2),
                _ => 0
            };
        }

        public static List<Product> GetRedeemableProductsForCustomer(int customerPoints, IEnumerable<Product>? catalog)
        {
            if (customerPoints <= 0 || catalog == null) return new List<Product>();
            return catalog
                .Where(p => p != null && !p.IsArchived && p.RedeemPointsCost > 0 && p.RedeemPointsCost <= customerPoints)
                .OrderBy(p => p.RedeemPointsCost)
                .ThenBy(p => p.NameAr, StringComparer.CurrentCulture)
                .ToList();
        }

        public static OrderDiscountBreakdown ComputeCombinedOrderDiscounts(
            double subtotal,
            double manualDiscount,
            IReadOnlyList<OrderLoyaltyAttachment>? attachments,
            double redeemedProductDiscount = 0)
        {
            if (!double.IsFinite(subtotal) || subtotal <= 0)
            {
                return new OrderDiscountBreakdown(0, 0, 0, 0, 0, string.Empty, 0);
            }

            double cleanSubtotal = Math.Round(subtotal, 2);
            double autoDiscount = 0;
            string autoCustomerName = string.Empty;

            if (attachments != null && attachments.Count > 0)
            {
                foreach (var att in attachments)
                {
                    double candidate = CalculateCustomerAutoDiscount(att.Customer, cleanSubtotal);
                    if (candidate > autoDiscount)
                    {
                        autoDiscount = candidate;
                        autoCustomerName = att.Customer.FullName;
                    }
                }
            }

            double remaining = Math.Max(0, Math.Round(cleanSubtotal - autoDiscount, 2));
            double rewardDiscount = 0;

            if (attachments != null && attachments.Count > 0 && remaining > 0)
            {
                foreach (var att in attachments)
                {
                    if (att.SelectedReward == null || remaining <= 0) continue;
                    double rDisc = CalculateRewardDiscount(att.SelectedReward, remaining);
                    if (rDisc > 0)
                    {
                        att.RewardDiscountAmount = rDisc;
                        rewardDiscount = Math.Round(rewardDiscount + rDisc, 2);
                        remaining = Math.Max(0, Math.Round(remaining - rDisc, 2));
                    }
                }
            }

            double pointsRedeemDisc = 0;
            if (double.IsFinite(redeemedProductDiscount) && redeemedProductDiscount > 0)
            {
                pointsRedeemDisc = Math.Round(Math.Min(remaining, redeemedProductDiscount), 2);
                remaining = Math.Max(0, Math.Round(remaining - pointsRedeemDisc, 2));
            }
            else if (attachments != null && attachments.Count > 0 && remaining > 0)
            {
                foreach (var att in attachments)
                {
                    if (att.PointsToSpend <= 0 || att.PointsRedemptionDiscountAmount <= 0 || remaining <= 0) continue;
                    double pDisc = Math.Round(Math.Min(remaining, att.PointsRedemptionDiscountAmount), 2);
                    if (pDisc > 0)
                    {
                        pointsRedeemDisc = Math.Round(pointsRedeemDisc + pDisc, 2);
                        remaining = Math.Max(0, Math.Round(remaining - pDisc, 2));
                    }
                }
            }

            double cleanManual = double.IsFinite(manualDiscount) && manualDiscount > 0
                ? Math.Round(Math.Min(remaining, manualDiscount), 2)
                : 0;
            remaining = Math.Max(0, Math.Round(remaining - cleanManual, 2));

            // Wallet balance deduction (atomic partial deduction — keeps remainder in customer's wallet!)
            double walletDiscount = 0;
            if (attachments != null && attachments.Count > 0)
            {
                foreach (var att in attachments)
                {
                    if (!att.UseWalletBalance || att.Customer == null || att.Customer.WalletBalance <= 0.001 || remaining <= 0)
                    {
                        if (att != null) att.WalletAmountToSpend = 0;
                        continue;
                    }

                    double cap = att.MaxWalletBalanceSnapshot > 0.001
                        ? Math.Min(att.Customer.WalletBalance, att.MaxWalletBalanceSnapshot)
                        : att.Customer.WalletBalance;
                    double applied = Math.Round(Math.Min(remaining, cap), 2);
                    if (applied > 0)
                    {
                        att.WalletAmountToSpend = applied;
                        walletDiscount = Math.Round(walletDiscount + applied, 2);
                        remaining = Math.Max(0, Math.Round(remaining - applied, 2));
                    }
                    else
                    {
                        att.WalletAmountToSpend = 0;
                    }
                }
            }

            double totalDiscount = Math.Round(Math.Min(cleanSubtotal, autoDiscount + rewardDiscount + pointsRedeemDisc + cleanManual + walletDiscount), 2);
            double netTotal = Math.Round(Math.Max(0, cleanSubtotal - totalDiscount), 2);

            return new OrderDiscountBreakdown(cleanManual, autoDiscount, rewardDiscount, totalDiscount, netTotal, autoCustomerName, pointsRedeemDisc, walletDiscount);
        }

        public static (List<LoyaltyPurchasedItem> Items, string Summary) BuildOrderItemsSnapshot(IEnumerable<OrderItem>? items)
        {
            var result = new List<LoyaltyPurchasedItem>();
            if (items == null) return (result, string.Empty);

            foreach (var item in items)
            {
                if (item == null || item.ProductId <= 0 || item.Quantity <= 0 || string.IsNullOrWhiteSpace(item.NameAr))
                    continue;

                result.Add(new LoyaltyPurchasedItem
                {
                    Name = item.NameAr.Trim(),
                    Size = (item.SelectedSize ?? string.Empty).Trim(),
                    Quantity = item.Quantity,
                    UnitPrice = Math.Round(Math.Max(0, item.Price), 2)
                });
            }

            string summary = string.Join("، ", result.Select(i =>
                string.IsNullOrWhiteSpace(i.Size)
                    ? $"{i.Quantity}× {i.Name}"
                    : $"{i.Quantity}× {i.Name} ({i.Size})"));

            if (summary.Length > 480) summary = summary[..477] + "...";
            return (result, summary);
        }

        public static CustomerConsumptionAnalytics AnalyzeCustomerProfile(IReadOnlyList<LoyaltyTransaction>? transactions)
        {
            if (transactions == null || transactions.Count == 0)
            {
                return new CustomerConsumptionAnalytics(
                    new List<CustomerFavoriteItem>(),
                    "غير محدد بعد",
                    "غير محدد بعد",
                    0,
                    "لا توجد زيارات بعد",
                    "لا توجد عمليات مسح بعد");
            }

            var visits = transactions.Where(t => string.Equals(t.TxType, "OrderEarn", StringComparison.OrdinalIgnoreCase)).ToList();
            var itemStats = new Dictionary<string, (int Qty, int Orders, double Spent)>(StringComparer.OrdinalIgnoreCase);
            var dayCounts = new Dictionary<DayOfWeek, int>();
            double sinSum = 0;
            double cosSum = 0;
            int timeCount = 0;
            double totalOrderSpend = 0;
            int spendVisitCount = 0;

            foreach (var tx in visits)
            {
                if (tx.OrderTotal > 0)
                {
                    totalOrderSpend += tx.OrderTotal;
                    spendVisitCount++;
                }

                var dt = tx.EffectiveAttendanceTime?.ToLocalTime();
                if (dt.HasValue)
                {
                    // Circular mean over 1440 minutes so late-night visits wrap cleanly around midnight
                    double minutes = dt.Value.Hour * 60.0 + dt.Value.Minute;
                    double angle = (minutes / 1440.0) * 2.0 * Math.PI;
                    sinSum += Math.Sin(angle);
                    cosSum += Math.Cos(angle);
                    timeCount++;
                    dayCounts[dt.Value.DayOfWeek] = dayCounts.TryGetValue(dt.Value.DayOfWeek, out int dc) ? dc + 1 : 1;
                }

                try
                {
                    string rawJson = tx.ItemsJsonRaw;
                    if (!string.IsNullOrWhiteSpace(rawJson) && rawJson != "[]")
                    {
                        var purchased = JsonSerializer.Deserialize<List<LoyaltyPurchasedItem>>(rawJson, JsonOptions);
                        if (purchased != null)
                        {
                            var seenInThisVisit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var p in purchased)
                            {
                                if (string.IsNullOrWhiteSpace(p.Name)) continue;
                                string key = p.Name.Trim();
                                itemStats.TryGetValue(key, out var cur);
                                int nextOrders = cur.Orders + (seenInThisVisit.Add(key) ? 1 : 0);
                                itemStats[key] = (cur.Qty + Math.Max(1, p.Quantity), nextOrders, Math.Round(cur.Spent + p.LineTotal, 2));
                            }
                        }
                    }
                }
                catch { }
            }

            var topItems = itemStats
                .OrderByDescending(kv => kv.Value.Qty)
                .ThenByDescending(kv => kv.Value.Spent)
                .Take(6)
                .Select(kv => new CustomerFavoriteItem(kv.Key, kv.Value.Qty, kv.Value.Orders, kv.Value.Spent))
                .ToList();

            string peakPeriod = "غير محدد بعد";
            if (timeCount > 0)
            {
                double meanAngle = Math.Atan2(sinSum / timeCount, cosSum / timeCount);
                if (meanAngle < 0) meanAngle += 2.0 * Math.PI;
                int avgMinutes = ((int)Math.Round(meanAngle / (2.0 * Math.PI) * 1440.0)) % 1440;
                int h24 = avgMinutes / 60;
                int mins = avgMinutes % 60;
                string meridiem = h24 >= 12 ? "م" : "ص";
                int h12 = h24 % 12;
                if (h12 == 0) h12 = 12;
                peakPeriod = $"الساعة {h12:00}:{mins:00} {meridiem}";
            }

            string topDay = dayCounts.Count > 0
                ? FormatArabicDay(dayCounts.OrderByDescending(kv => kv.Value).First().Key)
                : "غير محدد بعد";

            double avgSpend = spendVisitCount > 0 ? Math.Round(totalOrderSpend / spendVisitCount, 2) : 0;

            var orderedDates = visits
                .Select(v => v.EffectiveAttendanceTime)
                .Where(d => d.HasValue)
                .Select(d => d!.Value.ToLocalTime())
                .OrderBy(d => d)
                .ToList();

            static string FormatExactClock(DateTimeOffset dto)
            {
                string mer = dto.Hour >= 12 ? "م" : "ص";
                int h = dto.Hour % 12;
                if (h == 0) h = 12;
                return $"{dto:yyyy-MM-dd} • {h:00}:{dto.Minute:00} {mer}";
            }

            string firstVisit = orderedDates.Count > 0 ? FormatExactClock(orderedDates.First()) : "لا توجد زيارات بعد";
            string lastScan = orderedDates.Count > 0 ? FormatExactClock(orderedDates.Last()) : "لا توجد عمليات مسح بعد";

            return new CustomerConsumptionAnalytics(topItems, peakPeriod, topDay, avgSpend, firstVisit, lastScan);
        }

        private static string FormatArabicDay(DayOfWeek day) => day switch
        {
            DayOfWeek.Saturday => "السبت",
            DayOfWeek.Sunday => "الأحد",
            DayOfWeek.Monday => "الإثنين",
            DayOfWeek.Tuesday => "الثلاثاء",
            DayOfWeek.Wednesday => "الأربعاء",
            DayOfWeek.Thursday => "الخميس",
            DayOfWeek.Friday => "الجمعة",
            _ => "غير محدد"
        };

        public static string CalculateTier(int totalVisits, double totalSpent)
        {
            if (totalSpent >= 1500 || totalVisits >= 40) return "VIP";
            if (totalSpent >= 600 || totalVisits >= 20) return "Gold";
            if (totalSpent >= 200 || totalVisits >= 8) return "Silver";
            return "Bronze";
        }

        // =========================================================================
        // ZERO-TRUST POS GATEWAY HTTP TRANSPORT (/functions/v1/roma-pos-api)
        // =========================================================================

        private HttpRequestMessage CreatePosGatewayRequest(object payload, string? overrideSecret = null)
        {
            string url = SettingsHelper.Current.SupabaseUrl.TrimEnd('/') + "/functions/v1/roma-pos-api";
            string anonKey = SettingsHelper.Current.SupabaseAnonKey;
            string posSecret = overrideSecret ?? SettingsHelper.GetPosApiSecret();

            var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("apikey", anonKey);
            req.Headers.Add("Authorization", "Bearer " + anonKey);
            req.Headers.Add("x-roma-pos-secret", posSecret);
            req.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");
            return req;
        }

        private async Task<JsonDocument?> CallPosGatewayAsync(object payload, CancellationToken ct = default, string? overrideSecret = null)
        {
            if (overrideSecret == null && !IsConfigured()) return null;

            using var req = CreatePosGatewayRequest(payload, overrideSecret);
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;

            string raw = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonDocument.Parse(raw);
        }

        public async Task<(bool Ok, string Message)> VerifyPosSecretAsync(string candidateSecret, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(candidateSecret))
                return (false, "يرجى إدخال مفتاح الربط الأمني للسحابة.");

            try
            {
                using var doc = await CallPosGatewayAsync(new { action = "ping" }, ct, candidateSecret.Trim()).ConfigureAwait(false);
                bool ok = doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
                return ok
                    ? (true, "تم التحقق من مفتاح السحابة الأمني بنجاح (اتصال Zero-Trust موثّق)!")
                    : (false, "مفتاح السحابة الأمني غير صحيح أو مرفوض من الخادم (HTTP 401).");
            }
            catch (Exception ex)
            {
                return (false, $"تعذر الاتصال بالخادم للتحقق من المفتاح: {ex.Message}");
            }
        }

        // =========================================================================
        // FAST SINGLE-ROUNDTRIP SCAN, CRM SNAPSHOT & PROFILE METHODS
        // =========================================================================

        public async Task<(List<LoyaltyCustomer> Customers, LoyaltySettings Settings, List<LoyaltyNotification> Notifications)> GetCrmSnapshotAsync(
            int notifLimit = 50,
            CancellationToken ct = default)
        {
            if (!IsConfigured())
                return (new List<LoyaltyCustomer>(), new LoyaltySettings(), new List<LoyaltyNotification>());

            using var doc = await CallPosGatewayAsync(new { action = "crm_snapshot", notif_limit = notifLimit }, ct).ConfigureAwait(false);
            if (doc == null)
                return (new List<LoyaltyCustomer>(), new LoyaltySettings(), new List<LoyaltyNotification>());

            var root = doc.RootElement;
            var customers = root.TryGetProperty("customers", out var cp) && cp.ValueKind == JsonValueKind.Array
                ? (JsonSerializer.Deserialize<List<LoyaltyCustomer>>(cp.GetRawText(), JsonOptions) ?? new List<LoyaltyCustomer>())
                : new List<LoyaltyCustomer>();

            var settings = root.TryGetProperty("settings", out var sp) && sp.ValueKind == JsonValueKind.Object
                ? (JsonSerializer.Deserialize<LoyaltySettings>(sp.GetRawText(), JsonOptions) ?? new LoyaltySettings())
                : new LoyaltySettings();

            var notifs = root.TryGetProperty("notifications", out var np) && np.ValueKind == JsonValueKind.Array
                ? (JsonSerializer.Deserialize<List<LoyaltyNotification>>(np.GetRawText(), JsonOptions) ?? new List<LoyaltyNotification>())
                : new List<LoyaltyNotification>();

            _cachedSettings = settings;
            _cachedCrmCustomers = customers.ToList();
            _cachedCrmNotifications = notifs.ToList();
            foreach (var c in customers) UpsertCustomerCache(c);

            return (customers, settings, notifs);
        }

        public async Task<LoyaltySettings> GetSettingsAsync(CancellationToken ct = default)
        {
            if (!IsConfigured()) return _cachedSettings;
            using var doc = await CallPosGatewayAsync(new { action = "get_settings" }, ct).ConfigureAwait(false);
            if (doc != null && doc.RootElement.TryGetProperty("settings", out var sp) && sp.ValueKind == JsonValueKind.Object)
            {
                var parsed = JsonSerializer.Deserialize<LoyaltySettings>(sp.GetRawText(), JsonOptions);
                if (parsed != null)
                {
                    _cachedSettings = parsed;
                    return parsed;
                }
            }
            return _cachedSettings;
        }

        public async Task<bool> SaveSettingsAsync(LoyaltySettings settings, CancellationToken ct = default)
        {
            if (!IsConfigured() || settings == null) return false;
            var payload = new
            {
                action = "save_settings",
                settings = new
                {
                    mode = settings.Mode,
                    currency_unit = Math.Max(0.1, Math.Round(settings.CurrencyUnit, 2)),
                    points_per_currency = Math.Max(0, Math.Round(settings.PointsPerCurrency, 4)),
                    points_target = Math.Max(1, settings.PointsTarget),
                    stamp_min_order = Math.Max(0, Math.Round(settings.StampMinOrder, 2)),
                    stamps_target = Math.Max(1, settings.StampsTarget),
                    auto_reward_enabled = settings.AutoRewardEnabled,
                    auto_reward_type = settings.AutoRewardType,
                    auto_reward_value = Math.Max(0, Math.Round(settings.AutoRewardValue, 2)),
                    auto_reward_title = (settings.AutoRewardTitle ?? string.Empty).Trim(),
                    point_value_ils = Math.Max(0, Math.Round(settings.PointValueIls, 4)),
                    wallet_conversion_mode = string.Equals(settings.WalletConversionMode, "OnGoal", StringComparison.OrdinalIgnoreCase) ? "OnGoal" : "Instant",
                    welcome_reward_enabled = settings.WelcomeRewardEnabled,
                    welcome_reward_type = settings.WelcomeRewardType,
                    welcome_reward_value = Math.Max(0, Math.Round(settings.WelcomeRewardValue, 2)),
                    welcome_reward_title = (settings.WelcomeRewardTitle ?? string.Empty).Trim(),
                    welcome_reward_expiry_days = Math.Max(0, settings.WelcomeRewardExpiryDays),
                    tiers_enabled = settings.TiersEnabled,
                    tier_silver_visits = Math.Max(1, settings.TierSilverVisits),
                    tier_silver_spent = Math.Max(0, Math.Round(settings.TierSilverSpent, 2)),
                    tier_gold_visits = Math.Max(1, settings.TierGoldVisits),
                    tier_gold_spent = Math.Max(0, Math.Round(settings.TierGoldSpent, 2)),
                    tier_vip_visits = Math.Max(1, settings.TierVipVisits),
                    tier_vip_spent = Math.Max(0, Math.Round(settings.TierVipSpent, 2)),
                    birthday_reward_enabled = settings.BirthdayRewardEnabled,
                    birthday_reward_type = settings.BirthdayRewardType,
                    birthday_reward_value = Math.Max(0, Math.Round(settings.BirthdayRewardValue, 2)),
                    birthday_reward_title = (settings.BirthdayRewardTitle ?? string.Empty).Trim(),
                    inactivity_reminder_days = Math.Max(1, settings.InactivityReminderDays),
                    inactivity_reminder_message = (settings.InactivityReminderMessage ?? string.Empty).Trim()
                }
            };

            using var doc = await CallPosGatewayAsync(payload, ct).ConfigureAwait(false);
            bool ok = doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
            if (ok) _cachedSettings = settings;
            return ok;
        }

        public async Task<List<LoyaltyCustomer>> GetAllCustomersAsync(string? search = null, CancellationToken ct = default)
        {
            var (list, _, _) = await GetCrmSnapshotAsync(10, ct).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(search))
            {
                string q = search.Trim();
                string normPhone = NormalizePhone(q);
                string normCard = NormalizeCardCode(q);

                list = list.Where(c =>
                    (!string.IsNullOrEmpty(normCard) && c.CardCode.Equals(normCard, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(normPhone) && (c.Phone ?? string.Empty).Contains(normPhone, StringComparison.OrdinalIgnoreCase)) ||
                    c.CardCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (c.Phone ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (c.Email ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    ArabicSearchHelper.IsMatch(c.FullName, q)).ToList();
            }

            return list;
        }

        /// <summary>
        /// Single-roundtrip laser scan lookup via roma-pos-api (action: scan_fast).
        /// Fetches customer + settings + available rewards in ONE network call and updates local 0ms cache!
        /// </summary>
        public async Task<LoyaltyCustomerDetail?> LookupCustomerByScanOrQueryAsync(string rawQuery, CancellationToken ct = default)
        {
            if (!IsConfigured() || string.IsNullOrWhiteSpace(rawQuery)) return null;

            using var doc = await CallPosGatewayAsync(new { action = "scan_fast", query = rawQuery.Trim() }, ct).ConfigureAwait(false);
            if (doc == null) return null;

            var root = doc.RootElement;
            bool found = root.TryGetProperty("found", out var fp) && fp.ValueKind == JsonValueKind.True;
            if (!found || !root.TryGetProperty("customer", out var cp) || cp.ValueKind != JsonValueKind.Object)
                return null;

            var customer = JsonSerializer.Deserialize<LoyaltyCustomer>(cp.GetRawText(), JsonOptions);
            if (customer == null) return null;

            var settings = root.TryGetProperty("settings", out var sp) && sp.ValueKind == JsonValueKind.Object
                ? (JsonSerializer.Deserialize<LoyaltySettings>(sp.GetRawText(), JsonOptions) ?? _cachedSettings)
                : _cachedSettings;

            var rewards = root.TryGetProperty("rewards", out var rp) && rp.ValueKind == JsonValueKind.Array
                ? (JsonSerializer.Deserialize<List<CustomerReward>>(rp.GetRawText(), JsonOptions) ?? new List<CustomerReward>())
                : new List<CustomerReward>();

            UpsertCustomerCache(customer, settings, rewards);
            return new LoyaltyCustomerDetail(customer, settings, rewards, new List<LoyaltyTransaction>());
        }

        public async Task<LoyaltyCustomerDetail?> GetCustomerDetailAsync(long customerId, CancellationToken ct = default)
        {
            if (!IsConfigured() || customerId <= 0) return null;

            using var doc = await CallPosGatewayAsync(new { action = "customer_detail", customer_id = customerId }, ct).ConfigureAwait(false);
            if (doc == null) return null;

            var root = doc.RootElement;
            bool found = root.TryGetProperty("found", out var fp) && fp.ValueKind == JsonValueKind.True;
            if (!found || !root.TryGetProperty("customer", out var cp) || cp.ValueKind != JsonValueKind.Object)
                return null;

            var customer = JsonSerializer.Deserialize<LoyaltyCustomer>(cp.GetRawText(), JsonOptions);
            if (customer == null) return null;

            var settings = root.TryGetProperty("settings", out var sp) && sp.ValueKind == JsonValueKind.Object
                ? (JsonSerializer.Deserialize<LoyaltySettings>(sp.GetRawText(), JsonOptions) ?? _cachedSettings)
                : _cachedSettings;

            var rewards = root.TryGetProperty("rewards", out var rp) && rp.ValueKind == JsonValueKind.Array
                ? (JsonSerializer.Deserialize<List<CustomerReward>>(rp.GetRawText(), JsonOptions) ?? new List<CustomerReward>())
                : new List<CustomerReward>();

            var txs = root.TryGetProperty("transactions", out var tp) && tp.ValueKind == JsonValueKind.Array
                ? (JsonSerializer.Deserialize<List<LoyaltyTransaction>>(tp.GetRawText(), JsonOptions) ?? new List<LoyaltyTransaction>())
                : new List<LoyaltyTransaction>();

            var detail = new LoyaltyCustomerDetail(customer, settings, rewards, txs);
            UpsertCustomerCache(customer, settings, rewards.Where(r => r.IsAvailable).ToList());
            _cacheDetailByCustomerId[customerId] = detail;
            return detail;
        }

        public async Task<List<LoyaltyNotification>> GetRecentNotificationsAsync(int limit = 40, CancellationToken ct = default)
        {
            var (_, _, notifs) = await GetCrmSnapshotAsync(limit, ct).ConfigureAwait(false);
            return notifs;
        }

        public async Task<bool> UpdateCustomerProfileAsync(
            long customerId,
            string fullName,
            string phone,
            string? birthDate,
            string? autoDiscountType = null,
            double? autoDiscountValue = null,
            CancellationToken ct = default)
        {
            if (!IsConfigured() || customerId <= 0) return false;
            var payload = new
            {
                action = "update_customer_profile",
                customer_id = customerId,
                full_name = fullName.Trim(),
                phone = NormalizePhone(phone),
                birth_date = string.IsNullOrWhiteSpace(birthDate) ? null : birthDate.Trim(),
                auto_discount_type = autoDiscountType,
                auto_discount_value = autoDiscountValue
            };

            using var doc = await CallPosGatewayAsync(payload, ct).ConfigureAwait(false);
            return doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
        }

        public async Task<bool> UpdateCustomerAutoDiscountAsync(long customerId, string discountType, double discountValue, CancellationToken ct = default)
        {
            if (!IsConfigured() || customerId <= 0) return false;
            var payload = new
            {
                action = "update_auto_discount",
                customer_id = customerId,
                discount_type = discountType,
                discount_value = discountValue
            };

            using var doc = await CallPosGatewayAsync(payload, ct).ConfigureAwait(false);
            return doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
        }

        public async Task<(bool Ok, string Message)> ResetCustomerPasswordAsync(long customerId, string newPassword, CancellationToken ct = default)
        {
            if (!IsConfigured()) return (false, "مفتاح السحابة الأمني غير مفعّل على هذا الجهاز.");
            using var doc = await CallPosGatewayAsync(new
            {
                action = "reset_password",
                customer_id = customerId,
                new_password = newPassword
            }, ct).ConfigureAwait(false);

            bool ok = doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
            return ok ? (true, "تم تحديث كلمة مرور الزبون بنجاح.") : (false, "تعذر تحديث كلمة المرور.");
        }

        public async Task<bool> DeleteCustomerAsync(long customerId, CancellationToken ct = default)
        {
            if (!IsConfigured() || customerId <= 0) return false;
            using var doc = await CallPosGatewayAsync(new
            {
                action = "delete_customer",
                customer_id = customerId
            }, ct).ConfigureAwait(false);

            bool ok = doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
            if (ok)
            {
                foreach (var kv in _cacheByCardCode.Where(x => x.Value.Id == customerId).ToList())
                    _cacheByCardCode.TryRemove(kv.Key, out _);
                foreach (var kv in _cacheByPhone.Where(x => x.Value.Id == customerId).ToList())
                    _cacheByPhone.TryRemove(kv.Key, out _);
                _cacheRewardsByCustomerId.TryRemove(customerId, out _);
                _cacheDetailByCustomerId.TryRemove(customerId, out _);
                var list = _cachedCrmCustomers;
                if (list != null)
                {
                    _cachedCrmCustomers = list.Where(c => c.Id != customerId).ToList();
                }
            }
            return ok;
        }

        public async Task<(bool Ok, string Tier, bool TierLocked)> UpdateCustomerTierAsync(long customerId, string tierOrAuto, CancellationToken ct = default)
        {
            if (!IsConfigured() || customerId <= 0) return (false, "Bronze", false);
            using var doc = await CallPosGatewayAsync(new
            {
                action = "update_customer_tier",
                customer_id = customerId,
                tier = string.IsNullOrWhiteSpace(tierOrAuto) ? "Auto" : tierOrAuto.Trim()
            }, ct).ConfigureAwait(false);

            if (doc == null || !doc.RootElement.TryGetProperty("ok", out var p) || p.ValueKind != JsonValueKind.True)
                return (false, "Bronze", false);

            string tier = doc.RootElement.TryGetProperty("tier", out var tp) ? (tp.GetString() ?? "Bronze") : "Bronze";
            bool locked = doc.RootElement.TryGetProperty("tier_locked", out var lp) && lp.ValueKind == JsonValueKind.True;

            foreach (var c in _cacheByCardCode.Values.Where(x => x.Id == customerId))
            {
                c.Tier = tier;
                c.TierLocked = locked;
            }
            return (true, tier, locked);
        }

        public async Task<bool> AdjustCustomerBalanceAsync(long customerId, int pointsDelta, int stampsDelta, string notes, string adminName, double walletDelta = 0, CancellationToken ct = default)
        {
            if (!IsConfigured()) return false;
            using var doc = await CallPosGatewayAsync(new
            {
                action = "adjust_balance",
                customer_id = customerId,
                points_delta = pointsDelta,
                stamps_delta = stampsDelta,
                wallet_delta = Math.Round(walletDelta, 2),
                notes = string.IsNullOrWhiteSpace(notes) ? "تعديل يدوي من الإدارة" : notes.Trim(),
                admin_name = string.IsNullOrWhiteSpace(adminName) ? "مدير النظام" : adminName.Trim()
            }, ct).ConfigureAwait(false);

            return doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
        }

        public async Task<bool> GrantManualRewardAsync(
            long customerId,
            string title,
            string rewardType,
            double rewardValue,
            DateTime? expiresAt,
            string notes,
            string adminName,
            bool sendPush = true,
            CancellationToken ct = default)
        {
            if (!IsConfigured() || customerId <= 0 || string.IsNullOrWhiteSpace(title)) return false;

            using var doc = await CallPosGatewayAsync(new
            {
                action = "grant_reward",
                customer_id = customerId,
                title = title.Trim(),
                reward_type = rewardType,
                reward_value = Math.Max(0, Math.Round(rewardValue, 2)),
                notes = (notes ?? string.Empty).Trim(),
                expires_at = expiresAt.HasValue ? expiresAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : null,
                admin_name = string.IsNullOrWhiteSpace(adminName) ? "مدير النظام" : adminName.Trim(),
                send_push = sendPush
            }, ct).ConfigureAwait(false);

            return doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
        }

        public async Task<bool> UpdateRewardStatusAsync(long rewardId, string newStatus, CancellationToken ct = default)
        {
            if (!IsConfigured() || rewardId <= 0) return false;
            using var doc = await CallPosGatewayAsync(new { action = "update_reward_status", reward_id = rewardId, status = newStatus }, ct).ConfigureAwait(false);
            return doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
        }

        public async Task<bool> DeleteRewardAsync(long rewardId, CancellationToken ct = default)
        {
            if (!IsConfigured() || rewardId <= 0) return false;
            using var doc = await CallPosGatewayAsync(new { action = "delete_reward", reward_id = rewardId }, ct).ConfigureAwait(false);
            return doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
        }

        public async Task<LoyaltyOrderAwardResult> AwardLoyaltyForOrderAsync(
            long customerId,
            double orderTotal,
            long orderId,
            int tableNumber,
            string cashierName,
            long? redeemedRewardId = null,
            IEnumerable<OrderItem>? purchasedItems = null,
            DateTimeOffset? scannedAt = null,
            string? visitNote = null,
            string? idempotencyKey = null,
            bool redeemOnly = false,
            int pointsSpent = 0,
            string? redeemedItemName = null,
            double walletSpent = 0,
            CancellationToken ct = default)
        {
            if (!IsConfigured())
            {
                return new LoyaltyOrderAwardResult(false, 0, 0, 0, 0, "Bronze", 0, null, null, null, null, "مفتاح السحابة الأمني غير مفعّل.");
            }

            var (itemsSnapshot, itemsSummary) = BuildOrderItemsSnapshot(purchasedItems);

            using var doc = await CallPosGatewayAsync(new
            {
                action = "award_order",
                customer_id = customerId,
                order_total = Math.Round(Math.Max(0, orderTotal), 2),
                order_id = orderId > 0 ? (long?)orderId : null,
                table_number = tableNumber,
                cashier_name = string.IsNullOrWhiteSpace(cashierName) ? "كاشير" : cashierName.Trim(),
                redeemed_reward_id = redeemedRewardId,
                items_json = itemsSnapshot,
                items_summary = itemsSummary,
                scanned_at = (scannedAt ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                visit_note = string.IsNullOrWhiteSpace(visitNote) ? null : visitNote.Trim(),
                idempotency_key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim(),
                redeem_only = redeemOnly,
                points_spent = Math.Max(0, pointsSpent),
                wallet_spent = Math.Round(Math.Max(0, walletSpent), 2),
                redeemed_item_name = string.IsNullOrWhiteSpace(redeemedItemName) ? null : redeemedItemName.Trim()
            }, ct).ConfigureAwait(false);

            if (doc == null)
            {
                return new LoyaltyOrderAwardResult(false, 0, 0, 0, 0, "Bronze", 0, null, null, null, null, "تعذر الاتصال ببوابة السحابة.");
            }

            var r = doc.RootElement;
            bool ok = r.TryGetProperty("ok", out var okp) && okp.ValueKind == JsonValueKind.True;
            if (!ok)
            {
                string err = r.TryGetProperty("error", out var ep) ? (ep.GetString() ?? "ERROR") : "ERROR";
                return new LoyaltyOrderAwardResult(false, 0, 0, 0, 0, "Bronze", 0, null, null, null, null, err);
            }

            bool isDuplicate = r.TryGetProperty("duplicate", out var dup) && dup.ValueKind == JsonValueKind.True;
            bool isRedeemOnly = r.TryGetProperty("redeem_only", out var rop) && rop.ValueKind == JsonValueKind.True;

            int newPoints = r.TryGetProperty("new_points", out var np) ? np.GetInt32() : 0;
            int newStamps = r.TryGetProperty("new_stamps", out var ns) ? ns.GetInt32() : 0;
            double newWallet = r.TryGetProperty("new_wallet_balance", out var nw) && nw.TryGetDouble(out var nwd) ? nwd : 0;
            double actualWalletSpent = r.TryGetProperty("wallet_spent", out var ws) && ws.TryGetDouble(out var wsd) ? wsd : 0;
            double walletCredited = r.TryGetProperty("wallet_credited", out var wc) && wc.TryGetDouble(out var wcd) ? wcd : 0;
            string tier = r.TryGetProperty("tier", out var tp) ? (tp.GetString() ?? "Bronze") : "Bronze";

            // Immediately remove redeemed reward from local 0ms cache so it cannot appear available on a quick re-scan!
            if (redeemedRewardId.HasValue && _cacheRewardsByCustomerId.TryGetValue(customerId, out var cachedRewards))
            {
                cachedRewards.RemoveAll(rw => rw.Id == redeemedRewardId.Value);
            }

            // Refresh cached customer points/stamps/wallet immediately so next scan is 100% fresh!
            if (!isDuplicate)
            {
                foreach (var cached in _cacheByCardCode.Values.Where(c => c.Id == customerId))
                {
                    cached.Points = newPoints;
                    cached.Stamps = newStamps;
                    cached.WalletBalance = newWallet;
                    if (!isRedeemOnly)
                    {
                        cached.Tier = tier;
                        cached.TotalVisits += 1;
                        cached.TotalSpent = Math.Round(cached.TotalSpent + Math.Max(0, orderTotal), 2);
                    }
                }
            }

            return new LoyaltyOrderAwardResult(
                Ok: true,
                PointsEarned: r.TryGetProperty("points_earned", out var pe) ? pe.GetInt32() : 0,
                StampsEarned: r.TryGetProperty("stamps_earned", out var se) ? se.GetInt32() : 0,
                NewPoints: newPoints,
                NewStamps: newStamps,
                Tier: tier,
                UnlockedCount: r.TryGetProperty("unlocked_count", out var uc) ? uc.GetInt32() : 0,
                UnlockedTitle: r.TryGetProperty("unlocked_title", out var ut) && ut.ValueKind == JsonValueKind.String ? ut.GetString() : null,
                RedeemedTitle: r.TryGetProperty("redeemed_title", out var rt) && rt.ValueKind == JsonValueKind.String ? rt.GetString() : null,
                NotificationTitle: r.TryGetProperty("notification_title", out var ntp) ? ntp.GetString() : null,
                NotificationBody: r.TryGetProperty("notification_body", out var nbp) ? nbp.GetString() : null,
                NewWalletBalance: newWallet,
                WalletSpent: actualWalletSpent,
                WalletCredited: walletCredited);
        }

        /// <summary>
        /// Persists the loyalty award / gift redemption to SQLite FIRST (never lost if Wi-Fi drops),
        /// then attempts immediate delivery to roma-pos-api with idempotency protection.
        /// </summary>
        public async Task<LoyaltyOrderAwardResult> EnqueueAndProcessOrderAwardAsync(
            string idempotencyKey,
            long customerId,
            string customerName,
            double orderTotal,
            long orderId,
            int tableNumber,
            string cashierName,
            long? redeemedRewardId = null,
            IEnumerable<OrderItem>? purchasedItems = null,
            DateTimeOffset? scannedAt = null,
            string? visitNote = null,
            bool redeemOnly = false,
            int pointsSpent = 0,
            string? redeemedItemName = null,
            double walletSpent = 0,
            CancellationToken ct = default)
        {
            var (itemsSnapshot, itemsSummary) = BuildOrderItemsSnapshot(purchasedItems);
            string scannedIso = (scannedAt ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

            var rec = new PendingLoyaltyAwardRecord
            {
                IdempotencyKey = idempotencyKey,
                CustomerId = customerId,
                CustomerName = customerName ?? string.Empty,
                OrderTotal = Math.Round(Math.Max(0, orderTotal), 2),
                OrderId = orderId,
                TableNumber = tableNumber,
                CashierName = string.IsNullOrWhiteSpace(cashierName) ? "كاشير" : cashierName.Trim(),
                RedeemedRewardId = redeemedRewardId,
                ItemsJson = JsonSerializer.Serialize(itemsSnapshot),
                ItemsSummary = itemsSummary,
                ScannedAtIso = scannedIso,
                VisitNote = visitNote,
                RedeemOnly = redeemOnly,
                PointsSpent = Math.Max(0, pointsSpent),
                WalletSpent = Math.Round(Math.Max(0, walletSpent), 2),
                RedeemedItemName = string.IsNullOrWhiteSpace(redeemedItemName) ? null : redeemedItemName.Trim()
            };

            try
            {
                DataAccess.DatabaseHelper.EnqueuePendingLoyaltyAward(rec);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"EnqueuePendingLoyaltyAward error: {ex.Message}");
            }

            if (!IsConfigured())
            {
                return new LoyaltyOrderAwardResult(false, 0, 0, 0, 0, "Bronze", 0, null, null, null, null, "محفوظة محلياً بانتظار الاتصال بالسحابة.");
            }

            var res = await AwardLoyaltyForOrderAsync(
                customerId,
                orderTotal,
                orderId,
                tableNumber,
                rec.CashierName,
                redeemedRewardId,
                purchasedItems,
                scannedAt,
                visitNote,
                idempotencyKey,
                redeemOnly,
                rec.PointsSpent,
                rec.RedeemedItemName,
                rec.WalletSpent,
                ct).ConfigureAwait(false);

            if (res.Ok)
            {
                try
                {
                    var matching = DataAccess.DatabaseHelper.GetPendingLoyaltyAwards(100)
                        .FirstOrDefault(p => string.Equals(p.IdempotencyKey, idempotencyKey, StringComparison.Ordinal));
                    if (matching != null)
                    {
                        DataAccess.DatabaseHelper.DeletePendingLoyaltyAward(matching.Id);
                    }
                }
                catch { }
            }

            return res;
        }

        /// <summary>
        /// Flushes any locally queued offline loyalty awards or paid-off debt points to Supabase.
        /// Uses idempotency keys so retries can never double-award points or double-redeem gifts.
        /// </summary>
        public async Task<int> ProcessPendingAwardsQueueAsync(CancellationToken ct = default)
        {
            if (!IsConfigured()) return 0;
            if (!await _queueFlushLock.WaitAsync(0, ct).ConfigureAwait(false)) return 0;

            int processed = 0;
            try
            {
                var pending = DataAccess.DatabaseHelper.GetPendingLoyaltyAwards(50);
                foreach (var rec in pending)
                {
                    if (ct.IsCancellationRequested) break;

                    try
                    {
                        List<OrderItem> items = new();
                        if (!string.IsNullOrWhiteSpace(rec.ItemsJson) && rec.ItemsJson != "[]")
                        {
                            var snap = JsonSerializer.Deserialize<List<LoyaltyPurchasedItem>>(rec.ItemsJson, JsonOptions);
                            if (snap != null)
                            {
                                items = snap.Select((s, idx) => new OrderItem
                                {
                                    ProductId = idx + 1,
                                    NameAr = s.Name,
                                    SelectedSize = s.Size,
                                    Quantity = s.Quantity,
                                    Price = s.UnitPrice
                                }).ToList();
                            }
                        }

                        DateTimeOffset? scannedAt = DateTimeOffset.TryParse(
                            rec.ScannedAtIso,
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind,
                            out var dt) ? dt : null;

                        var res = await AwardLoyaltyForOrderAsync(
                            rec.CustomerId,
                            rec.OrderTotal,
                            rec.OrderId,
                            rec.TableNumber,
                            rec.CashierName,
                            rec.RedeemedRewardId,
                            items,
                            scannedAt,
                            rec.VisitNote,
                            rec.IdempotencyKey,
                            rec.RedeemOnly,
                            rec.PointsSpent,
                            rec.RedeemedItemName,
                            rec.WalletSpent,
                            ct).ConfigureAwait(false);

                        if (res.Ok)
                        {
                            DataAccess.DatabaseHelper.DeletePendingLoyaltyAward(rec.Id);
                            if (!rec.RedeemOnly) processed++;
                        }
                        else
                        {
                            DataAccess.DatabaseHelper.RecordPendingLoyaltyAwardFailure(rec.Id, res.ErrorMessage);
                            break; // Stop burst if gateway temporarily unreachable
                        }
                    }
                    catch (Exception ex)
                    {
                        DataAccess.DatabaseHelper.RecordPendingLoyaltyAwardFailure(rec.Id, ex.Message);
                        break;
                    }
                }
            }
            finally
            {
                _queueFlushLock.Release();
            }

            return processed;
        }

        public Task<(bool Ok, int PushSent, string Message)> SendNotificationAsync(
            long? customerId,
            string title,
            string body,
            string notifType = "Offer",
            CancellationToken ct = default)
        {
            IReadOnlyList<long>? ids = customerId.HasValue && customerId.Value > 0
                ? new[] { customerId.Value }
                : null;
            return SendTargetedNotificationAsync(ids, title, body, notifType, ct);
        }

        public async Task<(bool Ok, int PushSent, string Message)> SendTargetedNotificationAsync(
            IReadOnlyList<long>? customerIds,
            string title,
            string body,
            string notifType = "Offer",
            CancellationToken ct = default)
        {
            if (!IsConfigured() || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body))
            {
                return (false, 0, "يرجى إدخال عنوان ونص الإشعار والتأكد من تفعيل مفتاح السحابة الأمني.");
            }

            long[]? cleanIds = customerIds != null && customerIds.Count > 0
                ? customerIds.Where(id => id > 0).Distinct().ToArray()
                : null;

            object payload = cleanIds != null && cleanIds.Length > 1
                ? new
                {
                    action = "send_notification",
                    customer_ids = cleanIds,
                    title = title.Trim(),
                    body = body.Trim(),
                    notif_type = notifType
                }
                : new
                {
                    action = "send_notification",
                    customer_id = cleanIds != null && cleanIds.Length == 1 ? (long?)cleanIds[0] : null,
                    title = title.Trim(),
                    body = body.Trim(),
                    notif_type = notifType
                };

            using var doc = await CallPosGatewayAsync(payload, ct).ConfigureAwait(false);

            if (doc == null || !doc.RootElement.TryGetProperty("ok", out var okp) || okp.ValueKind != JsonValueKind.True)
            {
                return (false, 0, "تعذر إرسال الإشعار عبر بوابة السحابة.");
            }

            int sent = doc.RootElement.TryGetProperty("push_sent", out var ps) ? ps.GetInt32() : 0;
            int recipients = doc.RootElement.TryGetProperty("recipients_count", out var rc)
                ? rc.GetInt32()
                : (cleanIds?.Length ?? 0);

            string targetNote = cleanIds != null ? $"إلى {recipients} زبون محدد" : "لجميع الزبائن";
            return (true, sent, sent > 0
                ? $"تم إرسال الإشعار {targetNote} بنجاح (وصل فوراً عبر Push إلى {sent} جهاز + صندوق التطبيق)!"
                : $"تم إرسال الإشعار {targetNote} إلى صندوق تطبيق الزبائن بنجاح!");
        }

        public async Task<bool> DeleteNotificationAsync(long notificationId, CancellationToken ct = default)
        {
            if (!IsConfigured() || notificationId <= 0) return false;
            using var doc = await CallPosGatewayAsync(new
            {
                action = "delete_notification",
                notification_id = notificationId
            }, ct).ConfigureAwait(false);

            bool ok = doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
            if (ok)
            {
                var list = _cachedCrmNotifications;
                if (list != null)
                {
                    _cachedCrmNotifications = list.Where(n => n.Id != notificationId).ToList();
                }
            }
            return ok;
        }

        public async Task<bool> ClearAllNotificationsAsync(CancellationToken ct = default)
        {
            if (!IsConfigured()) return false;
            using var doc = await CallPosGatewayAsync(new
            {
                action = "clear_notifications"
            }, ct).ConfigureAwait(false);

            bool ok = doc != null && doc.RootElement.TryGetProperty("ok", out var p) && p.ValueKind == JsonValueKind.True;
            if (ok)
            {
                _cachedCrmNotifications = new List<LoyaltyNotification>();
            }
            return ok;
        }

        public async Task<(int BirthdayCount, int InactiveRemindedCount)> RunAutomatedRemindersAsync(bool sendInactivityReminders, CancellationToken ct = default)
        {
            if (!IsConfigured()) return (0, 0);

            using var doc = await CallPosGatewayAsync(new
            {
                action = "run_reminders",
                send_inactivity = sendInactivityReminders
            }, ct).ConfigureAwait(false);

            if (doc == null) return (0, 0);
            int bdays = doc.RootElement.TryGetProperty("birthday_count", out var bc) ? bc.GetInt32() : 0;
            int inactive = doc.RootElement.TryGetProperty("inactive_count", out var ic) ? ic.GetInt32() : 0;
            return (bdays, inactive);
        }
    }
}
