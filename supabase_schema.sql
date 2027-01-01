-- ==============================================================================
-- ☕ ROMA Cafe POS v4.0 - Unified Multi-PC Cloud Sync + ROMA Club Loyalty Schema
-- Replaces legacy Garson waiter tables completely with Customer Loyalty Card,
-- Code 128 Barcode Scan, Admin-Configurable Rewards, and Web Push Notifications.
-- Idempotent migration script for project: vexzurqeefkesndgpvyz
-- ==============================================================================

CREATE EXTENSION IF NOT EXISTS "uuid-ossp" WITH SCHEMA extensions;
CREATE EXTENSION IF NOT EXISTS "pgcrypto" WITH SCHEMA extensions;

-- ==============================================================================
-- 1. DECOMMISSION LEGACY GARSON SYSTEM COMPLETELY
-- ==============================================================================
DROP FUNCTION IF EXISTS public.verify_waiter_pin(TEXT, TEXT);
DROP FUNCTION IF EXISTS public.roma_bump_order_version() CASCADE;
DROP TABLE IF EXISTS public.omerta_print_jobs CASCADE;
DROP TABLE IF EXISTS public.omerta_notifications CASCADE;
DROP TABLE IF EXISTS public.omerta_orders CASCADE;
DROP TABLE IF EXISTS public.omerta_tables CASCADE;
DROP TABLE IF EXISTS public.omerta_menu CASCADE;
DROP TABLE IF EXISTS public.omerta_audit_logs CASCADE;
DROP TABLE IF EXISTS public.omerta_pin_attempts CASCADE;

-- ==============================================================================
-- 2. COMMON TRIGGER FUNCTION
-- ==============================================================================
CREATE OR REPLACE FUNCTION public.roma_touch_updated_at()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = ''
AS $$
BEGIN
    NEW.updated_at = NOW();
    RETURN NEW;
END;
$$;

-- ==============================================================================
-- 3. UNIFIED MULTI-PC POS CLOUD SYNC DOMAINS (Strictly excludes POS users/PINs!)
-- ==============================================================================
CREATE TABLE IF NOT EXISTS public.roma_sync_domains (
    domain TEXT PRIMARY KEY,
    revision BIGINT NOT NULL DEFAULT 0,
    payload JSONB NOT NULL DEFAULT '{}'::jsonb,
    updated_by_device TEXT NOT NULL DEFAULT '',
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT chk_roma_sync_domain_name CHECK (
        domain IN ('menu', 'tables', 'inventory', 'shifts', 'orders', 'expenses', 'debts', 'audit_logs')
    ),
    CONSTRAINT chk_roma_sync_revision_nonneg CHECK (revision >= 0)
);

CREATE INDEX IF NOT EXISTS idx_roma_sync_domains_updated_at ON public.roma_sync_domains(updated_at DESC);

CREATE OR REPLACE FUNCTION public.push_pos_domain(
    p_domain TEXT,
    p_expected_rev BIGINT,
    p_device_id TEXT,
    p_payload JSONB
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_current_rev BIGINT;
    v_new_rev BIGINT;
    v_clean_device TEXT;
BEGIN
    IF p_domain NOT IN ('menu', 'tables', 'inventory', 'shifts', 'orders', 'expenses', 'debts', 'audit_logs') THEN
        RETURN jsonb_build_object('ok', false, 'error', 'FORBIDDEN_DOMAIN');
    END IF;

    IF p_expected_rev IS NULL OR p_expected_rev < 0 OR p_payload IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'INVALID_ARGUMENTS');
    END IF;

    v_clean_device := LEFT(TRIM(COALESCE(p_device_id, '')), 64);

    INSERT INTO public.roma_sync_domains (domain, revision, payload, updated_by_device, updated_at)
    VALUES (p_domain, 0, '{}'::jsonb, '', NOW())
    ON CONFLICT (domain) DO NOTHING;

    SELECT revision INTO v_current_rev
    FROM public.roma_sync_domains
    WHERE domain = p_domain
    FOR UPDATE;

    IF v_current_rev <> p_expected_rev THEN
        RETURN jsonb_build_object(
            'ok', false,
            'conflict', true,
            'current_revision', v_current_rev
        );
    END IF;

    v_new_rev := v_current_rev + 1;

    UPDATE public.roma_sync_domains
    SET revision = v_new_rev,
        payload = p_payload,
        updated_by_device = v_clean_device,
        updated_at = NOW()
    WHERE domain = p_domain;

    RETURN jsonb_build_object(
        'ok', true,
        'conflict', false,
        'revision', v_new_rev
    );
END;
$$;

-- Zero-Trust Lockdown (v4.2.0):
-- roma_sync_domains & push_pos_domain are STRICTLY inaccessible to anon/authenticated keys!
REVOKE ALL ON FUNCTION public.push_pos_domain(TEXT, BIGINT, TEXT, JSONB) FROM PUBLIC;
REVOKE ALL ON FUNCTION public.push_pos_domain(TEXT, BIGINT, TEXT, JSONB) FROM anon, authenticated;
GRANT EXECUTE ON FUNCTION public.push_pos_domain(TEXT, BIGINT, TEXT, JSONB) TO service_role;

ALTER TABLE public.roma_sync_domains ENABLE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS "roma_sync_domains_select" ON public.roma_sync_domains;
DROP POLICY IF EXISTS "roma_sync_domains_insert" ON public.roma_sync_domains;
DROP POLICY IF EXISTS "roma_sync_domains_update" ON public.roma_sync_domains;

INSERT INTO public.roma_sync_domains (domain, revision, payload, updated_by_device)
VALUES
    ('menu', 0, '{}'::jsonb, ''),
    ('tables', 0, '{}'::jsonb, ''),
    ('inventory', 0, '{}'::jsonb, ''),
    ('shifts', 0, '{}'::jsonb, ''),
    ('orders', 0, '{}'::jsonb, ''),
    ('expenses', 0, '{}'::jsonb, ''),
    ('debts', 0, '{}'::jsonb, ''),
    ('audit_logs', 0, '{}'::jsonb, '')
ON CONFLICT (domain) DO NOTHING;

-- ==============================================================================
-- 4. ROMA CLUB LOYALTY SYSTEM TABLES (Admin-Configurable Rules + Customer Cards)
-- ==============================================================================

