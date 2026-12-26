export const ROMA_CLUB_URL = 'https://romaclub.netlify.app';

const ARABIC_DIGIT_MAP = {
  '٠': '0', '١': '1', '٢': '2', '٣': '3', '٤': '4',
  '٥': '5', '٦': '6', '٧': '7', '٨': '8', '٩': '9',
  '۰': '0', '۱': '1', '۲': '2', '۳': '3', '۴': '4',
  '۵': '5', '۶': '6', '۷': '7', '۸': '8', '۹': '9',
};

export function normalizeDigits(raw = '') {
  return String(raw).replace(/[٠-٩۰-۹]/g, (d) => ARABIC_DIGIT_MAP[d] ?? d);
}

export function normalizePhone(raw = '') {
  let digits = normalizeDigits(raw).replace(/[^0-9]/g, '');
  if (digits.startsWith('00970') || digits.startsWith('00972')) {
    digits = '0' + digits.slice(5);
  } else if (digits.startsWith('970') || digits.startsWith('972')) {
    digits = '0' + digits.slice(3);
  }
  return digits;
}

export function validateRegistrationForm({ fullName, phone, password, confirmPassword, birthDate }) {
  const cleanName = (fullName || '').trim();
  const cleanPhone = normalizePhone(phone);

  if (cleanName.length < 2) {
    return { ok: false, error: 'يرجى إدخال الاسم الكامل (حرفين على الأقل).' };
  }
  if (cleanPhone.length < 8 || cleanPhone.length > 15) {
    return { ok: false, error: 'يرجى إدخال رقم هاتف صحيح.' };
  }
  if (!password || password.length < 4) {
    return { ok: false, error: 'كلمة المرور يجب أن تكون 4 أحرف أو أرقام على الأقل.' };
  }
  if (password !== confirmPassword) {
    return { ok: false, error: 'كلمتا المرور غير متطابقتين! يرجى التأكد وإعادة الإدخال.' };
  }
  const cleanBirth = (birthDate || '').trim();
  if (cleanBirth && !/^\d{4}-\d{2}-\d{2}$/.test(cleanBirth)) {
    return { ok: false, error: 'صيغة تاريخ الميلاد غير صالحة.' };
  }

  return {
    ok: true,
    payload: {
      fullName: cleanName,
      phone: cleanPhone,
      password,
      birthDate: cleanBirth || null,
    },
  };
}

export function computeProgress(customer, settings) {
  const mode = settings?.mode || 'Points';
  const pointsTarget = Math.max(1, Number(settings?.points_target || 100));
  const stampsTarget = Math.max(1, Number(settings?.stamps_target || 7));
  const points = Math.max(0, Number(customer?.points || 0));
  const stamps = Math.max(0, Number(customer?.stamps || 0));

  return {
    mode,
    showPoints: mode === 'Points' || mode === 'Both',
    showStamps: mode === 'Stamps' || mode === 'Both',
    points,
    pointsTarget,
    pointsRemaining: Math.max(0, pointsTarget - points),
    pointsPercent: Math.min(100, Math.round((points / pointsTarget) * 100)),
    stamps,
    stampsTarget,
    stampsRemaining: Math.max(0, stampsTarget - stamps),
    stampsPercent: Math.min(100, Math.round((stamps / stampsTarget) * 100)),
  };
}

export function formatTierArabic(tier) {
  switch (tier) {
    case 'VIP': return { label: 'عضو VIP', badge: '👑 VIP', color: 'text-[#3D0B17] border-[#F0D5A0] bg-[#FCECC7]' };
    case 'Gold': return { label: 'عضو ذهبي', badge: '🥇 ذهبي', color: 'text-[#4B2C00] border-[#F0D999] bg-[#FDF1CB]' };
    case 'Silver': return { label: 'عضو فضي', badge: '🥈 فضي', color: 'text-[#353941] border-[#E0E4EC] bg-[#F1F3F7]' };
    default: return { label: 'عضو برونزي', badge: '🥉 برونزي', color: 'text-[#4E2318] border-[#EED2BA] bg-[#FBF0E4]' };
  }
}

export function formatEarnRuleSummaryAr(settings) {
  const mode = settings?.mode || 'Points';
  const unit = Math.max(0.1, Number(settings?.currency_unit || 1));
  const ptsPer = Math.max(0, Number(settings?.points_per_currency || 1));
  const ptsTarget = Math.max(1, Number(settings?.points_target || 100));
  const minOrder = Math.max(0, Number(settings?.stamp_min_order || 10));
  const stampsTarget = Math.max(1, Number(settings?.stamps_target || 7));
  const rewardTitle = (settings?.auto_reward_title || 'مكافأتك المجانية').trim();

  const unitStr = Number.isInteger(unit) ? String(unit) : unit.toFixed(1);
  const ptsStr = Number.isInteger(ptsPer) ? String(ptsPer) : ptsPer.toFixed(1);
  const minStr = Number.isInteger(minOrder) ? String(minOrder) : minOrder.toFixed(1);

  if (mode === 'Stamps') {
    return `كل زيارة بقيمة ${minStr} ₪ فأكثر تمنحك ختماً — وعند جمع ${stampsTarget} أختام تحصل على «${rewardTitle}» تلقائياً!`;
  }
  if (mode === 'Both') {
    return `كل ${unitStr} ₪ = ${ptsStr} نقطة (الهدف ${ptsTarget})، وكل طلب من ${minStr} ₪ فأكثر يمنحك ختماً (الهدف ${stampsTarget}) لفتح «${rewardTitle}»!`;
  }
  return `كل ${unitStr} ₪ من فاتورتك تمنحك ${ptsStr} نقطة — وعند جمع ${ptsTarget} نقطة تحصل على «${rewardTitle}» تلقائياً!`;
}

