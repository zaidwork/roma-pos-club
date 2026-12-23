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
        lineColor: '#000000',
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

export default function BarcodeCard({ customer }) {
  const [expanded, setExpanded] = useState(false);
  const [copied, setCopied] = useState(false);
  const tierInfo = formatTierArabic(customer?.tier);
  const cardCode = customer?.card_code || 'RM-000000';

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
      <section className="roma-card-shimmer rounded-3xl p-4 sm:p-5 border border-[#E6C49F]/30 shadow-[0_18px_48px_rgba(0,0,0,0.55)] relative overflow-hidden">
        <div className="absolute -top-12 -left-12 w-40 h-40 rounded-full bg-[#E6C49F]/10 blur-2xl pointer-events-none" />

        {/* Card Top Row */}
        <div className="flex items-center justify-between gap-2 mb-3.5 relative z-10">
          <div className="flex items-center gap-2.5 min-w-0">
            <img
              src="/logo.png"
              alt="ROMA Cafe"
              className="w-10 h-10 rounded-2xl object-contain border border-[#E6C49F]/40 bg-[#18050A] p-1 shadow-md shrink-0"
            />
            <div className="min-w-0">
              <div className="flex items-center gap-1.5">
                <span className="text-sm sm:text-base font-black tracking-wider text-[#FAF5EE]">ROMA CLUB</span>
                <Sparkles className="w-3.5 h-3.5 text-[#E6C49F] shrink-0" />
              </div>
              <p className="text-[11px] text-[#E6C49F]/80 font-semibold truncate">بطاقة العضوية والمكافآت الرقمية</p>
            </div>
          </div>

          <span className={`px-2.5 py-1 rounded-full text-[11px] font-extrabold border shrink-0 ${tierInfo.color}`}>
            {tierInfo.badge}
          </span>
        </div>

        {/* Member Name, Phone & VIP Permanent Auto-Discount Badge */}
        <div className="mb-3.5 relative z-10 flex items-end justify-between gap-2 flex-wrap">
          <div className="min-w-0">
            <h2 className="text-lg sm:text-xl font-black text-white leading-snug truncate">{customer?.full_name}</h2>
            <p className="text-xs text-[#E6C49F]/75 font-semibold mt-0.5" dir="ltr">
              {customer?.phone}
            </p>
          </div>
          {customer?.auto_discount_type &&
            customer.auto_discount_type !== 'None' &&
            Number(customer.auto_discount_value) > 0 && (
              <span className="px-3 py-1 rounded-full text-[11px] font-black bg-emerald-500/20 text-emerald-200 border border-emerald-400/45 shadow-sm">
                🏷️ خصم دائم:{' '}
                {customer.auto_discount_type === 'Percent'
                  ? `${Number(customer.auto_discount_value)}%`
                  : `${Number(customer.auto_discount_value)} ₪`}
              </span>
            )}
        </div>

        {/* High-Contrast White Code 128 Barcode Box (Laser-Scanner Optimized!) */}
        <div
          onClick={() => setExpanded(true)}
          role="button"
          tabIndex={0}
          onKeyDown={(e) => e.key === 'Enter' && setExpanded(true)}
          className="bg-white rounded-2xl px-2.5 py-3 shadow-inner border-2 border-[#E6C49F]/55 cursor-pointer active:scale-[0.99] transition-transform relative z-10"
        >
          <Code128Svg value={cardCode} height={66} width={1.95} fontSize={16} />

          <div className="mt-2 pt-2 border-t border-neutral-200 flex items-center justify-between gap-2 text-[11px] text-neutral-600 font-bold px-1">
            <span className="flex items-center gap-1 truncate">
              <Coffee className="w-3.5 h-3.5 text-[#722F37] shrink-0" />
              <span className="truncate">أبرز الكرت للكاشير</span>
            </span>

            <div className="flex items-center gap-2 shrink-0">
              <button
                type="button"
                onClick={handleCopyCode}
                className="flex items-center gap-1 px-2 py-1 rounded-lg bg-neutral-100 text-neutral-700 hover:bg-neutral-200 active:scale-95 transition-transform"
                title="نسخ رقم الكرت"
              >
                {copied ? <Check className="w-3 h-3 text-emerald-600" /> : <Copy className="w-3 h-3" />}
                <span>{copied ? 'نُسخ' : 'نسخ'}</span>
              </button>
              <span className="flex items-center gap-1 text-[#722F37]">
                <Maximize2 className="w-3.5 h-3.5" />
                تكبير
              </span>
            </div>
          </div>
        </div>
      </section>

      {/* Fullscreen High-Brightness Scanner Modal */}
      {expanded && (
        <div
          className="fixed inset-0 z-50 bg-white flex flex-col items-center justify-center p-5 text-neutral-900"
          onClick={() => setExpanded(false)}
        >
          <button
            type="button"
            onClick={() => setExpanded(false)}
            className="absolute top-[max(20px,env(safe-area-inset-top))] left-5 w-11 h-11 rounded-full bg-neutral-100 border border-neutral-300 flex items-center justify-center text-neutral-800 shadow-sm"
            aria-label="إغلاق"
          >
            <X className="w-6 h-6" />
          </button>

          <p className="text-sm font-extrabold text-[#722F37] mb-1">ROMA Club — كرت الزبون</p>
          <h3 className="text-2xl font-black text-neutral-900 mb-6 text-center">{customer?.full_name}</h3>

          <div
            className="w-full max-w-md bg-white p-4 rounded-2xl border-2 border-neutral-200 shadow-sm"
            onClick={(e) => e.stopPropagation()}
          >
            <Code128Svg value={cardCode} height={112} width={2.45} fontSize={22} />
          </div>

          <p className="text-xs text-neutral-500 font-bold mt-6 text-center max-w-xs leading-relaxed">
            قرّب شاشة الهاتف من ماسح الكاشير (ارفع السطوع لقراءة فورية) — اضغط في أي مكان للإغلاق
          </p>
        </div>
      )}
    </>
  );
}