-- 4A. Admin-Controlled Loyalty Rules Singleton
CREATE TABLE IF NOT EXISTS public.roma_loyalty_settings (
    id INT PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    mode TEXT NOT NULL DEFAULT 'Points' CHECK (mode IN ('Points', 'Stamps', 'Both')),
    currency_unit NUMERIC(10, 2) NOT NULL DEFAULT 1.00 CHECK (currency_unit > 0),
    points_per_currency NUMERIC(10, 4) NOT NULL DEFAULT 1.0000 CHECK (points_per_currency >= 0),
    points_target INT NOT NULL DEFAULT 100 CHECK (points_target > 0),
    stamp_min_order NUMERIC(10, 2) NOT NULL DEFAULT 10.00 CHECK (stamp_min_order >= 0),
    stamps_target INT NOT NULL DEFAULT 7 CHECK (stamps_target > 0),
    auto_reward_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    auto_reward_type TEXT NOT NULL DEFAULT 'FreeDrink' CHECK (auto_reward_type IN ('FreeDrink', 'PercentDiscount', 'FixedDiscount', 'CustomGift', 'WalletCredit')),
    auto_reward_value NUMERIC(10, 2) NOT NULL DEFAULT 15.00 CHECK (auto_reward_value >= 0),
    auto_reward_title TEXT NOT NULL DEFAULT 'كاسة مجانية من ROMA Cafe ☕',
    point_value_ils NUMERIC(10, 4) NOT NULL DEFAULT 0.5000 CHECK (point_value_ils >= 0),
    wallet_conversion_mode TEXT NOT NULL DEFAULT 'Instant' CHECK (wallet_conversion_mode IN ('OnGoal', 'Instant')),
    welcome_reward_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    welcome_reward_type TEXT NOT NULL DEFAULT 'FreeDrink' CHECK (welcome_reward_type IN ('FreeDrink', 'PercentDiscount', 'FixedDiscount', 'CustomGift', 'WalletCredit')),
    welcome_reward_value NUMERIC(10, 2) NOT NULL DEFAULT 5.00 CHECK (welcome_reward_value >= 0),
    welcome_reward_title TEXT NOT NULL DEFAULT 'اسبريسو وسط مجاناً (هدية الترحيب)',
    welcome_reward_expiry_days INT NOT NULL DEFAULT 30 CHECK (welcome_reward_expiry_days >= 0),
    tiers_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    tier_silver_visits INT NOT NULL DEFAULT 8 CHECK (tier_silver_visits >= 1),
    tier_silver_spent NUMERIC(10, 2) NOT NULL DEFAULT 200.00 CHECK (tier_silver_spent >= 0),
    tier_gold_visits INT NOT NULL DEFAULT 20 CHECK (tier_gold_visits >= 1),
    tier_gold_spent NUMERIC(10, 2) NOT NULL DEFAULT 600.00 CHECK (tier_gold_spent >= 0),
    tier_vip_visits INT NOT NULL DEFAULT 40 CHECK (tier_vip_visits >= 1),
    tier_vip_spent NUMERIC(10, 2) NOT NULL DEFAULT 1500.00 CHECK (tier_vip_spent >= 0),
    birthday_reward_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    birthday_reward_type TEXT NOT NULL DEFAULT 'FreeDrink' CHECK (birthday_reward_type IN ('FreeDrink', 'PercentDiscount', 'FixedDiscount', 'CustomGift')),
    birthday_reward_value NUMERIC(10, 2) NOT NULL DEFAULT 20.00 CHECK (birthday_reward_value >= 0),
    birthday_reward_title TEXT NOT NULL DEFAULT '🎂 هدية عيد ميلادك من ROMA Cafe!',
    inactivity_reminder_days INT NOT NULL DEFAULT 14 CHECK (inactivity_reminder_days >= 1),
    inactivity_reminder_message TEXT NOT NULL DEFAULT 'اشتقنالك في ROMA Cafe ☕ تفضل زورنا واستمتع بأطيب المشروبات والأجواء!',
    vapid_public_key TEXT NOT NULL DEFAULT '',
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4B. Customer Profiles (No passwords stored here — strictly separated into roma_customer_auth!)
CREATE TABLE IF NOT EXISTS public.roma_customers (
    id BIGSERIAL PRIMARY KEY,
    card_code TEXT NOT NULL UNIQUE,
    full_name TEXT NOT NULL,
    phone TEXT NULL UNIQUE,
    email TEXT NULL,
    auth_user_id UUID NULL,
    birth_date DATE NULL,
    points INT NOT NULL DEFAULT 0 CHECK (points >= 0),
    stamps INT NOT NULL DEFAULT 0 CHECK (stamps >= 0),
    total_visits INT NOT NULL DEFAULT 0 CHECK (total_visits >= 0),
    total_spent NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (total_spent >= 0),
    tier TEXT NOT NULL DEFAULT 'Bronze' CHECK (tier IN ('Bronze', 'Silver', 'Gold', 'VIP')),
    tier_locked BOOLEAN NOT NULL DEFAULT FALSE,
    wallet_balance NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (wallet_balance >= 0),
    auto_discount_type TEXT NOT NULL DEFAULT 'None' CHECK (auto_discount_type IN ('None', 'Percent', 'Fixed')),
    auto_discount_value NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (auto_discount_value >= 0),
    last_visit_at TIMESTAMPTZ NULL,
    last_notif_read_at TIMESTAMPTZ NULL,
    last_birthday_gift_year INT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4C. Locked Customer Auth Secrets (ZERO anon RLS policies — accessible ONLY via SECURITY DEFINER RPC!)
CREATE TABLE IF NOT EXISTS public.roma_customer_auth (
    customer_id BIGINT PRIMARY KEY REFERENCES public.roma_customers(id) ON DELETE CASCADE,
    password_hash TEXT NOT NULL,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4D. Locked Customer Sessions (ZERO anon RLS policies — token stored as SHA-256 hash!)
CREATE TABLE IF NOT EXISTS public.roma_customer_sessions (
    token_hash TEXT PRIMARY KEY,
    customer_id BIGINT NOT NULL REFERENCES public.roma_customers(id) ON DELETE CASCADE,
    expires_at TIMESTAMPTZ NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4E. Locked Customer Login Rate Limiting (ZERO anon RLS policies!)
CREATE TABLE IF NOT EXISTS public.roma_customer_login_attempts (
    client_key TEXT PRIMARY KEY,
    failed_count INT NOT NULL DEFAULT 0,
    locked_until TIMESTAMPTZ NULL,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4F. Customer Rewards & Manual/Auto Gifts
CREATE TABLE IF NOT EXISTS public.roma_customer_rewards (
    id BIGSERIAL PRIMARY KEY,
    customer_id BIGINT NOT NULL REFERENCES public.roma_customers(id) ON DELETE CASCADE,
    title TEXT NOT NULL,
    reward_type TEXT NOT NULL DEFAULT 'FreeDrink' CHECK (reward_type IN ('FreeDrink', 'PercentDiscount', 'FixedDiscount', 'CustomGift')),
    reward_value NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (reward_value >= 0),
    source TEXT NOT NULL DEFAULT 'Manual' CHECK (source IN ('AutoPoints', 'AutoStamps', 'Birthday', 'Manual', 'Campaign', 'Welcome')),
    notes TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'Available' CHECK (status IN ('Available', 'Redeemed', 'Expired', 'Revoked')),
    expires_at TIMESTAMPTZ NULL,
    redeemed_at TIMESTAMPTZ NULL,
    redeemed_order_id BIGINT NULL,
    created_by TEXT NOT NULL DEFAULT 'System',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4G. Loyalty Activity / Order History Ledger
CREATE TABLE IF NOT EXISTS public.roma_loyalty_transactions (
    id BIGSERIAL PRIMARY KEY,
    customer_id BIGINT NOT NULL REFERENCES public.roma_customers(id) ON DELETE CASCADE,
    tx_type TEXT NOT NULL CHECK (tx_type IN ('OrderEarn', 'ManualAdjust', 'RewardEarned', 'RewardRedeemed', 'BirthdayGift', 'PointsRedeemed', 'WalletCredit', 'WalletSpent', 'WelcomeGift')),
    points_delta INT NOT NULL DEFAULT 0,
    stamps_delta INT NOT NULL DEFAULT 0,
    wallet_delta NUMERIC(12, 2) NOT NULL DEFAULT 0.00,
    order_total NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    order_id BIGINT NULL,
    table_number INT NULL,
    items_json JSONB NOT NULL DEFAULT '[]'::jsonb,
    items_summary TEXT NOT NULL DEFAULT '',
    scanned_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    notes TEXT NOT NULL DEFAULT '',
    created_by TEXT NOT NULL DEFAULT 'System',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4H. Customer Notifications & Offers Inbox (customer_id NULL = broadcast to all members)
CREATE TABLE IF NOT EXISTS public.roma_loyalty_notifications (
    id BIGSERIAL PRIMARY KEY,
    customer_id BIGINT NULL REFERENCES public.roma_customers(id) ON DELETE CASCADE,
    title TEXT NOT NULL,
    body TEXT NOT NULL,
    notif_type TEXT NOT NULL DEFAULT 'Offer' CHECK (notif_type IN ('Offer', 'Reward', 'Points', 'Reminder', 'Birthday', 'General')),
    is_read BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4H-2. Per-Customer Dismissed Broadcast Notifications (customer hides a broadcast without deleting it for everyone!)
CREATE TABLE IF NOT EXISTS public.roma_customer_dismissed_notifs (
    customer_id BIGINT NOT NULL REFERENCES public.roma_customers(id) ON DELETE CASCADE,
    notification_id BIGINT NOT NULL REFERENCES public.roma_loyalty_notifications(id) ON DELETE CASCADE,
    dismissed_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (customer_id, notification_id)
);

-- 4I. Locked Web Push Subscriptions (ZERO anon RLS policies — written via RPC, read by Edge Function!)
CREATE TABLE IF NOT EXISTS public.roma_push_subscriptions (
    id BIGSERIAL PRIMARY KEY,
    customer_id BIGINT NOT NULL REFERENCES public.roma_customers(id) ON DELETE CASCADE,
    endpoint TEXT NOT NULL UNIQUE,
    p256dh TEXT NOT NULL,
    auth TEXT NOT NULL,
    user_agent TEXT NOT NULL DEFAULT '',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Idempotent column upgrades for existing live roma-ops deployments (v4.1.0)
ALTER TABLE public.roma_customers
    ADD COLUMN IF NOT EXISTS auto_discount_type TEXT NOT NULL DEFAULT 'None' CHECK (auto_discount_type IN ('None', 'Percent', 'Fixed'));
ALTER TABLE public.roma_customers
    ADD COLUMN IF NOT EXISTS auto_discount_value NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (auto_discount_value >= 0);
ALTER TABLE public.roma_customers
    ADD COLUMN IF NOT EXISTS last_notif_read_at TIMESTAMPTZ NULL;

ALTER TABLE public.roma_loyalty_transactions
    ADD COLUMN IF NOT EXISTS items_json JSONB NOT NULL DEFAULT '[]'::jsonb;
ALTER TABLE public.roma_loyalty_transactions
    ADD COLUMN IF NOT EXISTS items_summary TEXT NOT NULL DEFAULT '';
ALTER TABLE public.roma_loyalty_transactions
    ADD COLUMN IF NOT EXISTS scanned_at TIMESTAMPTZ NOT NULL DEFAULT NOW();
ALTER TABLE public.roma_loyalty_transactions
    ADD COLUMN IF NOT EXISTS idempotency_key TEXT NULL;
ALTER TABLE public.roma_loyalty_transactions
    ADD COLUMN IF NOT EXISTS wallet_delta NUMERIC(12, 2) NOT NULL DEFAULT 0.00;

-- Idempotent v4.4.0 upgrades: wallet balance, tier lock, welcome gift, full admin control toggles & dynamic tier thresholds
ALTER TABLE public.roma_customers
    ADD COLUMN IF NOT EXISTS wallet_balance NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (wallet_balance >= 0);
ALTER TABLE public.roma_customers
    ADD COLUMN IF NOT EXISTS tier_locked BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE public.roma_customers
    ALTER COLUMN phone DROP NOT NULL;
ALTER TABLE public.roma_customers
    ADD COLUMN IF NOT EXISTS email TEXT NULL;
ALTER TABLE public.roma_customers
    ADD COLUMN IF NOT EXISTS auth_user_id UUID NULL;
CREATE UNIQUE INDEX IF NOT EXISTS idx_roma_customers_auth_user_id
    ON public.roma_customers(auth_user_id)
    WHERE auth_user_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_roma_customers_email
    ON public.roma_customers(LOWER(email))
    WHERE email IS NOT NULL;

ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS auto_reward_enabled BOOLEAN NOT NULL DEFAULT TRUE;
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS point_value_ils NUMERIC(10, 4) NOT NULL DEFAULT 0.5000 CHECK (point_value_ils >= 0);
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS wallet_conversion_mode TEXT NOT NULL DEFAULT 'Instant';
ALTER TABLE public.roma_loyalty_settings DROP CONSTRAINT IF EXISTS roma_loyalty_settings_wallet_conversion_mode_check;
ALTER TABLE public.roma_loyalty_settings ADD CONSTRAINT roma_loyalty_settings_wallet_conversion_mode_check
    CHECK (wallet_conversion_mode IN ('OnGoal', 'Instant'));
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS welcome_reward_enabled BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE public.roma_loyalty_settings
    ALTER COLUMN welcome_reward_enabled SET DEFAULT FALSE;
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS welcome_reward_type TEXT NOT NULL DEFAULT 'FreeDrink';
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS welcome_reward_value NUMERIC(10, 2) NOT NULL DEFAULT 5.00 CHECK (welcome_reward_value >= 0);
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS welcome_reward_title TEXT NOT NULL DEFAULT 'اسبريسو وسط مجاناً (هدية الترحيب)';
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS welcome_reward_expiry_days INT NOT NULL DEFAULT 30 CHECK (welcome_reward_expiry_days >= 0);
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS tiers_enabled BOOLEAN NOT NULL DEFAULT TRUE;
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS tier_silver_visits INT NOT NULL DEFAULT 8 CHECK (tier_silver_visits >= 1);
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS tier_silver_spent NUMERIC(10, 2) NOT NULL DEFAULT 200.00 CHECK (tier_silver_spent >= 0);
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS tier_gold_visits INT NOT NULL DEFAULT 20 CHECK (tier_gold_visits >= 1);
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS tier_gold_spent NUMERIC(10, 2) NOT NULL DEFAULT 600.00 CHECK (tier_gold_spent >= 0);
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS tier_vip_visits INT NOT NULL DEFAULT 40 CHECK (tier_vip_visits >= 1);
ALTER TABLE public.roma_loyalty_settings
    ADD COLUMN IF NOT EXISTS tier_vip_spent NUMERIC(10, 2) NOT NULL DEFAULT 1500.00 CHECK (tier_vip_spent >= 0);

ALTER TABLE public.roma_loyalty_settings DROP CONSTRAINT IF EXISTS roma_loyalty_settings_auto_reward_type_check;
ALTER TABLE public.roma_loyalty_settings ADD CONSTRAINT roma_loyalty_settings_auto_reward_type_check
    CHECK (auto_reward_type IN ('FreeDrink', 'PercentDiscount', 'FixedDiscount', 'CustomGift', 'WalletCredit'));

ALTER TABLE public.roma_loyalty_settings DROP CONSTRAINT IF EXISTS roma_loyalty_settings_welcome_reward_type_check;
ALTER TABLE public.roma_loyalty_settings ADD CONSTRAINT roma_loyalty_settings_welcome_reward_type_check
    CHECK (welcome_reward_type IN ('FreeDrink', 'PercentDiscount', 'FixedDiscount', 'CustomGift', 'WalletCredit'));

ALTER TABLE public.roma_customer_rewards DROP CONSTRAINT IF EXISTS roma_customer_rewards_source_check;
ALTER TABLE public.roma_customer_rewards ADD CONSTRAINT roma_customer_rewards_source_check
    CHECK (source IN ('AutoPoints', 'AutoStamps', 'Birthday', 'Manual', 'Campaign', 'Welcome'));

ALTER TABLE public.roma_loyalty_transactions DROP CONSTRAINT IF EXISTS roma_loyalty_transactions_tx_type_check;
ALTER TABLE public.roma_loyalty_transactions ADD CONSTRAINT roma_loyalty_transactions_tx_type_check
    CHECK (tx_type IN ('OrderEarn', 'ManualAdjust', 'RewardEarned', 'RewardRedeemed', 'BirthdayGift', 'PointsRedeemed', 'WalletCredit', 'WalletSpent', 'WelcomeGift'));

-- Indexes for fast lookup, barcode scan, CRM search, and batch push delivery
CREATE UNIQUE INDEX IF NOT EXISTS idx_roma_loyalty_tx_idempotency
    ON public.roma_loyalty_transactions(idempotency_key)
    WHERE idempotency_key IS NOT NULL;
DROP INDEX IF EXISTS public.idx_roma_customers_card_code;
DROP INDEX IF EXISTS public.idx_roma_customers_phone;
CREATE INDEX IF NOT EXISTS idx_roma_dismissed_notifs_notif_id ON public.roma_customer_dismissed_notifs(notification_id);
CREATE INDEX IF NOT EXISTS idx_roma_customers_last_visit ON public.roma_customers(last_visit_at DESC);
CREATE INDEX IF NOT EXISTS idx_roma_customer_sessions_customer ON public.roma_customer_sessions(customer_id);
CREATE INDEX IF NOT EXISTS idx_roma_customer_sessions_expires ON public.roma_customer_sessions(expires_at);
CREATE INDEX IF NOT EXISTS idx_roma_customer_rewards_lookup ON public.roma_customer_rewards(customer_id, status, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_roma_loyalty_tx_customer ON public.roma_loyalty_transactions(customer_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_roma_loyalty_notif_customer ON public.roma_loyalty_notifications(customer_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_roma_loyalty_notif_broadcast ON public.roma_loyalty_notifications(created_at DESC) WHERE customer_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_roma_push_sub_customer ON public.roma_push_subscriptions(customer_id);

DROP TRIGGER IF EXISTS trg_roma_loyalty_settings_updated_at ON public.roma_loyalty_settings;
CREATE TRIGGER trg_roma_loyalty_settings_updated_at
BEFORE UPDATE ON public.roma_loyalty_settings
FOR EACH ROW EXECUTE FUNCTION public.roma_touch_updated_at();

DROP TRIGGER IF EXISTS trg_roma_customers_updated_at ON public.roma_customers;
CREATE TRIGGER trg_roma_customers_updated_at
BEFORE UPDATE ON public.roma_customers
FOR EACH ROW EXECUTE FUNCTION public.roma_touch_updated_at();

DROP TRIGGER IF EXISTS trg_roma_push_subscriptions_updated_at ON public.roma_push_subscriptions;
CREATE TRIGGER trg_roma_push_subscriptions_updated_at
BEFORE UPDATE ON public.roma_push_subscriptions
FOR EACH ROW EXECUTE FUNCTION public.roma_touch_updated_at();

-- ==============================================================================
-- 5. HELPER & SECURITY DEFINER RPCS FOR ROMA CLUB
-- ==============================================================================

CREATE OR REPLACE FUNCTION public.roma_normalize_phone(p_raw TEXT)
RETURNS TEXT
LANGUAGE plpgsql
IMMUTABLE
SET search_path = ''
AS $$
DECLARE
    v TEXT;
BEGIN
    v := COALESCE(p_raw, '');
    -- Convert Arabic-Indic and Eastern Arabic digits to ASCII 0-9
    v := translate(v, '٠١٢٣٤٥٦٧٨٩۰۱۲۳۴۵۶۷۸۹', '01234567890123456789');
    v := regexp_replace(v, '[^0-9]', '', 'g');
    IF LEFT(v, 5) = '00970' OR LEFT(v, 5) = '00972' THEN
        v := '0' || SUBSTRING(v FROM 6);
    ELSIF LEFT(v, 3) = '970' OR LEFT(v, 3) = '972' THEN
        v := '0' || SUBSTRING(v FROM 4);
    END IF;
    RETURN v;
END;
$$;

CREATE OR REPLACE FUNCTION public.roma_compute_tier(p_visits INT, p_spent NUMERIC)
RETURNS TEXT
LANGUAGE plpgsql
IMMUTABLE
SET search_path = ''
AS $$
BEGIN
    IF p_spent >= 1500 OR p_visits >= 40 THEN
        RETURN 'VIP';
    ELSIF p_spent >= 600 OR p_visits >= 20 THEN
        RETURN 'Gold';
    ELSIF p_spent >= 200 OR p_visits >= 8 THEN
        RETURN 'Silver';
    END IF;
    RETURN 'Bronze';
END;
$$;

CREATE OR REPLACE FUNCTION public.roma_compute_tier_dynamic(
    p_visits INT,
    p_spent NUMERIC,
    p_s_visits INT,
    p_s_spent NUMERIC,
    p_g_visits INT,
    p_g_spent NUMERIC,
    p_v_visits INT,
    p_v_spent NUMERIC
)
RETURNS TEXT
LANGUAGE plpgsql
IMMUTABLE
SET search_path = ''
AS $$
BEGIN
    IF p_spent >= COALESCE(p_v_spent, 1500) OR p_visits >= COALESCE(p_v_visits, 40) THEN
        RETURN 'VIP';
    ELSIF p_spent >= COALESCE(p_g_spent, 600) OR p_visits >= COALESCE(p_g_visits, 20) THEN
        RETURN 'Gold';
    ELSIF p_spent >= COALESCE(p_s_spent, 200) OR p_visits >= COALESCE(p_s_visits, 8) THEN
        RETURN 'Silver';
    END IF;
    RETURN 'Bronze';
END;
$$;

-- 5A. Register New Customer (Name + Phone + Password + Optional BirthDate + Admin-Controlled Welcome Gift)
CREATE OR REPLACE FUNCTION public.register_roma_customer(
    p_full_name TEXT,
    p_phone TEXT,
    p_password TEXT,
    p_birth_date DATE DEFAULT NULL
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_name TEXT;
    v_phone TEXT;
    v_code TEXT;
    v_customer_id BIGINT;
    v_raw_token TEXT;
    v_token_hash TEXT;
    v_attempt INT := 0;
    v_customer JSONB;
    v_settings RECORD;
    v_welcome_title TEXT;
    v_welcome_msg TEXT;
BEGIN
    v_name := TRIM(COALESCE(p_full_name, ''));
    v_phone := public.roma_normalize_phone(p_phone);

    IF LENGTH(v_name) < 2 OR LENGTH(v_name) > 80 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'INVALID_NAME', 'message', 'يرجى إدخال اسم صحيح (حرفان على الأقل).');
    END IF;

    IF LENGTH(v_phone) < 8 OR LENGTH(v_phone) > 15 OR v_phone !~ '^0[0-9]{8,14}$' OR v_phone ~ '^0(\d)\1{7,}$' THEN
        RETURN jsonb_build_object('ok', false, 'error', 'INVALID_PHONE', 'message', 'يرجى إدخال رقم هاتف صحيح.');
    END IF;

    IF (SELECT COUNT(*) FROM public.roma_customers WHERE created_at > NOW() - INTERVAL '1 minute') >= 25 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'RATE_LIMITED', 'message', 'يرجى الانتظار لحظات ثم المحاولة مجدداً.');
    END IF;

    IF p_password IS NULL OR LENGTH(p_password) < 4 OR LENGTH(p_password) > 72 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'INVALID_PASSWORD', 'message', 'كلمة المرور يجب أن تكون 4 أحرف/أرقام على الأقل.');
    END IF;

    IF EXISTS (SELECT 1 FROM public.roma_customers WHERE phone = v_phone) THEN
        RETURN jsonb_build_object('ok', false, 'error', 'PHONE_EXISTS', 'message', 'رقم الهاتف مسجل مسبقاً! يمكنك تسجيل الدخول مباشرة.');
    END IF;

    -- Generate unique short 6-digit Code 128 barcode (RM-XXXXXX)
    LOOP
        v_attempt := v_attempt + 1;
        v_code := 'RM-' || LPAD((FLOOR(random() * 900000) + 100000)::INT::TEXT, 6, '0');
        EXIT WHEN NOT EXISTS (SELECT 1 FROM public.roma_customers WHERE card_code = v_code);
        IF v_attempt > 30 THEN
            v_code := 'RM-' || LPAD((FLOOR(random() * 90000000) + 10000000)::INT::TEXT, 8, '0');
            EXIT;
        END IF;
    END LOOP;

    INSERT INTO public.roma_customers (card_code, full_name, phone, birth_date)
    VALUES (v_code, v_name, v_phone, p_birth_date)
    RETURNING id INTO v_customer_id;

    INSERT INTO public.roma_customer_auth (customer_id, password_hash)
    VALUES (v_customer_id, extensions.crypt(p_password, extensions.gen_salt('bf', 10)));

    v_raw_token := encode(extensions.gen_random_bytes(32), 'hex');
    v_token_hash := encode(extensions.digest(convert_to(v_raw_token, 'UTF8'), 'sha256'::text), 'hex');

    INSERT INTO public.roma_customer_sessions (token_hash, customer_id, expires_at)
    VALUES (v_token_hash, v_customer_id, NOW() + INTERVAL '90 days');

    SELECT * INTO v_settings FROM public.roma_loyalty_settings WHERE id = 1;
    v_welcome_msg := 'تم تفعيل كرتك الرقمي بنجاح! أبرز الباركود للكاشير في كل زيارة لتجمع نقاطك وهداياك.';

    IF FOUND AND COALESCE(v_settings.welcome_reward_enabled, FALSE) THEN
        v_welcome_title := COALESCE(NULLIF(TRIM(v_settings.welcome_reward_title), ''), 'هدية الترحيب من ROMA Cafe');
        IF v_settings.welcome_reward_type = 'WalletCredit' AND COALESCE(v_settings.welcome_reward_value, 0) > 0 THEN
            UPDATE public.roma_customers
            SET wallet_balance = ROUND(wallet_balance + v_settings.welcome_reward_value, 2),
                updated_at = NOW()
            WHERE id = v_customer_id;

            INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, wallet_delta, notes, created_by)
            VALUES (v_customer_id, 'WelcomeGift', ROUND(v_settings.welcome_reward_value, 2), 'هدية الترحيب: إضافة ' || ROUND(v_settings.welcome_reward_value, 2)::TEXT || ' ₪ لمحفظتك', 'System');

            v_welcome_msg := 'تم تفعيل كرتك الرقمي وإضافة رصيد ترحيبي بقيمة ' || ROUND(v_settings.welcome_reward_value, 2)::TEXT || ' ₪ في محفظتك! أبرز الباركود للكاشير لاستخدامه.';
        ELSE
            INSERT INTO public.roma_customer_rewards (customer_id, title, reward_type, reward_value, source, notes, expires_at, created_by)
            VALUES (
                v_customer_id,
                v_welcome_title,
                COALESCE(v_settings.welcome_reward_type, 'FreeDrink'),
                COALESCE(v_settings.welcome_reward_value, 5.00),
                'Welcome',
                'هدية ترحيب تلقائية عند تسجيل حساب جديد',
                CASE WHEN COALESCE(v_settings.welcome_reward_expiry_days, 30) > 0 THEN NOW() + (v_settings.welcome_reward_expiry_days || ' days')::INTERVAL ELSE NULL END,
                'System'
            );

            INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, notes, created_by)
            VALUES (v_customer_id, 'WelcomeGift', 'هدية الترحيب: ' || v_welcome_title, 'System');

            v_welcome_msg := 'تم تفعيل كرتك الرقمي ومنحك هدية الترحيب: ' || v_welcome_title || '! أبرز الباركود للكاشير للاستمتاع بها.';
        END IF;
    END IF;

    INSERT INTO public.roma_loyalty_notifications (customer_id, title, body, notif_type)
    VALUES (
        v_customer_id,
        'أهلاً بك في ROMA Club ☕✨',
        v_welcome_msg,
        CASE WHEN FOUND AND COALESCE(v_settings.welcome_reward_enabled, FALSE) THEN 'Reward' ELSE 'General' END
    );

    SELECT to_jsonb(c) INTO v_customer FROM public.roma_customers c WHERE c.id = v_customer_id;
    RETURN jsonb_build_object('ok', true, 'token', v_raw_token, 'customer', v_customer);
END;
$$;

-- 5B. Login Customer (Rate-Limited + bcrypt)
CREATE OR REPLACE FUNCTION public.login_roma_customer(
    p_phone TEXT,
    p_password TEXT,
    p_client_key TEXT DEFAULT 'default'
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_phone TEXT;
    v_phone_key TEXT;
    v_client_key TEXT;
    v_locked_until TIMESTAMPTZ;
    v_customer_id BIGINT;
    v_hash TEXT;
    v_raw_token TEXT;
    v_token_hash TEXT;
    v_customer JSONB;
BEGIN
    v_phone := public.roma_normalize_phone(p_phone);
    v_phone_key := 'phone:' || COALESCE(NULLIF(v_phone, ''), 'empty');
    v_client_key := 'client:' || LEFT(COALESCE(NULLIF(TRIM(p_client_key), ''), v_phone, 'default'), 70);

    -- Dual lockout: prevents brute-force by rotating p_client_key on the same phone number!
    SELECT MAX(locked_until) INTO v_locked_until
    FROM public.roma_customer_login_attempts
    WHERE client_key IN (v_phone_key, v_client_key)
      AND locked_until IS NOT NULL
      AND locked_until > NOW();

    IF v_locked_until IS NOT NULL THEN
        RETURN jsonb_build_object(
            'ok', false,
            'error', 'LOCKED',
            'retry_after', GREATEST(1, EXTRACT(EPOCH FROM (v_locked_until - NOW()))::INT),
            'message', 'تم تقييد المحاولات مؤقتاً لحماية حسابك. حاول مجدداً بعد قليل.'
        );
    END IF;

    SELECT c.id, a.password_hash INTO v_customer_id, v_hash
    FROM public.roma_customers c
    JOIN public.roma_customer_auth a ON a.customer_id = c.id
    WHERE c.phone = v_phone AND c.is_active = TRUE
    LIMIT 1;

    IF v_customer_id IS NOT NULL AND p_password IS NOT NULL AND v_hash = extensions.crypt(p_password, v_hash) THEN
        DELETE FROM public.roma_customer_login_attempts WHERE client_key IN (v_phone_key, v_client_key);
        DELETE FROM public.roma_customer_sessions WHERE expires_at < NOW();

        v_raw_token := encode(extensions.gen_random_bytes(32), 'hex');
        v_token_hash := encode(extensions.digest(convert_to(v_raw_token, 'UTF8'), 'sha256'::text), 'hex');

        INSERT INTO public.roma_customer_sessions (token_hash, customer_id, expires_at)
        VALUES (v_token_hash, v_customer_id, NOW() + INTERVAL '90 days');

        SELECT to_jsonb(c) INTO v_customer FROM public.roma_customers c WHERE c.id = v_customer_id;
        RETURN jsonb_build_object('ok', true, 'token', v_raw_token, 'customer', v_customer);
    END IF;

    -- Progressive lockout on BOTH phone key and client key
    INSERT INTO public.roma_customer_login_attempts (client_key, failed_count, locked_until, updated_at)
    VALUES (v_phone_key, 1, NULL, NOW())
    ON CONFLICT (client_key) DO UPDATE
    SET failed_count = public.roma_customer_login_attempts.failed_count + 1,
        locked_until = CASE
            WHEN public.roma_customer_login_attempts.failed_count + 1 >= 15 THEN NOW() + INTERVAL '15 minutes'
            WHEN public.roma_customer_login_attempts.failed_count + 1 >= 10 THEN NOW() + INTERVAL '5 minutes'
            WHEN public.roma_customer_login_attempts.failed_count + 1 >= 5 THEN NOW() + INTERVAL '60 seconds'
            ELSE NULL
        END,
        updated_at = NOW();

    IF v_client_key <> v_phone_key THEN
        INSERT INTO public.roma_customer_login_attempts (client_key, failed_count, locked_until, updated_at)
        VALUES (v_client_key, 1, NULL, NOW())
        ON CONFLICT (client_key) DO UPDATE
        SET failed_count = public.roma_customer_login_attempts.failed_count + 1,
            locked_until = CASE
                WHEN public.roma_customer_login_attempts.failed_count + 1 >= 15 THEN NOW() + INTERVAL '15 minutes'
                WHEN public.roma_customer_login_attempts.failed_count + 1 >= 10 THEN NOW() + INTERVAL '5 minutes'
                WHEN public.roma_customer_login_attempts.failed_count + 1 >= 5 THEN NOW() + INTERVAL '60 seconds'
                ELSE NULL
            END,
            updated_at = NOW();
    END IF;

    RETURN jsonb_build_object('ok', false, 'error', 'INVALID_CREDENTIALS', 'message', 'رقم الهاتف أو كلمة المرور غير صحيحة.');
END;
$$;

-- 5C. Authenticated Customer Portal Snapshot
CREATE OR REPLACE FUNCTION public.get_roma_customer_portal(p_token TEXT)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_token_hash TEXT;
    v_customer_id BIGINT;
    v_customer_created_at TIMESTAMPTZ;
    v_customer JSONB;
    v_settings JSONB;
    v_rewards JSONB;
    v_txs JSONB;
    v_notifs JSONB;
    v_has_push BOOLEAN;
BEGIN
    IF p_token IS NULL OR LENGTH(TRIM(p_token)) < 16 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    v_token_hash := encode(extensions.digest(convert_to(TRIM(p_token), 'UTF8'), 'sha256'::text), 'hex');

    SELECT s.customer_id, c.created_at INTO v_customer_id, v_customer_created_at
    FROM public.roma_customer_sessions s
    JOIN public.roma_customers c ON c.id = s.customer_id
    WHERE s.token_hash = v_token_hash
      AND s.expires_at > NOW()
      AND c.is_active = TRUE
    LIMIT 1;

    IF v_customer_id IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    -- Auto-expire any stale rewards before returning the portal snapshot
    UPDATE public.roma_customer_rewards
    SET status = 'Expired'
    WHERE customer_id = v_customer_id
      AND status = 'Available'
      AND expires_at IS NOT NULL
      AND expires_at <= NOW();

    SELECT to_jsonb(c) INTO v_customer FROM public.roma_customers c WHERE c.id = v_customer_id;
    SELECT to_jsonb(st) INTO v_settings FROM public.roma_loyalty_settings st WHERE st.id = 1;

    SELECT COALESCE(jsonb_agg(to_jsonb(r) ORDER BY CASE WHEN r.status = 'Available' THEN 0 ELSE 1 END, r.created_at DESC), '[]'::jsonb)
    INTO v_rewards
    FROM (
        SELECT * FROM public.roma_customer_rewards
        WHERE customer_id = v_customer_id
        ORDER BY created_at DESC
        LIMIT 30
    ) r;

    SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t.created_at DESC), '[]'::jsonb)
    INTO v_txs
    FROM (
        SELECT * FROM public.roma_loyalty_transactions
        WHERE customer_id = v_customer_id
        ORDER BY created_at DESC
        LIMIT 25
    ) t;

    -- Only show personal notifications + broadcasts sent ON OR AFTER the customer registered (excluding dismissed)!
    SELECT COALESCE(jsonb_agg(to_jsonb(n) ORDER BY n.created_at DESC), '[]'::jsonb)
    INTO v_notifs
    FROM (
        SELECT nl.* FROM public.roma_loyalty_notifications nl
        WHERE (
                nl.customer_id = v_customer_id
                OR (nl.customer_id IS NULL AND nl.created_at >= v_customer_created_at)
              )
          AND NOT EXISTS (
              SELECT 1 FROM public.roma_customer_dismissed_notifs d
              WHERE d.customer_id = v_customer_id AND d.notification_id = nl.id
          )
        ORDER BY nl.created_at DESC
        LIMIT 30
    ) n;

    SELECT EXISTS (SELECT 1 FROM public.roma_push_subscriptions WHERE customer_id = v_customer_id) INTO v_has_push;

    RETURN jsonb_build_object(
        'ok', true,
        'customer', v_customer,
        'settings', v_settings,
        'rewards', v_rewards,
        'transactions', v_txs,
        'notifications', v_notifs,
        'has_push_subscription', v_has_push
    );
END;
$$;

-- 5D. Logout Customer (also removes THIS device's Web Push subscription so the next user never gets prior customer alerts!)
CREATE OR REPLACE FUNCTION public.logout_roma_customer(
    p_token TEXT,
    p_endpoint TEXT DEFAULT NULL
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_token_hash TEXT;
    v_customer_id BIGINT;
BEGIN
    IF p_token IS NOT NULL AND LENGTH(TRIM(p_token)) >= 16 THEN
        v_token_hash := encode(extensions.digest(convert_to(TRIM(p_token), 'UTF8'), 'sha256'::text), 'hex');

        IF p_endpoint IS NOT NULL AND LENGTH(TRIM(p_endpoint)) > 0 THEN
            SELECT customer_id INTO v_customer_id
            FROM public.roma_customer_sessions
            WHERE token_hash = v_token_hash AND expires_at > NOW()
            LIMIT 1;

            IF v_customer_id IS NOT NULL THEN
                DELETE FROM public.roma_push_subscriptions
                WHERE customer_id = v_customer_id AND endpoint = TRIM(p_endpoint);
            END IF;
        END IF;

        DELETE FROM public.roma_customer_sessions WHERE token_hash = v_token_hash;
    END IF;
    RETURN jsonb_build_object('ok', true);
END;
$$;

-- 5E. Save Customer Web Push Subscription (Session-Authenticated)
CREATE OR REPLACE FUNCTION public.save_roma_push_subscription(
    p_token TEXT,
    p_endpoint TEXT,
    p_p256dh TEXT,
    p_auth TEXT,
    p_user_agent TEXT DEFAULT ''
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_token_hash TEXT;
    v_customer_id BIGINT;
BEGIN
    IF p_token IS NULL OR LENGTH(TRIM(p_token)) < 16 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    IF p_endpoint IS NULL OR p_endpoint NOT LIKE 'https://%' OR COALESCE(p_p256dh, '') = '' OR COALESCE(p_auth, '') = '' THEN
        RETURN jsonb_build_object('ok', false, 'error', 'INVALID_SUBSCRIPTION');
    END IF;

    v_token_hash := encode(extensions.digest(convert_to(TRIM(p_token), 'UTF8'), 'sha256'::text), 'hex');

    SELECT customer_id INTO v_customer_id
    FROM public.roma_customer_sessions
    WHERE token_hash = v_token_hash AND expires_at > NOW()
    LIMIT 1;

    IF v_customer_id IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    INSERT INTO public.roma_push_subscriptions (customer_id, endpoint, p256dh, auth, user_agent, updated_at)
    VALUES (v_customer_id, TRIM(p_endpoint), TRIM(p_p256dh), TRIM(p_auth), LEFT(COALESCE(p_user_agent, ''), 200), NOW())
    ON CONFLICT (endpoint) DO UPDATE
    SET customer_id = excluded.customer_id,
        p256dh = excluded.p256dh,
        auth = excluded.auth,
        user_agent = excluded.user_agent,
        updated_at = NOW();

    RETURN jsonb_build_object('ok', true);
END;
$$;

-- 5F. Mark Customer Notifications Read
CREATE OR REPLACE FUNCTION public.mark_roma_notifications_read(p_token TEXT)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_token_hash TEXT;
    v_customer_id BIGINT;
BEGIN
    IF p_token IS NULL OR LENGTH(TRIM(p_token)) < 16 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    v_token_hash := encode(extensions.digest(convert_to(TRIM(p_token), 'UTF8'), 'sha256'::text), 'hex');
    SELECT customer_id INTO v_customer_id
    FROM public.roma_customer_sessions
    WHERE token_hash = v_token_hash AND expires_at > NOW()
    LIMIT 1;

    IF v_customer_id IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    UPDATE public.roma_loyalty_notifications
    SET is_read = TRUE
    WHERE customer_id = v_customer_id AND is_read = FALSE;

    UPDATE public.roma_customers
    SET last_notif_read_at = NOW()
    WHERE id = v_customer_id;

    RETURN jsonb_build_object('ok', true, 'read_at', NOW());
END;
$$;

-- 5F-2. Delete / Dismiss a Single Customer Notification (Session-Authenticated)
CREATE OR REPLACE FUNCTION public.delete_roma_customer_notification(
    p_token TEXT,
    p_notification_id BIGINT
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_token_hash TEXT;
    v_customer_id BIGINT;
    v_notif_owner BIGINT;
    v_found BOOLEAN;
BEGIN
    IF p_token IS NULL OR LENGTH(TRIM(p_token)) < 16 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;
    IF p_notification_id IS NULL OR p_notification_id <= 0 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'INVALID_NOTIFICATION_ID');
    END IF;

    v_token_hash := encode(extensions.digest(convert_to(TRIM(p_token), 'UTF8'), 'sha256'::text), 'hex');
    SELECT customer_id INTO v_customer_id
    FROM public.roma_customer_sessions
    WHERE token_hash = v_token_hash AND expires_at > NOW()
    LIMIT 1;

    IF v_customer_id IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    SELECT customer_id, TRUE INTO v_notif_owner, v_found
    FROM public.roma_loyalty_notifications
    WHERE id = p_notification_id
    LIMIT 1;

    IF COALESCE(v_found, FALSE) THEN
        IF v_notif_owner = v_customer_id THEN
            DELETE FROM public.roma_loyalty_notifications
            WHERE id = p_notification_id AND customer_id = v_customer_id;
        ELSIF v_notif_owner IS NULL THEN
            INSERT INTO public.roma_customer_dismissed_notifs (customer_id, notification_id)
            VALUES (v_customer_id, p_notification_id)
            ON CONFLICT (customer_id, notification_id) DO NOTHING;
        END IF;
    END IF;

    RETURN jsonb_build_object('ok', true);
END;
$$;

-- 5F-3. Clear All Customer Notifications (deletes personal + dismisses visible broadcasts)
CREATE OR REPLACE FUNCTION public.clear_roma_customer_notifications(p_token TEXT)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_token_hash TEXT;
    v_customer_id BIGINT;
    v_customer_created_at TIMESTAMPTZ;
BEGIN
    IF p_token IS NULL OR LENGTH(TRIM(p_token)) < 16 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    v_token_hash := encode(extensions.digest(convert_to(TRIM(p_token), 'UTF8'), 'sha256'::text), 'hex');
    SELECT s.customer_id, c.created_at INTO v_customer_id, v_customer_created_at
    FROM public.roma_customer_sessions s
    JOIN public.roma_customers c ON c.id = s.customer_id
    WHERE s.token_hash = v_token_hash AND s.expires_at > NOW()
    LIMIT 1;

    IF v_customer_id IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    DELETE FROM public.roma_loyalty_notifications
    WHERE customer_id = v_customer_id;

    INSERT INTO public.roma_customer_dismissed_notifs (customer_id, notification_id)
    SELECT v_customer_id, n.id
    FROM public.roma_loyalty_notifications n
    WHERE n.customer_id IS NULL AND n.created_at >= v_customer_created_at
    ON CONFLICT (customer_id, notification_id) DO NOTHING;

    UPDATE public.roma_customers
    SET last_notif_read_at = NOW()
    WHERE id = v_customer_id;

    RETURN jsonb_build_object('ok', true);
END;
$$;

-- 5G. Admin Password Reset for Customer (from POS CRM)
CREATE OR REPLACE FUNCTION public.reset_roma_customer_password(
    p_customer_id BIGINT,
    p_new_password TEXT
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
BEGIN
    IF p_customer_id IS NULL OR p_new_password IS NULL OR LENGTH(p_new_password) < 4 OR LENGTH(p_new_password) > 72 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'INVALID_ARGUMENTS');
    END IF;

    IF NOT EXISTS (SELECT 1 FROM public.roma_customers WHERE id = p_customer_id) THEN
        RETURN jsonb_build_object('ok', false, 'error', 'NOT_FOUND');
    END IF;

    INSERT INTO public.roma_customer_auth (customer_id, password_hash, updated_at)
    VALUES (p_customer_id, extensions.crypt(p_new_password, extensions.gen_salt('bf', 10)), NOW())
    ON CONFLICT (customer_id) DO UPDATE
    SET password_hash = excluded.password_hash,
        updated_at = NOW();

    DELETE FROM public.roma_customer_sessions WHERE customer_id = p_customer_id;

    RETURN jsonb_build_object('ok', true);
END;
$$;

-- 5H. Atomic Order Award, Wallet Cashback & Reward Redemption RPC (called by POS on payment, split payment & paid debt!)
DROP FUNCTION IF EXISTS public.award_loyalty_for_order(BIGINT, NUMERIC, BIGINT, INT, TEXT, BIGINT);
DROP FUNCTION IF EXISTS public.award_loyalty_for_order(BIGINT, NUMERIC, BIGINT, INT, TEXT, BIGINT, JSONB, TEXT, TIMESTAMPTZ, TEXT);
DROP FUNCTION IF EXISTS public.award_loyalty_for_order(BIGINT, NUMERIC, BIGINT, INT, TEXT, BIGINT, JSONB, TEXT, TIMESTAMPTZ, TEXT, TEXT, BOOLEAN);
DROP FUNCTION IF EXISTS public.award_loyalty_for_order(BIGINT, NUMERIC, BIGINT, INT, TEXT, BIGINT, JSONB, TEXT, TIMESTAMPTZ, TEXT, TEXT, BOOLEAN, INT, TEXT);

CREATE OR REPLACE FUNCTION public.award_loyalty_for_order(
    p_customer_id BIGINT,
    p_order_total NUMERIC,
    p_order_id BIGINT DEFAULT NULL,
    p_table_number INT DEFAULT 0,
    p_cashier_name TEXT DEFAULT 'كاشير',
    p_redeemed_reward_id BIGINT DEFAULT NULL,
    p_items_json JSONB DEFAULT '[]'::jsonb,
    p_items_summary TEXT DEFAULT '',
    p_scanned_at TIMESTAMPTZ DEFAULT NULL,
    p_visit_note TEXT DEFAULT NULL,
    p_idempotency_key TEXT DEFAULT NULL,
    p_redeem_only BOOLEAN DEFAULT FALSE,
    p_points_spent INT DEFAULT 0,
    p_redeemed_item_name TEXT DEFAULT NULL,
    p_wallet_spent NUMERIC DEFAULT 0
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_settings RECORD;
    v_cust RECORD;
    v_points_earned INT := 0;
    v_stamps_earned INT := 0;
    v_points_spent INT := GREATEST(0, COALESCE(p_points_spent, 0));
    v_wallet_spent NUMERIC(12, 2) := ROUND(GREATEST(0, COALESCE(p_wallet_spent, 0)), 2);
    v_actual_wallet_spent NUMERIC(12, 2) := 0.00;
    v_wallet_credited NUMERIC(12, 2) := 0.00;
    v_credit NUMERIC(12, 2) := 0.00;
    v_new_wallet NUMERIC(12, 2) := 0.00;
    v_is_instant_wallet BOOLEAN := FALSE;
    v_wallet_equiv NUMERIC(12, 2) := 0.00;
    v_pts_equiv INT := 0;
    v_order_earn_wallet_delta NUMERIC(12, 2) := 0.00;
    v_redeemed_item TEXT := NULLIF(LEFT(TRIM(COALESCE(p_redeemed_item_name, '')), 120), '');
    v_new_points INT;
    v_new_stamps INT;
    v_new_visits INT;
    v_new_spent NUMERIC(12, 2);
    v_new_tier TEXT;
    v_unlocked_count INT := 0;
    v_redeemed_title TEXT := NULL;
    v_notif_title TEXT;
    v_notif_body TEXT;
    v_effective_note TEXT;
    v_effective_items JSONB := COALESCE(p_items_json, '[]'::jsonb);
    v_effective_summary TEXT := LEFT(COALESCE(TRIM(p_items_summary), ''), 500);
    v_effective_scanned TIMESTAMPTZ := COALESCE(p_scanned_at, NOW());
    v_idem TEXT := NULLIF(LEFT(TRIM(COALESCE(p_idempotency_key, '')), 120), '');
BEGIN
    SELECT * INTO v_settings FROM public.roma_loyalty_settings WHERE id = 1;
    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'MISSING_SETTINGS');
    END IF;

    v_is_instant_wallet := COALESCE(v_settings.auto_reward_enabled, TRUE)
        AND v_settings.auto_reward_type = 'WalletCredit'
        AND COALESCE(v_settings.wallet_conversion_mode, 'Instant') = 'Instant'
        AND v_settings.mode IN ('Points', 'Both')
        AND COALESCE(v_settings.point_value_ils, 0) > 0;

    SELECT * INTO v_cust FROM public.roma_customers WHERE id = p_customer_id FOR UPDATE;
    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'CUSTOMER_NOT_FOUND');
    END IF;

    -- Idempotency guard: safe retries never double-award points, wallet credit, or double-redeem gifts!
    IF v_idem IS NOT NULL AND EXISTS (
        SELECT 1 FROM public.roma_loyalty_transactions WHERE idempotency_key = v_idem
    ) THEN
        RETURN jsonb_build_object(
            'ok', true,
            'duplicate', true,
            'points_earned', 0,
            'stamps_earned', 0,
            'new_points', v_cust.points,
            'new_stamps', v_cust.stamps,
            'new_wallet_balance', v_cust.wallet_balance,
            'wallet_spent', 0,
            'wallet_credited', 0,
            'tier', v_cust.tier,
            'unlocked_count', 0
        );
    END IF;

    -- 0A. Atomically verify and deduct direct product points redemption if supplied
    IF v_points_spent > 0 THEN
        IF v_cust.points < v_points_spent THEN
            RETURN jsonb_build_object('ok', false, 'error', 'INSUFFICIENT_POINTS', 'current_points', v_cust.points);
        END IF;

        v_new_points := v_cust.points - v_points_spent;
        IF v_is_instant_wallet THEN
            v_wallet_equiv := ROUND(LEAST(COALESCE(v_cust.wallet_balance, 0), v_points_spent * v_settings.point_value_ils), 2);
            v_new_wallet := ROUND(GREATEST(0, COALESCE(v_cust.wallet_balance, 0) - v_wallet_equiv), 2);
            UPDATE public.roma_customers
            SET points = v_new_points,
                wallet_balance = v_new_wallet,
                updated_at = NOW()
            WHERE id = p_customer_id;
            v_cust.wallet_balance := v_new_wallet;
        ELSE
            v_wallet_equiv := 0.00;
            UPDATE public.roma_customers
            SET points = v_new_points,
                updated_at = NOW()
            WHERE id = p_customer_id;
        END IF;
        v_cust.points := v_new_points;

        INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, points_delta, wallet_delta, order_total, order_id, table_number, items_json, items_summary, scanned_at, notes, created_by, idempotency_key)
        VALUES (
            p_customer_id,
            'PointsRedeemed',
            -v_points_spent,
            -v_wallet_equiv,
            COALESCE(p_order_total, 0),
            p_order_id,
            p_table_number,
            v_effective_items,
            v_effective_summary,
            v_effective_scanned,
            'استبدال ' || v_points_spent::TEXT || ' نقطة مقابل: ' || COALESCE(v_redeemed_item, 'منتج مجاني'),
            COALESCE(p_cashier_name, 'كاشير'),
            CASE WHEN COALESCE(p_redeem_only, FALSE) AND p_redeemed_reward_id IS NULL AND v_wallet_spent = 0 THEN v_idem ELSE NULL END
        );
    END IF;

    -- 0B. Atomically verify and deduct wallet balance (supports partial deduction keeping remainder & 1:1 points sync in Instant mode!)
    IF v_wallet_spent > 0 THEN
        IF v_wallet_spent > COALESCE(v_cust.wallet_balance, 0) + 0.01 THEN
            RETURN jsonb_build_object('ok', false, 'error', 'INSUFFICIENT_WALLET', 'current_wallet_balance', v_cust.wallet_balance);
        END IF;

        v_actual_wallet_spent := ROUND(LEAST(COALESCE(v_cust.wallet_balance, 0), v_wallet_spent), 2);
        v_new_wallet := ROUND(GREATEST(0, COALESCE(v_cust.wallet_balance, 0) - v_actual_wallet_spent), 2);
        IF v_is_instant_wallet THEN
            v_pts_equiv := LEAST(v_cust.points, ROUND(v_actual_wallet_spent / v_settings.point_value_ils)::INT);
            v_new_points := GREATEST(0, v_cust.points - v_pts_equiv);
            UPDATE public.roma_customers
            SET wallet_balance = v_new_wallet,
                points = v_new_points,
                updated_at = NOW()
            WHERE id = p_customer_id;
            v_cust.points := v_new_points;
        ELSE
            v_pts_equiv := 0;
            UPDATE public.roma_customers
            SET wallet_balance = v_new_wallet,
                updated_at = NOW()
            WHERE id = p_customer_id;
        END IF;
        v_cust.wallet_balance := v_new_wallet;

        INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, points_delta, wallet_delta, order_total, order_id, table_number, items_json, items_summary, scanned_at, notes, created_by, idempotency_key)
        VALUES (
            p_customer_id,
            'WalletSpent',
            -v_pts_equiv,
            -v_actual_wallet_spent,
            COALESCE(p_order_total, 0),
            p_order_id,
            p_table_number,
            v_effective_items,
            v_effective_summary,
            v_effective_scanned,
            'خصم من رصيد المحفظة (' || v_actual_wallet_spent::TEXT || ' ₪) — المتبقي في المحفظة: ' || v_new_wallet::TEXT || ' ₪',
            COALESCE(p_cashier_name, 'كاشير'),
            CASE WHEN COALESCE(p_redeem_only, FALSE) AND p_redeemed_reward_id IS NULL THEN v_idem ELSE NULL END
        );
    END IF;

    -- 1. Redeem selected reward atomically if supplied (strictly enforcing expiration!)
    IF p_redeemed_reward_id IS NOT NULL THEN
        UPDATE public.roma_customer_rewards
        SET status = 'Redeemed',
            redeemed_at = NOW(),
            redeemed_order_id = p_order_id
        WHERE id = p_redeemed_reward_id
          AND customer_id = p_customer_id
          AND status = 'Available'
          AND (expires_at IS NULL OR expires_at > NOW())
        RETURNING title INTO v_redeemed_title;

        IF v_redeemed_title IS NOT NULL THEN
            INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, order_total, order_id, table_number, items_json, items_summary, scanned_at, notes, created_by, idempotency_key)
            VALUES (
                p_customer_id,
                'RewardRedeemed',
                COALESCE(p_order_total, 0),
                p_order_id,
                p_table_number,
                v_effective_items,
                v_effective_summary,
                v_effective_scanned,
                'استخدام مكافأة: ' || v_redeemed_title,
                COALESCE(p_cashier_name, 'كاشير'),
                CASE WHEN COALESCE(p_redeem_only, FALSE) THEN v_idem ELSE NULL END
            );
        END IF;
    END IF;

    -- Debt checkout mode: redeem gift/points/wallet immediately so they cannot be reused,
    -- but DO NOT grant points/stamps/visits/spend until the debt invoice is paid off in full!
    IF COALESCE(p_redeem_only, FALSE) THEN
        RETURN jsonb_build_object(
            'ok', true,
            'redeem_only', true,
            'points_earned', 0,
            'stamps_earned', 0,
            'new_points', v_cust.points,
            'new_stamps', v_cust.stamps,
            'new_wallet_balance', v_cust.wallet_balance,
            'wallet_spent', v_actual_wallet_spent,
            'wallet_credited', 0,
            'tier', v_cust.tier,
            'unlocked_count', 0,
            'redeemed_title', v_redeemed_title
        );
    END IF;

    -- 2. Calculate earned points and/or stamps from Admin-configured settings
    IF COALESCE(p_order_total, 0) > 0 THEN
        IF v_settings.mode IN ('Points', 'Both') AND v_settings.currency_unit > 0 THEN
            v_points_earned := GREATEST(0, FLOOR((p_order_total / v_settings.currency_unit) * v_settings.points_per_currency)::INT);
        END IF;

        IF v_settings.mode IN ('Stamps', 'Both') AND p_order_total >= v_settings.stamp_min_order THEN
            v_stamps_earned := 1;
        END IF;
    END IF;

    v_new_points := v_cust.points + v_points_earned;
    v_new_stamps := v_cust.stamps + v_stamps_earned;
    v_new_wallet := COALESCE(v_cust.wallet_balance, 0);
    v_new_visits := v_cust.total_visits + 1;
    v_new_spent := ROUND(v_cust.total_spent + GREATEST(0, COALESCE(p_order_total, 0)), 2);

    -- 3. Auto-unlock rewards or sync instant 1:1 wallet credit (ONLY when auto_reward_enabled is ON!)
    IF COALESCE(v_settings.auto_reward_enabled, TRUE) THEN
        IF v_is_instant_wallet THEN
            IF v_points_earned > 0 THEN
                v_credit := ROUND(v_points_earned * v_settings.point_value_ils, 2);
                v_new_wallet := ROUND(v_new_wallet + v_credit, 2);
                v_wallet_credited := ROUND(v_wallet_credited + v_credit, 2);
                v_order_earn_wallet_delta := v_credit;
            END IF;
        ELSIF v_settings.mode IN ('Points', 'Both') AND v_settings.points_target > 0 THEN
            WHILE v_new_points >= v_settings.points_target LOOP
                v_new_points := v_new_points - v_settings.points_target;
                v_unlocked_count := v_unlocked_count + 1;

                IF v_settings.auto_reward_type = 'WalletCredit' THEN
                    v_credit := CASE
                        WHEN COALESCE(v_settings.point_value_ils, 0) > 0 THEN ROUND(v_settings.points_target * v_settings.point_value_ils, 2)
                        ELSE ROUND(GREATEST(0, COALESCE(v_settings.auto_reward_value, 0)), 2)
                    END;
                    v_new_wallet := ROUND(v_new_wallet + v_credit, 2);
                    v_wallet_credited := ROUND(v_wallet_credited + v_credit, 2);

                    INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, points_delta, wallet_delta, order_id, table_number, scanned_at, notes, created_by)
                    VALUES (p_customer_id, 'WalletCredit', -v_settings.points_target, v_credit, p_order_id, p_table_number, v_effective_scanned, 'تحويل تلقائي لرصيد المحفظة: +' || v_credit::TEXT || ' ₪', 'System');
                ELSE
                    INSERT INTO public.roma_customer_rewards (customer_id, title, reward_type, reward_value, source, notes, created_by)
                    VALUES (p_customer_id, v_settings.auto_reward_title, v_settings.auto_reward_type, v_settings.auto_reward_value, 'AutoPoints', 'مكافأة تلقائية لاكتمال النقاط', 'System');

                    INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, points_delta, order_id, table_number, scanned_at, notes, created_by)
                    VALUES (p_customer_id, 'RewardEarned', -v_settings.points_target, p_order_id, p_table_number, v_effective_scanned, 'فتح مكافأة تلقائية: ' || v_settings.auto_reward_title, 'System');
                END IF;
            END LOOP;
        END IF;

        IF v_settings.mode IN ('Stamps', 'Both') AND v_settings.stamps_target > 0 THEN
            WHILE v_new_stamps >= v_settings.stamps_target LOOP
                v_new_stamps := v_new_stamps - v_settings.stamps_target;
                v_unlocked_count := v_unlocked_count + 1;

                IF v_settings.auto_reward_type = 'WalletCredit' THEN
                    v_credit := ROUND(GREATEST(0, COALESCE(v_settings.auto_reward_value, 0)), 2);
                    v_new_wallet := ROUND(v_new_wallet + v_credit, 2);
                    v_wallet_credited := ROUND(v_wallet_credited + v_credit, 2);

                    INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, stamps_delta, wallet_delta, order_id, table_number, scanned_at, notes, created_by)
                    VALUES (p_customer_id, 'WalletCredit', -v_settings.stamps_target, v_credit, p_order_id, p_table_number, v_effective_scanned, 'تحويل تلقائي لرصيد المحفظة: +' || v_credit::TEXT || ' ₪', 'System');
                ELSE
                    INSERT INTO public.roma_customer_rewards (customer_id, title, reward_type, reward_value, source, notes, created_by)
                    VALUES (p_customer_id, v_settings.auto_reward_title, v_settings.auto_reward_type, v_settings.auto_reward_value, 'AutoStamps', 'مكافأة تلقائية لاكتمال الأختام', 'System');

                    INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, stamps_delta, order_id, table_number, scanned_at, notes, created_by)
                    VALUES (p_customer_id, 'RewardEarned', -v_settings.stamps_target, p_order_id, p_table_number, v_effective_scanned, 'فتح مكافأة تلقائية: ' || v_settings.auto_reward_title, 'System');
                END IF;
            END LOOP;
        END IF;
    END IF;

    IF COALESCE(v_cust.tier_locked, FALSE) OR NOT COALESCE(v_settings.tiers_enabled, TRUE) THEN
        v_new_tier := v_cust.tier;
    ELSE
        v_new_tier := public.roma_compute_tier_dynamic(
            v_new_visits,
            v_new_spent,
            v_settings.tier_silver_visits,
            v_settings.tier_silver_spent,
            v_settings.tier_gold_visits,
            v_settings.tier_gold_spent,
            v_settings.tier_vip_visits,
            v_settings.tier_vip_spent
        );
    END IF;

    UPDATE public.roma_customers
    SET points = v_new_points,
        stamps = v_new_stamps,
        wallet_balance = v_new_wallet,
        total_visits = v_new_visits,
        total_spent = v_new_spent,
        tier = v_new_tier,
        last_visit_at = NOW(),
        updated_at = NOW()
    WHERE id = p_customer_id;

    v_effective_note := COALESCE(
        NULLIF(TRIM(p_visit_note), ''),
        CASE WHEN p_table_number > 0 THEN 'فاتورة طاولة #' || p_table_number::TEXT ELSE 'فاتورة طلب سفري' END
    );

    INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, points_delta, stamps_delta, wallet_delta, order_total, order_id, table_number, items_json, items_summary, scanned_at, notes, created_by, idempotency_key)
    VALUES (
        p_customer_id,
        'OrderEarn',
        v_points_earned,
        v_stamps_earned,
        v_order_earn_wallet_delta,
        GREATEST(0, COALESCE(p_order_total, 0)),
        p_order_id,
        p_table_number,
        v_effective_items,
        v_effective_summary,
        v_effective_scanned,
        v_effective_note,
        COALESCE(p_cashier_name, 'كاشير'),
        v_idem
    );

    -- 4. Build notification message & persist in customer's inbox
    IF v_wallet_credited > 0 THEN
        v_notif_title := '💰 مبروك يا ' || v_cust.full_name || '! تم تحويل نقاطك لرصيد نقدي';
        v_notif_body := 'أُضيف ' || v_wallet_credited::TEXT || ' ₪ إلى محفظتك! رصيد محفظتك الآن: ' || v_new_wallet::TEXT || ' ₪ جاهزة للصرف عند الكاشير.';
    ELSIF v_unlocked_count > 0 THEN
        v_notif_title := '🎉 مبروك يا ' || v_cust.full_name || '! فتحت هدية جديدة';
        v_notif_body := 'حصلت على: ' || v_settings.auto_reward_title || ' في ROMA Cafe! يمكنك استخدامها في زيارتك القادمة.';
    ELSIF v_actual_wallet_spent > 0 THEN
        v_notif_title := '💳 تم الخصم من محفظة ROMA Club';
        v_notif_body := 'تم خصم ' || v_actual_wallet_spent::TEXT || ' ₪ من محفظتك — المتبقي في محفظتك: ' || v_new_wallet::TEXT || ' ₪' ||
            CASE WHEN v_points_earned > 0 THEN ' (+' || v_points_earned::TEXT || ' نقطة جديدة).' ELSE '.' END;
    ELSIF v_points_spent > 0 THEN
        v_notif_title := '🎁 تم استبدال نقاطك بنجاح في ROMA Cafe';
        v_notif_body := 'تم خصم ' || v_points_spent::TEXT || ' نقطة مقابل ' || COALESCE(v_redeemed_item, 'منتج مجاني') ||
            CASE WHEN v_points_earned > 0 THEN ' وإضافة +' || v_points_earned::TEXT || ' نقطة' ELSE '' END ||
            ' (رصيدك الحالي: ' || v_new_points::TEXT || ' نقطة).';
    ELSE
        v_notif_title := 'شكراً لزيارتك ROMA Cafe ☕';
        v_notif_body := 'تم تحديث كرتك: ' ||
            CASE WHEN v_points_earned > 0 THEN '+' || v_points_earned::TEXT || ' نقطة (رصيدك ' || v_new_points::TEXT || ') ' ELSE '' END ||
            CASE WHEN v_stamps_earned > 0 THEN '+' || v_stamps_earned::TEXT || ' ختم (أختامك ' || v_new_stamps::TEXT || '/' || v_settings.stamps_target::TEXT || ')' ELSE '' END;
        IF TRIM(v_notif_body) = 'تم تحديث كرتك:' THEN
            v_notif_body := 'سعدنا بزيارتك اليوم! رصيدك الحالي: ' || v_new_points::TEXT || ' نقطة.';
        END IF;
    END IF;

    INSERT INTO public.roma_loyalty_notifications (customer_id, title, body, notif_type)
    VALUES (p_customer_id, v_notif_title, TRIM(v_notif_body), CASE WHEN v_unlocked_count > 0 OR v_wallet_credited > 0 THEN 'Reward' ELSE 'Points' END);

    RETURN jsonb_build_object(
        'ok', true,
        'points_earned', v_points_earned,
        'stamps_earned', v_stamps_earned,
        'new_points', v_new_points,
        'new_stamps', v_new_stamps,
        'new_wallet_balance', v_new_wallet,
        'wallet_spent', v_actual_wallet_spent,
        'wallet_credited', v_wallet_credited,
        'tier', v_new_tier,
        'unlocked_count', v_unlocked_count,
        'unlocked_title', CASE
            WHEN v_wallet_credited > 0 THEN 'رصيد محفظة +' || v_wallet_credited::TEXT || ' ₪'
            WHEN v_unlocked_count > 0 THEN v_settings.auto_reward_title
            ELSE NULL
        END,
        'redeemed_title', v_redeemed_title,
        'notification_title', v_notif_title,
        'notification_body', TRIM(v_notif_body)
    );
END;
$$;

-- 5I. Manual Balance Adjustment RPC (Points, Stamps & Wallet Credit — from POS CRM)
DROP FUNCTION IF EXISTS public.adjust_roma_customer_balance(BIGINT, INT, INT, TEXT, TEXT);

CREATE OR REPLACE FUNCTION public.adjust_roma_customer_balance(
    p_customer_id BIGINT,
    p_points_delta INT,
    p_stamps_delta INT,
    p_notes TEXT DEFAULT 'تعديل يدوي من الإدارة',
    p_admin_name TEXT DEFAULT 'مدير النظام',
    p_wallet_delta NUMERIC DEFAULT 0
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_settings RECORD;
    v_cust RECORD;
    v_is_instant BOOLEAN := FALSE;
    v_pts_delta INT := COALESCE(p_points_delta, 0);
    v_wal_delta NUMERIC(12, 2) := ROUND(COALESCE(p_wallet_delta, 0), 2);
    v_new_points INT;
    v_new_stamps INT;
    v_new_wallet NUMERIC(12, 2);
BEGIN
    SELECT * INTO v_settings FROM public.roma_loyalty_settings WHERE id = 1;
    v_is_instant := FOUND
        AND COALESCE(v_settings.auto_reward_enabled, TRUE)
        AND v_settings.auto_reward_type = 'WalletCredit'
        AND COALESCE(v_settings.wallet_conversion_mode, 'Instant') = 'Instant'
        AND COALESCE(v_settings.point_value_ils, 0) > 0;

    SELECT * INTO v_cust FROM public.roma_customers WHERE id = p_customer_id FOR UPDATE;
    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'NOT_FOUND');
    END IF;

    -- Keep points & wallet 1:1 synchronized in Instant mode when admin adjusts only one side
    IF v_is_instant THEN
        IF v_pts_delta <> 0 AND v_wal_delta = 0 THEN
            v_wal_delta := ROUND(v_pts_delta * v_settings.point_value_ils, 2);
        ELSIF v_wal_delta <> 0 AND v_pts_delta = 0 THEN
            v_pts_delta := ROUND(v_wal_delta / v_settings.point_value_ils)::INT;
        END IF;
    END IF;

    v_new_points := GREATEST(0, v_cust.points + v_pts_delta);
    v_new_stamps := GREATEST(0, v_cust.stamps + COALESCE(p_stamps_delta, 0));
    v_new_wallet := ROUND(GREATEST(0, COALESCE(v_cust.wallet_balance, 0) + v_wal_delta), 2);

    UPDATE public.roma_customers
    SET points = v_new_points,
        stamps = v_new_stamps,
        wallet_balance = v_new_wallet,
        updated_at = NOW()
    WHERE id = p_customer_id;

    INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, points_delta, stamps_delta, wallet_delta, notes, created_by)
    VALUES (
        p_customer_id,
        'ManualAdjust',
        v_pts_delta,
        COALESCE(p_stamps_delta, 0),
        v_wal_delta,
        COALESCE(NULLIF(TRIM(p_notes), ''), 'تعديل يدوي من الإدارة'),
        COALESCE(p_admin_name, 'مدير النظام')
    );

    RETURN jsonb_build_object('ok', true, 'points', v_new_points, 'stamps', v_new_stamps, 'wallet_balance', v_new_wallet);
