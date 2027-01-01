import React, { useEffect, useRef, useState } from 'react';
import {
  BellRing,
  BellOff,
  CheckCircle2,
  Download,
  ShieldCheck,
  Smartphone,
  RefreshCw,
  Copy,
  Check,
} from 'lucide-react';
import { savePushSubscription } from '../lib/supabase';
import { ROMA_CLUB_URL, detectIosPushEnv, urlBase64ToUint8Array } from '../lib/loyaltyHelpers';

function requestNotificationPermission() {
  if (typeof Notification === 'undefined' || typeof Notification.requestPermission !== 'function') {
    return Promise.resolve('denied');
  }
  try {
    const result = Notification.requestPermission();
    if (result && typeof result.then === 'function') {
      return result;
    }
    return new Promise((resolve) => {
      Notification.requestPermission((perm) => resolve(perm || 'default'));
    });
  } catch {
    return new Promise((resolve) => {
      try {
        Notification.requestPermission((perm) => resolve(perm || 'default'));
      } catch {
        resolve('denied');
      }
    });
  }
}

export default function PushBanner({
  token,
  vapidPublicKey,
  initialSubscribed,
  onSubscribedChange,
  compact = false,
  highlighted = false,
}) {
  const [subscribed, setSubscribed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState('');
  const [copiedSafariLink, setCopiedSafariLink] = useState(false);
  const [installPrompt, setInstallPrompt] = useState(null);
  const [installedNow, setInstalledNow] = useState(false);
  const [permState, setPermState] = useState(() =>
    typeof Notification !== 'undefined' ? Notification.permission : 'default'
  );
  const swRegRef = useRef(null);

  const { isIos, isIosAltBrowser, isStandalone } = detectIosPushEnv();
  const isSecure = typeof window !== 'undefined' && Boolean(window.isSecureContext);
  const hasPushApi =
    typeof window !== 'undefined' &&
    ('PushManager' in window ||
      (typeof ServiceWorkerRegistration !== 'undefined' && 'pushManager' in ServiceWorkerRegistration.prototype));
  const pushSupported =
    isSecure &&
    typeof navigator !== 'undefined' &&
    'serviceWorker' in navigator &&
    hasPushApi &&
    typeof Notification !== 'undefined';

  // Pre-warm ServiceWorker registration so iOS Standalone PWA taps never lose the user gesture
  useEffect(() => {
    if (!isSecure || typeof navigator === 'undefined' || !('serviceWorker' in navigator)) return;
    let cancelled = false;
    (async () => {
      try {
        const existing = await navigator.serviceWorker.getRegistration('/sw.js');
        if (existing && !cancelled) swRegRef.current = existing;
        const ready = await navigator.serviceWorker.ready;
        if (ready && !cancelled) swRegRef.current = ready;
      } catch {
        // ignore prewarm failures
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [isSecure]);

  const getReadySwRegistration = async (timeoutMs = 10000) => {
    if (swRegRef.current?.active && swRegRef.current?.pushManager) {
      return swRegRef.current;
    }

    const existing = await navigator.serviceWorker.getRegistration('/sw.js').catch(() => null);
    if (!existing) {
      await navigator.serviceWorker.register('/sw.js', { updateViaCache: 'none' }).catch(() => null);
    } else if (existing.active && existing.pushManager) {
      swRegRef.current = existing;
      return existing;
    }

    const ready = await Promise.race([
      navigator.serviceWorker.ready,
      new Promise((_, reject) =>
        setTimeout(() => reject(new Error('تأخر تجهيز خدمة الإشعارات. أعد فتح التطبيق وحاول مجدداً.')), timeoutMs)
      ),
    ]);
    swRegRef.current = ready;
    return ready;
  };

  // Determine THIS device's actual push subscription state (never lock out a 2nd phone via global initialSubscribed!)
  useEffect(() => {
    if (!pushSupported) {
      setSubscribed(false);
      onSubscribedChange?.(false);
      return;
    }

    let cancelled = false;
    (async () => {
      try {
        const currentPerm = Notification.permission;
        if (!cancelled) setPermState(currentPerm);
        if (currentPerm !== 'granted') {
          if (!cancelled) {
            setSubscribed(false);
            onSubscribedChange?.(false);
          }
          return;
        }
        const reg = swRegRef.current || (await navigator.serviceWorker.ready);
        if (!cancelled && reg) swRegRef.current = reg;
        const localSub = await reg.pushManager.getSubscription();
        if (!cancelled) {
          const hasLocal = Boolean(localSub);
          setSubscribed(hasLocal);
          onSubscribedChange?.(hasLocal);
        }
      } catch {
        if (!cancelled) setSubscribed(false);
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [pushSupported, token, onSubscribedChange]);

  // Capture Android/Desktop native PWA install prompt
  useEffect(() => {
    const onBeforeInstall = (e) => {
      e.preventDefault();
      setInstallPrompt(e);
    };
    const onAppInstalled = () => {
      setInstallPrompt(null);
      setInstalledNow(true);
    };
    window.addEventListener('beforeinstallprompt', onBeforeInstall);
    window.addEventListener('appinstalled', onAppInstalled);
    return () => {
      window.removeEventListener('beforeinstallprompt', onBeforeInstall);
      window.removeEventListener('appinstalled', onAppInstalled);
    };
  }, []);

  // Auto-sync an already-granted browser push subscription silently on mount
  useEffect(() => {
    if (!pushSupported || !token || !vapidPublicKey?.trim()) return;
    if (Notification.permission !== 'granted') return;

    let cancelled = false;
    (async () => {
      try {
        const reg = await getReadySwRegistration(8000);
        let sub = await reg.pushManager.getSubscription();
        if (!sub) {
          sub = await reg.pushManager.subscribe({
            userVisibleOnly: true,
            applicationServerKey: urlBase64ToUint8Array(vapidPublicKey.trim()),
          });
        }
        if (sub && !cancelled) {
          const res = await savePushSubscription(token, sub);
          if (res?.ok && !cancelled) {
            setSubscribed(true);
            setPermState('granted');
            onSubscribedChange?.(true);
          }
        }
      } catch {
        // ignore silent sync failures
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [pushSupported, token, vapidPublicKey, onSubscribedChange]);

  const handleInstallPwa = async () => {
    if (!installPrompt) return;
    try {
      installPrompt.prompt();
      const choice = await installPrompt.userChoice;
      if (choice?.outcome === 'accepted') {
        setInstalledNow(true);
      }
      setInstallPrompt(null);
    } catch {
      // ignore
    }
  };

  const handleCopySafariLink = async () => {
    try {
      await navigator.clipboard?.writeText(ROMA_CLUB_URL);
      setCopiedSafariLink(true);
      setTimeout(() => setCopiedSafariLink(false), 2200);
    } catch {
      setFeedback(`انسخ هذا الرابط وافتحه في Safari: ${ROMA_CLUB_URL}`);
    }
  };

  const handleEnablePush = async () => {
    setFeedback('');
    const cleanVapid = String(vapidPublicKey || '').trim();
    if (!cleanVapid) {
      setFeedback('جاري تحميل إعدادات الإشعارات — انتظر ثانية ثم اضغط مجدداً.');
      return;
    }

    setBusy(true);
    try {
      // Request permission IMMEDIATELY inside the tap handler to preserve iOS WebKit user gesture!
      const perm = await requestNotificationPermission();
      setPermState(perm);
      if (perm !== 'granted') {
        if (isIos && isStandalone) {
          setFeedback('إذن الإشعارات مغلق في الآيفون — افتح إعدادات الآيفون ← الإشعارات ← ROMA Club ← السماح بالإشعارات، ثم أعد المحاولة.');
        } else {
          setFeedback('إذن الإشعارات مغلق في المتصفح — اضغط رمز القفل/الإعدادات بجانب عنوان الموقع واختر «السماح بالإشعارات» ثم أعد المحاولة.');
        }
        return;
      }

      const reg = await getReadySwRegistration(10000);
      if (!reg?.pushManager) {
        setFeedback('المتصفح الحالي لا يدعم إشعارات الخلفية. حدّث iOS إلى 16.4 أو أحدث.');
        return;
      }

      const appServerKey = urlBase64ToUint8Array(cleanVapid);
      let sub = await reg.pushManager.getSubscription();
      if (!sub) {
        try {
          sub = await reg.pushManager.subscribe({
            userVisibleOnly: true,
            applicationServerKey: appServerKey,
          });
        } catch (subErr) {
          if (subErr?.name === 'InvalidStateError' || subErr?.name === 'AbortError') {
            const stale = await reg.pushManager.getSubscription().catch(() => null);
            if (stale) await stale.unsubscribe().catch(() => {});
            sub = await reg.pushManager.subscribe({
              userVisibleOnly: true,
              applicationServerKey: appServerKey,
            });
          } else {
            throw subErr;
          }
        }
      }

      const res = await savePushSubscription(token, sub);
      if (res?.ok) {
        setSubscribed(true);
        setFeedback('');
        onSubscribedChange?.(true);
      } else {
        setFeedback('تعذر حفظ اشتراك الإشعارات على الخادم. حاول مجدداً.');
      }
    } catch (err) {
      setFeedback(err?.message || 'تعذر تفعيل الإشعارات على هذا الجهاز.');
    } finally {
      setBusy(false);
    }
  };

  if (compact && subscribed) {
    return null;
  }

  return (
    <div id={compact ? undefined : 'roma-push-card'} className="space-y-2.5">
      {/* Native 1-Click PWA Install Card */}
      {!compact && !isStandalone && !installedNow && installPrompt && (
        <div className="roma-apple-surface rounded-2xl p-3.5 flex items-center justify-between gap-3">
          <div className="flex items-center gap-2.5 min-w-0">
            <div className="w-10 h-10 rounded-xl bg-[#6E182B]/10 flex items-center justify-center shrink-0">
              <Download className="w-5 h-5 text-[#6E182B]" />
            </div>
            <div className="min-w-0">
              <p className="text-xs font-extrabold text-[#2B1017] truncate">ثبّت ROMA Club على شاشتك</p>
              <p className="text-[11px] text-[#7A5E57] font-semibold truncate">يفتح الباركود فوراً حتى بدون إنترنت</p>
            </div>
          </div>
          <button
            type="button"
            onClick={handleInstallPwa}
            className="px-4 py-2 rounded-full bg-[#6E182B] text-white font-bold text-xs shrink-0 active:scale-95 transition-transform shadow-sm"
          >
            تثبيت
          </button>
        </div>
      )}

      {/* Web Push Notifications Card */}
      {subscribed ? (
        <div className="rounded-2xl bg-[#ECF8F1] border border-[#B9E4CA] px-4 py-3 flex items-center gap-2.5 text-xs text-[#1D5E3A] font-bold">
          <CheckCircle2 className="w-4 h-4 text-[#23834E] shrink-0" />
          <span>إشعارات الهدايا والعروض الفورية مفعّلة على هاتفك بنجاح</span>
        </div>
      ) : (
        <div className={`roma-apple-surface rounded-3xl p-4 space-y-3 transition-all ${highlighted ? 'roma-push-highlight' : ''}`}>
          <div className="flex items-start gap-3">
            <div className="w-10 h-10 rounded-2xl bg-[#6E182B]/10 flex items-center justify-center shrink-0">
              {permState === 'denied' ? (
                <BellOff className="w-5 h-5 text-amber-700" />
              ) : (
                <BellRing className="w-5 h-5 text-[#6E182B]" />
              )}
            </div>
            <div className="min-w-0">
              <p className="text-sm font-black text-[#2B1017]">فعّل إشعارات الهدايا والعروض</p>
              <p className="text-[11.5px] text-[#6E544E] font-semibold mt-0.5 leading-relaxed">
                لتصلك نقاطك فور المسح، وعروض مقهى روما الجديدة، وهدية عيد ميلادك مباشرةً على شاشة هاتفك.
              </p>
            </div>
          </div>

          {!isSecure ? (
            <div className="roma-beige-inset rounded-2xl p-3 text-[11px] text-[#5C413A] font-semibold flex items-start gap-2">
              <ShieldCheck className="w-4 h-4 text-[#6E182B] shrink-0 mt-0.5" />
              <span>افتح البطاقة عبر الرابط الآمن (https://romaclub.netlify.app) لتفعيل الإشعارات الفورية.</span>
            </div>
          ) : isIos && !isStandalone && isIosAltBrowser ? (
            <div className="roma-beige-inset rounded-2xl p-3 text-[11.5px] text-[#4B322C] font-semibold space-y-2">
              <div className="flex items-center gap-1.5 text-[#6E182B] font-extrabold">
                <Smartphone className="w-4 h-4 shrink-0" />
                <span>تفعيل إشعارات iPhone يتطلب Safari</span>
              </div>
              <p className="leading-relaxed">
                شركة Apple تسمح بالإشعارات على iPhone فقط عند تثبيت البطاقة من <strong>Safari</strong>. انسخ الرابط، افتحه في Safari، ثم اختر <strong>«إضافة إلى الشاشة الرئيسية»</strong>.
              </p>
              <button
                type="button"
                onClick={handleCopySafariLink}
                className="w-full py-2.5 rounded-2xl bg-[#6E182B] text-white font-bold text-xs flex items-center justify-center gap-1.5 active:scale-[0.98] transition-transform"
              >
                {copiedSafariLink ? <Check className="w-4 h-4" /> : <Copy className="w-4 h-4" />}
                <span>{copiedSafariLink ? 'تم نسخ الرابط ✓ افتحه في Safari' : 'نسخ الرابط لفتحه في Safari'}</span>
              </button>
            </div>
          ) : isIos && !isStandalone ? (
            <div className="roma-beige-inset rounded-2xl p-3 text-[11.5px] text-[#4B322C] font-semibold space-y-1.5">
              <div className="flex items-center gap-1.5 text-[#6E182B] font-extrabold">
                <Smartphone className="w-4 h-4 shrink-0" />
                <span>لتفعيل الإشعارات على iPhone في 3 خطوات:</span>
              </div>
              <p>1. اضغط زر <strong>المشاركة ⬆️</strong> أسفل متصفح Safari.</p>
              <p>2. اختر <strong>«إضافة إلى الشاشة الرئيسية»</strong>.</p>
              <p>3. افتح <strong>ROMA Club</strong> من الشاشة الرئيسية واضغط <strong>تفعيل الإشعارات</strong>.</p>
            </div>
          ) : pushSupported ? (
            <div className="space-y-2">
              {permState === 'denied' && (
                <div className="rounded-2xl bg-[#FFF6E5] border border-[#F0D39A] p-2.5 text-[11px] text-[#7A4B00] font-semibold leading-relaxed">
                  {isIos && isStandalone ? (
                    <span>إذن الإشعارات مغلق: افتح <strong>إعدادات الآيفون</strong> ← <strong>الإشعارات</strong> ← <strong>ROMA Club</strong> ← فعّل <strong>السماح بالإشعارات</strong>، ثم اضغط إعادة المحاولة.</span>
                  ) : (
                    <span>إذن الإشعارات محظور حالياً: اضغط رمز القفل بجانب رابط <strong>romaclub.netlify.app</strong> ← الإشعارات ← <strong>سماح</strong>، ثم أعد المحاولة.</span>
                  )}
                </div>
              )}
              <button
                type="button"
                disabled={busy}
                onClick={handleEnablePush}
                className="w-full py-3 rounded-2xl bg-[#6E182B] text-white font-bold text-xs sm:text-sm shadow-[0_6px_16px_rgba(110,24,43,0.22)] hover:brightness-110 active:scale-[0.98] transition-all disabled:opacity-50 flex items-center justify-center gap-2"
              >
                {busy ? (
                  <>
                    <RefreshCw className="w-4 h-4 animate-spin" />
                    <span>جاري تفعيل الإشعارات...</span>
                  </>
                ) : (
                  <>
                    <BellRing className="w-4 h-4" />
                    <span>{permState === 'denied' ? 'إعادة محاولة تفعيل الإشعارات' : 'تفعيل إشعارات الجوال الآن'}</span>
                  </>
                )}
              </button>
            </div>
          ) : (
            <p className="text-[11px] text-[#7A5E57] font-semibold leading-relaxed">
              {isIos
                ? 'لتفعيل الإشعارات الفورية على iPhone، حدّث النظام إلى iOS 16.4 أو أحدث وافتح ROMA Club من الشاشة الرئيسية.'
                : 'ثبّت التطبيق على الشاشة الرئيسية لمتابعة كافة عروضك وهداياك بسهولة.'}
            </p>
          )}

          {feedback && <p className="text-[11px] text-[#A4161A] font-bold leading-relaxed">{feedback}</p>}
        </div>
      )}
    </div>
  );
}
