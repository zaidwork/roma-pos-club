const SUPABASE_URL = import.meta.env.VITE_SUPABASE_URL || 'https://vexzurqeefkesndgpvyz.supabase.co';
const SUPABASE_ANON_KEY = import.meta.env.VITE_SUPABASE_ANON_KEY ||
  'eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6InZleHp1cnFlZWZrZXNuZGdwdnl6Iiwicm9sZSI6ImFub24iLCJpYXQiOjE3OTQ1MzMwMjMsImV4cCI6MjExMDEwOTAyM30.z1iy8uPrJsjNqD8gtEv30brj_xwCgh4Jo9lHsH8Zff4';
export const GOOGLE_CLIENT_ID = import.meta.env.VITE_GOOGLE_CLIENT_ID ||
  '58454216128-kpm3lk6nbar0093anibrru2ld6lf12mq.apps.googleusercontent.com';

const SESSION_KEY = 'roma_club_session_token_v1';
const PKCE_VERIFIER_KEY = 'roma_oauth_pkce_verifier';
const PKCE_VERIFIER_LS_KEY = 'roma_oauth_pkce_verifier_ls';
const PKCE_TTL_MS = 10 * 60 * 1000;
let oauthCallbackPromise = null;

function savePkceVerifier(verifier) {
  try {
    sessionStorage.setItem(PKCE_VERIFIER_KEY, verifier);
  } catch {
    // sessionStorage may be cleared or blocked on iOS/PWA redirects
  }
  try {
    localStorage.setItem(
      PKCE_VERIFIER_LS_KEY,
      JSON.stringify({ v: verifier, exp: Date.now() + PKCE_TTL_MS })
    );
  } catch {
    // ignore storage errors
  }
}

function readAndClearPkceVerifier() {
  let verifier = '';
  try {
    verifier = sessionStorage.getItem(PKCE_VERIFIER_KEY) || '';
    sessionStorage.removeItem(PKCE_VERIFIER_KEY);
  } catch {
    // ignore storage errors
  }
  try {
    const raw = localStorage.getItem(PKCE_VERIFIER_LS_KEY);
    localStorage.removeItem(PKCE_VERIFIER_LS_KEY);
    if (!verifier && raw) {
      const parsed = JSON.parse(raw);
      if (parsed && typeof parsed.v === 'string' && Number(parsed.exp) > Date.now()) {
        verifier = parsed.v;
      }
    }
  } catch {
    // ignore storage/parse errors
  }
  return verifier;
}