END;
$$;

-- 5J. Issue Birthday Rewards Today (Idempotent once per customer per year!)
CREATE OR REPLACE FUNCTION public.issue_birthday_rewards_today()
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_settings RECORD;
    v_cust RECORD;
    v_year INT := EXTRACT(YEAR FROM CURRENT_DATE)::INT;
    v_results JSONB := '[]'::jsonb;
    v_title TEXT;
    v_body TEXT;
BEGIN
    SELECT * INTO v_settings FROM public.roma_loyalty_settings WHERE id = 1;
    IF NOT FOUND OR NOT v_settings.birthday_reward_enabled THEN
        RETURN jsonb_build_object('ok', true, 'issued', '[]'::jsonb);
    END IF;

    FOR v_cust IN
        SELECT * FROM public.roma_customers
        WHERE is_active = TRUE
          AND birth_date IS NOT NULL
          AND EXTRACT(MONTH FROM birth_date) = EXTRACT(MONTH FROM CURRENT_DATE)
          AND EXTRACT(DAY FROM birth_date) = EXTRACT(DAY FROM CURRENT_DATE)
          AND (last_birthday_gift_year IS NULL OR last_birthday_gift_year < v_year)
        FOR UPDATE
    LOOP
        v_title := '🎂 كل عام وأنت بخير يا ' || v_cust.full_name || '!';
        v_body := 'بمناسبة عيد ميلادك، أضفنا لك هدية خاصة على كرتك: ' || v_settings.birthday_reward_title || ' — نتشرف بزيارتك في ROMA Cafe!';

        INSERT INTO public.roma_customer_rewards (customer_id, title, reward_type, reward_value, source, notes, expires_at, created_by)
        VALUES (v_cust.id, v_settings.birthday_reward_title, v_settings.birthday_reward_type, v_settings.birthday_reward_value, 'Birthday', 'هدية عيد ميلاد تلقائية ' || v_year::TEXT, NOW() + INTERVAL '14 days', 'System');

        INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, notes, created_by)
        VALUES (v_cust.id, 'BirthdayGift', 'هدية عيد ميلاد ' || v_year::TEXT || ': ' || v_settings.birthday_reward_title, 'System');

        INSERT INTO public.roma_loyalty_notifications (customer_id, title, body, notif_type)
        VALUES (v_cust.id, v_title, v_body, 'Birthday');

        UPDATE public.roma_customers
        SET last_birthday_gift_year = v_year, updated_at = NOW()
        WHERE id = v_cust.id;

        v_results := v_results || jsonb_build_object(
            'customer_id', v_cust.id,
            'full_name', v_cust.full_name,
            'title', v_title,
            'body', v_body
        );
    END LOOP;

    RETURN jsonb_build_object('ok', true, 'issued', v_results);
