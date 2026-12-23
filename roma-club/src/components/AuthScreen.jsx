import React, { useState } from 'react';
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
} from 'lucide-react';
import { loginCustomer, registerCustomer } from '../lib/supabase';
import { ROMA_CLUB_URL, normalizePhone, validateRegistrationForm } from '../lib/loyaltyHelpers';

const DEMO_BARS = [2, 1, 3, 0, 1, 2, 1, 2, 0, 3, 1, 2, 1, 0, 2, 2, 1, 3, 0, 1, 2, 1, 2, 1, 0, 3, 1, 2, 1, 2];

export default function AuthScreen({ onAuthenticated }) {
  const [mode, setMode] = useState('register'); // 'register' | 'login'
  const [fullName, setFullName] = useState('');
  const [phone, setPhone] = useState('');
  const [password, setPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [birthDate, setBirthDate] = useState('');
  const [showPwd, setShowPwd] = useState(false);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [sharedFeedback, setSharedFeedback] = useState('');

  const passwordsMatch = password.length >= 4 && password === confirmPassword;
  const previewName = fullName.trim() || 'اسمك يظهر هنا';

  const handleShareLink = async () => {
    const shareData = {
      title: 'ROMA Club ☕ — بطاقة الولاء الرقمية',
      text: 'سجّل الآن في بطاقة ROMA Club لمقهى روما واجمع نقاطك وهداياك والعروض الحصرية!',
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

    if (mode === 'register') {
      const check = validateRegistrationForm({ fullName, phone, password, confirmPassword, birthDate });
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

    // Login mode
    const cleanPhone = normalizePhone(phone);
    if (cleanPhone.length < 8 || !password) {
      setError('يرجى إدخال رقم الهاتف وكلمة المرور.');
      return;
    }

    setLoading(true);
    try {
      const res = await loginCustomer({ phone: cleanPhone, password });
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
    <div className="min-h-[100dvh] roma-bg-shell flex flex-col items-center justify-center px-3.5 pt-[max(16px,env(safe-area-inset-top))] pb-[max(24px,env(safe-area-inset-bottom))]">
      <div className="w-full max-w-md space-y-3.5">
        {/* Compact Brand Header + Quick Share Link Button */}
        <div className="flex items-center justify-between gap-2 px-1">
          <div className="flex items-center gap-2.5">
            <div className="w-11 h-11 rounded-2xl bg-gradient-to-br from-[#E6C49F] via-[#B87D55] to-[#632531] p-[1.5px] shadow-md shrink-0">
              <div className="w-full h-full rounded-[14px] bg-[#160308] flex items-center justify-center overflow-hidden p-1">
                <img src="/logo.png" alt="ROMA Cafe" className="w-full h-full object-contain" />
              </div>
            </div>
            <div>
              <h1 className="text-lg font-black text-white tracking-wide flex items-center gap-1 leading-tight">
                <span>ROMA CLUB</span>
                <Sparkles className="w-4 h-4 text-[#E6C49F]" />
              </h1>
              <p className="text-[11px] text-[#E6C49F]/80 font-bold">كرت الولاء والهدايا الرقمي — مقهى روما</p>
            </div>
          </div>

          <button
            type="button"
            onClick={handleShareLink}
            className="flex items-center gap-1.5 px-3 py-2 rounded-xl bg-[#270811] border border-[#E6C49F]/25 text-[#E6C49F] text-[11px] font-extrabold active:scale-95 transition-transform shrink-0"
            title="مشاركة رابط بطاقة ROMA Club"
          >
            {sharedFeedback ? <Check className="w-3.5 h-3.5 text-emerald-400" /> : <Share2 className="w-3.5 h-3.5" />}
            <span>{sharedFeedback || 'مشاركة'}</span>
          </button>
        </div>

        {/* Live Interactive Card Preview (lets every visitor experience the ROMA VIP card immediately!) */}
        <div className="roma-card-shimmer rounded-3xl p-4 border border-[#E6C49F]/30 shadow-[0_14px_38px_rgba(0,0,0,0.5)] relative overflow-hidden">
          <div className="flex items-center justify-between gap-2 mb-3">
            <div className="min-w-0">
              <span className="inline-flex items-center gap-1 text-[10px] font-extrabold text-[#E6C49F]/85 bg-[#E6C49F]/10 border border-[#E6C49F]/25 px-2 py-0.5 rounded-full">
                ✨ معاينة بطاقتك الرقمية
              </span>
              <p className="text-sm font-black text-white truncate mt-1">{previewName}</p>
            </div>
            <span className="px-2.5 py-1 rounded-full text-[10px] font-black bg-emerald-500/15 text-emerald-200 border border-emerald-400/35 shrink-0">
              مجانية 100%
            </span>
          </div>

          <div className="bg-white/95 rounded-2xl px-3 py-2 flex items-center justify-between gap-3 border border-[#E6C49F]/50">
            <div className="flex items-stretch gap-[2px] h-9 flex-1 justify-center overflow-hidden" aria-hidden="true">
              {DEMO_BARS.map((w, i) => (
                <span
                  key={i}
                  className={w === 0 ? 'w-[3px]' : w === 1 ? 'w-[2px] bg-neutral-900' : w === 2 ? 'w-[4px] bg-neutral-900' : 'w-[6px] bg-neutral-900'}
                />
              ))}
            </div>
            <div className="text-left shrink-0 border-r border-neutral-200 pr-2.5">
              <p className="text-[10px] font-extrabold text-[#722F37]">كود المسح</p>
              <p className="text-xs font-black font-mono text-neutral-900 tracking-wider" dir="ltr">
                RM-••••••
              </p>
            </div>
          </div>

          <div className="grid grid-cols-3 gap-1.5 mt-3 text-[10px] font-extrabold text-[#F5E4D0]/90">
            <div className="rounded-xl bg-black/25 border border-[#E6C49F]/15 py-1.5 px-2 flex items-center justify-center gap-1">
              <Coffee className="w-3 h-3 text-[#E6C49F] shrink-0" />
              <span className="truncate">نقاط وأختام</span>
            </div>
            <div className="rounded-xl bg-black/25 border border-[#E6C49F]/15 py-1.5 px-2 flex items-center justify-center gap-1">
              <Gift className="w-3 h-3 text-emerald-300 shrink-0" />
              <span className="truncate">هدايا مجانية</span>
            </div>
            <div className="rounded-xl bg-black/25 border border-[#E6C49F]/15 py-1.5 px-2 flex items-center justify-center gap-1">
              <BellRing className="w-3 h-3 text-amber-300 shrink-0" />
              <span className="truncate">عروض فورية</span>
            </div>
          </div>
        </div>

        {/* Auth Form Card */}
        <div className="rounded-3xl bg-[#22070E]/95 border border-[#E6C49F]/20 shadow-[0_20px_60px_rgba(0,0,0,0.6)] p-5 relative overflow-hidden">
          <div className="absolute top-0 left-10 right-10 h-[2px] bg-gradient-to-r from-transparent via-[#E6C49F]/70 to-transparent" />

          {/* Mode Switcher */}
          <div className="grid grid-cols-2 gap-1.5 p-1 rounded-2xl bg-[#140308] border border-[#E6C49F]/15 mb-4">
            <button
              type="button"
              onClick={() => { setMode('register'); setError(''); }}
              className={`py-2.5 rounded-xl text-xs font-extrabold transition-all ${
                mode === 'register'
                  ? 'bg-[#E6C49F] text-[#22070E] shadow-md'
                  : 'text-[#E6C49F]/75 hover:text-white'
              }`}
            >
              إنشاء كرت جديد
            </button>
            <button
              type="button"
              onClick={() => { setMode('login'); setError(''); }}
              className={`py-2.5 rounded-xl text-xs font-extrabold transition-all ${
                mode === 'login'
                  ? 'bg-[#E6C49F] text-[#22070E] shadow-md'
                  : 'text-[#E6C49F]/75 hover:text-white'
              }`}
            >
              لدي كرت بالفعل
            </button>
          </div>

          {error && (
            <div className="mb-4 p-3 rounded-2xl bg-red-950/75 border border-red-500/40 text-red-200 text-xs font-bold flex items-center gap-2">
              <AlertCircle className="w-4 h-4 shrink-0 text-red-400" />
              <span>{error}</span>
            </div>
          )}

          <form onSubmit={handleSubmit} className="space-y-3">
            {mode === 'register' && (
              <div>
                <label className="block text-xs font-bold text-[#E6C49F] mb-1">الاسم الكامل *</label>
                <div className="relative">
                  <User className="w-4 h-4 text-[#E6C49F]/60 absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                  <input
                    type="text"
                    required
                    autoComplete="name"
                    value={fullName}
                    onChange={(e) => setFullName(e.target.value)}
                    placeholder="مثال: أحمد محمد"
                    className="w-full pr-10 pl-3 py-3 rounded-2xl bg-[#140408] border border-[#E6C49F]/20 text-base text-white placeholder-[#E6C49F]/35 focus:outline-none focus:border-[#E6C49F]"
                  />
                </div>
              </div>
            )}

            <div>
              <label className="block text-xs font-bold text-[#E6C49F] mb-1">رقم الهاتف *</label>
              <div className="relative">
                <Phone className="w-4 h-4 text-[#E6C49F]/60 absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                <input
                  type="tel"
                  inputMode="tel"
                  autoComplete="tel"
                  required
                  dir="ltr"
                  value={phone}
                  onChange={(e) => setPhone(e.target.value)}
                  placeholder="059xxxxxxx"
                  className="w-full pr-10 pl-3 py-3 rounded-2xl bg-[#140408] border border-[#E6C49F]/20 text-base text-white text-right placeholder-[#E6C49F]/35 focus:outline-none focus:border-[#E6C49F]"
                />
              </div>
            </div>

            <div>
              <label className="block text-xs font-bold text-[#E6C49F] mb-1">كلمة المرور *</label>
              <div className="relative">
                <Lock className="w-4 h-4 text-[#E6C49F]/60 absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                <input
                  type={showPwd ? 'text' : 'password'}
                  autoComplete={mode === 'register' ? 'new-password' : 'current-password'}
                  required
                  minLength={4}
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  placeholder="4 أحرف أو أرقام على الأقل"
                  className="w-full pr-10 pl-10 py-3 rounded-2xl bg-[#140408] border border-[#E6C49F]/20 text-base text-white placeholder-[#E6C49F]/35 focus:outline-none focus:border-[#E6C49F]"
                />
                <button
                  type="button"
                  onClick={() => setShowPwd((v) => !v)}
                  className="absolute left-3 top-1/2 -translate-y-1/2 text-[#E6C49F]/65 hover:text-white p-1"
                  aria-label="إظهار أو إخفاء كلمة المرور"
                >
                  {showPwd ? <EyeOff className="w-4 h-4" /> : <Eye className="w-4 h-4" />}
                </button>
              </div>
            </div>

            {mode === 'register' && (
              <>
                <div>
                  <label className="block text-xs font-bold text-[#E6C49F] mb-1">تأكيد كلمة المرور *</label>
                  <div className="relative">
                    <Lock className="w-4 h-4 text-[#E6C49F]/60 absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                    <input
                      type={showPwd ? 'text' : 'password'}
                      autoComplete="new-password"
                      required
                      minLength={4}
                      value={confirmPassword}
                      onChange={(e) => setConfirmPassword(e.target.value)}
                      placeholder="أعد كتابة كلمة المرور للتأكيد"
                      className={`w-full pr-10 pl-10 py-3 rounded-2xl bg-[#140408] border text-base text-white placeholder-[#E6C49F]/35 focus:outline-none ${
                        confirmPassword.length > 0
                          ? passwordsMatch
                            ? 'border-emerald-500/70'
                            : 'border-red-500/70'
                          : 'border-[#E6C49F]/20 focus:border-[#E6C49F]'
                      }`}
                    />
                    {passwordsMatch && (
                      <CheckCircle2 className="w-4 h-4 text-emerald-400 absolute left-3 top-1/2 -translate-y-1/2" />
                    )}
                  </div>
                </div>

                <div>
                  <label className="block text-xs font-bold text-[#E6C49F] mb-1">
                    تاريخ الميلاد <span className="text-[#E6C49F]/60 font-semibold">(اختياري)</span>
                  </label>
                  <div className="relative">
                    <Calendar className="w-4 h-4 text-[#E6C49F]/60 absolute right-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                    <input
                      type="date"
                      value={birthDate}
                      onChange={(e) => setBirthDate(e.target.value)}
                      className="w-full pr-10 pl-3 py-3 rounded-2xl bg-[#140408] border border-[#E6C49F]/20 text-base text-white focus:outline-none focus:border-[#E6C49F]"
                    />
                  </div>
                  <p className="mt-1.5 text-[11px] leading-relaxed text-[#E6C49F]/85 bg-[#E6C49F]/10 border border-[#E6C49F]/20 rounded-xl px-3 py-2 font-semibold">
                    🎁 اختياري — نستخدم تاريخ ميلادك لإرسال هدية خاصة لك في عيد ميلادك، ويمكنك التسجيل بدونه بكل سهولة.
                  </p>
                </div>
              </>
            )}

            <button
              type="submit"
              disabled={loading}
              className="w-full py-3.5 rounded-2xl bg-gradient-to-l from-[#E6C49F] to-[#C89362] text-[#22070E] font-black text-sm shadow-lg hover:brightness-105 active:scale-[0.98] transition-all disabled:opacity-50 flex items-center justify-center gap-2 mt-1"
            >
              <Coffee className="w-4 h-4" />
              <span>
                {loading
                  ? 'جاري تجهيز كرتك...'
                  : mode === 'register'
                  ? 'احصل على كرت ROMA الآن'
                  : 'دخول إلى كرتي'}
              </span>
            </button>
          </form>
        </div>

        <p className="text-center text-[11px] text-[#E6C49F]/50 font-bold" dir="ltr">
          romaclub.netlify.app
        </p>
      </div>
    </div>
  );
}
