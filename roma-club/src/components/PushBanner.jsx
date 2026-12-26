import React, { useEffect, useState } from 'react';
import { BellRing, BellOff, CheckCircle2, Download, ShieldCheck, Smartphone, RefreshCw } from 'lucide-react';
import { savePushSubscription } from '../lib/supabase';
import { urlBase64ToUint8Array } from '../lib/loyaltyHelpers';

export default function PushBanner({
  token,
  vapidPublicKey,
  initialSubscribed,
  onSubscribedChange,
  compact = false,
}) {
  const [subscribed, setSubscribed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState('');
  const [installPrompt, setInstallPrompt] = useState(null);
  const [installedNow, setInstalledNow] = useState(false);
  const [permState, setPermState] = useState(() =>
    typeof Notification !== 'undefined' ? Notification.permission : 'default'
  );

  const isIos = /iPad|iPhone|iPod/.test(navigator.userAgent);
  const isStandalone =
    window.matchMedia?.('(display-mode: standalone)').matches || window.navigator.standalone === true;
  const isSecure = Boolean(window.isSecureContext);
  const pushSupported =
    isSecure && 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;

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
        const reg = await navigator.serviceWorker.ready;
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
    if (!pushSupported || !token || !vapidPublicKey) return;
    if (Notification.permission !== 'granted') return;

    let cancelled = false;
    (async () => {
      try {
        const reg = await navigator.serviceWorker.ready;
        let sub = await reg.pushManager.getSubscription();
        if (!sub) {
          sub = await reg.pushManager.subscribe({
            userVisibleOnly: true,
            applicationServerKey: urlBase64ToUint8Array(vapidPublicKey),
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

  const handleEnablePush = async () => {
    setFeedback('');
    if (!vapidPublicKey) {
      setFeedback('خدمة الإشعارات قيد التفعيل من الإدارة.');
      return;
    }

    setBusy(true);
    try {
      const perm = await Notification.requestPermission();
      setPermState(perm);
      if (perm !== 'granted') {
        setFeedback('إذن الإشعارات مغلق في المتصفح — اضغط رمز القفل/الإعدادات بجانب عنوان الموقع واختر «السماح بالإشعارات» ثم أعد المحاولة.');
        return;
      }

      const reg = await navigator.serviceWorker.ready;
      let sub = await reg.pushManager.getSubscription();
      if (!sub) {
        sub = await reg.pushManager.subscribe({
          userVisibleOnly: true,
          applicationServerKey: urlBase64ToUint8Array(vapidPublicKey),
        });
      }

      const res = await savePushSubscription(token, sub);
      if (res?.ok) {
        setSubscribed(true);
        onSubscribedChange?.(true);
      } else {
        setFeedback('تعذر حفظ اشتراك الإشعارات. حاول مجدداً.');
      }
    } catch (err) {
      setFeedback(err.message || 'تعذر تفعيل الإشعارات على هذا الجهاز.');
    } finally {
      setBusy(false);
    }
  };

  if (compact && subscribed) {
    return null;
  }

  return (
    <div id="roma-push-card" className="space-y-2.5">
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
        <div className="roma-apple-surface rounded-3xl p-4 space-y-3">
          <div className="flex items-start gap-3">
            <div className="w-10 h-10 rounded-2xl bg-[#6E182B]/10 flex items-center justify-center shrink-0">
              {permState === 'denied' ? (
                <BellOff className="w-5 h-5 text-amber-700" />
              ) : (
                <BellRing className="w-5 h-5 text-[#6E182B]" />
              )}
            </div>
            <div>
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
                  إذن الإشعارات محظور حالياً: اضغط رمز القفل بجانب رابط <strong>romaclub.netlify.app</strong> ← الإشعارات ← <strong>سماح</strong>، ثم أعد المحاولة.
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
            <p className="text-[11px] text-[#7A5E57] font-semibold">
              ثبّت التطبيق على الشاشة الرئيسية لمتابعة كافة عروضك وهداياك بسهولة.
            </p>
          )}

          {feedback && <p className="text-[11px] text-[#A4161A] font-bold leading-relaxed">{feedback}</p>}
        </div>
      )}
    </div>
  );
}