END;
$$;

-- Public Customer Self-Service RPCs (strictly scoped to the customer's own bcrypt password or SHA-256 session token)
REVOKE ALL ON FUNCTION public.register_roma_customer(TEXT, TEXT, TEXT, DATE) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.register_roma_customer(TEXT, TEXT, TEXT, DATE) TO anon, authenticated;

REVOKE ALL ON FUNCTION public.login_roma_customer(TEXT, TEXT, TEXT) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.login_roma_customer(TEXT, TEXT, TEXT) TO anon, authenticated;

REVOKE ALL ON FUNCTION public.get_roma_customer_portal(TEXT) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.get_roma_customer_portal(TEXT) TO anon, authenticated;

REVOKE ALL ON FUNCTION public.logout_roma_customer(TEXT) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.logout_roma_customer(TEXT) TO anon, authenticated;

REVOKE ALL ON FUNCTION public.save_roma_push_subscription(TEXT, TEXT, TEXT, TEXT, TEXT) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.save_roma_push_subscription(TEXT, TEXT, TEXT, TEXT, TEXT) TO anon, authenticated;

REVOKE ALL ON FUNCTION public.mark_roma_notifications_read(TEXT) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.mark_roma_notifications_read(TEXT) TO anon, authenticated;

REVOKE ALL ON FUNCTION public.delete_roma_customer_notification(TEXT, BIGINT) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.delete_roma_customer_notification(TEXT, BIGINT) TO anon, authenticated;

REVOKE ALL ON FUNCTION public.clear_roma_customer_notifications(TEXT) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.clear_roma_customer_notifications(TEXT) TO anon, authenticated;

-- Google OAuth Session Bridge & Profile Completion (Supabase Auth PKCE -> 90-day ROMA session token)
CREATE OR REPLACE FUNCTION public.auth_roma_customer_with_oauth()
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_uid UUID;
    v_email TEXT;
    v_name TEXT;
    v_cust RECORD;
    v_customer_id BIGINT;
    v_code TEXT;
    v_attempt INT := 0;
    v_raw_token TEXT;
    v_token_hash TEXT;
    v_customer JSONB;
    v_settings RECORD;
    v_welcome_title TEXT;
    v_welcome_msg TEXT;
BEGIN
    v_uid := auth.uid();
    IF v_uid IS NULL THEN
        RETURN jsonb_build_object(
            'ok', false,
            'error', 'UNAUTHORIZED',
            'message', 'انتهت جلسة التحقق من Google. يرجى المحاولة مجدداً.'
        );
    END IF;

    -- Serialize concurrent OAuth callbacks for the same Google account
    PERFORM pg_advisory_xact_lock(hashtext('roma_oauth_' || v_uid::TEXT));

    SELECT
        NULLIF(TRIM(u.email), ''),
        COALESCE(
            NULLIF(TRIM(u.raw_user_meta_data->>'full_name'), ''),
            NULLIF(TRIM(u.raw_user_meta_data->>'name'), ''),
            NULLIF(SPLIT_PART(COALESCE(u.email, ''), '@', 1), ''),
            'عضو ROMA'
        )
    INTO v_email, v_name
    FROM auth.users u
    WHERE u.id = v_uid
    LIMIT 1;

    IF v_name IS NULL THEN
        RETURN jsonb_build_object(
            'ok', false,
            'error', 'AUTH_USER_NOT_FOUND',
            'message', 'تعذر العثور على بيانات حساب Google.'
        );
    END IF;

    SELECT * INTO v_cust
    FROM public.roma_customers
    WHERE auth_user_id = v_uid
    LIMIT 1;

    IF FOUND THEN
        IF NOT COALESCE(v_cust.is_active, TRUE) THEN
            RETURN jsonb_build_object(
                'ok', false,
                'error', 'ACCOUNT_DISABLED',
                'message', 'هذا الحساب موقوف حالياً.'
            );
        END IF;

        IF v_email IS DISTINCT FROM v_cust.email THEN
            UPDATE public.roma_customers
            SET email = v_email,
                updated_at = NOW()
            WHERE id = v_cust.id;
        END IF;

        DELETE FROM public.roma_customer_sessions WHERE expires_at < NOW();

        v_raw_token := encode(extensions.gen_random_bytes(32), 'hex');
        v_token_hash := encode(extensions.digest(convert_to(v_raw_token, 'UTF8'), 'sha256'::text), 'hex');

        INSERT INTO public.roma_customer_sessions (token_hash, customer_id, expires_at)
        VALUES (v_token_hash, v_cust.id, NOW() + INTERVAL '90 days');

        SELECT to_jsonb(c) INTO v_customer FROM public.roma_customers c WHERE c.id = v_cust.id;
        RETURN jsonb_build_object('ok', true, 'token', v_raw_token, 'customer', v_customer, 'is_new', false);
    END IF;

    IF (SELECT COUNT(*) FROM public.roma_customers WHERE created_at > NOW() - INTERVAL '1 minute') >= 25 THEN
        RETURN jsonb_build_object(
            'ok', false,
            'error', 'RATE_LIMITED',
            'message', 'يرجى الانتظار لحظات ثم المحاولة مجدداً.'
        );
    END IF;

    LOOP
        v_attempt := v_attempt + 1;
        v_code := 'RM-' || LPAD((FLOOR(random() * 900000) + 100000)::INT::TEXT, 6, '0');
        EXIT WHEN NOT EXISTS (SELECT 1 FROM public.roma_customers WHERE card_code = v_code);
        IF v_attempt > 30 THEN
            v_code := 'RM-' || LPAD((FLOOR(random() * 90000000) + 10000000)::INT::TEXT, 8, '0');
            EXIT;
        END IF;
    END LOOP;

    INSERT INTO public.roma_customers (card_code, full_name, phone, email, auth_user_id)
    VALUES (v_code, LEFT(v_name, 80), NULL, v_email, v_uid)
    RETURNING id INTO v_customer_id;

    v_raw_token := encode(extensions.gen_random_bytes(32), 'hex');
    v_token_hash := encode(extensions.digest(convert_to(v_raw_token, 'UTF8'), 'sha256'::text), 'hex');

    INSERT INTO public.roma_customer_sessions (token_hash, customer_id, expires_at)
    VALUES (v_token_hash, v_customer_id, NOW() + INTERVAL '90 days');

    SELECT * INTO v_settings FROM public.roma_loyalty_settings WHERE id = 1;
    v_welcome_msg := 'تم تفعيل كرتك الرقمي بنجاح! أبرز الباركود للكاشير في كل زيارة لتجمع نقاطك وهداياك.';

    IF FOUND AND COALESCE(v_settings.welcome_reward_enabled, FALSE) THEN
        v_welcome_title := COALESCE(NULLIF(TRIM(v_settings.welcome_reward_title), ''), 'هدية الترحيب من ROMA Cafe');
        IF v_settings.welcome_reward_type = 'WalletCredit' AND COALESCE(v_settings.welcome_reward_value, 0) > 0 THEN
            UPDATE public.roma_customers
            SET wallet_balance = ROUND(wallet_balance + v_settings.welcome_reward_value, 2),
                updated_at = NOW()
            WHERE id = v_customer_id;

            INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, wallet_delta, notes, created_by)
            VALUES (v_customer_id, 'WelcomeGift', ROUND(v_settings.welcome_reward_value, 2), 'هدية الترحيب: إضافة ' || ROUND(v_settings.welcome_reward_value, 2)::TEXT || ' ₪ لمحفظتك', 'System');

            v_welcome_msg := 'تم تفعيل كرتك الرقمي وإضافة رصيد ترحيبي بقيمة ' || ROUND(v_settings.welcome_reward_value, 2)::TEXT || ' ₪ في محفظتك! أبرز الباركود للكاشير لاستخدامه.';
        ELSE
            INSERT INTO public.roma_customer_rewards (customer_id, title, reward_type, reward_value, source, notes, expires_at, created_by)
            VALUES (
                v_customer_id,
                v_welcome_title,
                COALESCE(v_settings.welcome_reward_type, 'FreeDrink'),
                COALESCE(v_settings.welcome_reward_value, 5.00),
                'Welcome',
                'هدية ترحيب تلقائية عند تسجيل حساب جديد',
                CASE WHEN COALESCE(v_settings.welcome_reward_expiry_days, 30) > 0 THEN NOW() + (v_settings.welcome_reward_expiry_days || ' days')::INTERVAL ELSE NULL END,
                'System'
            );

            INSERT INTO public.roma_loyalty_transactions (customer_id, tx_type, notes, created_by)
            VALUES (v_customer_id, 'WelcomeGift', 'هدية الترحيب: ' || v_welcome_title, 'System');

            v_welcome_msg := 'تم تفعيل كرتك الرقمي ومنحك هدية الترحيب: ' || v_welcome_title || '! أبرز الباركود للكاشير للاستمتاع بها.';
        END IF;
    END IF;

    INSERT INTO public.roma_loyalty_notifications (customer_id, title, body, notif_type)
    VALUES (
        v_customer_id,
        'أهلاً بك في ROMA Club ☕✨',
        v_welcome_msg,
        CASE WHEN FOUND AND COALESCE(v_settings.welcome_reward_enabled, FALSE) THEN 'Reward' ELSE 'General' END
    );

    SELECT to_jsonb(c) INTO v_customer FROM public.roma_customers c WHERE c.id = v_customer_id;
    RETURN jsonb_build_object('ok', true, 'token', v_raw_token, 'customer', v_customer, 'is_new', true);
