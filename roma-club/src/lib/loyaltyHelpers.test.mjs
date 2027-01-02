import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import {
  ROMA_CLUB_URL,
  normalizePhone,
  validateRegistrationForm,
  computeProgress,
  formatRewardBadge,
  urlBase64ToUint8Array,
  filterNotificationsSinceJoin,
  countUnreadNotifications,
  formatRelativeTimeAr,
  isRewardAvailable,
  formatEarnRuleSummaryAr,
  formatTxTypeAr,
  computeTierProgress,
  formatExactDateTimeAr,
  isEmbeddedWebView,
  detectIosPushEnv,
} from './loyaltyHelpers.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const pwaRoot = path.resolve(__dirname, '../..');
const repoRoot = path.resolve(pwaRoot, '..');

test('normalizePhone handles Arabic digits and Palestine/Israel country codes', () => {
  assert.equal(normalizePhone('٠٥٩٩ ١٢٣ ٤٥٦'), '0599123456');
  assert.equal(normalizePhone('+970-599-123-456'), '0599123456');
  assert.equal(normalizePhone('+972599123456'), '0599123456');
});

test('validateRegistrationForm requires password confirmation twice and allows optional birthDate', () => {
  const mismatch = validateRegistrationForm({
    fullName: 'زيد بشار',
    phone: '0599123456',
    password: 'secret1',
    confirmPassword: 'secret2',
    birthDate: '',
  });
  assert.equal(mismatch.ok, false);

  const validNoBirth = validateRegistrationForm({
    fullName: 'زيد بشار',
    phone: '٠٥٩٩١٢٣٤٥٦',
    password: 'secret1',
    confirmPassword: 'secret1',
    birthDate: '',
  });
  assert.equal(validNoBirth.ok, true);
  assert.equal(validNoBirth.payload.phone, '0599123456');
  assert.equal(validNoBirth.payload.birthDate, null);

  const validWithBirth = validateRegistrationForm({
    fullName: 'زيد بشار',
    phone: '0599123456',
    password: 'secret1',
    confirmPassword: 'secret1',
    birthDate: '1999-04-15',
  });
  assert.equal(validWithBirth.ok, true);
  assert.equal(validWithBirth.payload.birthDate, '1999-04-15');
});

test('computeProgress respects Admin-configured mode (Points, Stamps, Both)', () => {
  const p = computeProgress({ points: 65, stamps: 4 }, { mode: 'Both', points_target: 100, stamps_target: 7 });
  assert.equal(p.showPoints, true);
  assert.equal(p.showStamps, true);
  assert.equal(p.pointsPercent, 65);
  assert.equal(p.pointsRemaining, 35);
  assert.equal(p.stampsRemaining, 3);

  const stampsOnly = computeProgress({ points: 65, stamps: 7 }, { mode: 'Stamps', points_target: 100, stamps_target: 7 });
  assert.equal(stampsOnly.showPoints, false);
  assert.equal(stampsOnly.showStamps, true);
  assert.equal(stampsOnly.stampsPercent, 100);
});

test('formatRewardBadge and urlBase64ToUint8Array produce expected outputs', () => {
  assert.match(formatRewardBadge({ reward_type: 'PercentDiscount', reward_value: 20 }), /20%/);
  assert.match(formatRewardBadge({ reward_type: 'FreeDrink', reward_value: 15 }), /15/);
  const bytes = urlBase64ToUint8Array('AQID');
  assert.deepEqual(Array.from(bytes), [1, 2, 3]);
});

test('filterNotificationsSinceJoin excludes old broadcasts sent before customer registered', () => {
  const joinedAt = '2026-12-21T10:00:00.000Z';
  const notifications = [
    { id: 1, customer_id: null, title: 'عرض قديم قبل أسبوع', created_at: '2026-12-14T10:00:00.000Z', is_read: false },
    { id: 2, customer_id: 42, title: 'أهلاً بك في ROMA Club', created_at: '2026-12-21T10:00:00.000Z', is_read: false },
    { id: 3, customer_id: null, title: 'عرض جديد بعد التسجيل', created_at: '2026-12-21T12:00:00.000Z', is_read: false },
  ];

  const visible = filterNotificationsSinceJoin(notifications, joinedAt);
  assert.deepEqual(visible.map((n) => n.id), [2, 3]);
});

test('countUnreadNotifications tracks both personal and post-join broadcast offers accurately', () => {
  const notifications = [
    { id: 2, customer_id: 42, created_at: '2026-12-21T10:00:00.000Z', is_read: false },
    { id: 3, customer_id: null, created_at: '2026-12-21T12:00:00.000Z', is_read: false },
  ];

  assert.equal(countUnreadNotifications(notifications, null), 2);
  assert.equal(countUnreadNotifications(notifications, '2026-12-21T11:00:00.000Z'), 1);
  assert.equal(countUnreadNotifications(notifications, '2026-12-21T12:05:00.000Z'), 0);
});

