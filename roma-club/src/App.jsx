import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Gift,
  Bell,
  BellRing,
  History,
  CreditCard,
  LogOut,
  RefreshCw,
  Sparkles,
  Coffee,
  CheckCircle2,
  Clock,
  Share2,
  Check,
  WifiOff,
  Megaphone,
  Cake,
  ChevronLeft,
  Info,
  Wallet,
  X,
  Trash2,
  Phone,
} from 'lucide-react';
import AuthScreen from './components/AuthScreen';
import BarcodeCard from './components/BarcodeCard';
import PushBanner from './components/PushBanner';
import {
  clearCustomerNotifications,
  completeCustomerProfile,
  deleteCustomerNotification,
  exchangeOAuthCallback,
  fetchCustomerPortal,
  getSavedToken,
  logoutCustomer,
  markNotificationsRead,
  saveToken,
} from './lib/supabase';
import {
  ROMA_CLUB_URL,
  computeProgress,
  computeTierProgress,
  countUnreadNotifications,
  detectIosPushEnv,
  filterNotificationsSinceJoin,
  formatEarnRuleSummaryAr,
  formatExactDateTimeAr,
  formatRelativeTimeAr,
  formatRewardBadge,
  formatTxTypeAr,
  isRewardAvailable,
} from './lib/loyaltyHelpers';

const PORTAL_CACHE_KEY = 'roma_club_portal_cache_v1';
const VISIBILITY_COOLDOWN_MS = 15000;
const FOREGROUND_HEARTBEAT_MS = 60000;

function readCachedPortal() {
  try {
    const raw = localStorage.getItem(PORTAL_CACHE_KEY);
    return raw ? JSON.parse(raw) : null;
  } catch {
    return null;
  }
}

function writeCachedPortal(data) {
  try {
    if (data) localStorage.setItem(PORTAL_CACHE_KEY, JSON.stringify(data));
    else localStorage.removeItem(PORTAL_CACHE_KEY);
  } catch {
    // ignore storage limits
  }
}

function getNotifBadgeMeta(type) {
  switch (type) {
    case 'Reward':
      return { label: 'هدية', icon: Gift, tone: 'text-[#1D5E3A] bg-[#EAF7EF] border-[#B9E4CA]' };
    case 'Birthday':
      return { label: 'عيد ميلاد', icon: Cake, tone: 'text-[#8B1E4B] bg-[#FCEEF4] border-[#F0C8DA]' };
    case 'Points':
      return { label: 'نقاطك', icon: Sparkles, tone: 'text-[#7A4B00] bg-[#FFF4DC] border-[#F0D39A]' };
    case 'Promos':
      return { label: 'عروضات روما', icon: Sparkles, tone: 'text-[#5C1422] bg-[#F7E8EC] border-[#E4C2CB]' };
    case 'Offer':
      return { label: 'عرض خاص', icon: Megaphone, tone: 'text-[#6E182B] bg-[#F8E9ED] border-[#E6C0CB]' };
    case 'Reminder':
      return { label: 'تذكير زيارة', icon: Bell, tone: 'text-[#5A423A] bg-[#F5EFE6] border-[#E1D4C5]' };
    default:
      return { label: 'إعلان عام', icon: Bell, tone: 'text-[#4B3A35] bg-[#F4EFE8] border-[#E2D8CB]' };
  }
}