END;
$$;

REVOKE ALL ON FUNCTION public.auth_roma_customer_with_oauth() FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.auth_roma_customer_with_oauth() TO authenticated, service_role;

CREATE OR REPLACE FUNCTION public.complete_roma_customer_profile(
    p_token TEXT,
    p_phone TEXT DEFAULT NULL,
    p_birth_date DATE DEFAULT NULL
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = ''
AS $$
DECLARE
    v_token_hash TEXT;
    v_customer_id BIGINT;
    v_phone TEXT;
    v_customer JSONB;
BEGIN
    IF p_token IS NULL OR LENGTH(TRIM(p_token)) < 16 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    v_token_hash := encode(extensions.digest(convert_to(TRIM(p_token), 'UTF8'), 'sha256'::text), 'hex');

    SELECT s.customer_id INTO v_customer_id
    FROM public.roma_customer_sessions s
    JOIN public.roma_customers c ON c.id = s.customer_id
    WHERE s.token_hash = v_token_hash
      AND s.expires_at > NOW()
      AND c.is_active = TRUE
    LIMIT 1;

    IF v_customer_id IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'UNAUTHORIZED');
    END IF;

    IF p_phone IS NOT NULL AND LENGTH(TRIM(p_phone)) > 0 THEN
        v_phone := public.roma_normalize_phone(p_phone);
        IF LENGTH(v_phone) < 8 OR LENGTH(v_phone) > 15 OR v_phone !~ '^0[0-9]{8,14}$' OR v_phone ~ '^0(\d)\1{7,}$' THEN
            RETURN jsonb_build_object('ok', false, 'error', 'INVALID_PHONE', 'message', 'يرجى إدخال رقم هاتف صحيح.');
        END IF;

        IF EXISTS (SELECT 1 FROM public.roma_customers WHERE phone = v_phone AND id <> v_customer_id) THEN
            RETURN jsonb_build_object('ok', false, 'error', 'PHONE_EXISTS', 'message', 'رقم الهاتف مستخدم لحساب آخر.');
        END IF;

        UPDATE public.roma_customers
        SET phone = v_phone,
            updated_at = NOW()
        WHERE id = v_customer_id;
    END IF;

    IF p_birth_date IS NOT NULL THEN
        UPDATE public.roma_customers
        SET birth_date = p_birth_date,
            updated_at = NOW()
        WHERE id = v_customer_id;
    END IF;

    SELECT to_jsonb(c) INTO v_customer FROM public.roma_customers c WHERE c.id = v_customer_id;
    RETURN jsonb_build_object('ok', true, 'customer', v_customer);