test('formatRelativeTimeAr returns clean Arabic relative labels', () => {
  const now = Date.parse('2026-12-21T12:00:00.000Z');
  assert.equal(formatRelativeTimeAr('2026-12-21T11:59:40.000Z', now), 'الآن');
  assert.match(formatRelativeTimeAr('2026-12-21T11:55:00.000Z', now), /دقائق/);
  assert.match(formatRelativeTimeAr('2026-12-21T10:00:00.000Z', now), /ساعتين|ساعات/);
});

test('production URL, Open Graph share card, compressed assets, and free-tier guards are properly configured', () => {
  assert.equal(ROMA_CLUB_URL, 'https://romaclub.netlify.app');

  const html = fs.readFileSync(path.join(pwaRoot, 'index.html'), 'utf8');
  assert.match(html, /https:\/\/romaclub\.netlify\.app\/og-card\.png/);
  assert.match(html, /property="og:title"/);
  assert.match(html, /property="og:description"/);
  assert.match(html, /property="og:url"\s+content="https:\/\/romaclub\.netlify\.app\/?"/);
  assert.match(html, /name="twitter:card"\s+content="summary_large_image"/);
  assert.doesNotMatch(html, /user-scalable=no/);

  const ogCardPath = path.join(pwaRoot, 'public', 'og-card.png');
  assert.equal(fs.existsSync(ogCardPath), true, 'og-card.png must exist for WhatsApp/Social preview');
  assert.ok(fs.statSync(ogCardPath).size < 250 * 1024, 'og-card.png should be optimized (<250KB)');
  assert.ok(fs.statSync(path.join(pwaRoot, 'public', 'icon.png')).size < 120 * 1024, 'icon.png should be optimized (<120KB)');
  assert.ok(fs.statSync(path.join(pwaRoot, 'public', 'logo.png')).size < 120 * 1024, 'logo.png should be optimized (<120KB)');

  // App.jsx must NOT unconditionally poll every 20s (protects Supabase Free Egress & CPU)
  const appSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'App.jsx'), 'utf8');
  assert.doesNotMatch(appSrc, /setInterval\(\(\) => loadPortal\(token, true\), 20000\)/);

  // SQL schema must filter broadcast notifications by customer created_at
  const schemaSql = fs.readFileSync(path.join(repoRoot, 'supabase_schema.sql'), 'utf8');
  assert.match(schemaSql, /(?:nl\.)?customer_id IS NULL AND (?:nl\.)?created_at >= v_customer_created_at/);
});

test('isRewardAvailable rejects expired rewards even when status is still Available', () => {
  const now = Date.parse('2026-12-23T00:00:00.000Z');
  assert.equal(isRewardAvailable({ status: 'Available', expires_at: null }, now), true);
  assert.equal(isRewardAvailable({ status: 'Available', expires_at: '2026-12-24T00:00:00.000Z' }, now), true);
  assert.equal(isRewardAvailable({ status: 'Available', expires_at: '2026-12-22T23:59:59.000Z' }, now), false);
  assert.equal(isRewardAvailable({ status: 'Available', expires_at: '2026-12-23T00:00:00.000Z' }, now), false);
  assert.equal(isRewardAvailable({ status: 'Redeemed', expires_at: '2026-12-30T00:00:00.000Z' }, now), false);
  assert.equal(isRewardAvailable({ status: 'Expired', expires_at: null }, now), false);
});

