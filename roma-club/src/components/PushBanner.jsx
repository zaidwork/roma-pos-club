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
      {/* Native 1-Click PWA Install Card (Android / Chrome / Edge) */}
      {!compact && !isStandalone && !installedNow && installPrompt && (
        <div className="rounded-2xl bg-gradient-to-l from-[#330C18] to-[#240710] border border-[#E6C49F]/35 p-3.5 flex items-center justify-between gap-3 shadow-md">
          <div className="flex items-center gap-2.5 min-w-0">
            <div className="w-9 h-9 rounded-xl bg-[#E6C49F]/15 border border-[#E6C49F]/30 flex items-center justify-center shrink-0">
              <Download className="w-4 h-4 text-[#E6C49F]" />
            </div>
            <div className="min-w-0">
              <p className="text-xs font-extrabold text-white truncate">ثبّت ROMA Club كتطبيق سريع</p>
              <p className="text-[11px] text-[#E6C49F]/75 font-semibold truncate">يفتح الباركود فوراً حتى بدون إنترنت</p>
            </div>
          </div>
          <button
            type="button"
            onClick={handleInstallPwa}
            className="px-3.5 py-2 rounded-xl bg-[#E6C49F] text-[#22070E] font-black text-xs shrink-0 active:scale-95 transition-transform"
          >
            تثبيت
          </button>
        </div>
      )}

      {/* Web Push Notifications Card */}
      {subscribed ? (
        <div className="rounded-2xl bg-emerald-950/45 border border-emerald-500/35 px-4 py-3 flex items-center gap-2.5 text-xs text-emerald-200 font-bold">
          <CheckCircle2 className="w-4 h-4 text-emerald-400 shrink-0" />
          <span>إشعارات الهدايا والعروض الفورية مفعّلة على هاتفك بنجاح!</span>
        </div>
      ) : (
        <div className="rounded-2xl bg-[#270912] border border-[#E6C49F]/30 p-4 space-y-3 shadow-md">
          <div className="flex items-start gap-2.5">
            <div className="w-10 h-10 rounded-2xl bg-[#E6C49F]/15 border border-[#E6C49F]/35 flex items-center justify-center shrink-0">
              {permState === 'denied' ? (
                <BellOff className="w-5 h-5 text-amber-300" />
              ) : (
                <BellRing className="w-5 h-5 text-[#E6C49F]" />
              )}
            </div>
            <div>
              <p className="text-xs sm:text-sm font-black text-white">فعّل إشعارات الهدايا والعروض الفورية</p>
              <p className="text-[11px] text-[#E6C49F]/80 font-semibold mt-0.5 leading-relaxed">
                لتصلك نقاطك فور المسح، وعروض مقهى روما الجديدة، وهدية عيد ميلادك مباشرةً على شاشة الهاتف.
              </p>
            </div>
          </div>

          {!isSecure ? (
            <div className="rounded-xl bg-[#160409] border border-[#E6C49F]/20 p-3 text-[11px] text-[#E6C49F]/85 font-semibold flex items-start gap-2">
              <ShieldCheck className="w-4 h-4 text-[#E6C49F] shrink-0 mt-0.5" />
              <span>افتح البطاقة عبر الرابط الآمن (https://romaclub.netlify.app) لتفعيل إشعارات الجوال فوراً.</span>
            </div>
          ) : isIos && !isStandalone ? (
            <div className="rounded-xl bg-[#160409] border border-[#E6C49F]/25 p-3 text-[11px] text-[#FAF5EE]/90 font-semibold space-y-1.5">
              <div className="flex items-center gap-1.5 text-[#E6C49F] font-extrabold">
                <Smartphone className="w-4 h-4 shrink-0" />
                <span>لتفعيل الإشعارات على iPhone في 3 خطوات:</span>
              </div>
              <p>1️⃣ اضغط زر <strong>المشاركة ⬆️</strong> في أسفل متصفح Safari.</p>
              <p>2️⃣ اختر <strong>«إضافة إلى الشاشة الرئيسية»</strong> (Add to Home Screen).</p>
              <p>3️⃣ افتح تطبيق <strong>ROMA Club</strong> من الشاشة الرئيسية واضغط <strong>تفعيل الإشعارات</strong>.</p>
            </div>
          ) : pushSupported ? (
            <div className="space-y-2">
              {permState === 'denied' && (
                <div className="rounded-xl bg-amber-950/50 border border-amber-500/35 p-2.5 text-[11px] text-amber-200 font-semibold leading-relaxed">
                  إذن الإشعارات محظور حالياً في المتصفح: اضغط على أيقونة الإعدادات/القفل بجانب رابط <strong>romaclub.netlify.app</strong> ← الإشعارات ← <strong>سماح</strong>، ثم اضغط الزر أدناه.
                </div>
              )}
              <button
                type="button"
                disabled={busy}
                onClick={handleEnablePush}
                className="w-full py-3 rounded-xl bg-gradient-to-l from-[#E6C49F] to-[#CE9868] text-[#22070E] font-black text-xs sm:text-sm shadow-md hover:brightness-105 active:scale-[0.98] transition-all disabled:opacity-50 flex items-center justify-center gap-2"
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
            <p className="text-[11px] text-[#E6C49F]/70 font-semibold">
              ثبّت التطبيق على الشاشة الرئيسية لمتابعة كافة عروضك وهداياك بسهولة.
            </p>
          )}

          {feedback && <p className="text-[11px] text-amber-300 font-bold leading-relaxed">{feedback}</p>}
        </div>
      )}
    </div>
  );
}