function bytesToBase64Url(bytes) {
  let binary = '';
  for (let i = 0; i < bytes.length; i++) {
    binary += String.fromCharCode(bytes[i]);
  }
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

function generateCodeVerifier() {
  const bytes = new Uint8Array(64);
  crypto.getRandomValues(bytes);
  return bytesToBase64Url(bytes);
}

async function computeCodeChallenge(verifier) {
  const data = new TextEncoder().encode(verifier);
  const digest = await crypto.subtle.digest('SHA-256', data);
  return bytesToBase64Url(new Uint8Array(digest));
}

export async function startGoogleSignIn() {
  const baseUrl = SUPABASE_URL.replace(/\/$/, '');
  const redirectTo = `${window.location.origin}/`;
  const params = new URLSearchParams({
    provider: 'google',
    redirect_to: redirectTo,
  });

  if (window.crypto?.subtle && window.crypto?.getRandomValues) {
    const verifier = generateCodeVerifier();
    savePkceVerifier(verifier);
    const challenge = await computeCodeChallenge(verifier);
    params.set('code_challenge', challenge);
    params.set('code_challenge_method', 's256');
  }

  oauthCallbackPromise = null;
  window.location.assign(`${baseUrl}/auth/v1/authorize?${params.toString()}`);
}

export function exchangeOAuthCallback() {
  if (oauthCallbackPromise) {
    return oauthCallbackPromise;
  }

  const searchParams = new URLSearchParams(window.location.search);
  const hashStr = window.location.hash.startsWith('#') ? window.location.hash.slice(1) : '';
  const hashParams = new URLSearchParams(hashStr);

  const authCode = searchParams.get('code');
  const hashToken = hashParams.get('access_token');
  const oauthError = searchParams.get('error') || hashParams.get('error');
  const oauthErrorDesc = searchParams.get('error_description') || hashParams.get('error_description') || '';

  if (!authCode && !hashToken && !oauthError) {
    return Promise.resolve(null);
  }

  oauthCallbackPromise = performOAuthExchange({
    authCode,
    hashToken,
    oauthError,
    oauthErrorDesc,
  });
  return oauthCallbackPromise;
}

async function performOAuthExchange({ authCode, hashToken, oauthError, oauthErrorDesc }) {
  try {
    window.history.replaceState({}, '', window.location.pathname || '/');
  } catch {
    // ignore history errors
  }

  if (oauthError) {
    readAndClearPkceVerifier();
    const normalized = String(oauthErrorDesc || oauthError).toLowerCase();
    const message = normalized.includes('not enabled') || normalized.includes('unsupported provider')
      ? 'الدخول عبر Google قيد التفعيل حالياً. يمكنك التسجيل برقم الهاتف فوراً!'
      : normalized.includes('access_denied') || normalized.includes('cancelled')
      ? 'تم إلغاء تسجيل الدخول بحساب Google.'
      : 'تعذر إتمام تسجيل الدخول بحساب Google. حاول مجدداً أو استخدم رقم الهاتف.';
    return { ok: false, message };
  }

  const baseUrl = SUPABASE_URL.replace(/\/$/, '');
  let accessToken = hashToken || '';

  if (authCode) {
    const verifier = readAndClearPkceVerifier();

    if (!verifier) {
      return {
        ok: false,
        message: 'انتهت صلاحية جلسة التحقق من Google. يرجى الضغط على زر Google مجدداً.',
      };
    }

    const tokenRes = await fetch(`${baseUrl}/auth/v1/token?grant_type=pkce`, {
      method: 'POST',
      headers: {
        apikey: SUPABASE_ANON_KEY,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify({
        auth_code: authCode,
        code_verifier: verifier,
      }),
    });

    if (!tokenRes.ok) {
      return {
        ok: false,
        message: 'تعذر تأكيد حساب Google. يرجى المحاولة مرة أخرى.',
      };
    }

    const tokenData = await tokenRes.json();
    accessToken = tokenData?.access_token || '';
  }

  if (!accessToken) {
    return { ok: false, message: 'لم يتم استلام تصريح الدخول من Google.' };
  }

  const bridgeRes = await fetch(`${baseUrl}/rest/v1/rpc/auth_roma_customer_with_oauth`, {
    method: 'POST',
    headers: {
      apikey: SUPABASE_ANON_KEY,
      Authorization: `Bearer ${accessToken}`,
      'Content-Type': 'application/json',
    },
    body: JSON.stringify({}),
  });

  if (!bridgeRes.ok) {
    return { ok: false, message: `تعذر تفعيل البطاقة بحساب Google (HTTP ${bridgeRes.status})` };
  }

  const bridgeData = await bridgeRes.json();

  // Best-effort cleanup of Supabase Auth session token (our 90-day ROMA session token is active)
  fetch(`${baseUrl}/auth/v1/logout`, {
    method: 'POST',
    headers: {
      apikey: SUPABASE_ANON_KEY,
      Authorization: `Bearer ${accessToken}`,
    },
  }).catch(() => {});

  return bridgeData;
}

export function completeCustomerProfile(token, { phone, birthDate } = {}) {
  return callRpc('complete_roma_customer_profile', {
    p_token: token,
    p_phone: phone ? String(phone).trim() : null,
    p_birth_date: birthDate ? String(birthDate).trim() : null,
  });
}

export async function generateGoogleNoncePair() {
  const bytes = new Uint8Array(32);
  crypto.getRandomValues(bytes);
  const rawNonce = bytesToBase64Url(bytes);
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(rawNonce));
  const hashedNonce = Array.from(new Uint8Array(digest))
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('');
  return { rawNonce, hashedNonce };
}

export async function signInWithGoogleIdToken(idToken, rawNonce) {
  if (!idToken) {
    return { ok: false, message: 'لم يتم استلام بيانات حساب Google.' };
  }

  const baseUrl = SUPABASE_URL.replace(/\/$/, '');
  const tokenRes = await fetch(`${baseUrl}/auth/v1/token?grant_type=id_token`, {
    method: 'POST',
    headers: {
      apikey: SUPABASE_ANON_KEY,
      'Content-Type': 'application/json',
    },
    body: JSON.stringify({
      provider: 'google',
      id_token: idToken,
      nonce: rawNonce,
    }),
  });

  if (!tokenRes.ok) {
    return { ok: false, message: 'تعذر التحقق من حساب Google. يرجى المحاولة مجدداً.' };
  }

  const tokenData = await tokenRes.json();
  const accessToken = tokenData?.access_token || '';
  if (!accessToken) {
    return { ok: false, message: 'لم يتم استلام تصريح الدخول من Google.' };
  }

  const bridgeRes = await fetch(`${baseUrl}/rest/v1/rpc/auth_roma_customer_with_oauth`, {
    method: 'POST',
    headers: {
      apikey: SUPABASE_ANON_KEY,
      Authorization: `Bearer ${accessToken}`,
      'Content-Type': 'application/json',
    },
    body: JSON.stringify({}),
  });

  if (!bridgeRes.ok) {
    return { ok: false, message: `تعذر تفعيل البطاقة بحساب Google (HTTP ${bridgeRes.status})` };
  }

  const bridgeData = await bridgeRes.json();

  // Best-effort cleanup of Supabase Auth session token (our 90-day ROMA session token is active)
  fetch(`${baseUrl}/auth/v1/logout`, {
    method: 'POST',
    headers: {
      apikey: SUPABASE_ANON_KEY,
      Authorization: `Bearer ${accessToken}`,
    },
  }).catch(() => {});

  return bridgeData;
}

export function getSavedToken() {
  try {
    return localStorage.getItem(SESSION_KEY) || '';
  } catch {
    return '';
  }
}

export function saveToken(token) {
  try {
    if (token) localStorage.setItem(SESSION_KEY, token);
    else localStorage.removeItem(SESSION_KEY);
  } catch {
    // ignore storage restrictions
  }
}

async function callRpc(fnName, params = {}, { signal } = {}) {
  const res = await fetch(`${SUPABASE_URL.replace(/\/$/, '')}/rest/v1/rpc/${fnName}`, {
    method: 'POST',
    headers: {
      apikey: SUPABASE_ANON_KEY,
      Authorization: `Bearer ${SUPABASE_ANON_KEY}`,
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(params),
    signal,
  });

  if (!res.ok) {
    throw new Error(`تعذر الاتصال بالخادم (HTTP ${res.status})`);
  }
  return res.json();
}

export function registerCustomer({ fullName, phone, password, birthDate }) {
  return callRpc('register_roma_customer', {
    p_full_name: fullName,
    p_phone: phone,
    p_password: password,
    p_birth_date: birthDate || null,
  });
}

export function loginCustomer({ phone, password }) {
  const clientKey = (() => {
    try {
      let k = localStorage.getItem('roma_club_client_key');
      if (!k) {
        k = 'web_' + Math.random().toString(36).slice(2) + Date.now().toString(36);
        localStorage.setItem('roma_club_client_key', k);
      }
      return k;
    } catch {
      return 'web_anon';
    }
  })();

  return callRpc('login_roma_customer', {
    p_phone: phone,
    p_password: password,
    p_client_key: clientKey,
  });
}

export function fetchCustomerPortal(token, opts = {}) {
  return callRpc('get_roma_customer_portal', { p_token: token }, opts);
}

export function logoutCustomer(token, endpoint = null) {
  return callRpc('logout_roma_customer', {
    p_token: token,
    p_endpoint: endpoint || null,
  }).catch(() => ({ ok: true }));
}

export function savePushSubscription(token, subscription) {
  const json = subscription.toJSON();
  return callRpc('save_roma_push_subscription', {
    p_token: token,
    p_endpoint: json.endpoint,
    p_p256dh: json.keys?.p256dh || '',
    p_auth: json.keys?.auth || '',
    p_user_agent: navigator.userAgent || '',
  });
}

export function markNotificationsRead(token) {
  return callRpc('mark_roma_notifications_read', { p_token: token }).catch(() => ({ ok: false }));
}

export function deleteCustomerNotification(token, notificationId) {
  return callRpc('delete_roma_customer_notification', {
    p_token: token,
    p_notification_id: notificationId,
  }).catch(() => ({ ok: false }));
}

export function clearCustomerNotifications(token) {
  return callRpc('clear_roma_customer_notifications', {
    p_token: token,
  }).catch(() => ({ ok: false }));
}