test('PWA logout unsubscribes Web Push, guards portal fetches, supports multi-device push, and caches /index.html properly', () => {
  const appSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'App.jsx'), 'utf8');
  assert.match(appSrc, /AbortController/, 'App.jsx must abort stale loadPortal requests');
  assert.match(appSrc, /unsubscribe\s*\(/, 'handleLogout must unsubscribe Web Push on the device');
  assert.match(appSrc, /setActiveTab\(\s*'card'\s*\)/, 'handleLogout must reset activeTab to card');

  const supabaseSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'lib', 'supabase.js'), 'utf8');
  assert.match(supabaseSrc, /p_endpoint/, 'logoutCustomer must send p_endpoint to backend');

  const schemaSql = fs.readFileSync(path.join(repoRoot, 'supabase_schema.sql'), 'utf8');
  assert.match(schemaSql, /logout_roma_customer\([^)]*p_endpoint/, 'logout_roma_customer SQL RPC must accept p_endpoint');

  const pushBannerSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'components', 'PushBanner.jsx'), 'utf8');
  assert.doesNotMatch(pushBannerSrc, /if\s*\(\s*initialSubscribed\s*\)\s*\{\s*setSubscribed\(true\)/, 'PushBanner must not lock out 2nd devices via global initialSubscribed');

  const swSrc = fs.readFileSync(path.join(pwaRoot, 'public', 'sw.js'), 'utf8');
  assert.match(swSrc, /roma-club-v4\.10/, 'sw.js cache name must be bumped');
  assert.match(swSrc, /put\(\s*'\/index\.html'/, 'sw.js must keep /index.html cache in sync with /');

  const edgeSrc = fs.readFileSync(path.join(repoRoot, 'supabase', 'functions', 'roma-pos-api', 'index.ts'), 'utf8');
  assert.match(edgeSrc, /\[%_,\(\)\.\\\]|\[%,\(\)\._\\\]|replace\(\/\[/, 'roma-pos-api must sanitize PostgREST .or() filter chars');
});

test('brand icons and transparent notification badge are properly configured for ROMA Club', () => {
  for (const rel of ['icon.png', 'icon-192.png', 'logo.png', 'badge.png']) {
    assert.equal(fs.existsSync(path.join(pwaRoot, 'public', rel)), true, `Missing public/${rel}`);
  }
  const swSrc = fs.readFileSync(path.join(pwaRoot, 'public', 'sw.js'), 'utf8');
  assert.match(swSrc, /roma-club-v4\.10/);
  assert.match(swSrc, /\/badge\.png/);

  const manifestSrc = JSON.parse(fs.readFileSync(path.join(pwaRoot, 'public', 'manifest.json'), 'utf8'));
  const srcs = manifestSrc.icons.map((i) => i.src);
  assert.ok(srcs.includes('/icon-192.png'), 'manifest.json must reference /icon-192.png');
  assert.ok(srcs.includes('/icon.png'), 'manifest.json must reference /icon.png');
});

test('formatEarnRuleSummaryAr, formatTxTypeAr, and Apple burgundy-beige theme are properly configured', () => {
  const ptsRule = formatEarnRuleSummaryAr({ mode: 'Points', currency_unit: 1, points_per_currency: 1, points_target: 100 });
  assert.match(ptsRule, /كل 1 ₪/);
  assert.match(ptsRule, /1 نقطة/);

  const stampsRule = formatEarnRuleSummaryAr({ mode: 'Stamps', stamp_min_order: 15, stamps_target: 7 });
  assert.match(stampsRule, /15/);
  assert.match(stampsRule, /7/);

  assert.equal(formatTxTypeAr('PointsRedeemed'), 'استبدال نقاط بمجاني');
  assert.equal(formatTxTypeAr('OrderEarn'), 'زيارة ومشتريات');

  const css = fs.readFileSync(path.join(pwaRoot, 'src', 'index.css'), 'utf8');
  assert.match(css, /#FAF6F0/i, 'index.css must use warm Apple cream/beige #FAF6F0 background');
  assert.doesNotMatch(css, /background-color:\s*#140308/i, 'index.css must replace dark #140308 background');

  const appSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'App.jsx'), 'utf8');
  assert.match(appSrc, /formatEarnRuleSummaryAr/, 'App.jsx must display live earn rule summary');
  assert.match(appSrc, /كيف تعمل بطاقة ROMA Club/, 'App.jsx must include practical 3-step guide');
});

test('wallet cashback balance, goal rewards, tier toggles, exact clock time, and long-notification overflow guards work cleanly', () => {
  const walletProgress = computeProgress(
    { points: 60, stamps: 2, wallet_balance: 50 },
    { mode: 'Points', points_target: 100, auto_reward_enabled: true, auto_reward_type: 'WalletCredit', point_value_ils: 0.5, tiers_enabled: true }
  );
  assert.equal(walletProgress.walletBalance, 50);
  assert.equal(walletProgress.autoRewardEnabled, true);
  assert.equal(walletProgress.pointsRemaining, 40);
  assert.match(walletProgress.pointsGoalRewardLabel, /50/);
  assert.match(walletProgress.pointsGoalRewardLabel, /محفظ/);

  const disabledAuto = computeProgress(
    { points: 40, wallet_balance: 0 },
    { mode: 'Points', points_target: 100, auto_reward_enabled: false, tiers_enabled: false }
  );
  assert.equal(disabledAuto.autoRewardEnabled, false);
  assert.equal(disabledAuto.tiersEnabled, false);

  const walletRule = formatEarnRuleSummaryAr({
    mode: 'Points',
    currency_unit: 1,
    points_per_currency: 1,
    points_target: 100,
    auto_reward_enabled: true,
    auto_reward_type: 'WalletCredit',
    point_value_ils: 0.5,
    wallet_conversion_mode: 'OnGoal',
  });
  assert.match(walletRule, /50/);
  assert.match(walletRule, /محفظ/);

  const tierDisabled = computeTierProgress(
    { tier: 'Bronze', total_visits: 3, total_spent: 60 },
    { tiers_enabled: false }
  );
  assert.equal(tierDisabled.enabled, false);

  const tierOn = computeTierProgress(
    { tier: 'Bronze', total_visits: 3, total_spent: 60 },
    { tiers_enabled: true, tier_silver_visits: 8, tier_silver_spent: 200, tier_gold_visits: 20, tier_gold_spent: 600, tier_vip_visits: 40, tier_vip_spent: 1500 }
  );
  assert.equal(tierOn.enabled, true);
  assert.equal(tierOn.nextTierLabel, 'فضي');
  assert.equal(tierOn.spentRemaining, 140);

  assert.equal(formatTxTypeAr('WalletCredit'), 'إضافة رصيد للمحفظة');
  assert.equal(formatTxTypeAr('WalletSpent'), 'خصم من رصيد المحفظة');
  assert.equal(formatTxTypeAr('WelcomeGift'), 'هدية الترحيب');

  const exactDt = formatExactDateTimeAr('2026-12-25T14:20:00.000Z');
  assert.match(exactDt, /\d{1,2}:\d{2}/);

  const appSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'App.jsx'), 'utf8');
  assert.match(appSrc, /overflow-wrap:anywhere|break-words/, 'App.jsx must guard long notifications against horizontal overflow');
  assert.match(appSrc, /line-clamp-3/, 'App.jsx must clamp long notification bodies in feed');
  assert.match(appSrc, /اقرأ كامل الإشعار/, 'App.jsx must provide a reading sheet button for long notifications');
  assert.match(appSrc, /رصيد محفظتك/, 'App.jsx must prominently display customer wallet balance');
});