export default function App() {
  const [token, setToken] = useState(() => getSavedToken());
  const [portal, setPortal] = useState(() => (getSavedToken() ? readCachedPortal() : null));
  const [loading, setLoading] = useState(() => Boolean(getSavedToken()) && !readCachedPortal());
  const [refreshing, setRefreshing] = useState(false);
  const [activeTab, setActiveTab] = useState('card'); // 'card' | 'rewards' | 'notifs' | 'history'
  const [pushSubscribed, setPushSubscribed] = useState(false);
  const [isOffline, setIsOffline] = useState(() => (typeof navigator !== 'undefined' ? !navigator.onLine : false));
  const [toastMsg, setToastMsg] = useState('');
  const [selectedNotif, setSelectedNotif] = useState(null);
  const [oauthBusy, setOauthBusy] = useState(() => {
    if (typeof window === 'undefined') return false;
    return (
      window.location.search.includes('code=') ||
      window.location.search.includes('error=') ||
      window.location.hash.includes('access_token=') ||
      window.location.hash.includes('error=')
    );
  });
  const [oauthError, setOauthError] = useState('');
  const [phoneInput, setPhoneInput] = useState('');
  const [phoneSaving, setPhoneSaving] = useState(false);
  const [phoneError, setPhoneError] = useState('');
  const [phonePromptDismissed, setPhonePromptDismissed] = useState(false);
  const [pushHighlight, setPushHighlight] = useState(false);
  const pushHighlightTimerRef = useRef(null);

  const lastFetchAtRef = useRef(0);
  const inFlightRef = useRef(false);
  const abortControllerRef = useRef(null);
  const requestIdRef = useRef(0);

  const showToast = useCallback((msg) => {
    setToastMsg(msg);
    setTimeout(() => setToastMsg((prev) => (prev === msg ? '' : prev)), 2400);
  }, []);

  const loadPortal = useCallback(async (activeToken, { silent = false, force = false } = {}) => {
    if (!activeToken) return;
    if (inFlightRef.current && !force) return;
    const now = Date.now();
    if (!force && now - lastFetchAtRef.current < 4000) return;

    if (abortControllerRef.current) {
      try { abortControllerRef.current.abort(); } catch { }
    }
    const controller = new AbortController();
    abortControllerRef.current = controller;
    const reqId = ++requestIdRef.current;

    inFlightRef.current = true;
    if (!silent) setLoading(true);
    else setRefreshing(true);

    try {
      const res = await fetchCustomerPortal(activeToken, { signal: controller.signal });
      if (reqId !== requestIdRef.current) return;
      lastFetchAtRef.current = Date.now();
      if (!res?.ok) {
        saveToken('');
        writeCachedPortal(null);
        setToken('');
        setPortal(null);
        setActiveTab('card');
        setPushSubscribed(false);
        return;
      }
      setPortal(res);
      writeCachedPortal(res);
      setIsOffline(false);
    } catch (err) {
      if (err?.name === 'AbortError' || reqId !== requestIdRef.current) return;
      if (typeof navigator !== 'undefined' && !navigator.onLine) {
        setIsOffline(true);
      }
    } finally {
      if (reqId === requestIdRef.current) {
        inFlightRef.current = false;
        setLoading(false);
        setRefreshing(false);
      }
    }
  }, []);

  useEffect(() => {
    const onOnline = () => {
      setIsOffline(false);
      if (token) loadPortal(token, { silent: true, force: true });
    };
    const onOffline = () => setIsOffline(true);
    window.addEventListener('online', onOnline);
    window.addEventListener('offline', onOffline);
    return () => {
      window.removeEventListener('online', onOnline);
      window.removeEventListener('offline', onOffline);
    };
  }, [token, loadPortal]);

  useEffect(() => {
    if (token) {
      loadPortal(token, { silent: Boolean(readCachedPortal()), force: true });
    }
  }, [token, loadPortal]);

  useEffect(() => {
    if (!token) return;

    const id = setInterval(() => {
      if (document.visibilityState === 'visible' && navigator.onLine) {
        loadPortal(token, { silent: true });
      }
    }, FOREGROUND_HEARTBEAT_MS);

    const onVisible = () => {
      if (document.visibilityState === 'visible' && Date.now() - lastFetchAtRef.current >= VISIBILITY_COOLDOWN_MS) {
        loadPortal(token, { silent: true });
      }
    };

    const onSwMessage = (ev) => {
      if (ev?.data?.type === 'ROMA_PUSH_RECEIVED') {
        loadPortal(token, { silent: true, force: true });
      }
    };

    document.addEventListener('visibilitychange', onVisible);
    navigator.serviceWorker?.addEventListener('message', onSwMessage);
    return () => {
      clearInterval(id);
      document.removeEventListener('visibilitychange', onVisible);
      navigator.serviceWorker?.removeEventListener('message', onSwMessage);
    };
  }, [token, loadPortal]);

  const handleAuthenticated = useCallback((newToken, customer) => {
    requestIdRef.current++;
    if (abortControllerRef.current) {
      try { abortControllerRef.current.abort(); } catch { }
      abortControllerRef.current = null;
    }
    inFlightRef.current = false;
    lastFetchAtRef.current = 0;
    setActiveTab('card');
    setPushSubscribed(false);
    setOauthError('');
    setPhonePromptDismissed(false);
    saveToken(newToken);
    setToken(newToken);
    const initial = { ok: true, customer, settings: {}, rewards: [], transactions: [], notifications: [] };
    setPortal(initial);
    writeCachedPortal(initial);
  }, []);

  useEffect(() => {
    let active = true;
    exchangeOAuthCallback()
      .then((res) => {
        if (!active) return;
        if (!res) {
          setOauthBusy(false);
          return;
        }
        if (res.ok && res.token && res.customer) {
          handleAuthenticated(res.token, res.customer);
          showToast('أهلاً بك في ROMA Club ✨');
        } else {
          setOauthError(res.message || 'تعذر إتمام تسجيل الدخول بحساب Google.');
        }
        setOauthBusy(false);
      })
      .catch(() => {
        if (!active) return;
        setOauthError('تعذر الاتصال بخدمة Google حالياً. حاول مجدداً.');
        setOauthBusy(false);
      });
    return () => {
      active = false;
    };
  }, [handleAuthenticated, showToast]);

  const handleSavePhone = async (e) => {
    e.preventDefault();
    if (!token) return;
    setPhoneError('');
    setPhoneSaving(true);
    try {
      const res = await completeCustomerProfile(token, { phone: phoneInput });
      if (!res?.ok) {
        setPhoneError(res?.message || 'يرجى إدخال رقم هاتف صحيح.');
        return;
      }
      setPortal((prev) => {
        if (!prev) return prev;
        const updated = { ...prev, customer: res.customer || { ...prev.customer, phone: phoneInput } };
        writeCachedPortal(updated);
        return updated;
      });
      setPhoneInput('');
      setPhonePromptDismissed(true);
      showToast('تم حفظ رقم هاتفك بنجاح ✓');
    } catch (err) {
      setPhoneError(err?.message || 'تعذر حفظ رقم الهاتف.');
    } finally {
      setPhoneSaving(false);
    }
  };

  const handleLogout = async () => {
    const oldToken = token;
    requestIdRef.current++;
    if (abortControllerRef.current) {
      try { abortControllerRef.current.abort(); } catch { }
      abortControllerRef.current = null;
    }
    inFlightRef.current = false;
    lastFetchAtRef.current = 0;

    let endpoint = null;
    try {
      if ('serviceWorker' in navigator && 'PushManager' in window) {
        const reg = await navigator.serviceWorker.ready;
        const sub = await reg?.pushManager?.getSubscription();
        if (sub) {
          endpoint = sub.endpoint || null;
          await sub.unsubscribe().catch(() => {});
        }
      }
    } catch {
      // ignore push cleanup errors
    }

    saveToken('');
    writeCachedPortal(null);
    setToken('');
    setPortal(null);
    setActiveTab('card');
    setPushSubscribed(false);
    if (oldToken) await logoutCustomer(oldToken, endpoint);
  };

  const handleShareCardLink = async () => {
    const shareData = {
      title: 'ROMA Club ☕ — بطاقة الولاء الرقمية',
      text: 'سجّل في بطاقة ROMA Club لمقهى روما واحصل على النقاط والهدايا والعروض الفورية!',
      url: ROMA_CLUB_URL,
    };

    try {
      if (navigator.share) {
        await navigator.share(shareData);
        showToast('تمت مشاركة رابط البطاقة ✨');
      } else if (navigator.clipboard?.writeText) {
        await navigator.clipboard.writeText(ROMA_CLUB_URL);
        showToast('تم نسخ رابط romaclub.netlify.app ✓');
      }
    } catch {
      // cancelled
    }
  };

  const jumpToPushSetup = () => {
    if (pushSubscribed) {
      openNotificationsTab();
      return;
    }
    const { isIos, isIosAltBrowser, isStandalone } = detectIosPushEnv();
    setActiveTab('card');
    setPushHighlight(true);
    if (pushHighlightTimerRef.current) clearTimeout(pushHighlightTimerRef.current);
    pushHighlightTimerRef.current = setTimeout(() => setPushHighlight(false), 2200);

    setTimeout(() => {
      document.getElementById('roma-push-card')?.scrollIntoView({ behavior: 'smooth', block: 'center' });
    }, 100);

    if (isIos && !isStandalone && isIosAltBrowser) {
      showToast('على iPhone: افتح الرابط في Safari وأضفه للشاشة الرئيسية أولاً');
    } else if (isIos && !isStandalone) {
      showToast('على iPhone: أضف ROMA Club للشاشة الرئيسية من Safari أولاً ⬆️');
    } else {
      showToast('اضغط زر «تفعيل الإشعارات» بالأسفل 🔔');
    }
  };

  const progress = useMemo(
    () => computeProgress(portal?.customer, portal?.settings),
    [portal]
  );

  const tierProgress = useMemo(
    () => computeTierProgress(portal?.customer, portal?.settings),
    [portal]
  );

  const earnRuleText = useMemo(
    () => formatEarnRuleSummaryAr(portal?.settings),
    [portal?.settings]
  );

  const availableRewards = useMemo(
    () => (portal?.rewards || []).filter((r) => isRewardAvailable(r)),
    [portal]
  );

  const pastRewards = useMemo(
    () => (portal?.rewards || []).filter((r) => !isRewardAvailable(r)),
    [portal]
  );

  const visibleNotifications = useMemo(
    () => filterNotificationsSinceJoin(portal?.notifications, portal?.customer?.created_at),
    [portal]
  );

  const unreadCount = useMemo(
    () => countUnreadNotifications(visibleNotifications, portal?.customer?.last_notif_read_at),
    [visibleNotifications, portal?.customer?.last_notif_read_at]
  );

  const openNotificationsTab = useCallback(() => {
    setActiveTab('notifs');
    if (unreadCount > 0 && token) {
      const nowIso = new Date().toISOString();
      markNotificationsRead(token);
      setPortal((prev) => {
        if (!prev) return prev;
        const updated = {
          ...prev,
          customer: prev.customer ? { ...prev.customer, last_notif_read_at: nowIso } : prev.customer,
          notifications: (prev.notifications || []).map((n) => ({ ...n, is_read: true })),
        };
        writeCachedPortal(updated);
        return updated;
      });
    }
  }, [unreadCount, token]);

  const handleDeleteNotification = useCallback((notifId, e) => {
    if (e) e.stopPropagation();
    if (!notifId || !token) return;
    setPortal((prev) => {
      if (!prev) return prev;
      const updated = {
        ...prev,
        notifications: (prev.notifications || []).filter((n) => n.id !== notifId),
      };
      writeCachedPortal(updated);
      return updated;
    });
    setSelectedNotif((prev) => (prev?.id === notifId ? null : prev));
    showToast('تم حذف الإشعار ✓');
    deleteCustomerNotification(token, notifId);
  }, [token, showToast]);

  const handleClearAllNotifications = useCallback(() => {
    if (!token || visibleNotifications.length === 0) return;
    const nowIso = new Date().toISOString();
    setPortal((prev) => {
      if (!prev) return prev;
      const updated = {
        ...prev,
        customer: prev.customer ? { ...prev.customer, last_notif_read_at: nowIso } : prev.customer,
        notifications: [],
      };
      writeCachedPortal(updated);
      return updated;
    });
    setSelectedNotif(null);
    showToast('تم مسح جميع الإشعارات ✓');
    clearCustomerNotifications(token);
  }, [token, visibleNotifications.length, showToast]);

  const firstName = useMemo(() => {
    const raw = (portal?.customer?.full_name || '').trim();
    return raw ? raw.split(/\s+/)[0] : '';
  }, [portal?.customer?.full_name]);

  if (oauthBusy) {
    return (
      <div className="min-h-[100dvh] roma-bg-shell flex flex-col items-center justify-center text-[#5C1422] gap-3 px-6 text-center">
        <Coffee className="w-10 h-10 animate-bounce" />
        <p className="text-sm font-extrabold">جاري تأكيد حساب Google وتجهيز بطاقتك...</p>
      </div>
    );
  }

  if (!token) {
    return <AuthScreen onAuthenticated={handleAuthenticated} externalError={oauthError} oauthBusy={oauthBusy} />;
  }

  if (loading && !portal) {
    return (
      <div className="min-h-[100dvh] roma-bg-shell flex flex-col items-center justify-center text-[#5C1422] gap-3">
        <Coffee className="w-10 h-10 animate-bounce" />
        <p className="text-sm font-extrabold">جاري تحميل بطاقة ROMA Club...</p>
      </div>
    );
  }

  if (!loading && !portal) {
    return (
      <div className="min-h-[100dvh] roma-bg-shell flex flex-col items-center justify-center text-[#2B1017] px-6 text-center gap-4">
        <Coffee className="w-12 h-12 text-[#6E182B]" />
        <h2 className="text-lg font-black">تعذر تحميل بيانات البطاقة حالياً</h2>
        <p className="text-xs text-[#6E544E] max-w-xs leading-relaxed">
          تحقق من اتصالك بالإنترنت وأعد المحاولة لعرض باركود بطاقتك ورصيد نقاطك.
        </p>
        <div className="flex gap-2">
          <button
            type="button"
            onClick={() => loadPortal(token, { silent: false, force: true })}
            className="px-5 py-2.5 rounded-full bg-[#6E182B] text-white text-sm font-bold active:scale-95 transition-transform shadow-sm"
          >
            إعادة المحاولة
          </button>
          <button
            type="button"
            onClick={handleLogout}
            className="px-4 py-2.5 rounded-full bg-white border border-[#6E182B]/20 text-[#5C1422] text-sm font-bold active:scale-95 transition-transform"
          >
            تسجيل الخروج
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="min-h-[100dvh] w-full max-w-full overflow-x-hidden roma-bg-shell text-[#2B1017] pb-[calc(env(safe-area-inset-bottom,0px)+108px)]">
      {/* Frosted Light Ivory Apple Header */}
      <header className="sticky top-0 z-30 roma-glass border-b border-[#5C1422]/10 pt-[calc(env(safe-area-inset-top,0px)+10px)] pb-3 pl-[max(16px,env(safe-area-inset-left))] pr-[max(16px,env(safe-area-inset-right))]">
        <div className="max-w-lg mx-auto flex items-center justify-between gap-2">
          <div className="flex items-center gap-2.5 min-w-0">
            <img src="/icon.png" alt="ROMA" className="w-9 h-9 rounded-xl shadow-sm border border-[#5C1422]/15 shrink-0" />
            <div className="min-w-0">
              <h1 className="text-sm font-black text-[#4C152A] leading-tight truncate">
                {firstName ? `أهلاً، ${firstName}` : 'ROMA Club'}
              </h1>
              <p className="text-[10.5px] text-[#7A5C54] font-bold truncate">بطاقتك في مقهى روما</p>
            </div>
          </div>

          <div className="flex items-center gap-1.5 shrink-0">
            <button
              type="button"
              onClick={jumpToPushSetup}
              className={`relative px-2.5 py-2 rounded-full border text-[11px] font-bold flex items-center gap-1 active:scale-95 transition-transform ${
                pushSubscribed
                  ? 'bg-[#ECF8F1] border-[#B9E4CA] text-[#1D5E3A]'
                  : 'bg-white border-[#6E182B]/15 text-[#5C1422] shadow-sm'
              }`}
              title={pushSubscribed ? 'الإشعارات مفعّلة' : 'اضغط لتفعيل الإشعارات'}
            >
              {pushSubscribed ? (
                <Bell className="w-3.5 h-3.5" />
              ) : (
                <>
                  <BellRing className="w-3.5 h-3.5" />
                  <span className="absolute -top-0.5 -right-0.5 w-2.5 h-2.5 rounded-full bg-[#C98A2C] animate-ping" />
                  <span className="absolute -top-0.5 -right-0.5 w-2.5 h-2.5 rounded-full bg-[#C98A2C]" />
                </>
              )}
            </button>

            <button
              type="button"
              onClick={handleShareCardLink}
              className="p-2 rounded-full bg-white border border-[#5C1422]/12 text-[#5C1422] shadow-sm active:scale-95 transition-transform"
              title="مشاركة رابط ROMA Club"
              aria-label="مشاركة الرابط"
            >
              {toastMsg ? <Check className="w-4 h-4 text-emerald-700" /> : <Share2 className="w-4 h-4" />}
            </button>

            <button
              type="button"
              onClick={() => loadPortal(token, { silent: true, force: true })}
              className="p-2 rounded-full bg-white border border-[#5C1422]/12 text-[#5C1422] shadow-sm active:scale-95 transition-transform"
              title="تحديث الرصيد"
              aria-label="تحديث الرصيد"
            >
              <RefreshCw className={`w-4 h-4 ${refreshing ? 'animate-spin' : ''}`} />
            </button>

            <button
              type="button"
              onClick={handleLogout}
              className="p-2 rounded-full bg-[#FDEEEF] border border-[#F2C3C8] text-[#9A1B29] active:scale-95 transition-transform"
              title="تسجيل الخروج"
              aria-label="تسجيل الخروج"
            >
              <LogOut className="w-4 h-4" />
            </button>
          </div>
        </div>
      </header>

      {/* Inline Feedback Toast */}
      {toastMsg && (
        <div className="fixed top-[calc(env(safe-area-inset-top,0px)+72px)] inset-x-4 z-40 max-w-sm mx-auto rounded-full bg-[#4C152A] text-white text-xs font-bold px-5 py-2.5 text-center shadow-xl">
          {toastMsg}
        </div>
      )}

      {/* Main Content */}
      <main className="w-full max-w-lg mx-auto overflow-x-hidden pt-4 space-y-4 pl-[max(16px,env(safe-area-inset-left))] pr-[max(16px,env(safe-area-inset-right))]">
        {isOffline && (
          <div className="rounded-2xl bg-[#FFF6E5] border border-[#F0D39A] px-3.5 py-2.5 flex items-center gap-2 text-[11.5px] text-[#7A4B00] font-bold">
            <WifiOff className="w-4 h-4 shrink-0" />
            <span>لا يوجد اتصال بالإنترنت — بطاقتك محفوظة وتعمل للمسح لدى الكاشير بشكل طبيعي!</span>
          </div>
        )}

        {activeTab === 'card' && (
          <>
            <BarcodeCard customer={portal?.customer} tiersEnabled={progress.tiersEnabled} />

            {/* Optional 1-tap phone completion for Google-only signups */}
            {portal?.customer && !portal.customer.phone && !phonePromptDismissed && (
              <section className="roma-apple-surface rounded-3xl p-4 space-y-2.5 border border-[#E6D4BC]">
                <div className="flex items-start justify-between gap-2">
                  <div className="flex items-center gap-2 min-w-0">
                    <div className="w-8 h-8 rounded-xl bg-[#FAF0E1] text-[#6E182B] flex items-center justify-center shrink-0">
                      <Phone className="w-4 h-4" />
                    </div>
                    <div className="min-w-0">
                      <h3 className="text-xs font-black text-[#2B1017]">أضف رقم هاتفك (اختياري)</h3>
                      <p className="text-[10.5px] text-[#7A5E57] font-semibold">ليتمكن الكاشير من إيجاد كرتك بالهاتف لو نفدت بطارية جهازك.</p>
                    </div>
                  </div>
                  <button
                    type="button"
                    onClick={() => setPhonePromptDismissed(true)}
                    className="p-1 rounded-full text-[#8E7068] hover:text-[#4C152A] shrink-0"
                    aria-label="تخطي"
                  >
                    <X className="w-4 h-4" />
                  </button>
                </div>

                <form onSubmit={handleSavePhone} className="flex items-center gap-2">
                  <input
                    type="tel"
                    inputMode="tel"
                    dir="ltr"
                    value={phoneInput}
                    onChange={(e) => setPhoneInput(e.target.value)}
                    placeholder="059xxxxxxx"
                    className="flex-1 min-w-0 px-3 py-2.5 rounded-2xl bg-[#F8F3EC] border border-[#E6DACB] text-base text-[#2B1017] text-right placeholder-[#A58F87] focus:outline-none focus:bg-white focus:border-[#6E182B]"
                  />
                  <button
                    type="submit"
                    disabled={phoneSaving || phoneInput.trim().length < 8}
                    className="px-4 py-2.5 rounded-2xl bg-[#6E182B] text-white text-xs font-extrabold disabled:opacity-50 active:scale-95 transition-transform shrink-0"
                  >
                    {phoneSaving ? 'حفظ...' : 'حفظ'}
                  </button>
                </form>

                {phoneError && (
                  <p className="text-[11px] font-bold text-[#9A1B29]">{phoneError}</p>
                )}
              </section>
            )}

            {/* Prominent Cashback Wallet Balance Card (shown when Wallet mode active or balance > 0) */}
            {progress.showWalletCard && (
              <section className="rounded-3xl bg-gradient-to-l from-[#145A32] to-[#1E7A46] text-white p-4 shadow-[0_10px_28px_rgba(20,90,50,0.22)] space-y-2.5">
                <div className="flex items-center justify-between gap-3">
                  <div className="min-w-0">
                    <p className="text-[11px] font-bold text-[#D4EFDF] flex items-center gap-1.5">
                      <Wallet className="w-3.5 h-3.5 shrink-0" />
                      <span>
                        {progress.isWalletPendingHeadline
                          ? `رصيد قيد التجميع (${progress.points} / ${progress.pointsTarget} نقطة)`
                          : 'رصيد محفظتك المتاح للصرف'}
                      </span>
                    </p>
                    <p className="text-3xl font-black tracking-tight mt-0.5 leading-none" dir="ltr">
                      <span className="inline-flex items-baseline gap-1">
                        <span>{progress.walletHeadlineAmount.toFixed(2)}</span>
                        <span className="text-base font-extrabold text-[#D4EFDF]">₪</span>
                      </span>
                    </p>
                    <p className="text-[10.5px] text-[#E6F7ED]/90 font-semibold mt-1.5 leading-snug">
                      {progress.isWalletPendingHeadline
                        ? `يُفتح للصرف تلقائياً عند بلوغ ${progress.pointsCreditValue.toFixed(2)} ₪`
                        : 'اخصمه مباشرة عند الكاشير — والباقي يبقى بمحفظتك'}
                    </p>
                  </div>
                  <div className="w-12 h-12 rounded-2xl bg-white/15 border border-white/25 flex items-center justify-center shrink-0">
                    <Wallet className="w-6 h-6 text-white" />
                  </div>
                </div>

                {progress.autoRewardType === 'WalletCredit' &&
                  progress.walletConversionMode === 'OnGoal' &&
                  progress.walletBalance > 0 &&
                  progress.pointsPendingValueIls > 0 && (
                    <div className="rounded-2xl bg-white/14 border border-white/20 px-3 py-2 flex items-center justify-between gap-2">
                      <span className="text-[10.5px] font-bold text-[#E6F7ED] truncate">
                        قيمة نقاطك الحالية ({progress.points} نقطة)
                      </span>
                      <span className="px-2.5 py-0.5 rounded-full bg-white text-[#145A32] text-xs font-black shrink-0" dir="ltr">
                        +{progress.pointsPendingValueIls.toFixed(2)} ₪
                      </span>
                    </div>
                  )}
              </section>
            )}

            {/* 3-Tile Apple Bento Summary Grid */}
            <section className="grid grid-cols-3 gap-2.5">
              <div className="roma-apple-surface rounded-2xl p-3 text-center">
                <p className="text-[10.5px] font-bold text-[#7A5E57]">نقاطك الحالية</p>
                <p className="text-2xl font-black text-[#5C1422] leading-tight mt-0.5">{progress.points}</p>
                <p className="text-[10px] font-semibold text-[#9A7E75]">نقطة</p>
              </div>
              <button
                type="button"
                onClick={() => setActiveTab('rewards')}
                className="roma-apple-surface rounded-2xl p-3 text-center active:scale-[0.98] transition-transform"
              >
                <p className="text-[10.5px] font-bold text-[#7A5E57]">هدايا متاحة</p>
                <p className={`text-2xl font-black leading-tight mt-0.5 ${availableRewards.length > 0 ? 'text-[#1D6B42]' : 'text-[#5C1422]'}`}>
                  {availableRewards.length}
                </p>
                <p className="text-[10px] font-semibold text-[#9A7E75]">جاهزة الآن</p>
              </button>
              <div className="roma-apple-surface rounded-2xl p-3 text-center">
                <p className="text-[10.5px] font-bold text-[#7A5E57]">زياراتك</p>
                <p className="text-2xl font-black text-[#5C1422] leading-tight mt-0.5">{portal?.customer?.total_visits || 0}</p>
                <p className="text-[10px] font-semibold text-[#9A7E75]">زيارة</p>
              </div>
            </section>

            {/* Clear Goals & Rewards Progress Card */}
            <section className="roma-apple-surface rounded-3xl p-4 space-y-3.5">
              <div className="flex items-center justify-between gap-2">
                <h3 className="text-sm font-black text-[#2B1017] flex items-center gap-1.5">
                  <Sparkles className="w-4 h-4 text-[#6E182B]" />
                  <span>أهدافي ومكافآتي</span>
                </h3>
                {progress.autoRewardEnabled && ((progress.showPoints && progress.walletConversionMode !== 'Instant') || progress.showStamps) && (
                  <span className="px-2.5 py-0.5 rounded-full text-[11px] font-bold bg-[#F6EFE6] text-[#5C1422]">
                    {(progress.showPoints && progress.walletConversionMode !== 'Instant') ? `${progress.pointsPercent}%` : `${progress.stampsPercent}%`}
                  </span>
                )}
              </div>

              {progress.showPoints && progress.autoRewardEnabled && progress.walletConversionMode !== 'Instant' && (
                <div className="space-y-1.5">
                  <div className="flex items-center justify-between text-xs font-extrabold">
                    <span className="text-[#5C1422]">هدف النقاط</span>
                    <span className="text-[#2B1017]">
                      {progress.points} / {progress.pointsTarget} نقطة
                    </span>
                  </div>
                  <div className="w-full h-3 rounded-full bg-[#EFE6DC] overflow-hidden">
                    <div
                      className="h-full rounded-full bg-gradient-to-l from-[#6E182B] to-[#B05A4A] transition-all duration-500"
                      style={{ width: `${progress.pointsPercent}%` }}
                    />
                  </div>
                  <p className="text-[11.5px] text-[#5A4039] font-semibold leading-relaxed">
                    {progress.pointsRemaining > 0
                      ? `متبقي لك ${progress.pointsRemaining} نقطة لتكسب: ${progress.pointsGoalRewardLabel}`
                      : `مبروك! أكملت هدف النقاط وستحصل على: ${progress.pointsGoalRewardLabel}`}
                  </p>
                </div>
              )}

              {progress.showStamps && (
                <div className="space-y-2">
                  <div className="flex items-center justify-between text-xs font-extrabold">
                    <span className="text-[#1D6B42]">أختام الزيارات</span>
                    <span className="text-[#2B1017]">
                      {progress.stamps} / {progress.stampsTarget} أختام
                    </span>
                  </div>
                  <div className="grid grid-cols-7 gap-1.5">
                    {Array.from({ length: Math.min(14, progress.stampsTarget) }).map((_, idx) => {
                      const filled = idx < progress.stamps;
                      return (
                        <div
                          key={idx}
                          className={`h-9 rounded-xl flex items-center justify-center border transition-all ${
                            filled
                              ? 'bg-[#6E182B] border-[#6E182B] text-[#F3D9B1] shadow-sm'
                              : 'bg-[#F6EFE6] border-[#E8DDD0] text-[#BCA89D]'
                          }`}
                        >
                          <Coffee className="w-4 h-4" />
                        </div>
                      );
                    })}
                  </div>
                  {progress.autoRewardEnabled && (
                    <p className="text-[11.5px] text-[#5A4039] font-semibold leading-relaxed">
                      {progress.stampsRemaining > 0
                        ? `متبقي لك ${progress.stampsRemaining} ختم لتكسب: ${progress.stampsGoalRewardLabel}`
                        : `مبروك! أكملت هدف الأختام!`}
                    </p>
                  )}
                </div>
              )}

              {tierProgress.enabled && tierProgress.nextTierLabel && (
                <div className="pt-2 border-t border-[#EFE6DC] space-y-1.5">
                  <div className="flex items-center justify-between text-[11.5px] font-extrabold">
                    <span className="text-[#6E182B]">الترقية إلى فئة {tierProgress.nextTierLabel}</span>
                    <span className="text-[#5C1422]">{tierProgress.percent}%</span>
                  </div>
                  <div className="w-full h-2 rounded-full bg-[#EFE6DC] overflow-hidden">
                    <div
                      className="h-full rounded-full bg-[#C98A2C] transition-all duration-500"
                      style={{ width: `${tierProgress.percent}%` }}
                    />
                  </div>
                  <p className="text-[11px] text-[#6E544E] font-semibold">
                    باقي {tierProgress.visitsRemaining} زيارة أو {tierProgress.spentRemaining.toFixed(0)} ₪ للوصول لفئة {tierProgress.nextTierLabel}.
                  </p>
                </div>
              )}

              {/* Live Admin Earn-Rule Pill */}
              <div className="roma-beige-inset rounded-2xl px-3.5 py-2.5 flex items-start gap-2">
                <Info className="w-4 h-4 text-[#6E182B] shrink-0 mt-0.5" />
                <p className="text-[11px] text-[#5C3F38] font-semibold leading-relaxed break-words">{earnRuleText}</p>
              </div>
            </section>

            {/* Quick Available Rewards Preview */}
            {availableRewards.length > 0 && (
              <section
                onClick={() => setActiveTab('rewards')}
                className="rounded-3xl bg-[#ECF8F1] border border-[#B9E4CA] p-4 cursor-pointer active:scale-[0.99] transition-transform shadow-sm"
              >
                <div className="flex items-center justify-between gap-3">
                  <div className="flex items-center gap-3 min-w-0">
                    <div className="w-10 h-10 rounded-2xl bg-[#1D6B42] text-white flex items-center justify-center shrink-0">
                      <Gift className="w-5 h-5" />
                    </div>
                    <div className="min-w-0">
                      <p className="text-sm font-black text-[#175133]">
                        لديك {availableRewards.length} هدية جاهزة الآن!
                      </p>
                      <p className="text-[11px] text-[#286B47] font-semibold mt-0.5 truncate">
                        {availableRewards[0].title} — أبرز الكرت للكاشير
                      </p>
                    </div>
                  </div>
                  <ChevronLeft className="w-5 h-5 text-[#1D6B42] shrink-0" />
                </div>
              </section>
            )}

            <PushBanner
              token={token}
              vapidPublicKey={portal?.settings?.vapid_public_key}
              initialSubscribed={pushSubscribed}
              onSubscribedChange={setPushSubscribed}
              highlighted={pushHighlight}
            />

            {/* Compact 3-Step Strip */}
            <section className="roma-apple-surface rounded-3xl p-3.5">
              <h3 className="text-xs font-black text-[#4C152A] mb-2.5 px-1">كيف تعمل بطاقة ROMA Club؟</h3>
              <div className="grid grid-cols-3 gap-2 text-center">
                <div className="roma-beige-inset rounded-2xl py-2.5 px-2">
                  <span className="w-6 h-6 rounded-full bg-[#6E182B] text-white text-[11px] font-black inline-flex items-center justify-center mb-1">1</span>
                  <p className="text-[11.5px] font-black text-[#2B1017] leading-tight">امسح الكرت</p>
                  <p className="text-[9.5px] text-[#7A5E57] font-semibold mt-0.5">عند الكاشير</p>
                </div>
                <div className="roma-beige-inset rounded-2xl py-2.5 px-2">
                  <span className="w-6 h-6 rounded-full bg-[#6E182B] text-white text-[11px] font-black inline-flex items-center justify-center mb-1">2</span>
                  <p className="text-[11.5px] font-black text-[#2B1017] leading-tight">اكسب رصيد</p>
                  <p className="text-[9.5px] text-[#7A5E57] font-semibold mt-0.5">مع كل طلب</p>
                </div>
                <div className="roma-beige-inset rounded-2xl py-2.5 px-2">
                  <span className="w-6 h-6 rounded-full bg-[#145A32] text-white text-[11px] font-black inline-flex items-center justify-center mb-1">3</span>
                  <p className="text-[11.5px] font-black text-[#2B1017] leading-tight">اخصم فوراً</p>
                  <p className="text-[9.5px] text-[#7A5E57] font-semibold mt-0.5">من فاتورتك</p>
                </div>
              </div>
            </section>
          </>
        )}

        {activeTab === 'rewards' && (
          <section className="space-y-4">
            <h2 className="text-base font-black text-[#2B1017] flex items-center gap-2 px-1">
              <Gift className="w-5 h-5 text-[#6E182B]" />
              <span>هداياي وكوبوناتي</span>
            </h2>

            {/* Ready Now */}
            <div className="space-y-2.5">
              <p className="text-xs font-extrabold text-[#1D6B42] px-1">
                جاهزة للاستخدام الآن ({availableRewards.length})
              </p>

              {availableRewards.length === 0 ? (
                <div className="roma-apple-surface rounded-3xl p-7 text-center">
                  <Gift className="w-10 h-10 text-[#C7B3A8] mx-auto mb-2" />
                  <p className="text-sm font-bold text-[#4C152A]">لا توجد هدايا جاهزة حالياً</p>
                  <p className="text-xs text-[#7A5E57] mt-1 leading-relaxed">
                    استمر بمسح كرتك في كل زيارة لتفتح هداياك تلقائياً!
                  </p>
                </div>
              ) : (
                availableRewards.map((reward) => (
                  <div key={reward.id} className="roma-apple-surface rounded-2xl p-4 border border-[#B9E4CA]">
                    <div className="flex items-start justify-between gap-2">
                      <div>
                        <p className="text-sm font-black text-[#2B1017]">{reward.title}</p>
                        <p className="text-xs font-bold text-[#6E182B] mt-1">
                          {formatRewardBadge(reward)}
                        </p>
                        {reward.expires_at && (
                          <p className="text-[10.5px] text-[#7A5E57] font-semibold mt-1">
                            صالحة حتى: {new Date(reward.expires_at).toLocaleDateString('ar-EG', { day: 'numeric', month: 'short', year: 'numeric' })}
                          </p>
                        )}
                      </div>
                      <span className="px-2.5 py-1 rounded-full text-[10px] font-extrabold bg-[#ECF8F1] text-[#1D6B42] border border-[#B9E4CA] shrink-0">
                        متاحة الآن
                      </span>
                    </div>
                    <button
                      type="button"
                      onClick={() => setActiveTab('card')}
                      className="mt-3 w-full py-2.5 rounded-xl bg-[#6E182B] text-white text-xs font-bold flex items-center justify-center gap-1.5 active:scale-[0.98] transition-transform"
                    >
                      <CheckCircle2 className="w-3.5 h-3.5" />
                      <span>اعرض الباركود لاستخدام الهدية</span>
                    </button>
                  </div>
                ))
              )}
            </div>

            {/* Past / Used / Expired */}
            {pastRewards.length > 0 && (
              <div className="space-y-2.5">
                <p className="text-xs font-extrabold text-[#7A5E57] px-1">
                  الهدايا السابقة ({pastRewards.length})
                </p>
                {pastRewards.map((reward) => (
                  <div key={reward.id} className="roma-beige-inset rounded-2xl p-3.5 opacity-80">
                    <div className="flex items-start justify-between gap-2">
                      <div>
                        <p className="text-sm font-bold text-[#4B3530]">{reward.title}</p>
                        <p className="text-xs text-[#7A5E57] mt-0.5">{formatRewardBadge(reward)}</p>
                      </div>
                      <span className="px-2.5 py-1 rounded-full text-[10px] font-bold bg-[#E8DFD4] text-[#5C4440] shrink-0">
                        {reward.status === 'Redeemed' ? 'تم الاستخدام' : 'منتهية'}
                      </span>
                    </div>
                  </div>
                ))}
              </div>
            )}
          </section>
        )}

        {activeTab === 'notifs' && (
          <section className="space-y-3">
            <div className="flex items-center justify-between gap-2 px-1">
              <h2 className="text-base font-black text-[#2B1017] flex items-center gap-2">
                <Bell className="w-5 h-5 text-[#6E182B]" />
                <span>العروض والإشعارات</span>
              </h2>
              {visibleNotifications.length > 0 && (
                <button
                  type="button"
                  onClick={handleClearAllNotifications}
                  className="px-3 py-1.5 rounded-full bg-[#FDEEEF] border border-[#F2C3C8] text-[#9A1B29] text-[11px] font-extrabold flex items-center gap-1 active:scale-95 transition-transform"
                >
                  <Trash2 className="w-3.5 h-3.5" />
                  <span>مسح الكل</span>
                </button>
              )}
            </div>

            <PushBanner
              compact
              token={token}
              vapidPublicKey={portal?.settings?.vapid_public_key}
              initialSubscribed={pushSubscribed}
              onSubscribedChange={setPushSubscribed}
            />

            {visibleNotifications.length === 0 ? (
              <div className="roma-apple-surface rounded-3xl p-8 text-center">
                <Bell className="w-10 h-10 text-[#C7B3A8] mx-auto mb-2" />
                <p className="text-sm font-bold text-[#4C152A]">لا توجد إشعارات جديدة بعد</p>
                <p className="text-xs text-[#7A5E57] mt-1">
                  ستظهر هنا جميع العروض والهدايا والتحديثات الخاصة بك منذ لحظة تسجيلك.
                </p>
              </div>
            ) : (
              visibleNotifications.map((n) => {
                const meta = getNotifBadgeMeta(n.notif_type);
                const IconComp = meta.icon;
                const bodyText = String(n.body || '');
                const isLong = bodyText.length > 110 || bodyText.split('\n').length > 2;
                return (
                  <article
                    key={n.id}
                    onClick={() => setSelectedNotif(n)}
                    className="roma-apple-surface rounded-2xl p-4 space-y-2 min-w-0 max-w-full overflow-hidden cursor-pointer active:scale-[0.99] transition-transform"
                  >
                    <div className="flex items-start justify-between gap-2 min-w-0">
                      <span className={`px-2.5 py-0.5 rounded-full text-[10.5px] font-extrabold border inline-flex items-center gap-1 shrink-0 ${meta.tone}`}>
                        <IconComp className="w-3 h-3" />
                        {meta.label}
                      </span>
                      <div className="flex items-center gap-1.5 shrink-0">
                        <span className="text-[10.5px] text-[#8E7068] font-semibold flex items-center gap-1">
                          <Clock className="w-3 h-3" />
                          {formatRelativeTimeAr(n.created_at)}
                        </span>
                        <button
                          type="button"
                          onClick={(e) => handleDeleteNotification(n.id, e)}
                          className="p-1.5 rounded-full bg-[#FDEEEF] text-[#9A1B29] hover:bg-[#FAD6D9] active:scale-90 transition-transform"
                          aria-label="حذف الإشعار"
                          title="حذف الإشعار"
                        >
                          <Trash2 className="w-3.5 h-3.5" />
                        </button>
                      </div>
                    </div>
                    <p className="text-sm font-black text-[#2B1017] leading-snug break-words [overflow-wrap:anywhere]">{n.title}</p>
                    <p className="text-xs text-[#5A4039] font-semibold leading-relaxed whitespace-pre-line break-words [overflow-wrap:anywhere] line-clamp-3">
                      {bodyText}
                    </p>
                    {isLong && (
                      <span className="inline-flex items-center gap-1 text-[11px] font-extrabold text-[#6E182B] pt-0.5">
                        اقرأ كامل الإشعار ←
                      </span>
                    )}
                  </article>
                );
              })
            )}
          </section>
        )}

        {activeTab === 'history' && (
          <section className="space-y-3">
            <h2 className="text-base font-black text-[#2B1017] flex items-center gap-2 px-1">
              <History className="w-5 h-5 text-[#6E182B]" />
              <span>سجل زياراتي ونقاطي</span>
            </h2>

            {(portal?.transactions || []).length === 0 ? (
              <div className="roma-apple-surface rounded-3xl p-8 text-center">
                <History className="w-10 h-10 text-[#C7B3A8] mx-auto mb-2" />
                <p className="text-sm font-bold text-[#4C152A]">لم تُسجل زيارات بعد</p>
                <p className="text-xs text-[#7A5E57] mt-1">
                  امسح بطاقتك عند الكاشير لتظهر زياراتك وتفاصيل طلباتك هنا فوراً.
                </p>
              </div>
            ) : (
              (portal?.transactions || []).map((tx) => (
                <div key={tx.id} className="roma-apple-surface rounded-2xl p-4 space-y-2 min-w-0 max-w-full overflow-hidden">
                  <div className="flex items-start justify-between gap-2 min-w-0">
                    <div className="min-w-0 flex-1">
                      <span className="inline-block px-2 py-0.5 rounded-full text-[10px] font-bold bg-[#F6EFE6] text-[#5C1422] mb-1">
                        {formatTxTypeAr(tx.tx_type)}
                      </span>
                      <p className="text-xs font-extrabold text-[#2B1017] leading-snug break-words [overflow-wrap:anywhere]">
                        {tx.notes || formatTxTypeAr(tx.tx_type)}
                      </p>
                    </div>
                    <div className="text-left shrink-0 flex flex-col items-end gap-1">
                      {Number(tx.wallet_delta) !== 0 && (
                        <p className={`text-xs font-black px-2 py-0.5 rounded-full inline-block ${Number(tx.wallet_delta) > 0 ? 'bg-[#E6F7ED] text-[#145A32]' : 'bg-[#FCEEEF] text-[#9A1B29]'}`}>
                          {Number(tx.wallet_delta) > 0 ? `+${Number(tx.wallet_delta).toFixed(2)}` : Number(tx.wallet_delta).toFixed(2)} ₪
                        </p>
                      )}
                      {tx.points_delta !== 0 && (
                        <p className={`text-xs font-black px-2 py-0.5 rounded-full inline-block ${tx.points_delta > 0 ? 'bg-[#ECF8F1] text-[#1D6B42]' : 'bg-[#F8E9ED] text-[#6E182B]'}`}>
                          {tx.points_delta > 0 ? `+${tx.points_delta}` : tx.points_delta} نقطة
                        </p>
                      )}
                      {tx.stamps_delta !== 0 && (
                        <p className={`text-xs font-black px-2 py-0.5 rounded-full inline-block ${tx.stamps_delta > 0 ? 'bg-[#ECF8F1] text-[#1D6B42]' : 'bg-[#F8E9ED] text-[#6E182B]'}`}>
                          {tx.stamps_delta > 0 ? `+${tx.stamps_delta}` : tx.stamps_delta} ختم
                        </p>
                      )}
                    </div>
                  </div>

                  {tx.items_summary && (
                    <p className="roma-beige-inset rounded-xl px-2.5 py-1.5 text-[11px] text-[#5A4039] font-semibold leading-relaxed break-words [overflow-wrap:anywhere]">
                      {tx.items_summary}
                    </p>
                  )}

                  <div className="flex items-center justify-between text-[10.5px] text-[#8E7068] font-semibold pt-0.5 gap-2">
                    <span className="flex items-center gap-1 min-w-0 truncate">
                      <Clock className="w-3 h-3 shrink-0" />
                      {formatExactDateTimeAr(tx.scanned_at || tx.created_at)}
                    </span>
                    {Number(tx.order_total) > 0 && (
                      <span className="font-bold text-[#4C152A] shrink-0">قيمة الفاتورة: {Number(tx.order_total).toFixed(2)} ₪</span>
                    )}
                  </div>
                </div>
              ))
            )}
          </section>
        )}
      </main>

      {/* Apple Reading Sheet Modal for Long Notifications (Prevents Zoom-Out & Layout Break!) */}
      {selectedNotif && (() => {
        const meta = getNotifBadgeMeta(selectedNotif.notif_type);
        const IconComp = meta.icon;
        return (
          <div
            className="fixed inset-0 z-50 bg-[#2B1017]/50 backdrop-blur-sm flex items-end sm:items-center justify-center p-3 sm:p-5"
            onClick={() => setSelectedNotif(null)}
          >
            <div
              className="bg-[#FAF6F0] w-full max-w-lg max-h-[84dvh] rounded-3xl shadow-2xl border border-[#5C1422]/15 flex flex-col overflow-hidden"
              onClick={(e) => e.stopPropagation()}
            >
              <div className="px-5 py-4 border-b border-[#5C1422]/10 flex items-center justify-between gap-2 bg-white">
                <div className="flex items-center gap-2 min-w-0">
                  <span className={`px-2.5 py-0.5 rounded-full text-[11px] font-extrabold border inline-flex items-center gap-1 shrink-0 ${meta.tone}`}>
                    <IconComp className="w-3.5 h-3.5" />
                    {meta.label}
                  </span>
                  <span className="text-[11px] text-[#7A5E57] font-semibold truncate">
                    {formatExactDateTimeAr(selectedNotif.created_at)}
                  </span>
                </div>
                <button
                  type="button"
                  onClick={() => setSelectedNotif(null)}
                  className="w-9 h-9 rounded-full bg-[#F6EFE6] text-[#4C152A] flex items-center justify-center shrink-0"
                  aria-label="إغلاق"
                >
                  <X className="w-5 h-5" />
                </button>
              </div>
              <div className="p-5 overflow-y-auto space-y-3 min-w-0">
                <h3 className="text-base font-black text-[#2B1017] leading-snug break-words [overflow-wrap:anywhere]">
                  {selectedNotif.title}
                </h3>
                <p className="text-sm text-[#4B3530] font-semibold leading-relaxed whitespace-pre-wrap break-words [overflow-wrap:anywhere]">
                  {selectedNotif.body}
                </p>
              </div>
              <div className="px-5 pt-3 pb-[calc(env(safe-area-inset-bottom,0px)+12px)] bg-white border-t border-[#5C1422]/10 flex items-center gap-2">
                <button
                  type="button"
                  onClick={() => handleDeleteNotification(selectedNotif.id)}
                  className="px-4 py-2.5 rounded-2xl bg-[#FDEEEF] border border-[#F2C3C8] text-[#9A1B29] text-sm font-bold flex items-center gap-1.5 active:scale-[0.98] transition-transform shrink-0"
                >
                  <Trash2 className="w-4 h-4" />
                  <span>حذف</span>
                </button>
                <button
                  type="button"
                  onClick={() => setSelectedNotif(null)}
                  className="flex-1 py-2.5 rounded-2xl bg-[#6E182B] text-white text-sm font-bold active:scale-[0.98] transition-transform"
                >
                  إغلاق
                </button>
              </div>
            </div>
          </div>
        );
      })()}

      {/* Frosted Ivory Apple Bottom Tab Bar */}
      <nav className="fixed bottom-0 inset-x-0 z-30 roma-glass border-t border-[#5C1422]/10 pt-2 pb-[calc(env(safe-area-inset-bottom,0px)+10px)] pl-[max(8px,env(safe-area-inset-left))] pr-[max(8px,env(safe-area-inset-right))]">
        <div className="max-w-lg mx-auto grid grid-cols-4 gap-1">
          <button
            type="button"
            onClick={() => setActiveTab('card')}
            className={`py-2 rounded-2xl flex flex-col items-center gap-1 text-[11px] font-extrabold transition-all ${
              activeTab === 'card' ? 'bg-[#6E182B] text-white shadow-sm' : 'text-[#7A5E57]'
            }`}
          >
            <CreditCard className="w-5 h-5" />
            <span>بطاقتي</span>
          </button>

          <button
            type="button"
            onClick={() => setActiveTab('rewards')}
            className={`py-2 rounded-2xl flex flex-col items-center gap-1 text-[11px] font-extrabold relative transition-all ${
              activeTab === 'rewards' ? 'bg-[#6E182B] text-white shadow-sm' : 'text-[#7A5E57]'
            }`}
          >
            <Gift className="w-5 h-5" />
            <span>هداياي</span>
            {availableRewards.length > 0 && (
              <span className="absolute top-1.5 right-[26%] min-w-[16px] h-4 px-1 rounded-full bg-[#1D6B42] text-white text-[9.5px] font-black flex items-center justify-center shadow">
                {availableRewards.length}
              </span>
            )}
          </button>

          <button
            type="button"
            onClick={openNotificationsTab}
            className={`py-2 rounded-2xl flex flex-col items-center gap-1 text-[11px] font-extrabold relative transition-all ${
              activeTab === 'notifs' ? 'bg-[#6E182B] text-white shadow-sm' : 'text-[#7A5E57]'
            }`}
          >
            <Bell className="w-5 h-5" />
            <span>إشعاراتي</span>
            {unreadCount > 0 && (
              <span className="absolute top-1.5 right-[24%] min-w-[16px] h-4 px-1 rounded-full bg-[#C98A2C] text-white text-[9.5px] font-black flex items-center justify-center shadow">
                {unreadCount}
              </span>
            )}
          </button>

          <button
            type="button"
            onClick={() => setActiveTab('history')}
            className={`py-2 rounded-2xl flex flex-col items-center gap-1 text-[11px] font-extrabold transition-all ${
              activeTab === 'history' ? 'bg-[#6E182B] text-white shadow-sm' : 'text-[#7A5E57]'
            }`}
          >
            <History className="w-5 h-5" />
            <span>زياراتي</span>
          </button>
        </div>
      </nav>
    </div>
  );
}