export function formatTxTypeAr(txType) {
  switch (txType) {
    case 'OrderEarn': return 'زيارة ومشتريات';
    case 'PointsRedeemed': return 'استبدال نقاط بمجاني';
    case 'RewardRedeemed': return 'استخدام هدية';
    case 'RewardEarned': return 'فتح مكافأة جديدة';
    case 'BirthdayGift': return 'هدية عيد ميلاد';
    case 'ManualAdjust': return 'تعديل من الإدارة';
    default: return txType || 'حركة على الكرت';
  }
}

export function formatRewardBadge(reward) {
  const val = Number(reward?.reward_value || 0);
  switch (reward?.reward_type) {
    case 'FreeDrink': return val > 0 ? `☕ مشروب مجاني (حتى ${val} ₪)` : '☕ مشروب مجاني';
    case 'PercentDiscount': return `🏷️ خصم ${val}%`;
    case 'FixedDiscount': return `💰 خصم ${val} ₪`;
    default: return val > 0 ? `🎁 هدية بقيمة ${val} ₪` : '🎁 هدية خاصة';
  }
}

/**
 * Defense-in-depth filter matching Supabase's server-side rule:
 * Personal notifications always appear; broadcast offers (customer_id == null)
 * ONLY appear if they were sent ON OR AFTER the customer's registration timestamp.
 */
export function filterNotificationsSinceJoin(notifications, customerCreatedAt) {
  const list = Array.isArray(notifications) ? notifications : [];
  const joinedMs = customerCreatedAt ? Date.parse(customerCreatedAt) : NaN;

  return list.filter((n) => {
    if (!n) return false;
    if (n.customer_id !== null && n.customer_id !== undefined) return true;
    if (!Number.isFinite(joinedMs)) return true;
    const notifMs = n.created_at ? Date.parse(n.created_at) : NaN;
    if (!Number.isFinite(notifMs)) return true;
    return notifMs >= joinedMs;
  });
}

/**
 * Counts unread notifications across BOTH personal alerts and post-join broadcast offers.
 */
export function countUnreadNotifications(notifications, lastNotifReadAt) {
  const list = Array.isArray(notifications) ? notifications : [];
  const readCutoffMs = lastNotifReadAt ? Date.parse(lastNotifReadAt) : NaN;

  return list.filter((n) => {
    if (!n) return false;
    const notifMs = n.created_at ? Date.parse(n.created_at) : NaN;
    if (n.customer_id !== null && n.customer_id !== undefined) {
      if (n.is_read) return false;
      if (Number.isFinite(readCutoffMs) && Number.isFinite(notifMs) && notifMs <= readCutoffMs) {
        return false;
      }
      return true;
    }
    // Broadcast notification: unread until customer opens the Offers tab after its timestamp
    if (!Number.isFinite(readCutoffMs)) return true;
    return Number.isFinite(notifMs) ? notifMs > readCutoffMs : false;
  }).length;
}

export function formatRelativeTimeAr(isoString, nowMs = Date.now()) {
  if (!isoString) return '';
  const ts = Date.parse(isoString);
  if (!Number.isFinite(ts)) return '';

  const diffSec = Math.max(0, Math.floor((nowMs - ts) / 1000));
  if (diffSec < 60) return 'الآن';

  const diffMin = Math.floor(diffSec / 60);
  if (diffMin === 1) return 'قبل دقيقة';
  if (diffMin === 2) return 'قبل دقيقتين';
  if (diffMin <= 10) return `قبل ${diffMin} دقائق`;
  if (diffMin < 60) return `قبل ${diffMin} دقيقة`;

  const diffHr = Math.floor(diffMin / 60);
  if (diffHr === 1) return 'قبل ساعة';
  if (diffHr === 2) return 'قبل ساعتين';
  if (diffHr <= 10) return `قبل ${diffHr} ساعات`;
  if (diffHr < 24) return `قبل ${diffHr} ساعة`;

  const diffDays = Math.floor(diffHr / 24);
  if (diffDays === 1) return 'أمس';
  if (diffDays === 2) return 'قبل يومين';
  if (diffDays <= 7) return `قبل ${diffDays} أيام`;

  try {
    return new Date(ts).toLocaleDateString('ar-EG', { day: 'numeric', month: 'short' });
  } catch {
    return new Date(ts).toISOString().slice(0, 10);
  }
}

export function isRewardAvailable(reward, nowMs = Date.now()) {
  if (!reward || reward.status !== 'Available') return false;
  if (!reward.expires_at) return true;
  const exp = Date.parse(reward.expires_at);
  return Number.isFinite(exp) ? exp > nowMs : true;
}

export function urlBase64ToUint8Array(base64String) {
  const padding = '='.repeat((4 - (base64String.length % 4)) % 4);
  const base64 = (base64String + padding).replace(/-/g, '+').replace(/_/g, '/');
  const raw = atob(base64);
  const output = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) {
    output[i] = raw.charCodeAt(i);
  }
  return output;
}