test('points-to-wallet live pending value, conditional wallet card visibility, instant mode, and notification deletion work cleanly', () => {
  const walletOnGoal = computeProgress(
    { points: 45, wallet_balance: 0 },
    { mode: 'Points', points_target: 100, auto_reward_enabled: true, auto_reward_type: 'WalletCredit', point_value_ils: 0.5, wallet_conversion_mode: 'OnGoal' }
  );
  assert.equal(walletOnGoal.showWalletCard, true);
  assert.equal(walletOnGoal.pointsPendingValueIls, 22.5);
  assert.equal(walletOnGoal.pointsCreditValue, 50);

  const freeDrinkZeroWallet = computeProgress(
    { points: 45, wallet_balance: 0 },
    { mode: 'Points', points_target: 100, auto_reward_enabled: true, auto_reward_type: 'FreeDrink' }
  );
  assert.equal(freeDrinkZeroWallet.showWalletCard, false);

  const freeDrinkPositiveWallet = computeProgress(
    { points: 10, wallet_balance: 15 },
    { mode: 'Points', points_target: 100, auto_reward_enabled: true, auto_reward_type: 'FreeDrink' }
  );
  assert.equal(freeDrinkPositiveWallet.showWalletCard, true);

  const instantRule = formatEarnRuleSummaryAr({
    mode: 'Points',
    currency_unit: 1,
    points_per_currency: 1,
    auto_reward_enabled: true,
    auto_reward_type: 'WalletCredit',
    point_value_ils: 0.5,
    wallet_conversion_mode: 'Instant',
  });
  assert.match(instantRule, /فوراً/);
  assert.match(instantRule, /محفظتك/);

  const appSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'App.jsx'), 'utf8');
  assert.match(appSrc, /deleteCustomerNotification/, 'App.jsx must wire single notification delete');
  assert.match(appSrc, /clearCustomerNotifications/, 'App.jsx must wire clear-all notifications');
  assert.match(appSrc, /مسح الكل/, 'App.jsx must display clear-all button');
  assert.match(appSrc, /قيمة نقاطك الحالية/, 'App.jsx must display pending ILS value of current points');

  const supabaseSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'lib', 'supabase.js'), 'utf8');
  assert.match(supabaseSrc, /delete_roma_customer_notification/);
  assert.match(supabaseSrc, /clear_roma_customer_notifications/);

  const schemaSql = fs.readFileSync(path.join(repoRoot, 'supabase_schema.sql'), 'utf8');
  assert.match(schemaSql, /roma_customer_dismissed_notifs/);
  assert.match(schemaSql, /delete_roma_customer_notification/);
  assert.match(schemaSql, /clear_roma_customer_notifications/);
});

