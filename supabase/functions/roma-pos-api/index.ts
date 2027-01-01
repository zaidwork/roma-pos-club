// ROMA Cafe POS — Zero-Trust Authenticated Cloud Gateway Edge Function (v4.2.0)
// Authenticates every request with constant-time SHA-256 verification of x-roma-pos-secret
// so public browsers holding the Supabase anon key in roma-club/dist have ZERO access
// to customer lists, loyalty points/rewards, VIP discounts, push broadcasts, or POS sync data!
//
// Secrets required in Supabase Project Secrets:
//   ROMA_POS_API_SECRET, SUPABASE_URL, SUPABASE_SERVICE_ROLE_KEY,
//   VAPID_PUBLIC_KEY, VAPID_PRIVATE_KEY, VAPID_SUBJECT

import { createClient, SupabaseClient } from "https://esm.sh/@supabase/supabase-js@2.49.1";
import webpush from "npm:web-push@3.6.7";

const CORS_HEADERS: Record<string, string> = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type, x-roma-pos-secret",
  "Access-Control-Allow-Methods": "POST, OPTIONS",
};

const ALLOWED_SYNC_DOMAINS = new Set([
  "menu",
  "tables",
  "orders",
  "shifts",
  "expenses",
  "inventory",
  "debts",
  "audit_logs",
]);

function jsonRes(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { ...CORS_HEADERS, "Content-Type": "application/json" },
  });
}

async function constantTimeSecretMatch(provided: string, expected: string): Promise<boolean> {
  if (!provided || !expected) return false;
  const enc = new TextEncoder();
  const [h1, h2] = await Promise.all([
    crypto.subtle.digest("SHA-256", enc.encode(provided)),
    crypto.subtle.digest("SHA-256", enc.encode(expected)),
  ]);
  const a = new Uint8Array(h1);
  const b = new Uint8Array(h2);
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a[i] ^ b[i];
  return diff === 0;
}

function normalizeDigits(raw: string): string {
  return (raw ?? "")
    .replace(/[٠-٩]/g, (d) => String(d.charCodeAt(0) - 0x0660))
    .replace(/[۰-۹]/g, (d) => String(d.charCodeAt(0) - 0x06f0));
}

function normalizePhone(raw: string): string {
  let digits = normalizeDigits(raw).replace(/[^0-9]/g, "");
  if (digits.startsWith("00970") || digits.startsWith("00972")) {
    digits = "0" + digits.slice(5);
  } else if (digits.startsWith("970") || digits.startsWith("972")) {
    digits = "0" + digits.slice(3);
  }
  return digits;
}

function normalizeCardCode(raw: string): string {
  const cleaned = normalizeDigits((raw ?? "").trim()).toUpperCase();
  const m = cleaned.match(/(?:RM|قة|قـة|قل|ٌ’|ٌ'|ٌ‘|ٌ\/|ٌة|ق’|ق'|ق\/|R’|R'|Rة|قM|ٌM|لإ’|لإ'|لإ\/|لإة)[-_\s]?(\d{6,10})(?!\d)/i);
  if (m) return `RM-${m[1]}`;
  const digitsOnly = cleaned.replace(/\s+/g, "");
  if (/^\d{6,8}$/.test(digitsOnly) && !digitsOnly.startsWith("05")) {
    return `RM-${digitsOnly}`;
  }
  return "";
}

function sanitizeCustomerRow(c: Record<string, unknown> | null | undefined): Record<string, unknown> | null {
  if (!c) return null;
  return {
    ...c,
    phone: typeof c.phone === "string" ? c.phone : "",
    email: typeof c.email === "string" ? c.email : "",
  };
}

