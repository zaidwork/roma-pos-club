const SUPABASE_URL = import.meta.env.VITE_SUPABASE_URL || 'https://vexzurqeefkesndgpvyz.supabase.co';
const SUPABASE_ANON_KEY = import.meta.env.VITE_SUPABASE_ANON_KEY ||
  'eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6InZleHp1cnFlZWZrZXNuZGdwdnl6Iiwicm9sZSI6ImFub24iLCJpYXQiOjE3OTQ1MzMwMjMsImV4cCI6MjExMDEwOTAyM30.z1iy8uPrJsjNqD8gtEv30brj_xwCgh4Jo9lHsH8Zff4';

const SESSION_KEY = 'roma_club_session_token_v1';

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
