import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  Coffee,
  User,
  Phone,
  Lock,
  Calendar,
  Eye,
  EyeOff,
  Sparkles,
  CheckCircle2,
  AlertCircle,
  Share2,
  Check,
  BellRing,
  Gift,
  RefreshCw,
} from 'lucide-react';
import {
  GOOGLE_CLIENT_ID,
  generateGoogleNoncePair,
  loginCustomer,
  registerCustomer,
  signInWithGoogleIdToken,
  startGoogleSignIn,
} from '../lib/supabase';
import { ROMA_CLUB_URL, isEmbeddedWebView, normalizeDigits, normalizePhone, validateRegistrationForm } from '../lib/loyaltyHelpers';

const DEMO_BARS = [2, 1, 3, 0, 1, 2, 1, 2, 0, 3, 1, 2, 1, 0, 2, 2, 1, 3, 0, 1, 2, 1, 2, 1, 0, 3, 1, 2, 1, 2];
const GSI_SCRIPT_SRC = 'https://accounts.google.com/gsi/client';
let gsiLoadPromise = null;

function loadGoogleGsiScript() {
  if (typeof window === 'undefined') return Promise.reject(new Error('No window'));
  if (window.google?.accounts?.id) return Promise.resolve();
  if (gsiLoadPromise) return gsiLoadPromise;

  gsiLoadPromise = new Promise((resolve, reject) => {
    const existing = document.querySelector(`script[src="${GSI_SCRIPT_SRC}"]`);
    const timer = setTimeout(() => reject(new Error('GSI timeout')), 7000);
    const done = () => {
      clearTimeout(timer);
      if (window.google?.accounts?.id) resolve();
      else reject(new Error('GSI unavailable'));
    };
    const fail = (err) => {
      clearTimeout(timer);
      gsiLoadPromise = null;
      reject(err);
    };
    if (existing) {
      existing.addEventListener('load', done, { once: true });
      existing.addEventListener('error', fail, { once: true });
      return;
    }
    const script = document.createElement('script');
    script.src = GSI_SCRIPT_SRC;
    script.async = true;
    script.defer = true;
    script.onload = done;
    script.onerror = fail;
    document.head.appendChild(script);
  });

  return gsiLoadPromise;
}

function GoogleIcon({ className = 'w-4 h-4' }) {
  return (
    <svg className={className} viewBox="0 0 24 24" aria-hidden="true">
      <path fill="#4285F4" d="M23.52 12.27c0-.85-.08-1.67-.22-2.45H12v4.64h6.46a5.52 5.52 0 0 1-2.4 3.62v3h3.88c2.27-2.09 3.58-5.17 3.58-8.81Z" />
      <path fill="#34A853" d="M12 24c3.24 0 5.95-1.07 7.94-2.92l-3.88-3c-1.07.72-2.45 1.15-4.06 1.15-3.12 0-5.77-2.11-6.72-4.95H1.27v3.1A12 12 0 0 0 12 24Z" />
      <path fill="#FBBC05" d="M5.28 14.28A7.2 7.2 0 0 1 4.9 12c0-.79.14-1.56.38-2.28v-3.1H1.27A12 12 0 0 0 0 12c0 1.94.46 3.77 1.27 5.38l4.01-3.1Z" />
      <path fill="#EA4335" d="M12 4.77c1.76 0 3.34.61 4.58 1.8l3.44-3.44C17.95 1.19 15.24 0 12 0A12 12 0 0 0 1.27 6.62l4.01 3.1C6.23 6.88 8.88 4.77 12 4.77Z" />
    </svg>
  );
}

