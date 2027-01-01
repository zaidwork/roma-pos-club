import React, { useEffect, useRef, useState } from 'react';
import JsBarcode from 'jsbarcode';
import { Maximize2, X, Sparkles, Coffee, Copy, Check } from 'lucide-react';
import { formatTierArabic } from '../lib/loyaltyHelpers';

function Code128Svg({ value, height = 70, width = 2.0, fontSize = 17 }) {
  const svgRef = useRef(null);

  useEffect(() => {
    if (!svgRef.current || !value) return;
    try {
      JsBarcode(svgRef.current, value, {
        format: 'CODE128',
        lineColor: '#1A0A0E',
        background: '#FFFFFF',
        width,
        height,
        displayValue: true,
        font: 'monospace',
        fontOptions: 'bold',
        fontSize,
        textMargin: 6,
        margin: 8,
      });
    } catch {
      // ignore invalid barcode render
    }
  }, [value, height, width, fontSize]);

  return <svg ref={svgRef} className="w-full max-w-[300px] h-auto mx-auto block" />;
}

export default function BarcodeCard({ customer, tiersEnabled = true }) {
  const [expanded, setExpanded] = useState(false);
  const [copied, setCopied] = useState(false);
  const tierInfo = formatTierArabic(customer?.tier);
  const cardCode = customer?.card_code || 'RM-000000';
  const walletBal = Math.max(0, Number(customer?.wallet_balance || 0));

  const handleCopyCode = async (e) => {
    e.stopPropagation();
    try {
      await navigator.clipboard?.writeText(cardCode);
      setCopied(true);
      setTimeout(() => setCopied(false), 1800);
    } catch {
      // ignore clipboard errors
    }
  };

  return (
    <>
      <section className="roma-card-shimmer rounded-[28px] p-4 sm:p-5 border border-[#E6C49F]/35 shadow-[0_18px_42px_rgba(76,21,42,0.28)] relative overflow-hidden text-[#FAF6F0]">
        <div className="absolute -top-12 -left-12 w-40 h-40 rounded-full bg-[#F3E0C2]/15 blur-2xl pointer-events-none" />
        <div className="absolute -bottom-10 -right-10 w-36 h-36 rounded-full bg-[#A8344E]/25 blur-2xl pointer-events-none" />

        {/* Wallet Pass Header */}
        <div className="flex items-center justify-between gap-2 mb-4 relative z-10">
          <div className="flex items-center gap-2.5 min-w-0">
            <img
              src="/logo.png"
              alt="ROMA Cafe"
              className="w-11 h-11 rounded-2xl object-cover border border-[#F3E0C2]/45 shadow-md shrink-0 bg-[#3D0B17]"
            />
            <div className="min-w-0">
              <div className="flex items-center gap-1.5">
                <span className="text-sm sm:text-base font-black tracking-wide text-white">ROMA CLUB</span>
                <Sparkles className="w-3.5 h-3.5 text-[#F3D9B1] shrink-0" />
              </div>
              <p className="text-[11px] text-[#F3DFC4]/85 font-semibold truncate">بطاقة العضوية والمكافآت الرقمية</p>
            </div>
          </div>

          {tiersEnabled && (
            <span className={`px-3 py-1 rounded-full text-[11px] font-black border shadow-sm shrink-0 ${tierInfo.color}`}>
              {tierInfo.badge}
            </span>
          )}
        </div>

        {/* Member Identity, Wallet Credit Pill & Permanent VIP Discount */}
        <div className="mb-4 relative z-10 flex items-end justify-between gap-2 flex-wrap">
          <div className="min-w-0">
            <p className="text-[10.5px] font-bold text-[#F3DFC4]/70 mb-0.5">حامل البطاقة</p>
            <h2 className="text-xl font-black text-white leading-tight truncate">{customer?.full_name}</h2>
            <p className="text-xs text-[#F3DFC4]/85 font-semibold mt-0.5 truncate" dir="ltr">
              {customer?.phone || customer?.email || ''}
            </p>
          </div>
          <div className="flex flex-wrap gap-1.5 items-center">
            {walletBal > 0 && (
              <span className="px-3 py-1 rounded-full text-[11px] font-black bg-[#E9F7EF] text-[#145A32] border border-[#9ED3B0] shadow-sm">
                💳 محفظتك: {walletBal.toFixed(2)} ₪
              </span>
            )}
            {customer?.auto_discount_type &&
              customer.auto_discount_type !== 'None' &&
              Number(customer.auto_discount_value) > 0 && (
                <span className="px-3 py-1 rounded-full text-[11px] font-black bg-[#E9F7EF] text-[#1A5E3A] border border-[#A8E0BE] shadow-sm">
                  🏷️ خصم دائم:{' '}
                  {customer.auto_discount_type === 'Percent'
                    ? `${Number(customer.auto_discount_value)}%`
                    : `${Number(customer.auto_discount_value)} ₪`}
                </span>
              )}
          </div>
        </div>

        {/* High-Contrast Apple Wallet White Barcode Well */}
        <div
          onClick={() => setExpanded(true)}
          role="button"
          tabIndex={0}
          onKeyDown={(e) => e.key === 'Enter' && setExpanded(true)}
          className="bg-white rounded-2xl px-3 pt-3 pb-2.5 shadow-[0_8px_22px_rgba(0,0,0,0.22)] cursor-pointer active:scale-[0.99] transition-transform relative z-10"
        >
          <Code128Svg value={cardCode} height={68} width={1.95} fontSize={16} />

          <div className="mt-2 pt-2 border-t border-[#EFE6DC] flex items-center justify-between gap-2 text-[11px] text-[#5C4440] font-bold px-0.5">
            <span className="flex items-center gap-1.5 min-w-0 truncate">
              <Coffee className="w-3.5 h-3.5 text-[#6E182B] shrink-0" />
              <span className="truncate">أبرز الشاشة للماسح عند الكاشير</span>
            </span>

            <div className="flex items-center gap-1.5 shrink-0">
              <button
                type="button"
                onClick={handleCopyCode}
                className="flex items-center gap-1 px-2.5 py-1 rounded-full bg-[#F6EFE6] text-[#4C152A] hover:bg-[#EDE2D4] active:scale-95 transition-transform"
                title="نسخ رقم الكرت"
              >
                {copied ? <Check className="w-3 h-3 text-emerald-700" /> : <Copy className="w-3 h-3" />}
                <span>{copied ? 'نُسخ' : 'نسخ'}</span>
              </button>
              <span className="flex items-center gap-1 px-2.5 py-1 rounded-full bg-[#6E182B]/10 text-[#6E182B]">
                <Maximize2 className="w-3 h-3" />
                تكبير
              </span>
            </div>
          </div>
        </div>
      </section>

      {/* Fullscreen High-Brightness Scanner Sheet */}
      {expanded && (
        <div
          className="fixed inset-0 z-50 bg-white flex flex-col items-center justify-center pt-[calc(env(safe-area-inset-top,0px)+20px)] pb-[calc(env(safe-area-inset-bottom,0px)+20px)] pl-[max(20px,env(safe-area-inset-left))] pr-[max(20px,env(safe-area-inset-right))] text-[#2B1017]"
          onClick={() => setExpanded(false)}
        >
          <button
            type="button"
            onClick={() => setExpanded(false)}
            className="absolute top-[calc(env(safe-area-inset-top,0px)+14px)] left-[max(16px,env(safe-area-inset-left))] w-11 h-11 rounded-full bg-[#F6EFE6] border border-[#E5D8C8] flex items-center justify-center text-[#4C152A] shadow-sm"
            aria-label="إغلاق"
          >
            <X className="w-6 h-6" />
          </button>

          <p className="text-xs font-extrabold tracking-wide text-[#6E182B] mb-1">ROMA Club — بطاقة الولاء</p>
          <h3 className="text-2xl font-black text-[#2B1017] mb-6 text-center">{customer?.full_name}</h3>

          <div
            className="w-full max-w-md bg-white p-5 rounded-3xl border border-[#E5D8C8] shadow-[0_12px_36px_rgba(76,21,42,0.1)]"
            onClick={(e) => e.stopPropagation()}
          >
            <Code128Svg value={cardCode} height={114} width={2.45} fontSize={22} />
          </div>

          <p className="text-xs text-[#6E544E] font-bold mt-6 text-center max-w-xs leading-relaxed">
            قرّب شاشة الهاتف من ماسح الكاشير (ارفع السطوع لقراءة فورية) — اضغط في أي مكان للإغلاق
          </p>
        </div>
      )}
    </>
  );
}