END;
$$;

REVOKE ALL ON FUNCTION public.complete_roma_customer_profile(TEXT, TEXT, DATE) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.complete_roma_customer_profile(TEXT, TEXT, DATE) TO anon, authenticated, service_role;

-- POS / Admin Privileged RPCs — STRICTLY REVOKED from anon & authenticated (service_role / roma-pos-api ONLY!)
REVOKE ALL ON FUNCTION public.reset_roma_customer_password(BIGINT, TEXT) FROM PUBLIC;
REVOKE ALL ON FUNCTION public.reset_roma_customer_password(BIGINT, TEXT) FROM anon, authenticated;
GRANT EXECUTE ON FUNCTION public.reset_roma_customer_password(BIGINT, TEXT) TO service_role;

REVOKE ALL ON FUNCTION public.award_loyalty_for_order(BIGINT, NUMERIC, BIGINT, INT, TEXT, BIGINT, JSONB, TEXT, TIMESTAMPTZ, TEXT, TEXT, BOOLEAN, INT, TEXT, NUMERIC) FROM PUBLIC;
REVOKE ALL ON FUNCTION public.award_loyalty_for_order(BIGINT, NUMERIC, BIGINT, INT, TEXT, BIGINT, JSONB, TEXT, TIMESTAMPTZ, TEXT, TEXT, BOOLEAN, INT, TEXT, NUMERIC) FROM anon, authenticated;
GRANT EXECUTE ON FUNCTION public.award_loyalty_for_order(BIGINT, NUMERIC, BIGINT, INT, TEXT, BIGINT, JSONB, TEXT, TIMESTAMPTZ, TEXT, TEXT, BOOLEAN, INT, TEXT, NUMERIC) TO service_role;