async function deliverWebPushInternal(
  admin: SupabaseClient,
  customerId: number | null,
  customerIds: number[] | null,
  title: string,
  body: string,
  tag: string
): Promise<number> {
  const vapidPublic = Deno.env.get("VAPID_PUBLIC_KEY") ?? "";
  const vapidPrivate = Deno.env.get("VAPID_PRIVATE_KEY") ?? "";
  const vapidSubject = Deno.env.get("VAPID_SUBJECT") ?? "mailto:zaidbashardaraghmeh@gmail.com";
  if (!vapidPublic || !vapidPrivate || !body.trim()) return 0;

  try {
    webpush.setVapidDetails(vapidSubject, vapidPublic, vapidPrivate);
    let q = admin.from("roma_push_subscriptions").select("id, customer_id, endpoint, p256dh, auth");
    if (Array.isArray(customerIds) && customerIds.length > 0) {
      q = q.in("customer_id", customerIds);
    } else if (typeof customerId === "number" && customerId > 0) {
      q = q.eq("customer_id", customerId);
    }

    const { data: subs } = await q;
    if (!subs || subs.length === 0) return 0;

    const payloadJson = JSON.stringify({
      title: title.trim().slice(0, 120),
      body: body.trim().slice(0, 500),
      url: "https://romaclub.netlify.app/",
      tag: tag.trim().slice(0, 48),
      icon: "/icon.png",
      badge: "/badge.png",
      timestamp: Date.now(),
    });

    let sent = 0;
    const staleIds: number[] = [];
    for (let i = 0; i < subs.length; i += 50) {
      const batch = subs.slice(i, i + 50);
      await Promise.all(
        batch.map(async (sub) => {
          try {
            await webpush.sendNotification(
              { endpoint: sub.endpoint, keys: { p256dh: sub.p256dh, auth: sub.auth } },
              payloadJson,
              { TTL: 86400 }
            );
            sent++;
          } catch (err: unknown) {
            const code = (err as { statusCode?: number })?.statusCode;
            if (code === 404 || code === 410) staleIds.push(sub.id);
          }
        })
      );
    }
    if (staleIds.length > 0) {
      await admin.from("roma_push_subscriptions").delete().in("id", staleIds);
    }
    return sent;
  } catch {
    return 0;
  }
}