test('unified instant wallet headline and ultra-compact 3-step guide work cleanly', () => {
  const instantProgress = computeProgress(
    { points: 45, wallet_balance: 22.5 },
    { mode: 'Points', points_target: 100, auto_reward_enabled: true, auto_reward_type: 'WalletCredit', point_value_ils: 0.5, wallet_conversion_mode: 'Instant' }
  );
  assert.equal(instantProgress.walletConversionMode, 'Instant');
  assert.equal(instantProgress.walletBalance, 22.5);
  assert.equal(instantProgress.walletHeadlineAmount, 22.5);
  assert.equal(instantProgress.isWalletPendingHeadline, false);
  assert.equal(instantProgress.showWalletCard, true);

  const onGoalZeroBalance = computeProgress(
    { points: 45, wallet_balance: 0 },
    { mode: 'Points', points_target: 100, auto_reward_enabled: true, auto_reward_type: 'WalletCredit', point_value_ils: 0.5, wallet_conversion_mode: 'OnGoal' }
  );
  assert.equal(onGoalZeroBalance.isWalletPendingHeadline, true);
  assert.equal(onGoalZeroBalance.walletHeadlineAmount, 22.5);

  const appSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'App.jsx'), 'utf8');
  assert.match(appSrc, /امسح الكرت/);
  assert.match(appSrc, /اكسب رصيد/);
  assert.match(appSrc, /اخصم فوراً/);
  assert.doesNotMatch(appSrc, /افتح بطاقتك عند الطلب أو الدفع ليمسحها الكاشير بالليزر خلال ثانية/);
  assert.match(appSrc, /walletConversionMode !== 'Instant'\) \|\| progress\.showStamps/, 'App.jsx must hide orphaned % badge in Instant mode');
});

test('Netlify security headers and production sourcemap disabling are configured', () => {
  const headersPath = path.join(pwaRoot, 'public', '_headers');
  assert.equal(fs.existsSync(headersPath), true, 'public/_headers must exist for Netlify HTTPS hardening');
  const headersContent = fs.readFileSync(headersPath, 'utf8');
  assert.match(headersContent, /Strict-Transport-Security:/i);
  assert.match(headersContent, /Content-Security-Policy:/i);
  assert.match(headersContent, /X-Frame-Options:\s*DENY/i);
  assert.match(headersContent, /X-Content-Type-Options:\s*nosniff/i);
  assert.match(headersContent, /https:\/\/vexzurqeefkesndgpvyz\.supabase\.co/);

  const viteCfg = fs.readFileSync(path.join(pwaRoot, 'vite.config.js'), 'utf8');
  assert.match(viteCfg, /sourcemap:\s*false/, 'vite.config.js must disable production source maps');
});

test('automatic zero-clear PWA updates are wired across _headers, sw.js, and main.jsx', () => {
  const headersContent = fs.readFileSync(path.join(pwaRoot, 'public', '_headers'), 'utf8');
  assert.match(headersContent, /^\/\s*\r?\n\s*Cache-Control:\s*no-cache,\s*no-store,\s*must-revalidate/m, '/ must disable caching');
  assert.match(headersContent, /^\/index\.html\s*\r?\n\s*Cache-Control:\s*no-cache,\s*no-store,\s*must-revalidate/m, '/index.html must disable caching');
  assert.match(headersContent, /^\/sw\.js\s*\r?\n\s*Cache-Control:\s*no-cache,\s*no-store,\s*must-revalidate/m, '/sw.js must disable caching');

  const swSrc = fs.readFileSync(path.join(pwaRoot, 'public', 'sw.js'), 'utf8');
  assert.match(swSrc, /cache:\s*'reload'/, 'sw.js must bypass HTTP cache during install precache');
  assert.match(swSrc, /cache:\s*'no-store'/, 'sw.js must bypass HTTP cache on navigations');
  assert.match(swSrc, /cache:\s*'no-cache'/, 'sw.js must revalidate brand assets and manifest in background');
  assert.match(swSrc, /ROMA_SW_UPDATED/, 'sw.js must notify open window clients when updated');

  const mainSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'main.jsx'), 'utf8');
  assert.match(mainSrc, /updateViaCache:\s*'none'/, 'main.jsx must register sw.js with updateViaCache: none');
  assert.match(mainSrc, /reg\.update\(/, 'main.jsx must check for SW updates on load and resume');
  assert.match(mainSrc, /visibilitychange/, 'main.jsx must check for SW updates on visibilitychange');
  assert.match(mainSrc, /controllerchange/, 'main.jsx must listen for controllerchange');
  assert.match(mainSrc, /ROMA_SW_UPDATED/, 'main.jsx must listen for ROMA_SW_UPDATED message');
  assert.match(mainSrc, /sessionStorage/, 'main.jsx must guard auto-reloads with sessionStorage');
  assert.match(mainSrc, /window\.location\.reload\(/, 'main.jsx must auto-reload once on update');
  assert.doesNotMatch(mainSrc, /localStorage\.clear/, 'main.jsx must never wipe customer login session');
});

