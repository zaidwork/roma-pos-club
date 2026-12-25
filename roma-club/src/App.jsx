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
} from 'lucide-react';
import AuthScreen from './components/AuthScreen';
import BarcodeCard from './components/BarcodeCard';
import PushBanner from './components/PushBanner';
import {
  fetchCustomerPortal,
  getSavedToken,
  logoutCustomer,
  markNotificationsRead,
  saveToken,
} from './lib/supabase';
import {
  ROMA_CLUB_URL,
  computeProgress,
  countUnreadNotifications,
  filterNotificationsSinceJoin,
  formatRelativeTimeAr,
  formatRewardBadge,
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
      return { label: 'هدية', icon: Gift, tone: 'text-emerald-300 bg-emerald-500/15 border-emerald-400/35' };
    case 'Birthday':
      return { label: 'عيد ميلاد', icon: Cake, tone: 'text-pink-300 bg-pink-500/15 border-pink-400/35' };
    case 'Points':
      return { label: 'نقاطك', icon: Sparkles, tone: 'text-amber-300 bg-amber-500/15 border-amber-400/35' };
    case 'Offer':
      return { label: 'عرض روما', icon: Megaphone, tone: 'text-[#E6C49F] bg-[#E6C49F]/15 border-[#E6C49F]/35' };
    default:
      return { label: 'إشعار', icon: Bell, tone: 'text-[#E6C49F] bg-[#E6C49F]/10 border-[#E6C49F]/25' };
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
      // Keep last cached portal state so barcode works 100% offline in the cafe!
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

  // Online / offline network badge listeners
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

  // Initial silent hydration when logged in
  useEffect(() => {
    if (token) {
      loadPortal(token, { silent: Boolean(readCachedPortal()), force: true });
    }
  }, [token, loadPortal]);

  // Smart Free-Tier Refresh Engine:
  // 1) Instant refresh when a Web Push notification arrives (e.g., right after laser scan!)
  // 2) Instant refresh when returning to foreground (with 15s cooldown to avoid spam)
  // 3) Light 60s heartbeat ONLY while the app tab is visible (0 requests when locked/minimized!)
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

  const handleAuthenticated = (newToken, customer) => {
    requestIdRef.current++;
    if (abortControllerRef.current) {
      try { abortControllerRef.current.abort(); } catch { }
      abortControllerRef.current = null;
    }
    inFlightRef.current = false;
    lastFetchAtRef.current = 0;
    setActiveTab('card');
    setPushSubscribed(false);
    saveToken(newToken);
    setToken(newToken);
    const initial = { ok: true, customer, settings: {}, rewards: [], transactions: [], notifications: [] };
    setPortal(initial);
    writeCachedPortal(initial);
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
    setActiveTab('card');
    setTimeout(() => {
      document.getElementById('roma-push-card')?.scrollIntoView({ behavior: 'smooth', block: 'center' });
    }, 80);
  };

  const progress = useMemo(
    () => computeProgress(portal?.customer, portal?.settings),
    [portal]
  );

  const availableRewards = useMemo(
    () => (portal?.rewards || []).filter((r) => isRewardAvailable(r)),
    [portal]
  );

  // Strictly enforce join-date filtering (defense-in-depth alongside Supabase SQL)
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

  if (!token) {
    return <AuthScreen onAuthenticated={handleAuthenticated} />;
  }

  if (loading && !portal) {
    return (
      <div className="min-h-[100dvh] roma-bg-shell flex flex-col items-center justify-center text-[#E6C49F] gap-3">
        <Coffee className="w-10 h-10 animate-bounce" />
        <p className="text-sm font-extrabold">جاري تحميل بطاقة ROMA Club...</p>
      </div>
    );
  }

  if (!loading && !portal) {
    return (
      <div className="min-h-[100dvh] roma-bg-shell flex flex-col items-center justify-center text-[#FAF5EE] px-6 text-center gap-4">
        <Coffee className="w-12 h-12 text-[#E6C49F]" />
        <h2 className="text-lg font-black">تعذر تحميل بيانات البطاقة حالياً</h2>
        <p className="text-xs text-[#E6C49F]/80 max-w-xs leading-relaxed">
          تحقق من اتصالك بالإنترنت وأعد المحاولة لعرض باركود بطاقتك ورصيد نقاطك.
        </p>
        <div className="flex gap-2">
          <button
            type="button"
            onClick={() => loadPortal(token, { silent: false, force: true })}
            className="px-5 py-2.5 rounded-xl bg-[#E6C49F] text-[#270811] text-sm font-black active:scale-95 transition-transform"
          >
            إعادة المحاولة
          </button>
          <button
            type="button"
            onClick={handleLogout}
            className="px-4 py-2.5 rounded-xl bg-[#35111B] border border-[#E6C49F]/30 text-[#E6C49F] text-sm font-bold active:scale-95 transition-transform"
          >
            تسجيل الخروج
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="min-h-[100dvh] roma-bg-shell text-[#FAF5EE] pb-24">
      {/* Top Glass Header (Safe-Area Aware) */}
      <header className="sticky top-0 z-30 roma-glass border-b border-[#E6C49F]/15 px-3.5 pt-[max(10px,env(safe-area-inset-top))] pb-2.5">
        <div className="max-w-lg mx-auto flex items-center justify-between gap-2">
          <div className="flex items-center gap-2 min-w-0">
            <img src="/icon.png" alt="ROMA" className="w-8 h-8 rounded-xl border border-[#E6C49F]/30 shrink-0" />
            <div className="min-w-0">
              <h1 className="text-sm font-black text-white leading-none truncate">ROMA Club</h1>
              <p className="text-[10px] text-[#E6C49F]/80 font-bold mt-0.5 truncate">مقهى روما</p>
            </div>
          </div>

          <div className="flex items-center gap-1.5 shrink-0">
            {/* Always-Accessible Push Bell Status Pill */}
            <button
              type="button"
              onClick={jumpToPushSetup}
              className={`relative px-2.5 py-2 rounded-xl border text-[11px] font-extrabold flex items-center gap-1 active:scale-95 transition-transform ${
                pushSubscribed
                  ? 'bg-emerald-950/50 border-emerald-500/35 text-emerald-300'
                  : 'bg-[#35111B] border-[#E6C49F]/45 text-[#E6C49F]'
              }`}
              title={pushSubscribed ? 'الإشعارات مفعّلة' : 'اضغط لتفعيل الإشعارات'}
            >
              {pushSubscribed ? (
                <Bell className="w-3.5 h-3.5 text-emerald-400" />
              ) : (
                <>
                  <BellRing className="w-3.5 h-3.5 text-[#E6C49F]" />
                  <span className="hidden xs:inline">فعّل التنبيه</span>
                  <span className="absolute -top-1 -right-1 w-2.5 h-2.5 rounded-full bg-amber-400 animate-ping" />
                  <span className="absolute -top-1 -right-1 w-2.5 h-2.5 rounded-full bg-amber-400" />
                </>
              )}
            </button>

            <button
              type="button"
              onClick={handleShareCardLink}
              className="p-2 rounded-xl bg-[#270811] border border-[#E6C49F]/20 text-[#E6C49F] active:scale-95 transition-transform"
              title="مشاركة رابط ROMA Club"
              aria-label="مشاركة الرابط"
            >
              {toastMsg ? <Check className="w-4 h-4 text-emerald-400" /> : <Share2 className="w-4 h-4" />}
            </button>

            <button
              type="button"
              onClick={() => loadPortal(token, { silent: true, force: true })}
              className="p-2 rounded-xl bg-[#270811] border border-[#E6C49F]/20 text-[#E6C49F] active:scale-95 transition-transform"
              title="تحديث الرصيد"
              aria-label="تحديث الرصيد"
            >
              <RefreshCw className={`w-4 h-4 ${refreshing ? 'animate-spin' : ''}`} />
            </button>

            <button
              type="button"
              onClick={handleLogout}
              className="p-2 rounded-xl bg-red-950/50 border border-red-800/40 text-red-200 active:scale-95 transition-transform"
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
        <div className="fixed top-16 inset-x-4 z-40 max-w-sm mx-auto rounded-2xl bg-emerald-950/95 border border-emerald-400/45 text-emerald-100 text-xs font-extrabold px-4 py-2.5 text-center shadow-xl">
          {toastMsg}
        </div>
      )}

      {/* Main Content */}
      <main className="max-w-lg mx-auto px-3.5 pt-3.5 space-y-3.5">
        {isOffline && (
          <div className="rounded-2xl bg-amber-950/55 border border-amber-500/40 px-3.5 py-2.5 flex items-center gap-2 text-[11px] text-amber-200 font-bold">
            <WifiOff className="w-4 h-4 text-amber-400 shrink-0" />
            <span>لا يوجد اتصال بالإنترنت — بطاقتك محفوظة وتعمل للمسح لدى الكاشير بشكل طبيعي!</span>
          </div>
        )}

        {activeTab === 'card' && (
          <>
            <BarcodeCard customer={portal?.customer} />

            {/* Live Progress Based on Admin Rules */}
            <section className="rounded-3xl bg-[#230710]/95 border border-[#E6C49F]/20 p-4 space-y-3.5 shadow-md">
              <div className="flex items-center justify-between gap-2">
                <h3 className="text-sm font-black text-white flex items-center gap-1.5">
                  <Sparkles className="w-4 h-4 text-[#E6C49F]" />
                  <span>تقدمك نحو المكافأة القادمة</span>
                </h3>
                <span className="px-2.5 py-0.5 rounded-full text-[11px] font-extrabold bg-[#E6C49F]/10 border border-[#E6C49F]/20 text-[#E6C49F]">
                  الزيارات: {portal?.customer?.total_visits || 0}
                </span>
              </div>

              {progress.showPoints && (
                <div className="space-y-1.5">
                  <div className="flex items-center justify-between text-xs font-extrabold">
                    <span className="text-[#E6C49F]">⭐ رصيد النقاط</span>
                    <span className="text-white">
                      {progress.points} / {progress.pointsTarget} نقطة
                    </span>
                  </div>
                  <div className="w-full h-3 rounded-full bg-[#130307] overflow-hidden border border-[#E6C49F]/15">
                    <div
                      className="h-full rounded-full bg-gradient-to-l from-[#E6C49F] to-[#C8844E] transition-all duration-500"
                      style={{ width: `${progress.pointsPercent}%` }}
                    />
                  </div>
                  <p className="text-[11px] text-[#E6C49F]/80 font-semibold leading-relaxed">
                    {progress.pointsRemaining > 0
                      ? `متبقي ${progress.pointsRemaining} نقطة للحصول على: ${portal?.settings?.auto_reward_title || 'مكافأة روما'}`
                      : 'مبروك! أكملت هدف النقاط 🎉'}
                  </p>
                </div>
              )}

              {progress.showStamps && (
                <div className="space-y-2">
                  <div className="flex items-center justify-between text-xs font-extrabold">
                    <span className="text-emerald-300">☕ أختام الزيارات</span>
                    <span className="text-white">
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
                              ? 'bg-emerald-500/20 border-emerald-400 text-emerald-300'
                              : 'bg-[#130307] border-[#E6C49F]/15 text-[#E6C49F]/25'
                          }`}
                        >
                          <Coffee className="w-4 h-4" />
                        </div>
                      );
                    })}
                  </div>
                </div>
              )}
            </section>

            {/* Quick Available Rewards Preview */}
            {availableRewards.length > 0 && (
              <section
                onClick={() => setActiveTab('rewards')}
                className="rounded-3xl bg-gradient-to-l from-emerald-950/75 to-[#230710] border border-emerald-400/45 p-4 cursor-pointer active:scale-[0.99] transition-transform shadow-md"
              >
                <div className="flex items-center gap-3">
                  <div className="w-10 h-10 rounded-2xl bg-emerald-500/20 border border-emerald-400/40 flex items-center justify-center shrink-0">
                    <Gift className="w-5 h-5 text-emerald-300" />
                  </div>
                  <div className="min-w-0">
                    <p className="text-sm font-black text-emerald-200">
                      لديك {availableRewards.length} هدية جاهزة للاستخدام الآن! 🎉
                    </p>
                    <p className="text-[11px] text-emerald-100/80 font-semibold mt-0.5 truncate">
                      {availableRewards[0].title} — أبرز الكرت للكاشير لاستبدالها
                    </p>
                  </div>
                </div>
              </section>
            )}

            <PushBanner
              token={token}
              vapidPublicKey={portal?.settings?.vapid_public_key}
              initialSubscribed={pushSubscribed}
              onSubscribedChange={setPushSubscribed}
            />
          </>
        )}

        {activeTab === 'rewards' && (
          <section className="space-y-3">
            <h2 className="text-base font-black text-white flex items-center gap-2 px-1">
              <Gift className="w-5 h-5 text-[#E6C49F]" />
              <span>هداياي وكوبوناتي ({availableRewards.length} متاحة)</span>
            </h2>

            {(portal?.rewards || []).length === 0 ? (
              <div className="rounded-3xl bg-[#230710] border border-[#E6C49F]/15 p-8 text-center">
                <Gift className="w-10 h-10 text-[#E6C49F]/40 mx-auto mb-2" />
                <p className="text-sm font-bold text-[#E6C49F]">لا توجد هدايا مضافة حالياً</p>
                <p className="text-xs text-[#E6C49F]/65 mt-1 leading-relaxed">
                  امسح كرتك في كل زيارة لتجمع النقاط وتفتح هداياك تلقائياً!
                </p>
              </div>
            ) : (
              (portal?.rewards || []).map((reward) => {
                const isAvail = isRewardAvailable(reward);
                return (
                  <div
                    key={reward.id}
                    className={`rounded-2xl p-4 border ${
                      isAvail
                        ? 'bg-[#260912] border-emerald-400/45 shadow-md'
                        : 'bg-[#1D060D] border-[#E6C49F]/10 opacity-65'
                    }`}
                  >
                    <div className="flex items-start justify-between gap-2">
                      <div>
                        <p className="text-sm font-black text-white">{reward.title}</p>
                        <p className="text-xs font-bold text-[#E6C49F] mt-1">
                          {formatRewardBadge(reward)}
                        </p>
                      </div>
                      <span
                        className={`px-2.5 py-1 rounded-full text-[10px] font-extrabold shrink-0 ${
                          isAvail
                            ? 'bg-emerald-500/20 text-emerald-300 border border-emerald-400/40'
                            : 'bg-neutral-800 text-neutral-300'
                        }`}
                      >
                        {isAvail ? 'متاحة الآن' : reward.status === 'Redeemed' ? 'تم الاستخدام' : 'منتهية'}
                      </span>
                    </div>
                    {isAvail && (
                      <p className="text-[11px] text-emerald-200/85 font-semibold mt-2 flex items-center gap-1">
                        <CheckCircle2 className="w-3.5 h-3.5 shrink-0" />
                        أبرز الباركود للكاشير لتطبيق هذه الهدية فوراً على فاتورتك
                      </p>
                    )}
                  </div>
                );
              })
            )}
          </section>
        )}

        {activeTab === 'notifs' && (
          <section className="space-y-3">
            <h2 className="text-base font-black text-white flex items-center gap-2 px-1">
              <Bell className="w-5 h-5 text-[#E6C49F]" />
              <span>العروض والإشعارات</span>
            </h2>

            {/* Always show Push Activation Card here too if not yet enabled! */}
            <PushBanner
              compact
              token={token}
              vapidPublicKey={portal?.settings?.vapid_public_key}
              initialSubscribed={pushSubscribed}
              onSubscribedChange={setPushSubscribed}
            />

            {visibleNotifications.length === 0 ? (
              <div className="rounded-3xl bg-[#230710] border border-[#E6C49F]/15 p-8 text-center">
                <Bell className="w-10 h-10 text-[#E6C49F]/40 mx-auto mb-2" />
                <p className="text-sm font-bold text-[#E6C49F]">لا توجد إشعارات جديدة بعد</p>
                <p className="text-xs text-[#E6C49F]/65 mt-1">
                  ستظهر هنا جميع العروض والهدايا والتحديثات الخاصة بك منذ لحظة تسجيلك.
                </p>
              </div>
            ) : (
              visibleNotifications.map((n) => {
                const meta = getNotifBadgeMeta(n.notif_type);
                const IconComp = meta.icon;
                return (
                  <div key={n.id} className="rounded-2xl bg-[#240710] border border-[#E6C49F]/20 p-4 space-y-2">
                    <div className="flex items-start justify-between gap-2">
                      <div className="flex items-center gap-2 min-w-0">
                        <span className={`px-2 py-0.5 rounded-full text-[10px] font-extrabold border flex items-center gap-1 shrink-0 ${meta.tone}`}>
                          <IconComp className="w-3 h-3" />
                          {meta.label}
                        </span>
                        <p className="text-sm font-black text-white truncate">{n.title}</p>
                      </div>
                      <span className="text-[10px] text-[#E6C49F]/70 font-semibold shrink-0 flex items-center gap-1">
                        <Clock className="w-3 h-3" />
                        {formatRelativeTimeAr(n.created_at)}
                      </span>
                    </div>
                    <p className="text-xs text-[#FAF5EE]/85 font-semibold leading-relaxed">{n.body}</p>
                  </div>
                );
              })
            )}
          </section>
        )}

        {activeTab === 'history' && (
          <section className="space-y-3">
            <h2 className="text-base font-black text-white flex items-center gap-2 px-1">
              <History className="w-5 h-5 text-[#E6C49F]" />
              <span>سجل زياراتي ونقاطي</span>
            </h2>

            {(portal?.transactions || []).length === 0 ? (
              <div className="rounded-3xl bg-[#230710] border border-[#E6C49F]/15 p-8 text-center">
                <History className="w-10 h-10 text-[#E6C49F]/40 mx-auto mb-2" />
                <p className="text-sm font-bold text-[#E6C49F]">لم تُسجل زيارات بعد</p>
                <p className="text-xs text-[#E6C49F]/65 mt-1">
                  امسح بطاقتك عند الكاشير لتظهر زياراتك ونقاطك هنا فوراً.
                </p>
              </div>
            ) : (
              (portal?.transactions || []).map((tx) => (
                <div key={tx.id} className="rounded-2xl bg-[#240710] border border-[#E6C49F]/15 p-3.5 flex items-center justify-between gap-2">
                  <div className="min-w-0">
                    <p className="text-xs font-extrabold text-white truncate">{tx.notes || tx.tx_type}</p>
                    <p className="text-[10px] text-[#E6C49F]/65 font-semibold mt-0.5">
                      {formatRelativeTimeAr(tx.created_at)}
                    </p>
                  </div>
                  <div className="text-left shrink-0">
                    {tx.points_delta !== 0 && (
                      <p className={`text-xs font-black ${tx.points_delta > 0 ? 'text-emerald-300' : 'text-amber-300'}`}>
                        {tx.points_delta > 0 ? `+${tx.points_delta}` : tx.points_delta} نقطة
                      </p>
                    )}
                    {tx.stamps_delta !== 0 && (
                      <p className={`text-xs font-black ${tx.stamps_delta > 0 ? 'text-emerald-300' : 'text-amber-300'}`}>
                        {tx.stamps_delta > 0 ? `+${tx.stamps_delta}` : tx.stamps_delta} ختم
                      </p>
                    )}
                  </div>
                </div>
              ))
            )}
          </section>
        )}
      </main>

      {/* Bottom Glass Navigation Bar (Safe-Area Aware) */}
      <nav className="fixed bottom-0 inset-x-0 z-30 roma-glass border-t border-[#E6C49F]/20 px-2 pb-[max(8px,env(safe-area-inset-bottom))] pt-2">
        <div className="max-w-lg mx-auto grid grid-cols-4 gap-1">
          <button
            type="button"
            onClick={() => setActiveTab('card')}
            className={`py-2 rounded-2xl flex flex-col items-center gap-1 text-[11px] font-extrabold transition-all ${
              activeTab === 'card' ? 'bg-[#E6C49F]/15 text-[#E6C49F]' : 'text-[#FAF5EE]/60'
            }`}
          >
            <CreditCard className="w-5 h-5" />
            <span>كرتي</span>
          </button>

          <button
            type="button"
            onClick={() => setActiveTab('rewards')}
            className={`py-2 rounded-2xl flex flex-col items-center gap-1 text-[11px] font-extrabold relative transition-all ${
              activeTab === 'rewards' ? 'bg-[#E6C49F]/15 text-[#E6C49F]' : 'text-[#FAF5EE]/60'
            }`}
          >
            <Gift className="w-5 h-5" />
            <span>الهدايا</span>
            {availableRewards.length > 0 && (
              <span className="absolute top-1 left-3.5 min-w-[18px] h-[18px] px-1 rounded-full bg-emerald-500 text-[#120408] text-[10px] font-black flex items-center justify-center">
                {availableRewards.length}
              </span>
            )}
          </button>

          <button
            type="button"
            onClick={openNotificationsTab}
            className={`py-2 rounded-2xl flex flex-col items-center gap-1 text-[11px] font-extrabold relative transition-all ${
              activeTab === 'notifs' ? 'bg-[#E6C49F]/15 text-[#E6C49F]' : 'text-[#FAF5EE]/60'
            }`}
          >
            <Bell className="w-5 h-5" />
            <span>العروض</span>
            {unreadCount > 0 && (
              <span className="absolute top-1 left-3.5 min-w-[18px] h-[18px] px-1 rounded-full bg-red-500 text-white text-[10px] font-black flex items-center justify-center">
                {unreadCount}
              </span>
            )}
          </button>

          <button
            type="button"
            onClick={() => setActiveTab('history')}
            className={`py-2 rounded-2xl flex flex-col items-center gap-1 text-[11px] font-extrabold transition-all ${
              activeTab === 'history' ? 'bg-[#E6C49F]/15 text-[#E6C49F]' : 'text-[#FAF5EE]/60'
            }`}
          >
            <History className="w-5 h-5" />
            <span>السجل</span>
          </button>
        </div>
      </nav>
    </div>
  );
}