Deno.serve(async (req: Request) => {
  if (req.method === "OPTIONS") return new Response("ok", { headers: CORS_HEADERS });
  if (req.method !== "POST") return jsonRes({ ok: false, error: "METHOD_NOT_ALLOWED" }, 405);

  try {
    const expectedSecret = Deno.env.get("ROMA_POS_API_SECRET") ?? "";
    const providedSecret = (req.headers.get("x-roma-pos-secret") ?? "").trim();

    if (!expectedSecret || !(await constantTimeSecretMatch(providedSecret, expectedSecret))) {
      return jsonRes({ ok: false, error: "UNAUTHORIZED_POS" }, 401);
    }

    const supabaseUrl = Deno.env.get("SUPABASE_URL") ?? "";
    const serviceKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY") ?? "";
    if (!supabaseUrl || !serviceKey) {
      return jsonRes({ ok: false, error: "SERVER_MISCONFIGURED" }, 500);
    }

    const admin = createClient(supabaseUrl, serviceKey, {
      auth: { persistSession: false, autoRefreshToken: false },
    });

    const body = await req.json();
    const action = String(body?.action ?? "").trim();

    switch (action) {
      // ── HEALTH / AUTH VERIFY ───────────────────────────────────────────
      case "ping": {
        return jsonRes({ ok: true, service: "roma-pos-api", version: "4.4.3" });
      }

      // ── HYPER-FAST SINGLE-ROUNDTRIP LASER SCAN LOOKUP ──────────────────
      case "scan_fast": {
        const rawQuery = String(body?.query ?? "").trim();
        if (!rawQuery) return jsonRes({ ok: true, found: false });

        const cardCode = normalizeCardCode(rawQuery);
        const phone = normalizePhone(rawQuery);

        // Fetch loyalty settings in parallel with customer lookup (1 roundtrip total!)
        const settingsPromise = admin.from("roma_loyalty_settings").select("*").eq("id", 1).maybeSingle();

        let customer: Record<string, unknown> | null = null;
        if (cardCode) {
          const { data } = await admin.from("roma_customers").select("*").eq("card_code", cardCode).limit(1).maybeSingle();
          customer = data;
        }
        if (!customer && phone.length >= 8) {
          const { data } = await admin.from("roma_customers").select("*").eq("phone", phone).limit(1).maybeSingle();
          customer = data;
        }
        if (!customer) {
          const safeLike = rawQuery.replace(/[%_,().\\]/g, "");
          if (safeLike.length > 0) {
            const { data } = await admin
              .from("roma_customers")
              .select("*")
              .or(`full_name.ilike.%${safeLike}%,phone.ilike.%${safeLike}%,email.ilike.%${safeLike}%,card_code.ilike.%${safeLike}%`)
              .limit(1);
            customer = data?.[0] ?? null;
          }
        }

        const { data: settings } = await settingsPromise;
        if (!customer) {
          return jsonRes({ ok: true, found: false, settings });
        }

        const nowIso = new Date().toISOString();
        const { data: rewards } = await admin
          .from("roma_customer_rewards")
          .select("*")
          .eq("customer_id", customer.id)
          .eq("status", "Available")
          .or(`expires_at.is.null,expires_at.gt.${nowIso}`)
          .order("created_at", { ascending: false })
          .limit(30);

        return jsonRes({
          ok: true,
          found: true,
          customer: sanitizeCustomerRow(customer),
          settings,
          rewards: rewards ?? [],
        });
      }

      // ── SINGLE-ROUNDTRIP CRM DASHBOARD / CACHE WARMUP ──────────────────
      case "crm_snapshot": {
        const limitNotifs = Math.min(100, Math.max(10, Number(body?.notif_limit ?? 50)));
        const [custRes, setRes, notifRes] = await Promise.all([
          admin
            .from("roma_customers")
            .select("*")
            .order("last_visit_at", { ascending: false, nullsFirst: false })
            .order("created_at", { ascending: false })
            .limit(2500),
          admin.from("roma_loyalty_settings").select("*").eq("id", 1).maybeSingle(),
          admin.from("roma_loyalty_notifications").select("*").order("created_at", { ascending: false }).limit(limitNotifs),
        ]);

        return jsonRes({
          ok: true,
          customers: (custRes.data ?? []).map((c) => sanitizeCustomerRow(c as Record<string, unknown>)),
          settings: setRes.data ?? null,
          notifications: notifRes.data ?? [],
        });
      }

      // ── FULL CUSTOMER PROFILE DETAIL ───────────────────────────────────
      case "customer_detail": {
        const customerId = Number(body?.customer_id ?? 0);
        if (customerId <= 0) return jsonRes({ ok: false, error: "INVALID_CUSTOMER_ID" }, 400);

        const nowIso = new Date().toISOString();
        await admin
          .from("roma_customer_rewards")
          .update({ status: "Expired" })
          .eq("customer_id", customerId)
          .eq("status", "Available")
          .lte("expires_at", nowIso);

        const [custRes, setRes, rewRes, txRes] = await Promise.all([
          admin.from("roma_customers").select("*").eq("id", customerId).maybeSingle(),
          admin.from("roma_loyalty_settings").select("*").eq("id", 1).maybeSingle(),
          admin.from("roma_customer_rewards").select("*").eq("customer_id", customerId).order("created_at", { ascending: false }).limit(50),
          admin.from("roma_loyalty_transactions").select("*").eq("customer_id", customerId).order("created_at", { ascending: false }).limit(60),
        ]);

        if (!custRes.data) return jsonRes({ ok: true, found: false });
        return jsonRes({
          ok: true,
          found: true,
          customer: sanitizeCustomerRow(custRes.data as Record<string, unknown>),
          settings: setRes.data ?? null,
          rewards: rewRes.data ?? [],
          transactions: txRes.data ?? [],
        });
      }

      case "get_settings": {
        const { data } = await admin.from("roma_loyalty_settings").select("*").eq("id", 1).maybeSingle();
        return jsonRes({ ok: true, settings: data ?? null });
      }

      case "save_settings": {
        const s = body?.settings ?? {};
        const mode = ["Points", "Stamps", "Both"].includes(s.mode) ? s.mode : "Points";
        const allowedRewardTypes = ["FreeDrink", "PercentDiscount", "FixedDiscount", "CustomGift", "WalletCredit"];
        const autoRewardType = allowedRewardTypes.includes(s.auto_reward_type) ? s.auto_reward_type : "FreeDrink";
        const welcomeRewardType = allowedRewardTypes.includes(s.welcome_reward_type) ? s.welcome_reward_type : "FreeDrink";
        const birthdayRewardType = ["FreeDrink", "PercentDiscount", "FixedDiscount", "CustomGift"].includes(s.birthday_reward_type)
          ? s.birthday_reward_type
          : "FreeDrink";

        const { error } = await admin
          .from("roma_loyalty_settings")
          .update({
            mode,
            currency_unit: Math.max(0.1, Number(s.currency_unit ?? 1)),
            points_per_currency: Math.max(0, Number(s.points_per_currency ?? 1)),
            points_target: Math.max(1, Math.trunc(Number(s.points_target ?? 100))),
            stamp_min_order: Math.max(0, Number(s.stamp_min_order ?? 10)),
            stamps_target: Math.max(1, Math.trunc(Number(s.stamps_target ?? 7))),
            auto_reward_enabled: s.auto_reward_enabled !== false,
            auto_reward_type: autoRewardType,
            auto_reward_value: Math.max(0, Number(s.auto_reward_value ?? 15)),
            auto_reward_title: String(s.auto_reward_title ?? "").trim().slice(0, 120),
            point_value_ils: Math.max(0, Math.round(Number(s.point_value_ils ?? 0.5) * 10000) / 10000),
            wallet_conversion_mode: s.wallet_conversion_mode === "OnGoal" ? "OnGoal" : "Instant",
            welcome_reward_enabled: s.welcome_reward_enabled === true,
            welcome_reward_type: welcomeRewardType,
            welcome_reward_value: Math.max(0, Number(s.welcome_reward_value ?? 5)),
            welcome_reward_title: String(s.welcome_reward_title ?? "اسبريسو وسط مجاناً (هدية الترحيب)").trim().slice(0, 120),
            welcome_reward_expiry_days: Math.max(0, Math.trunc(Number(s.welcome_reward_expiry_days ?? 30))),
            tiers_enabled: s.tiers_enabled !== false,
            tier_silver_visits: Math.max(1, Math.trunc(Number(s.tier_silver_visits ?? 8))),
            tier_silver_spent: Math.max(0, Number(s.tier_silver_spent ?? 200)),
            tier_gold_visits: Math.max(1, Math.trunc(Number(s.tier_gold_visits ?? 20))),
            tier_gold_spent: Math.max(0, Number(s.tier_gold_spent ?? 600)),
            tier_vip_visits: Math.max(1, Math.trunc(Number(s.tier_vip_visits ?? 40))),
            tier_vip_spent: Math.max(0, Number(s.tier_vip_spent ?? 1500)),
            birthday_reward_enabled: Boolean(s.birthday_reward_enabled),
            birthday_reward_type: birthdayRewardType,
            birthday_reward_value: Math.max(0, Number(s.birthday_reward_value ?? 20)),
            birthday_reward_title: String(s.birthday_reward_title ?? "").trim().slice(0, 120),
            inactivity_reminder_days: Math.max(1, Math.trunc(Number(s.inactivity_reminder_days ?? 14))),
            inactivity_reminder_message: String(s.inactivity_reminder_message ?? "").trim().slice(0, 400),
          })
          .eq("id", 1);

        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes({ ok: true });
      }

      case "delete_customer": {
        const customerId = Number(body?.customer_id ?? 0);
        if (customerId <= 0) return jsonRes({ ok: false, error: "INVALID_CUSTOMER_ID" }, 400);
        const { data: existing } = await admin
          .from("roma_customers")
          .select("auth_user_id")
          .eq("id", customerId)
          .maybeSingle();
        const { error } = await admin.from("roma_customers").delete().eq("id", customerId);
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        if (existing?.auth_user_id) {
          await admin.auth.admin.deleteUser(String(existing.auth_user_id)).catch(() => {});
        }
        return jsonRes({ ok: true });
      }

      case "update_customer_tier": {
        const customerId = Number(body?.customer_id ?? 0);
        const requested = String(body?.tier ?? "Auto").trim();
        if (customerId <= 0 || !["Auto", "Bronze", "Silver", "Gold", "VIP"].includes(requested)) {
          return jsonRes({ ok: false, error: "INVALID_TIER" }, 400);
        }

        let nextTier = requested;
        let tierLocked = true;

        if (requested === "Auto") {
          tierLocked = false;
          const [{ data: cust }, { data: st }] = await Promise.all([
            admin.from("roma_customers").select("total_visits, total_spent").eq("id", customerId).maybeSingle(),
            admin.from("roma_loyalty_settings").select("*").eq("id", 1).maybeSingle(),
          ]);
          if (!cust) return jsonRes({ ok: false, error: "NOT_FOUND" }, 404);
          const visits = Number(cust.total_visits ?? 0);
          const spent = Number(cust.total_spent ?? 0);
          if (spent >= Number(st?.tier_vip_spent ?? 1500) || visits >= Number(st?.tier_vip_visits ?? 40)) {
            nextTier = "VIP";
          } else if (spent >= Number(st?.tier_gold_spent ?? 600) || visits >= Number(st?.tier_gold_visits ?? 20)) {
            nextTier = "Gold";
          } else if (spent >= Number(st?.tier_silver_spent ?? 200) || visits >= Number(st?.tier_silver_visits ?? 8)) {
            nextTier = "Silver";
          } else {
            nextTier = "Bronze";
          }
        }

        const { error } = await admin
          .from("roma_customers")
          .update({ tier: nextTier, tier_locked: tierLocked })
          .eq("id", customerId);
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes({ ok: true, tier: nextTier, tier_locked: tierLocked });
      }

      case "update_customer_profile": {
        const customerId = Number(body?.customer_id ?? 0);
        const fullName = String(body?.full_name ?? "").trim();
        const rawPhone = String(body?.phone ?? "").trim();
        const phone = rawPhone ? normalizePhone(rawPhone) : "";
        const birthDate = body?.birth_date ? String(body.birth_date).trim() : null;
        if (customerId <= 0 || fullName.length < 2) {
          return jsonRes({ ok: false, error: "INVALID_PROFILE" }, 400);
        }

        const { data: existingCust } = await admin
          .from("roma_customers")
          .select("auth_user_id")
          .eq("id", customerId)
          .maybeSingle();
        const isOAuthUser = Boolean(existingCust?.auth_user_id);

        if ((!phone && !isOAuthUser) || (phone && phone.length < 8)) {
          return jsonRes({ ok: false, error: "INVALID_PROFILE" }, 400);
        }

        const patch: Record<string, unknown> = {
          full_name: fullName.slice(0, 80),
          phone: phone || null,
          birth_date: birthDate || null,
        };

        if (body?.auto_discount_type !== undefined && body?.auto_discount_type !== null) {
          const dType = ["None", "Percent", "Fixed"].includes(body.auto_discount_type) ? body.auto_discount_type : "None";
          let dVal = dType === "None" ? 0 : Math.max(0, Number(body.auto_discount_value ?? 0));
          if (dType === "Percent" && dVal > 100) dVal = 100;
          patch.auto_discount_type = dType;
          patch.auto_discount_value = Math.round(dVal * 100) / 100;
        }

        const { error } = await admin.from("roma_customers").update(patch).eq("id", customerId);
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes({ ok: true });
      }

      case "update_auto_discount": {
        const customerId = Number(body?.customer_id ?? 0);
        if (customerId <= 0) return jsonRes({ ok: false, error: "INVALID_CUSTOMER_ID" }, 400);
        const dType = ["None", "Percent", "Fixed"].includes(body?.discount_type) ? body.discount_type : "None";
        let dVal = dType === "None" ? 0 : Math.max(0, Number(body?.discount_value ?? 0));
        if (dType === "Percent" && dVal > 100) dVal = 100;

        const { error } = await admin
          .from("roma_customers")
          .update({
            auto_discount_type: dType,
            auto_discount_value: Math.round(dVal * 100) / 100,
          })
          .eq("id", customerId);

        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes({ ok: true });
      }

      case "reset_password": {
        const { data, error } = await admin.rpc("reset_roma_customer_password", {
          p_customer_id: Number(body?.customer_id ?? 0),
          p_new_password: String(body?.new_password ?? ""),
        });
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes(data ?? { ok: false });
      }

      case "adjust_balance": {
        const { data, error } = await admin.rpc("adjust_roma_customer_balance", {
          p_customer_id: Number(body?.customer_id ?? 0),
          p_points_delta: Math.trunc(Number(body?.points_delta ?? 0)),
          p_stamps_delta: Math.trunc(Number(body?.stamps_delta ?? 0)),
          p_notes: String(body?.notes ?? "تعديل يدوي من الإدارة"),
          p_admin_name: String(body?.admin_name ?? "مدير النظام"),
          p_wallet_delta: Math.round(Number(body?.wallet_delta ?? 0) * 100) / 100,
        });
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes(data ?? { ok: false });
      }

      case "grant_reward": {
        const customerId = Number(body?.customer_id ?? 0);
        const title = String(body?.title ?? "").trim();
        if (customerId <= 0 || !title) return jsonRes({ ok: false, error: "INVALID_REWARD" }, 400);

        const { error } = await admin.from("roma_customer_rewards").insert({
          customer_id: customerId,
          title: title.slice(0, 120),
          reward_type: String(body?.reward_type ?? "FreeDrink"),
          reward_value: Math.max(0, Number(body?.reward_value ?? 0)),
          source: "Manual",
          notes: String(body?.notes ?? "").trim().slice(0, 300),
          status: "Available",
          expires_at: body?.expires_at ?? null,
          created_by: String(body?.admin_name ?? "مدير النظام").trim().slice(0, 60),
        });
        if (error) return jsonRes({ ok: false, error: error.message }, 400);

        let pushSent = 0;
        if (body?.send_push !== false) {
          const nTitle = "لديك هدية جديدة في ROMA Cafe!";
          const nBody = `تم إضافة هدية خاصة على كرتك: ${title}. أبرز كرتك للكاشير للاستمتاع بها!`;
          await admin.from("roma_loyalty_notifications").insert({
            customer_id: customerId,
            title: nTitle,
            body: nBody,
            notif_type: "Reward",
          });
          pushSent = await deliverWebPushInternal(admin, customerId, null, nTitle, nBody, "reward");
        }
        return jsonRes({ ok: true, push_sent: pushSent });
      }

      case "update_reward_status": {
        const rewardId = Number(body?.reward_id ?? 0);
        const status = String(body?.status ?? "").trim();
        if (rewardId <= 0 || !["Available", "Redeemed", "Expired", "Revoked"].includes(status)) {
          return jsonRes({ ok: false, error: "INVALID_STATUS" }, 400);
        }
        const { error } = await admin.from("roma_customer_rewards").update({ status }).eq("id", rewardId);
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes({ ok: true });
      }

      case "delete_reward": {
        const rewardId = Number(body?.reward_id ?? 0);
        if (rewardId <= 0) return jsonRes({ ok: false, error: "INVALID_REWARD_ID" }, 400);
        const { error } = await admin.from("roma_customer_rewards").delete().eq("id", rewardId);
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes({ ok: true });
      }

      case "award_order": {
        const pointsSpent = Math.max(0, Math.trunc(Number(body?.points_spent ?? 0)));
        const walletSpent = Math.max(0, Math.round(Number(body?.wallet_spent ?? 0) * 100) / 100);
        const redeemedItemName = body?.redeemed_item_name ? String(body.redeemed_item_name).trim().slice(0, 120) : null;
        const { data, error } = await admin.rpc("award_loyalty_for_order", {
          p_customer_id: Number(body?.customer_id ?? 0),
          p_order_total: Math.max(0, Number(body?.order_total ?? 0)),
          p_order_id: body?.order_id ? Number(body.order_id) : null,
          p_table_number: Math.trunc(Number(body?.table_number ?? 0)),
          p_cashier_name: String(body?.cashier_name ?? "كاشير"),
          p_redeemed_reward_id: body?.redeemed_reward_id ? Number(body.redeemed_reward_id) : null,
          p_items_json: Array.isArray(body?.items_json) ? body.items_json : [],
          p_items_summary: String(body?.items_summary ?? ""),
          p_scanned_at: body?.scanned_at ?? null,
          p_visit_note: body?.visit_note ?? null,
          p_idempotency_key: body?.idempotency_key ? String(body.idempotency_key).trim().slice(0, 120) : null,
          p_redeem_only: Boolean(body?.redeem_only),
          p_points_spent: pointsSpent,
          p_redeemed_item_name: redeemedItemName,
          p_wallet_spent: walletSpent,
        });
        if (error) return jsonRes({ ok: false, error: error.message }, 400);

        if (data?.ok && !data?.duplicate && (!data?.redeem_only || pointsSpent > 0 || walletSpent > 0) && data?.notification_body) {
          await deliverWebPushInternal(
            admin,
            Number(body?.customer_id ?? 0),
            null,
            String(data.notification_title ?? "ROMA Cafe"),
            String(data.notification_body),
            Number(data?.wallet_credited ?? 0) > 0 || walletSpent > 0
              ? "loyalty-wallet"
              : (pointsSpent > 0 ? "loyalty-redeem" : "loyalty-earn")
          );
        } else if (data?.ok && !data?.duplicate && data?.redeem_only && (pointsSpent > 0 || walletSpent > 0)) {
          const msgParts: string[] = [];
          if (walletSpent > 0) {
            msgParts.push(`تم خصم ${walletSpent.toFixed(2)} ₪ من محفظتك (المتبقي: ${Number(data.new_wallet_balance ?? 0).toFixed(2)} ₪)`);
          }
          if (pointsSpent > 0) {
            msgParts.push(`تم خصم ${pointsSpent} نقطة مقابل ${redeemedItemName || "منتج مجاني"} (رصيدك: ${data.new_points ?? 0} نقطة)`);
          }
          await deliverWebPushInternal(
            admin,
            Number(body?.customer_id ?? 0),
            null,
            walletSpent > 0 ? "💳 تم الخصم من محفظة ROMA Club" : "🎁 تم استبدال نقاطك في ROMA Cafe",
            msgParts.join(" • "),
            walletSpent > 0 ? "loyalty-wallet" : "loyalty-redeem"
          );
        }
        return jsonRes(data ?? { ok: false });
      }

      case "send_notification": {
        const title = String(body?.title ?? "").trim().slice(0, 120);
        const msgBody = String(body?.body ?? "").trim().slice(0, 500);
        const notifType = String(body?.notif_type ?? "Offer").trim().slice(0, 32);
        if (!title || !msgBody) return jsonRes({ ok: false, error: "MISSING_CONTENT" }, 400);

        if (Array.isArray(body?.customer_ids) && body.customer_ids.length > 0) {
          const uniqueIds = Array.from(
            new Set(
              body.customer_ids
                .map((v: unknown) => Math.trunc(Number(v)))
                .filter((n: number) => Number.isFinite(n) && n > 0)
            )
          ).slice(0, 2500);

          if (uniqueIds.length === 0) return jsonRes({ ok: false, error: "INVALID_RECIPIENTS" }, 400);

          for (let i = 0; i < uniqueIds.length; i += 200) {
            const batch = uniqueIds.slice(i, i + 200).map((cid) => ({
              customer_id: cid,
              title,
              body: msgBody,
              notif_type: notifType,
            }));
            const { error } = await admin.from("roma_loyalty_notifications").insert(batch);
            if (error) return jsonRes({ ok: false, error: error.message }, 400);
          }

          const sent = await deliverWebPushInternal(admin, null, uniqueIds, title, msgBody, notifType.toLowerCase());
          return jsonRes({ ok: true, push_sent: sent, recipients_count: uniqueIds.length });
        }

        const customerId = body?.customer_id ? Number(body.customer_id) : null;
        const { error } = await admin.from("roma_loyalty_notifications").insert({
          customer_id: customerId,
          title,
          body: msgBody,
          notif_type: notifType,
        });
        if (error) return jsonRes({ ok: false, error: error.message }, 400);

        const sent = await deliverWebPushInternal(admin, customerId, null, title, msgBody, notifType.toLowerCase());
        return jsonRes({ ok: true, push_sent: sent, recipients_count: customerId ? 1 : 0 });
      }

      case "delete_notification": {
        const notificationId = Number(body?.notification_id ?? 0);
        if (notificationId <= 0) return jsonRes({ ok: false, error: "INVALID_NOTIFICATION_ID" }, 400);
        const { error } = await admin.from("roma_loyalty_notifications").delete().eq("id", notificationId);
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes({ ok: true });
      }

      case "clear_notifications": {
        const { error } = await admin.from("roma_loyalty_notifications").delete().gt("id", 0);
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes({ ok: true });
      }

      case "run_reminders": {
        let birthdayCount = 0;
        let inactiveCount = 0;

        const { data: bdayData } = await admin.rpc("issue_birthday_rewards_today", {});
        const issued = Array.isArray(bdayData?.issued) ? bdayData.issued : [];
        for (const item of issued) {
          birthdayCount++;
          await deliverWebPushInternal(
            admin,
            Number(item.customer_id),
            null,
            String(item.title ?? "عيد ميلاد سعيد!"),
            String(item.body ?? ""),
            "birthday"
          );
        }

        if (body?.send_inactivity === true) {
          const [{ data: settings }, { data: customers }] = await Promise.all([
            admin.from("roma_loyalty_settings").select("*").eq("id", 1).maybeSingle(),
            admin.from("roma_customers").select("id, last_visit_at, created_at, is_active").eq("is_active", true).limit(2500),
          ]);
          const days = Math.max(1, Number(settings?.inactivity_reminder_days ?? 14));
          const cutoffMs = Date.now() - days * 86400 * 1000;
          const inactiveIds = (customers ?? [])
            .filter((c) => {
              const ref = c.last_visit_at || c.created_at;
              return ref ? new Date(ref).getTime() < cutoffMs : false;
            })
            .map((c) => Number(c.id));

          if (inactiveIds.length > 0) {
            const title = "اشتقنالك في ROMA Cafe!";
            const msgBody = String(settings?.inactivity_reminder_message ?? "").trim() || "اشتقنالك في ROMA Cafe! تفضل زورنا اليوم.";
            await admin.from("roma_loyalty_notifications").insert(
              inactiveIds.map((cid) => ({
                customer_id: cid,
                title,
                body: msgBody,
                notif_type: "Reminder",
              }))
            );
            await deliverWebPushInternal(admin, null, inactiveIds, title, msgBody, "reminder");
            inactiveCount = inactiveIds.length;
          }
        }

        return jsonRes({ ok: true, birthday_count: birthdayCount, inactive_count: inactiveCount });
      }

      // ── UNIFIED MULTI-PC POS CLOUD SYNC (ZERO-TRUST PROTECTED!) ────────
      case "sync_meta": {
        const { data, error } = await admin
          .from("roma_sync_domains")
          .select("domain, revision, updated_by_device");
        if (error) return jsonRes({ ok: false, error: error.message }, 500);
        return jsonRes({ ok: true, domains: data ?? [] });
      }

      case "sync_fetch": {
        const domain = String(body?.domain ?? "").trim();
        if (!ALLOWED_SYNC_DOMAINS.has(domain)) {
          return jsonRes({ ok: false, error: "FORBIDDEN_DOMAIN" }, 403);
        }
        const { data, error } = await admin
          .from("roma_sync_domains")
          .select("revision, payload")
          .eq("domain", domain)
          .maybeSingle();
        if (error) return jsonRes({ ok: false, error: error.message }, 500);
        if (!data) return jsonRes({ ok: true, found: false });
        return jsonRes({ ok: true, found: true, revision: data.revision, payload: data.payload });
      }

      case "sync_push": {
        const domain = String(body?.domain ?? "").trim();
        if (!ALLOWED_SYNC_DOMAINS.has(domain)) {
          return jsonRes({ ok: false, error: "FORBIDDEN_DOMAIN" }, 403);
        }
        const { data, error } = await admin.rpc("push_pos_domain", {
          p_domain: domain,
          p_expected_rev: Math.trunc(Number(body?.expected_rev ?? 0)),
          p_device_id: String(body?.device_id ?? "pos"),
          p_payload: body?.payload ?? {},
        });
        if (error) return jsonRes({ ok: false, error: error.message }, 400);
        return jsonRes(data ?? { ok: false });
      }

      default:
        return jsonRes({ ok: false, error: "UNKNOWN_ACTION" }, 400);
    }
  } catch (err: unknown) {
    const msg = err instanceof Error ? err.message : String(err);
    return jsonRes({ ok: false, error: msg }, 500);
  }
});