test('instant earn summary multiplies points per unit accurately and schema disables welcome gift by default', () => {
  const multiPointRule = formatEarnRuleSummaryAr({
    mode: 'Points',
    currency_unit: 10,
    points_per_currency: 2,
    auto_reward_enabled: true,
    auto_reward_type: 'WalletCredit',
    point_value_ils: 0.3,
    wallet_conversion_mode: 'Instant',
  });
  assert.equal(multiPointRule, 'كل 10 ₪ = 2 نقطة (0.6 ₪) تضاف لمحفظتك فوراً!');

  const singlePointRule = formatEarnRuleSummaryAr({
    mode: 'Points',
    currency_unit: 1,
    points_per_currency: 1,
    auto_reward_enabled: true,
    auto_reward_type: 'WalletCredit',
    point_value_ils: 0.5,
    wallet_conversion_mode: 'Instant',
  });
  assert.equal(singlePointRule, 'كل 1 ₪ = 1 نقطة (0.5 ₪) تضاف لمحفظتك فوراً!');

  const schemaSql = fs.readFileSync(path.join(repoRoot, 'supabase_schema.sql'), 'utf8');
  assert.match(
    schemaSql,
    /welcome_reward_enabled\s+BOOLEAN\s+NOT\s+NULL\s+DEFAULT\s+FALSE/,
    'supabase_schema.sql must default welcome_reward_enabled to FALSE'
  );
  assert.match(
    schemaSql,
    /idx_roma_dismissed_notifs_notif_id/,
    'supabase_schema.sql must index roma_customer_dismissed_notifs(notification_id)'
  );
});

test('Google OAuth PKCE flow, session bridge RPC, optional phone completion, and SW OAuth query guard are properly configured', () => {
  const supabaseSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'lib', 'supabase.js'), 'utf8');
  assert.match(supabaseSrc, /export\s+(async\s+)?function\s+startGoogleSignIn/, 'supabase.js must export startGoogleSignIn');
  assert.match(supabaseSrc, /export\s+(async\s+)?function\s+exchangeOAuthCallback/, 'supabase.js must export exchangeOAuthCallback');
  assert.match(supabaseSrc, /export\s+(async\s+)?function\s+completeCustomerProfile/, 'supabase.js must export completeCustomerProfile');
  assert.match(supabaseSrc, /code_challenge_method/, 'supabase.js must use PKCE code_challenge_method');
  assert.match(supabaseSrc, /s256/i, 'supabase.js must use S256 PKCE challenge');
  assert.match(supabaseSrc, /grant_type=pkce/, 'supabase.js must exchange auth code via grant_type=pkce');
  assert.match(supabaseSrc, /auth_roma_customer_with_oauth/, 'supabase.js must bridge session via auth_roma_customer_with_oauth');
  assert.match(supabaseSrc, /complete_roma_customer_profile/, 'supabase.js must call complete_roma_customer_profile');

  const authSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'components', 'AuthScreen.jsx'), 'utf8');
  assert.match(authSrc, /startGoogleSignIn/, 'AuthScreen must invoke startGoogleSignIn');
  assert.match(authSrc, /Google/, 'AuthScreen must display Google Sign-In button');

  const appSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'App.jsx'), 'utf8');
  assert.match(appSrc, /exchangeOAuthCallback/, 'App.jsx must handle OAuth callback');
  assert.match(appSrc, /completeCustomerProfile/, 'App.jsx must allow optional phone completion for Google users');
  assert.match(appSrc, /!portal\?\.customer\?\.phone|!portal\.customer\.phone/, 'App.jsx must check missing phone');

  const swSrc = fs.readFileSync(path.join(pwaRoot, 'public', 'sw.js'), 'utf8');
  assert.match(swSrc, /!url\.search/, 'sw.js must skip caching URLs containing query strings such as OAuth ?code=');

  const schemaSql = fs.readFileSync(path.join(repoRoot, 'supabase_schema.sql'), 'utf8');
  assert.match(schemaSql, /ALTER\s+COLUMN\s+phone\s+DROP\s+NOT\s+NULL/i, 'supabase_schema.sql must make phone nullable');
  assert.match(schemaSql, /auth_user_id\s+UUID/i, 'supabase_schema.sql must add auth_user_id column');
  assert.match(schemaSql, /email\s+TEXT/i, 'supabase_schema.sql must add email column');
  assert.match(schemaSql, /CREATE\s+OR\s+REPLACE\s+FUNCTION\s+public\.auth_roma_customer_with_oauth/i);
  assert.match(schemaSql, /REVOKE\s+ALL\s+ON\s+FUNCTION\s+public\.auth_roma_customer_with_oauth\(\)\s+FROM\s+PUBLIC,\s*anon/i);
  assert.match(schemaSql, /CREATE\s+OR\s+REPLACE\s+FUNCTION\s+public\.complete_roma_customer_profile/i);
});