export default function AuthScreen({ onAuthenticated, externalError = '', oauthBusy = false }) {
  const [mode, setMode] = useState('register'); // 'register' | 'login'
  const [fullName, setFullName] = useState('');
  const [phone, setPhone] = useState('');
  const [password, setPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [birthDate, setBirthDate] = useState('');
  const [showPwd, setShowPwd] = useState(false);
  const [loading, setLoading] = useState(false);
  const [googleLoading, setGoogleLoading] = useState(false);
  const [gisReady, setGisReady] = useState(false);
  const [error, setError] = useState('');
  const [sharedFeedback, setSharedFeedback] = useState('');
  const gisBtnRef = useRef(null);

  const visibleError = error || externalError;
  const isGoogleBusy = googleLoading || oauthBusy;
  const inEmbeddedBrowser = useMemo(() => isEmbeddedWebView(), []);

  useEffect(() => {
    if (typeof window === 'undefined' || inEmbeddedBrowser) return;
    if (!window.crypto?.subtle || !window.crypto?.getRandomValues) return;
    const isAllowedOrigin =
      window.location.protocol === 'https:' ||
      window.location.hostname === 'localhost' ||
      window.location.hostname === '127.0.0.1';
    if (!isAllowedOrigin) return;

    let cancelled = false;
    (async () => {
      try {
        await loadGoogleGsiScript();
        if (cancelled || !window.google?.accounts?.id || !gisBtnRef.current) return;

        const { rawNonce, hashedNonce } = await generateGoogleNoncePair();
        if (cancelled || !gisBtnRef.current) return;

        window.google.accounts.id.initialize({
          client_id: GOOGLE_CLIENT_ID,
          nonce: hashedNonce,
          ux_mode: 'popup',
          auto_select: false,
          cancel_on_tap_outside: true,
          use_fedcm_for_prompt: true,
          itp_support: true,
          callback: async (response) => {
            if (!response?.credential) {
              setError('لم يتم استلام بيانات حساب Google.');
              return;
            }
            setError('');
            setGoogleLoading(true);
            try {
              const res = await signInWithGoogleIdToken(response.credential, rawNonce);
              if (res?.ok && res.token && res.customer) {
                onAuthenticated(res.token, res.customer);
              } else {
                setError(res?.message || 'تعذر تسجيل الدخول بحساب Google.');
                setGoogleLoading(false);
              }
            } catch (err) {
              setError(err?.message || 'تعذر الاتصال بخدمة Google.');
              setGoogleLoading(false);
            }
          },
        });

        gisBtnRef.current.innerHTML = '';
        const containerW = gisBtnRef.current.parentElement?.clientWidth || 320;
        const btnWidth = Math.min(360, Math.max(240, Math.floor(containerW)));
        window.google.accounts.id.renderButton(gisBtnRef.current, {
          type: 'standard',
          theme: 'outline',
          size: 'large',
          text: 'continue_with',
          shape: 'pill',
          locale: 'ar',
          width: btnWidth,
        });
        setGisReady(true);
        window.google.accounts.id.prompt();
      } catch {
        if (!cancelled) setGisReady(false);
      }
    })();

    return () => {
      cancelled = true;
      window.google?.accounts?.id?.cancel?.();
    };
  }, [inEmbeddedBrowser, onAuthenticated]);

  const handleGoogleLogin = async () => {
    setError('');
    setGoogleLoading(true);
    try {
      await startGoogleSignIn();
    } catch (err) {
      setGoogleLoading(false);
      setError(err?.message || 'تعذر فتح تسجيل الدخول عبر Google.');
    }
  };

  const passwordsMatch = password.length >= 4 && password === confirmPassword;
  const previewName = fullName.trim() || 'اسمك يظهر هنا';

  const handleShareLink = async () => {
    const shareData = {
      title: 'ROMA Club ☕ — بطاقة الولاء الرقمية',
      text: 'سجّل الآن في بطاقة ROMA Club لمقهى روما واحصل على نقاطك وهداياك والعروض الحصرية!',
      url: ROMA_CLUB_URL,
    };

    try {
      if (navigator.share) {
        await navigator.share(shareData);
        setSharedFeedback('تمت المشاركة');
      } else if (navigator.clipboard?.writeText) {
        await navigator.clipboard.writeText(ROMA_CLUB_URL);
        setSharedFeedback('تم نسخ الرابط');
      }
      setTimeout(() => setSharedFeedback(''), 2200);
    } catch {
      // user cancelled share sheet
    }
  };

  const handleSubmit = async (e) => {
    e.preventDefault();
    setError('');

    const normalizedPwd = normalizeDigits(password);
    const normalizedConfirm = normalizeDigits(confirmPassword);

    if (mode === 'register') {
      const check = validateRegistrationForm({ fullName, phone, password: normalizedPwd, confirmPassword: normalizedConfirm, birthDate });
      if (!check.ok) {
        setError(check.error);
        return;
      }

      setLoading(true);
      try {
        const res = await registerCustomer(check.payload);
        if (!res?.ok) {
          setError(res?.message || 'تعذر إنشاء الحساب. حاول مجدداً.');
          return;
        }
        onAuthenticated(res.token, res.customer);
      } catch (err) {
        setError(err.message || 'تعذر الاتصال بالخادم.');
      } finally {
        setLoading(false);
      }
      return;
    }

    const cleanPhone = normalizePhone(phone);
    if (cleanPhone.length < 8 || !normalizedPwd) {
      setError('يرجى إدخال رقم الهاتف وكلمة المرور.');
      return;
    }

    setLoading(true);
    try {
      const res = await loginCustomer({ phone: cleanPhone, password: normalizedPwd });
      if (!res?.ok) {
        setError(res?.message || 'رقم الهاتف أو كلمة المرور غير صحيحة.');
        return;
      }
      onAuthenticated(res.token, res.customer);
    } catch (err) {
      setError(err.message || 'تعذر الاتصال بالخادم.');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="min-h-[100dvh] roma-bg-shell flex flex-col items-center justify-center pt-[calc(env(safe-area-inset-top,0px)+18px)] pb-[calc(env(safe-area-inset-bottom,0px)+26px)] pl-[max(16px,env(safe-area-inset-left))] pr-[max(16px,env(safe-area-inset-right))]">
      <div className="w-full max-w-md space-y-4">
        {/* Clean Apple-Style Brand Header */}
        <div className="flex items-center justify-between gap-2 px-0.5">
          <div className="flex items-center gap-2.5">
            <img
              src="/logo.png"
              alt="ROMA Cafe"
              className="w-11 h-11 rounded-2xl object-cover shadow-md border border-[#6E182B]/15 shrink-0"
            />
            <div>
              <h1 className="text-lg font-black text-[#4C152A] tracking-tight flex items-center gap-1 leading-tight">
                <span>ROMA CLUB</span>
                <Sparkles className="w-4 h-4 text-[#B8863B]" />
              </h1>
              <p className="text-[11px] text-[#7A5C54] font-bold">بطاقة الولاء الرقمية — مقهى روما</p>
            </div>
          </div>

          <button
            type="button"
            onClick={handleShareLink}
            className="flex items-center gap-1.5 px-3 py-2 rounded-full bg-white border border-[#6E182B]/12 text-[#5C1422] text-[11px] font-bold shadow-sm active:scale-95 transition-transform shrink-0"
            title="مشاركة رابط بطاقة ROMA Club"
          >
            {sharedFeedback ? <Check className="w-3.5 h-3.5 text-emerald-700" /> : <Share2 className="w-3.5 h-3.5" />}
            <span>{sharedFeedback || 'مشاركة'}</span>
          </button>
        </div>

        {/* Live Apple Wallet Card Preview */}
        <div className="roma-card-shimmer rounded-[26px] p-4 border border-[#E6C49F]/35 shadow-[0_14px_34px_rgba(76,21,42,0.26)] relative overflow-hidden">
          <div className="flex items-center justify-between gap-2 mb-3">
            <div className="min-w-0">
              <span className="inline-flex items-center gap-1 text-[10px] font-bold text-[#F6E2C4] bg-white/10 border border-white/20 px-2.5 py-0.5 rounded-full">
                ✨ معاينة بطاقتك الرقمية
              </span>
              <p className="text-base font-black text-white truncate mt-1">{previewName}</p>
            </div>
            <span className="px-2.5 py-1 rounded-full text-[10px] font-black bg-[#FCECC7] text-[#3D0B17] shrink-0">
              مجانية 100%
            </span>
          </div>

          <div className="bg-white rounded-2xl px-3 py-2 flex items-center justify-between gap-3 shadow-inner">
            <div className="flex items-stretch gap-[2px] h-8 flex-1 justify-center overflow-hidden" aria-hidden="true">
              {DEMO_BARS.map((w, i) => (
                <span
                  key={i}
                  className={w === 0 ? 'w-[3px]' : w === 1 ? 'w-[2px] bg-[#1A0A0E]' : w === 2 ? 'w-[4px] bg-[#1A0A0E]' : 'w-[6px] bg-[#1A0A0E]'}
                />
              ))}
            </div>
            <div className="text-left shrink-0 border-r border-[#EFE6DC] pr-2.5">
              <p className="text-[10px] font-extrabold text-[#6E182B]">كود المسح</p>
              <p className="text-xs font-black font-mono text-[#2B1017] tracking-wider" dir="ltr">
                RM-••••••
              </p>
            </div>
          </div>

          <div className="grid grid-cols-3 gap-1.5 mt-3 text-[10px] font-bold text-[#F8EBDA]">
            <div className="rounded-xl bg-white/10 border border-white/10 py-1.5 px-2 flex items-center justify-center gap-1">
              <Coffee className="w-3 h-3 text-[#F3D9B1] shrink-0" />
              <span className="truncate">نقاط وأختام</span>
            </div>
            <div className="rounded-xl bg-white/10 border border-white/10 py-1.5 px-2 flex items-center justify-center gap-1">
              <Gift className="w-3 h-3 text-[#A8E0BE] shrink-0" />
              <span className="truncate">هدايا مجانية</span>
            </div>
            <div className="rounded-xl bg-white/10 border border-white/10 py-1.5 px-2 flex items-center justify-center gap-1">
              <BellRing className="w-3 h-3 text-[#FCE3A4] shrink-0" />
              <span className="truncate">عروض فورية</span>
            </div>
          </div>
        </div>

        {/* Crisp White Apple Form Card */}
        <div className="roma-apple-surface rounded-[28px] p-5">
          {/* Instant 1-Tap Google Sign-In (GIS directly on romaclub.netlify.app + PKCE fallback) */}
          <div className={gisReady && !isGoogleBusy ? 'w-full flex justify-center min-h-[44px]' : 'hidden'} dir="ltr">
            <div ref={gisBtnRef} className="flex justify-center" />
          </div>

          {isGoogleBusy && (
            <div className="w-full py-3 px-4 rounded-2xl bg-[#F8F3EC] border border-[#D8CCBD] text-[#4C152A] text-sm font-extrabold flex items-center justify-center gap-2.5">
              <RefreshCw className="w-4 h-4 animate-spin text-[#6E182B]" />
              <span>جاري تأكيد حساب Google وتجهيز بطاقتك...</span>
            </div>
          )}

          {!gisReady && !isGoogleBusy && (
            <button
              type="button"
              onClick={handleGoogleLogin}
              disabled={loading || isGoogleBusy}
              className="w-full py-3 px-4 rounded-2xl bg-white border border-[#D8CCBD] text-[#2B1017] text-sm font-extrabold shadow-[0_3px_12px_rgba(76,21,42,0.08)] hover:bg-[#FCF9F4] active:scale-[0.98] transition-all disabled:opacity-60 flex items-center justify-center gap-2.5"
            >
              <GoogleIcon className="w-5 h-5 shrink-0" />
              <span>المتابعة السريعة بحساب Google</span>
            </button>
          )}

          {inEmbeddedBrowser && (
            <div className="mt-2.5 p-2.5 rounded-2xl bg-[#FFF6E5] border border-[#F0D39A] text-[#7A4B00] text-[11px] font-bold leading-relaxed flex items-start gap-2">
              <AlertCircle className="w-4 h-4 shrink-0 mt-0.5 text-[#B87A14]" />
              <span>
                تنبيه: فتحت الرابط من داخل تطبيق (مثل إنستغرام أو فيسبوك). للدخول بحساب Google افتح الرابط في Chrome أو Safari، أو سجّل فوراً برقم الهاتف بالأسفل.
              </span>
            </div>
          )}

          <div className="flex items-center gap-2.5 my-4">
            <span className="h-px flex-1 bg-[#E8DDD0]" />
            <span className="text-[10.5px] font-bold text-[#8E7068] shrink-0">أو عبر رقم الهاتف وكلمة المرور</span>
            <span className="h-px flex-1 bg-[#E8DDD0]" />
          </div>

          {/* Segmented Control Switcher */}
          <div className="grid grid-cols-2 gap-1 p-1 rounded-2xl bg-[#F3ECE2] mb-4">
            <button
              type="button"
              onClick={() => { setMode('register'); setError(''); }}
              className={`py-2.5 rounded-xl text-xs font-extrabold transition-all ${
                mode === 'register'
                  ? 'bg-white text-[#5C1422] shadow-[0_2px_8px_rgba(76,21,42,0.1)]'
                  : 'text-[#7A5E57] hover:text-[#4C152A]'
              }`}
            >
              إنشاء كرت جديد
            </button>
            <button
              type="button"
              onClick={() => { setMode('login'); setError(''); }}
              className={`py-2.5 rounded-xl text-xs font-extrabold transition-all ${
                mode === 'login'
                  ? 'bg-white text-[#5C1422] shadow-[0_2px_8px_rgba(76,21,42,0.1)]'
                  : 'text-[#7A5E57] hover:text-[#4C152A]'
              }`}
            >
              لدي كرت بالفعل
            </button>
          </div>

          {visibleError && (
            <div className="mb-4 p-3 rounded-2xl bg-[#FDEEEF] border border-[#F2C3C8] text-[#8A1824] text-xs font-bold flex items-center gap-2">
              <AlertCircle className="w-4 h-4 shrink-0 text-[#B42333]" />
              <span>{visibleError}</span>
            </div>
          )}

          <form onSubmit={handleSubmit} className="space-y-3">
            {mode === 'register' && (
              <div>
                <label className="block text-xs font-bold text-[#4C152A] mb-1">الاسم الكامل *</label>
                <div className="relative">
                  <User className="w-4 h-4 text-[#8E7068] absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                  <input
                    type="text"
                    required
                    autoComplete="name"
                    value={fullName}
                    onChange={(e) => setFullName(e.target.value)}
                    placeholder="مثال: أحمد محمد"
                    className="w-full pr-10 pl-3 py-3 rounded-2xl bg-[#F8F3EC] border border-[#E6DACB] text-base text-[#2B1017] placeholder-[#A58F87] focus:outline-none focus:bg-white focus:border-[#6E182B] transition-colors"
                  />
                </div>
              </div>
            )}

            <div>
              <label className="block text-xs font-bold text-[#4C152A] mb-1">رقم الهاتف *</label>
              <div className="relative">
                <Phone className="w-4 h-4 text-[#8E7068] absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                <input
                  type="tel"
                  inputMode="tel"
                  autoComplete="tel"
                  required
                  dir="ltr"
                  value={phone}
                  onChange={(e) => setPhone(e.target.value)}
                  placeholder="059xxxxxxx"
                  className="w-full pr-10 pl-3 py-3 rounded-2xl bg-[#F8F3EC] border border-[#E6DACB] text-base text-[#2B1017] text-right placeholder-[#A58F87] focus:outline-none focus:bg-white focus:border-[#6E182B] transition-colors"
                />
              </div>
            </div>

            <div>
              <label className="block text-xs font-bold text-[#4C152A] mb-1">كلمة المرور *</label>
              <div className="relative">
                <Lock className="w-4 h-4 text-[#8E7068] absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                <input
                  type={showPwd ? 'text' : 'password'}
                  autoComplete={mode === 'register' ? 'new-password' : 'current-password'}
                  required
                  minLength={4}
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  placeholder="4 أحرف أو أرقام على الأقل"
                  className="w-full pr-10 pl-10 py-3 rounded-2xl bg-[#F8F3EC] border border-[#E6DACB] text-base text-[#2B1017] placeholder-[#A58F87] focus:outline-none focus:bg-white focus:border-[#6E182B] transition-colors"
                />
                <button
                  type="button"
                  onClick={() => setShowPwd((v) => !v)}
                  className="absolute left-3 top-1/2 -translate-y-1/2 text-[#7A5E57] hover:text-[#4C152A] p-1"
                  aria-label="إظهار أو إخفاء كلمة المرور"
                >
                  {showPwd ? <EyeOff className="w-4 h-4" /> : <Eye className="w-4 h-4" />}
                </button>
              </div>
            </div>

            {mode === 'register' && (
              <>
                <div>
                  <label className="block text-xs font-bold text-[#4C152A] mb-1">تأكيد كلمة المرور *</label>
                  <div className="relative">
                    <Lock className="w-4 h-4 text-[#8E7068] absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                    <input
                      type={showPwd ? 'text' : 'password'}
                      autoComplete="new-password"
                      required
                      minLength={4}
                      value={confirmPassword}
                      onChange={(e) => setConfirmPassword(e.target.value)}
                      placeholder="أعد كتابة كلمة المرور للتأكيد"
                      className={`w-full pr-10 pl-10 py-3 rounded-2xl bg-[#F8F3EC] border text-base text-[#2B1017] placeholder-[#A58F87] focus:outline-none focus:bg-white transition-colors ${
                        confirmPassword.length > 0
                          ? passwordsMatch
                            ? 'border-emerald-500'
                            : 'border-red-400'
                          : 'border-[#E6DACB] focus:border-[#6E182B]'
                      }`}
                    />
                    {passwordsMatch && (
                      <CheckCircle2 className="w-4 h-4 text-emerald-600 absolute left-3 top-1/2 -translate-y-1/2" />
                    )}
                  </div>
                </div>

                <div>
                  <label className="block text-xs font-bold text-[#4C152A] mb-1">
                    تاريخ الميلاد <span className="text-[#8E7068] font-semibold">(اختياري)</span>
                  </label>
                  <div className="relative">
                    <Calendar className="w-4 h-4 text-[#8E7068] absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                    <input
                      type="date"
                      value={birthDate}
                      onChange={(e) => setBirthDate(e.target.value)}
                      className="w-full pr-10 pl-3 py-3 rounded-2xl bg-[#F8F3EC] border border-[#E6DACB] text-base text-[#2B1017] focus:outline-none focus:bg-white focus:border-[#6E182B] transition-colors"
                    />
                  </div>
                  <p className="mt-1.5 text-[11px] leading-relaxed text-[#5C3D35] bg-[#FAF3E8] border border-[#EBDDC8] rounded-xl px-3 py-2 font-semibold">
                    🎁 اختياري — نستخدمه لإرسال هدية خاصة في عيد ميلادك، ويمكنك التسجيل بدونه بكل سهولة.
                  </p>
                </div>
              </>
            )}

            <button
              type="submit"
              disabled={loading}
              className="w-full py-3.5 rounded-2xl bg-gradient-to-l from-[#6E182B] to-[#4C1020] text-white font-extrabold text-sm shadow-[0_10px_22px_rgba(92,20,34,0.28)] hover:brightness-105 active:scale-[0.98] transition-all disabled:opacity-50 flex items-center justify-center gap-2 mt-1"
            >
              <Coffee className="w-4 h-4 text-[#F3D9B1]" />
              <span>
                {loading
                  ? 'جاري تجهيز بطاقتك...'
                  : mode === 'register'
                  ? 'احصل على بطاقة ROMA الآن'
                  : 'دخول إلى بطاقتي'}
              </span>
            </button>
          </form>
        </div>

        <p className="text-center text-[11px] text-[#8E7068] font-bold" dir="ltr">
          romaclub.netlify.app
        </p>
      </div>
    </div>
  );
}