REVOKE ALL ON FUNCTION public.adjust_roma_customer_balance(BIGINT, INT, INT, TEXT, TEXT, NUMERIC) FROM PUBLIC;
REVOKE ALL ON FUNCTION public.adjust_roma_customer_balance(BIGINT, INT, INT, TEXT, TEXT, NUMERIC) FROM anon, authenticated;
GRANT EXECUTE ON FUNCTION public.adjust_roma_customer_balance(BIGINT, INT, INT, TEXT, TEXT, NUMERIC) TO service_role;

REVOKE ALL ON FUNCTION public.issue_birthday_rewards_today() FROM PUBLIC;
REVOKE ALL ON FUNCTION public.issue_birthday_rewards_today() FROM anon, authenticated;
GRANT EXECUTE ON FUNCTION public.issue_birthday_rewards_today() TO service_role;

-- ==============================================================================
-- 6. ZERO-TRUST ROW LEVEL SECURITY (RLS) — ZERO OPEN ANON POLICIES ON ALL TABLES!
-- ==============================================================================
ALTER TABLE public.roma_loyalty_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_customers ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_customer_auth ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_customer_sessions ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_customer_login_attempts ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_customer_rewards ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_loyalty_transactions ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_loyalty_notifications ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_customer_dismissed_notifs ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.roma_push_subscriptions ENABLE ROW LEVEL SECURITY;