test('Google OAuth hardening protects mobile PKCE storage, double callbacks, in-app WebViews, and DB concurrency', () => {
  assert.equal(isEmbeddedWebView('Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) Mobile/15E148 Instagram 310.0.0'), true);
  assert.equal(isEmbeddedWebView('Mozilla/5.0 (Linux; Android 14; SM-A546B) FBAV/440.0.0'), true);
  assert.equal(isEmbeddedWebView('Mozilla/5.0 (Linux; Android 13) BytedanceWebview/d8a21c6'), true);
  assert.equal(isEmbeddedWebView('Mozilla/5.0 (Linux; Android 14; Pixel 8; wv) AppleWebKit/537.36 Chrome/120.0 Mobile Safari/537.36'), true);
  assert.equal(isEmbeddedWebView('Mozilla/5.0 (Linux; Android 14; SM-S928B) AppleWebKit/537.36 Chrome/122.0.0.0 Mobile Safari/537.36'), false);
  assert.equal(isEmbeddedWebView('Mozilla/5.0 (iPhone; CPU iPhone OS 17_4 like Mac OS X) AppleWebKit/605.1.15 Version/17.4 Mobile/15E148 Safari/604.1'), false);
  assert.equal(isEmbeddedWebView('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/122.0.0.0 Safari/537.36'), false);

  const supabaseSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'lib', 'supabase.js'), 'utf8');
  assert.match(supabaseSrc, /PKCE_VERIFIER_LS_KEY/, 'supabase.js must persist PKCE verifier fallback in localStorage');
  assert.match(supabaseSrc, /readAndClearPkceVerifier/, 'supabase.js must read and immediately clear PKCE verifier');
  assert.match(supabaseSrc, /exp/, 'supabase.js must enforce TTL expiration on localStorage PKCE fallback');
  assert.match(supabaseSrc, /oauthCallbackPromise/, 'supabase.js must memoize exchangeOAuthCallback to prevent double code consumption');

  const authSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'components', 'AuthScreen.jsx'), 'utf8');
  assert.match(authSrc, /isEmbeddedWebView/, 'AuthScreen.jsx must detect embedded WebViews');

  const schemaSql = fs.readFileSync(path.join(repoRoot, 'supabase_schema.sql'), 'utf8');
  assert.match(schemaSql, /pg_advisory_xact_lock/, 'auth_roma_customer_with_oauth must serialize concurrent callbacks');
});

