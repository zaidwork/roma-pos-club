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
  assert.match(schemaSql, /customer_id IS NULL AND created_at >= v_customer_created_at/);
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