-- Drop EVERY legacy anon/authenticated policy across all tables!
-- Public browsers holding the anon key in roma-club/dist CANNOT read or mutate ANY table directly.
DROP POLICY IF EXISTS "roma_loyalty_settings_select" ON public.roma_loyalty_settings;
DROP POLICY IF EXISTS "roma_loyalty_settings_update" ON public.roma_loyalty_settings;
DROP POLICY IF EXISTS "roma_customers_select" ON public.roma_customers;
DROP POLICY IF EXISTS "roma_customers_update" ON public.roma_customers;
DROP POLICY IF EXISTS "roma_customer_rewards_select" ON public.roma_customer_rewards;
DROP POLICY IF EXISTS "roma_customer_rewards_insert" ON public.roma_customer_rewards;
DROP POLICY IF EXISTS "roma_customer_rewards_update" ON public.roma_customer_rewards;
DROP POLICY IF EXISTS "roma_customer_rewards_delete" ON public.roma_customer_rewards;
DROP POLICY IF EXISTS "roma_loyalty_tx_select" ON public.roma_loyalty_transactions;
DROP POLICY IF EXISTS "roma_loyalty_tx_insert" ON public.roma_loyalty_transactions;
DROP POLICY IF EXISTS "roma_loyalty_notif_select" ON public.roma_loyalty_notifications;
DROP POLICY IF EXISTS "roma_loyalty_notif_insert" ON public.roma_loyalty_notifications;

-- ==============================================================================
-- 7. REALTIME PUBLICATION & INITIAL SEED
-- ==============================================================================
DO $$
BEGIN
    BEGIN ALTER PUBLICATION supabase_realtime ADD TABLE public.roma_sync_domains; EXCEPTION WHEN duplicate_object THEN NULL; END;
    BEGIN ALTER PUBLICATION supabase_realtime ADD TABLE public.roma_customers; EXCEPTION WHEN duplicate_object THEN NULL; END;
    BEGIN ALTER PUBLICATION supabase_realtime ADD TABLE public.roma_customer_rewards; EXCEPTION WHEN duplicate_object THEN NULL; END;
    BEGIN ALTER PUBLICATION supabase_realtime ADD TABLE public.roma_loyalty_notifications; EXCEPTION WHEN duplicate_object THEN NULL; END;
    BEGIN ALTER PUBLICATION supabase_realtime ADD TABLE public.roma_loyalty_settings; EXCEPTION WHEN duplicate_object THEN NULL; END;
END $$;

INSERT INTO public.roma_loyalty_settings (id)
VALUES (1)
ON CONFLICT (id) DO NOTHING;

NOTIFY pgrst, 'reload schema';