test('iPhone Web Push flow and iPhone 12-18 Dynamic Island / Notch / Home Indicator safe areas are properly handled', () => {
  const iosSafari = detectIosPushEnv(
    'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1',
    'iPhone',
    5,
    false
  );
  assert.deepEqual(iosSafari, { isIos: true, isIosSafari: true, isIosAltBrowser: false, isStandalone: false });

  const iosChrome = detectIosPushEnv(
    'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/130.0.0.0 Mobile/15E148 Safari/604.1',
    'iPhone',
    5,
    false
  );
  assert.deepEqual(iosChrome, { isIos: true, isIosSafari: false, isIosAltBrowser: true, isStandalone: false });

  const ipadOs = detectIosPushEnv(
    'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15',
    'MacIntel',
    5,
    false
  );
  assert.deepEqual(ipadOs, { isIos: true, isIosSafari: true, isIosAltBrowser: false, isStandalone: false });

  const iosStandalone = detectIosPushEnv(
    'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148',
    'iPhone',
    5,
    true
  );
  assert.equal(iosStandalone.isIos, true);
  assert.equal(iosStandalone.isStandalone, true);

  const androidChrome = detectIosPushEnv(
    'Mozilla/5.0 (Linux; Android 14; SM-S928B) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Mobile Safari/537.36',
    'Linux armv8l',
    5,
    false
  );
  assert.deepEqual(androidChrome, { isIos: false, isIosSafari: false, isIosAltBrowser: false, isStandalone: false });

  const pushSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'components', 'PushBanner.jsx'), 'utf8');
  assert.match(pushSrc, /detectIosPushEnv/, 'PushBanner must use detectIosPushEnv');
  assert.match(pushSrc, /ServiceWorkerRegistration\.prototype/, 'PushBanner must check ServiceWorkerRegistration.prototype.pushManager');
  assert.match(pushSrc, /swRegRef/, 'PushBanner must pre-warm ServiceWorker registration');
  assert.match(pushSrc, /InvalidStateError/, 'PushBanner must recover from stale InvalidStateError subscriptions');
  assert.match(pushSrc, /nsah|نسخ الرابط لفتحه في Safari/, 'PushBanner must guide Chrome-on-iOS users to Safari');
  assert.match(pushSrc, /إعدادات الآيفون|الإعدادات/, 'PushBanner must show iOS Settings instructions when denied on iOS PWA');
  assert.match(pushSrc, /compact \? undefined : 'roma-push-card'/, 'PushBanner must avoid duplicate #roma-push-card IDs');

  const appSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'App.jsx'), 'utf8');
  assert.match(appSrc, /calc\(env\(safe-area-inset-top/, 'App.jsx must handle Dynamic Island / Notch top safe area');
  assert.match(appSrc, /calc\(env\(safe-area-inset-bottom/, 'App.jsx must handle Home Indicator bottom safe area');
  assert.match(appSrc, /pushHighlight/, 'App.jsx must visually highlight PushBanner when bell icon is tapped');
  assert.doesNotMatch(appSrc, /placeholder="059xxxxxxx"\s+className="[^"]*text-sm /, 'App.jsx phone input must use text-base (16px) to avoid iOS zoom');

  const authSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'components', 'AuthScreen.jsx'), 'utf8');
  assert.match(authSrc, /calc\(env\(safe-area-inset-top/, 'AuthScreen must use calc() top safe area');
  assert.match(authSrc, /calc\(env\(safe-area-inset-bottom/, 'AuthScreen must use calc() bottom safe area');

  const barcodeSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'components', 'BarcodeCard.jsx'), 'utf8');
  assert.match(barcodeSrc, /calc\(env\(safe-area-inset-top/, 'BarcodeCard fullscreen sheet must use top safe area');

  const cssSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'index.css'), 'utf8');
  assert.match(cssSrc, /touch-action:\s*manipulation/, 'index.css must enable touch-action: manipulation');
  assert.match(cssSrc, /100svh/, 'index.css must include 100svh fallback alongside 100dvh');
  assert.match(cssSrc, /roma-push-highlight/, 'index.css must define .roma-push-highlight animation');
});

test('Google Identity Services (GIS + One Tap) with SHA-256 nonce and strict CSP replaces supabase.co consent domain', () => {
  const supabaseSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'lib', 'supabase.js'), 'utf8');
  assert.match(supabaseSrc, /export\s+const\s+GOOGLE_CLIENT_ID\s*=/, 'supabase.js must export GOOGLE_CLIENT_ID');
  assert.match(supabaseSrc, /export\s+async\s+function\s+generateGoogleNoncePair/, 'supabase.js must export generateGoogleNoncePair');
  assert.match(supabaseSrc, /export\s+async\s+function\s+signInWithGoogleIdToken/, 'supabase.js must export signInWithGoogleIdToken');
  assert.match(supabaseSrc, /grant_type=id_token/, 'supabase.js must exchange Google credential via grant_type=id_token');
  assert.match(supabaseSrc, /SHA-256/, 'supabase.js must hash nonce with SHA-256');
  assert.match(supabaseSrc, /auth_roma_customer_with_oauth/, 'supabase.js must bridge GIS id_token session via auth_roma_customer_with_oauth');

  const authSrc = fs.readFileSync(path.join(pwaRoot, 'src', 'components', 'AuthScreen.jsx'), 'utf8');
  assert.match(authSrc, /https:\/\/accounts\.google\.com\/gsi\/client/, 'AuthScreen must dynamically load GIS client script');
  assert.match(authSrc, /use_fedcm_for_prompt:\s*true/, 'AuthScreen must enable FedCM for One Tap');
  assert.match(authSrc, /itp_support:\s*true/, 'AuthScreen must enable ITP support for Safari/iOS');
  assert.match(authSrc, /renderButton/, 'AuthScreen must render native Google button');
  assert.match(authSrc, /\.prompt\(/, 'AuthScreen must trigger Google One Tap prompt');
  assert.match(authSrc, /signInWithGoogleIdToken/, 'AuthScreen must call signInWithGoogleIdToken');
  assert.match(authSrc, /\.cancel\?\.\(\)|\.cancel\(\)/, 'AuthScreen must cancel GIS prompt on unmount');
  assert.match(authSrc, /startGoogleSignIn/, 'AuthScreen must preserve redirect PKCE fallback');

  const headersSrc = fs.readFileSync(path.join(pwaRoot, 'public', '_headers'), 'utf8');
  assert.match(headersSrc, /Cross-Origin-Opener-Policy:\s*same-origin-allow-popups/i, '_headers must allow Google popup opener');
  assert.match(headersSrc, /script-src[^;]*https:\/\/accounts\.google\.com\/gsi\/client/i, 'CSP script-src must allow GIS script');
  assert.match(headersSrc, /style-src[^;]*https:\/\/accounts\.google\.com\/gsi\/style/i, 'CSP style-src must allow GIS styles');
  assert.match(headersSrc, /frame-src[^;]*https:\/\/accounts\.google\.com\/gsi\//i, 'CSP frame-src must allow GIS frames');
  assert.match(headersSrc, /connect-src[^;]*https:\/\/accounts\.google\.com\/gsi\//i, 'CSP connect-src must allow GIS connections');
});
