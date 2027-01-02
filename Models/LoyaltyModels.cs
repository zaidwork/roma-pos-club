using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DoubleShoter.Models
{
    public sealed class LoyaltySettings
    {
        [JsonPropertyName("id")]
        public int Id { get; set; } = 1;

        [JsonPropertyName("mode")]
        public string Mode { get; set; } = "Points"; // Points, Stamps, Both

        [JsonPropertyName("currency_unit")]
        public double CurrencyUnit { get; set; } = 1.0;

        [JsonPropertyName("points_per_currency")]
        public double PointsPerCurrency { get; set; } = 1.0;

        [JsonPropertyName("points_target")]
        public int PointsTarget { get; set; } = 100;

        [JsonPropertyName("stamp_min_order")]
        public double StampMinOrder { get; set; } = 10.0;

        [JsonPropertyName("stamps_target")]
        public int StampsTarget { get; set; } = 7;

        [JsonPropertyName("auto_reward_enabled")]
        public bool AutoRewardEnabled { get; set; } = true;

        [JsonPropertyName("auto_reward_type")]
        public string AutoRewardType { get; set; } = "FreeDrink"; // FreeDrink, PercentDiscount, FixedDiscount, CustomGift, WalletCredit

        [JsonPropertyName("auto_reward_value")]
        public double AutoRewardValue { get; set; } = 15.0;

        [JsonPropertyName("auto_reward_title")]
        public string AutoRewardTitle { get; set; } = "كاسة مجانية من ROMA Cafe";

        [JsonPropertyName("point_value_ils")]
        public double PointValueIls { get; set; } = 0.5;

        [JsonPropertyName("wallet_conversion_mode")]
        public string WalletConversionMode { get; set; } = "Instant"; // Instant, OnGoal

        [JsonPropertyName("welcome_reward_enabled")]
        public bool WelcomeRewardEnabled { get; set; } = false;

        [JsonPropertyName("welcome_reward_type")]
        public string WelcomeRewardType { get; set; } = "FreeDrink";

        [JsonPropertyName("welcome_reward_value")]
        public double WelcomeRewardValue { get; set; } = 5.0;

        [JsonPropertyName("welcome_reward_title")]
        public string WelcomeRewardTitle { get; set; } = "اسبريسو وسط مجاناً (هدية الترحيب)";

        [JsonPropertyName("welcome_reward_expiry_days")]
        public int WelcomeRewardExpiryDays { get; set; } = 30;

        [JsonPropertyName("tiers_enabled")]
        public bool TiersEnabled { get; set; } = true;

        [JsonPropertyName("tier_silver_visits")]
        public int TierSilverVisits { get; set; } = 8;

        [JsonPropertyName("tier_silver_spent")]
        public double TierSilverSpent { get; set; } = 200.0;

        [JsonPropertyName("tier_gold_visits")]
        public int TierGoldVisits { get; set; } = 20;

        [JsonPropertyName("tier_gold_spent")]
        public double TierGoldSpent { get; set; } = 600.0;

        [JsonPropertyName("tier_vip_visits")]
        public int TierVipVisits { get; set; } = 40;

        [JsonPropertyName("tier_vip_spent")]
        public double TierVipSpent { get; set; } = 1500.0;

        [JsonPropertyName("birthday_reward_enabled")]
        public bool BirthdayRewardEnabled { get; set; } = true;

        [JsonPropertyName("birthday_reward_type")]
        public string BirthdayRewardType { get; set; } = "FreeDrink";

        [JsonPropertyName("birthday_reward_value")]
        public double BirthdayRewardValue { get; set; } = 20.0;

        [JsonPropertyName("birthday_reward_title")]
        public string BirthdayRewardTitle { get; set; } = "هدية عيد ميلادك من ROMA Cafe!";

        [JsonPropertyName("inactivity_reminder_days")]
        public int InactivityReminderDays { get; set; } = 14;

        [JsonPropertyName("inactivity_reminder_message")]
        public string InactivityReminderMessage { get; set; } = "اشتقنالك في ROMA Cafe! تفضل زورنا واستمتع بأطيب المشروبات والأجواء.";

        [JsonPropertyName("vapid_public_key")]
        public string VapidPublicKey { get; set; } = string.Empty;
    }

    public sealed class LoyaltyCustomer
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("card_code")]
        public string CardCode { get; set; } = string.Empty;

        [JsonPropertyName("full_name")]
        public string FullName { get; set; } = string.Empty;

        private string _phone = string.Empty;
        private string _email = string.Empty;

        [JsonPropertyName("phone")]
        public string Phone
        {
            get => _phone;
            set => _phone = value ?? string.Empty;
        }

        [JsonPropertyName("email")]
        public string Email
        {
            get => _email;
            set => _email = value ?? string.Empty;
        }

        [JsonIgnore]
        public bool HasPhone => !string.IsNullOrWhiteSpace(Phone);

        [JsonIgnore]
        public bool HasEmail => !string.IsNullOrWhiteSpace(Email);

        [JsonIgnore]
        public string EmailDisplay => HasEmail ? Email : "غير مرتبط";

        [JsonIgnore]
        public string PrimaryContactDisplay =>
            HasPhone ? Phone : (HasEmail ? Email : CardCode);

        [JsonIgnore]
        public string HeaderContactDisplay
        {
            get
            {
                if (HasPhone && HasEmail)
                    return $"الجوال: {Phone}  •  البريد: {Email}";
                if (HasEmail)
                    return $"البريد (Google): {Email}";
                if (HasPhone)
                    return $"الجوال: {Phone}";
                return $"البطاقة: {CardCode}";
            }
        }

        [JsonPropertyName("birth_date")]
        public string? BirthDate { get; set; }

        [JsonPropertyName("points")]
        public int Points { get; set; }

        [JsonPropertyName("stamps")]
        public int Stamps { get; set; }

        [JsonPropertyName("total_visits")]
        public int TotalVisits { get; set; }

        [JsonPropertyName("total_spent")]
        public double TotalSpent { get; set; }

        [JsonPropertyName("tier")]
        public string Tier { get; set; } = "Bronze";

        [JsonPropertyName("tier_locked")]
        public bool TierLocked { get; set; }

        [JsonPropertyName("wallet_balance")]
        public double WalletBalance { get; set; }

        [JsonPropertyName("auto_discount_type")]
        public string AutoDiscountType { get; set; } = "None"; // None, Percent, Fixed

        [JsonPropertyName("auto_discount_value")]
        public double AutoDiscountValue { get; set; } = 0.0;

        [JsonPropertyName("last_visit_at")]
        public DateTimeOffset? LastVisitAt { get; set; }

        [JsonPropertyName("is_active")]
        public bool IsActive { get; set; } = true;

        [JsonPropertyName("created_at")]
        public DateTimeOffset? CreatedAt { get; set; }

        [JsonIgnore]
        public bool HasWalletBalance => WalletBalance > 0.001;

        [JsonIgnore]
        public string WalletBalanceDisplay => $"{Math.Max(0, WalletBalance):F2} ₪";

        [JsonIgnore]
        public string TierArabic => Tier switch
        {
            "VIP" => "VIP",
            "Gold" => "ذهبي",
            "Silver" => "فضي",
            _ => "برونزي"
        };

        [JsonIgnore]
        public bool HasAutoDiscount =>
            !string.Equals(AutoDiscountType, "None", StringComparison.OrdinalIgnoreCase) &&
            AutoDiscountValue > 0.001;

        [JsonIgnore]
        public string AutoDiscountBadgeText => AutoDiscountType switch
        {
            "Percent" when AutoDiscountValue > 0 => $"خصم دائم {AutoDiscountValue:0.##}%",
            "Fixed" when AutoDiscountValue > 0 => $"خصم دائم {AutoDiscountValue:0.##} ₪",
            _ => string.Empty
        };

        [JsonIgnore]
        public string Initials
        {
            get
            {
                if (string.IsNullOrWhiteSpace(FullName)) return "R";
                var parts = FullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                    return $"{parts[0][0]}{parts[1][0]}".ToUpperInvariant();
                return parts[0][0].ToString().ToUpperInvariant();
            }
        }

        [JsonIgnore]
        public string LastVisitDisplay => LastVisitAt.HasValue
            ? LastVisitAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : "لا توجد زيارات بعد";

        [JsonIgnore]
        public string BirthDateDisplay => string.IsNullOrWhiteSpace(BirthDate) ? "غير محدد" : BirthDate;
    }

    public sealed class CustomerReward
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("customer_id")]
        public long CustomerId { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("reward_type")]
        public string RewardType { get; set; } = "FreeDrink";

        [JsonPropertyName("reward_value")]
        public double RewardValue { get; set; }

        [JsonPropertyName("source")]
        public string Source { get; set; } = "Manual";

        [JsonPropertyName("notes")]
        public string Notes { get; set; } = string.Empty;

        [JsonPropertyName("status")]
        public string Status { get; set; } = "Available"; // Available, Redeemed, Expired, Revoked

        [JsonPropertyName("expires_at")]
        public DateTimeOffset? ExpiresAt { get; set; }

        [JsonPropertyName("redeemed_at")]
        public DateTimeOffset? RedeemedAt { get; set; }

        [JsonPropertyName("created_by")]
        public string CreatedBy { get; set; } = "System";

        [JsonPropertyName("created_at")]
        public DateTimeOffset? CreatedAt { get; set; }

        [JsonIgnore]
        public bool IsAvailable => string.Equals(Status, "Available", StringComparison.OrdinalIgnoreCase) &&
                                   (!ExpiresAt.HasValue || ExpiresAt.Value > DateTimeOffset.UtcNow);

        [JsonIgnore]
        public string TypeDisplay => RewardType switch
        {
            "FreeDrink" => RewardValue > 0 ? $"مشروب مجاني (حتى {RewardValue:0.##} ₪)" : "مشروب مجاني",
            "PercentDiscount" => $"خصم {RewardValue:0.##}%",
            "FixedDiscount" => $"خصم {RewardValue:0.##} ₪",
            _ => RewardValue > 0 ? $"هدية خاصة ({RewardValue:0.##} ₪)" : "هدية خاصة"
        };

        [JsonIgnore]
        public string StatusDisplay => Status switch
        {
            "Available" => "متاحة الآن",
            "Redeemed" => "تم الاستخدام",
            "Expired" => "منتهية الصلاحية",
            "Revoked" => "ملغاة",
            _ => Status
        };

        [JsonIgnore]
        public string SummaryLine => $"{Title} — {TypeDisplay}";
    }

    public sealed class LoyaltyPurchasedItem
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public string Size { get; set; } = string.Empty;

        [JsonPropertyName("qty")]
        public int Quantity { get; set; } = 1;

        [JsonPropertyName("price")]
        public double UnitPrice { get; set; }

        [JsonIgnore]
        public double LineTotal => Math.Round(UnitPrice * Math.Max(1, Quantity), 2);
    }

    public sealed class LoyaltyTransaction
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("customer_id")]
        public long CustomerId { get; set; }

        [JsonPropertyName("tx_type")]
        public string TxType { get; set; } = string.Empty;

        [JsonPropertyName("points_delta")]
        public int PointsDelta { get; set; }

        [JsonPropertyName("stamps_delta")]
        public int StampsDelta { get; set; }

        [JsonPropertyName("wallet_delta")]
        public double WalletDelta { get; set; }

        [JsonPropertyName("order_total")]
        public double OrderTotal { get; set; }

        [JsonPropertyName("order_id")]
        public long? OrderId { get; set; }

        [JsonPropertyName("table_number")]
        public int? TableNumber { get; set; }

        [JsonPropertyName("items_json")]
        public JsonElement? ItemsJsonElement { get; set; }

        [JsonPropertyName("items_summary")]
        public string ItemsSummary { get; set; } = string.Empty;

        [JsonPropertyName("scanned_at")]
        public DateTimeOffset? ScannedAt { get; set; }

        [JsonPropertyName("notes")]
        public string Notes { get; set; } = string.Empty;

        [JsonPropertyName("created_by")]
        public string CreatedBy { get; set; } = string.Empty;

        [JsonPropertyName("created_at")]
        public DateTimeOffset? CreatedAt { get; set; }

        /// <summary>
        /// Allows unit tests or internal callers to set raw JSON string directly alongside Supabase JSONB deserialization.
        /// </summary>
        [JsonIgnore]
        public string ItemsJsonRaw
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_manualItemsJsonRaw)) return _manualItemsJsonRaw;
                if (ItemsJsonElement.HasValue && ItemsJsonElement.Value.ValueKind == JsonValueKind.Array)
                    return ItemsJsonElement.Value.GetRawText();
                return "[]";
            }
            set => _manualItemsJsonRaw = value ?? "[]";
        }
        private string? _manualItemsJsonRaw;

        [JsonIgnore]
        public DateTimeOffset? EffectiveAttendanceTime => ScannedAt ?? CreatedAt;

        [JsonIgnore]
        public string CreatedAtDisplay => EffectiveAttendanceTime.HasValue
            ? EffectiveAttendanceTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : string.Empty;

        [JsonIgnore]
        public string ItemsOrNotesDisplay => !string.IsNullOrWhiteSpace(ItemsSummary)
            ? $"{Notes} — {ItemsSummary}"
            : Notes;

        [JsonIgnore]
        public string TxTypeArabic => TxType switch
        {
            "OrderEarn" => "زيارة / طلب",
            "RewardRedeemed" => "استخدام هدية",
            "PointsRedeemed" => "استبدال نقاط",
            "RewardEarned" => "فتح مكافأة",
            "WalletCredit" => "إضافة رصيد محفظة",
            "WalletSpent" => "خصم من المحفظة",
            "WelcomeGift" => "هدية الترحيب",
            "BirthdayGift" => "هدية ميلاد",
            "ManualAdjust" => "تعديل يدوي",
            _ => TxType
        };

        [JsonIgnore]
        public string DeltaSummary
        {
            get
            {
                var parts = new List<string>();
                if (PointsDelta != 0) parts.Add($"{(PointsDelta > 0 ? "+" : "")}{PointsDelta} نقطة");
                if (StampsDelta != 0) parts.Add($"{(StampsDelta > 0 ? "+" : "")}{StampsDelta} ختم");
                if (Math.Abs(WalletDelta) > 0.001) parts.Add($"{(WalletDelta > 0 ? "+" : "")}{WalletDelta:F2} ₪ محفظة");
                if (OrderTotal > 0) parts.Add($"{OrderTotal:F2} ₪");
                return parts.Count > 0 ? string.Join(" • ", parts) : "—";
            }
        }
    }

    public sealed class LoyaltyNotification
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("customer_id")]
        public long? CustomerId { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("body")]
        public string Body { get; set; } = string.Empty;

        [JsonPropertyName("notif_type")]
        public string NotifType { get; set; } = "Offer";

        [JsonPropertyName("is_read")]
        public bool IsRead { get; set; }

        [JsonPropertyName("created_at")]
        public DateTimeOffset? CreatedAt { get; set; }

        [JsonIgnore]
        public string? ResolvedCustomerName { get; set; }

        [JsonIgnore]
        public string ScopeDisplay => CustomerId.HasValue
            ? (!string.IsNullOrWhiteSpace(ResolvedCustomerName) ? ResolvedCustomerName : $"عضو #{CustomerId.Value}")
            : "جميع الأعضاء";

        [JsonIgnore]
        public string CreatedAtDisplay => CreatedAt.HasValue
            ? CreatedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : string.Empty;
    }

    public sealed record LoyaltyCustomerDetail(
        LoyaltyCustomer Customer,
        LoyaltySettings Settings,
        List<CustomerReward> Rewards,
        List<LoyaltyTransaction> Transactions);

    public sealed record LoyaltyEarnCalculation(int PointsEarned, int StampsEarned);

    public sealed record OrderDiscountBreakdown(
        double ManualDiscount,
        double AutoDiscount,
        double RewardDiscount,
        double TotalDiscount,
        double NetTotal,
        string AppliedAutoDiscountCustomerName = "",
        double PointsRedemptionDiscount = 0,
        double WalletDiscount = 0);

    public sealed record CustomerFavoriteItem(
        string ItemName,
        int TotalQuantity,
        int OrderCount,
        double TotalSpent)
    {
        public string SummaryDisplay => $"{ItemName} ({TotalQuantity}×)";
    }

    public sealed record CustomerConsumptionAnalytics(
        List<CustomerFavoriteItem> TopItems,
        string PeakAttendancePeriod,
        string MostFrequentWeekday,
        double AverageSpendPerVisit,
        string FirstVisitDisplay,
        string LastScanDisplay);

    public sealed record LoyaltyOrderAwardResult(
        bool Ok,
        int PointsEarned,
        int StampsEarned,
        int NewPoints,
        int NewStamps,
        string Tier,
        int UnlockedCount,
        string? UnlockedTitle,
        string? RedeemedTitle,
        string? NotificationTitle,
        string? NotificationBody,
        string? ErrorMessage = null,
        double NewWalletBalance = 0,
        double WalletSpent = 0,
        double WalletCredited = 0);

    public sealed class OrderLoyaltyAttachment
    {
        public LoyaltyCustomer Customer { get; set; } = new();
        public CustomerReward? SelectedReward { get; set; }
        public double RewardDiscountAmount { get; set; }
        public double AutoDiscountAmount { get; set; }
        public int PointsToSpend { get; set; }
        public string? PointsRedeemedProductName { get; set; }
        public double PointsRedemptionDiscountAmount { get; set; }
        public bool UseWalletBalance { get; set; }
        public double MaxWalletBalanceSnapshot { get; set; }
        public double WalletAmountToSpend { get; set; }
        public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.UtcNow;

        public string BannerLine
        {
            get
            {
                var extras = new List<string>();
                if (Customer.HasAutoDiscount) extras.Add(Customer.AutoDiscountBadgeText);
                if (SelectedReward != null) extras.Add($"هدية: {SelectedReward.Title}");
                if (PointsToSpend > 0 && !string.IsNullOrWhiteSpace(PointsRedeemedProductName))
                    extras.Add($"مجاني بالنقاط: {PointsRedeemedProductName} ({PointsToSpend} نقطة)");
                if (UseWalletBalance && WalletAmountToSpend > 0)
                    extras.Add($"محفظة: -{WalletAmountToSpend:F2} ₪");
                string suffix = extras.Count > 0 ? $" • {string.Join(" + ", extras)}" : string.Empty;
                return $"{Customer.FullName} ({Customer.CardCode}){suffix}";
            }
        }
    }

    public sealed class DeferredDebtLoyaltyEntry
    {
        public long CustomerId { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string CardCode { get; set; } = string.Empty;
        public double ShareTotal { get; set; }
        public int TableNumber { get; set; }
        public List<OrderItem> Items { get; set; } = new();
        public string ScannedAtIso { get; set; } = string.Empty;
    }

    public sealed class PendingLoyaltyAwardRecord
    {
        public long Id { get; set; }
        public string IdempotencyKey { get; set; } = string.Empty;
        public long CustomerId { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public double OrderTotal { get; set; }
        public long OrderId { get; set; }
        public int TableNumber { get; set; }
        public string CashierName { get; set; } = string.Empty;
        public long? RedeemedRewardId { get; set; }
        public string ItemsJson { get; set; } = "[]";
        public string ItemsSummary { get; set; } = string.Empty;
        public string ScannedAtIso { get; set; } = string.Empty;
        public string? VisitNote { get; set; }
        public bool RedeemOnly { get; set; }
        public int PointsSpent { get; set; }
        public double WalletSpent { get; set; }
        public string? RedeemedItemName { get; set; }
        public int Attempts { get; set; }
    }

    public sealed class LoyaltyAudienceFilter
    {
        public string? SearchQuery { get; set; }
        public double? MinSpent { get; set; }
        public double? MaxSpent { get; set; }
        public int? MinPoints { get; set; }
        public string? Tier { get; set; } = "All"; // All, Bronze, Silver, Gold, VIP
        public string? RecencyMode { get; set; } = "All"; // All, Today, Last7Days, Last30Days, Inactive7, Inactive14, Inactive30, NeverVisited
        public DateTime? LastVisitFrom { get; set; }
        public DateTime? LastVisitTo { get; set; }
        public DateTime? JoinedFrom { get; set; }
        public DateTime? JoinedTo { get; set; }
        public bool BirthdayThisMonthOnly { get; set; }
    }
}
