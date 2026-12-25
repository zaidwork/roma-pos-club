using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Input;
using DoubleShoter.Services;

namespace DoubleShoter.Helpers
{
    /// <summary>
    /// Detects USB/2D CMOS/Bluetooth barcode scanner bursts, supporting:
    /// - Fast &amp; slower wireless inter-character cadence (default 250ms window)
    /// - Enter, Return, Tab, LineFeed terminators
    /// - Automatic idle-flush completion for scanners configured without an Enter suffix
    /// </summary>
    public sealed class BarcodeScannerBuffer
    {
        private readonly long _maxInterKeyMs;
        private readonly StringBuilder _buffer = new();
        private long _lastCharTimestampMs = -1;
        private int _fastCharCount = 0;

        public event Action<string>? BarcodeScanned;

        public bool HasPendingInput => _buffer.Length > 0;

        /// <summary>
        /// True when the buffer already contains a complete explicit ROMA card code (RM- + 6..10 digits),
        /// enabling an ultra-fast 55ms idle flush for scanners without an Enter suffix.
        /// </summary>
        public bool HasCompleteExplicitCardCode =>
            _buffer.Length >= 8 && _fastCharCount >= 4 && !string.IsNullOrEmpty(LoyaltyService.ExtractExplicitCardCode(_buffer.ToString()));

        public BarcodeScannerBuffer(long maxInterKeyMs = 95)
        {
            _maxInterKeyMs = Math.Max(20, maxInterKeyMs);
        }

        public void Reset()
        {
            _buffer.Clear();
            _lastCharTimestampMs = -1;
            _fastCharCount = 0;
        }

        /// <summary>
        /// Feeds a character with a monotonic millisecond timestamp (testable without wall-clock flakiness).
        /// </summary>
        public bool FeedChar(char ch, long timestampMs)
        {
            if (char.IsControl(ch)) return false;

            if (_lastCharTimestampMs >= 0 && (timestampMs - _lastCharTimestampMs) > _maxInterKeyMs)
            {
                Reset();
            }

            if (_lastCharTimestampMs >= 0 && (timestampMs - _lastCharTimestampMs) <= _maxInterKeyMs)
            {
                _fastCharCount++;
            }

            _buffer.Append(ch);
            _lastCharTimestampMs = timestampMs;

            // Cap buffer length to prevent runaway memory if someone holds a key down
            if (_buffer.Length > 64)
            {
                Reset();
            }

            return true;
        }

        /// <summary>
        /// Feeds a WPF PreviewTextInput string (handles 2D scanners in Alt+Numpad / VK_PACKET Unicode mode).
        /// Returns true if an embedded terminator immediately dispatched a valid card code.
        /// </summary>
        public bool FeedText(string? text, long timestampMs)
        {
            if (string.IsNullOrEmpty(text)) return false;

            bool dispatched = false;
            foreach (char ch in text)
            {
                if (ch == '\r' || ch == '\n' || ch == '\t')
                {
                    if (FeedTerminator(timestampMs, requireExplicitPrefix: ch == '\t'))
                    {
                        dispatched = true;
                    }
                }
                else if (!char.IsControl(ch))
                {
                    FeedChar(ch, timestampMs);
                }
            }
            return dispatched;
        }

        /// <summary>
        /// Completes a scan when Enter/Return/Tab/LF is received within the scanner burst window.
        /// </summary>
        public bool FeedEnter(long timestampMs) => FeedTerminator(timestampMs, requireExplicitPrefix: false);

        public bool FeedTerminator(long timestampMs, bool requireExplicitPrefix = false)
        {
            if (_buffer.Length < 6 || _lastCharTimestampMs < 0 || (timestampMs - _lastCharTimestampMs) > Math.Max(180, _maxInterKeyMs * 2))
            {
                Reset();
                return false;
            }

            // Require at least 4 rapid consecutive scanner keystrokes so slow manual typing never hijacks Enter/Tab
            if (_fastCharCount < 4)
            {
                Reset();
                return false;
            }

            string raw = _buffer.ToString();
            Reset();

            // Tab terminator strictly requires an explicit RM- prefix so normal PIN/phone typing + Tab never hijacks!
            string normalized = requireExplicitPrefix
                ? LoyaltyService.ExtractExplicitCardCode(raw)
                : LoyaltyService.NormalizeCardCode(raw);
            if (!string.IsNullOrEmpty(normalized))
            {
                BarcodeScanned?.Invoke(normalized);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Auto-completes a scan after a brief idle pause (~160-200ms) for scanners configured WITHOUT
        /// an Enter/Tab suffix. Strictly requires an explicit ROMA prefix (RM- / Arabic layout equivalent)
        /// so manual typing of prices or phone numbers can NEVER auto-trigger.
        /// </summary>
        public bool TryFlushIdle(long timestampMs)
        {
            if (_buffer.Length < 8 || _lastCharTimestampMs < 0)
            {
                return false;
            }

            if (_fastCharCount < 4)
            {
                Reset();
                return false;
            }

            string raw = _buffer.ToString();
            string explicitCode = LoyaltyService.ExtractExplicitCardCode(raw);
            Reset();

            if (!string.IsNullOrEmpty(explicitCode))
            {
                BarcodeScanned?.Invoke(explicitCode);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Maps physical WPF virtual Key directly to ASCII barcode characters regardless of active
        /// Windows keyboard layout (fixes Arabic layout sending ق/ة or ٌ/’ instead of R/M on USB scanners!).
        /// </summary>
        public static char? MapPhysicalKeyToBarcodeChar(Key key)
        {
            if (key >= Key.A && key <= Key.Z)
            {
                return (char)('A' + (key - Key.A));
            }
            if (key >= Key.D0 && key <= Key.D9)
            {
                return (char)('0' + (key - Key.D0));
            }
            if (key >= Key.NumPad0 && key <= Key.NumPad9)
            {
                return (char)('0' + (key - Key.NumPad0));
            }
            if (key == Key.OemMinus || key == Key.Subtract)
            {
                return '-';
            }
            return null;
        }

        public static Key ResolveActualKey(KeyEventArgs e)
        {
            if (e.Key == Key.System) return e.SystemKey;
            if (e.Key == Key.ImeProcessed) return e.ImeProcessedKey;
            return e.Key;
        }
    }

    /// <summary>
    /// Dual-channel HID barcode scanner engine that listens simultaneously to:
    /// 1) Physical virtual keys (PreviewKeyDown) — 100% immune to Arabic keyboard layout
    /// 2) Composed text (PreviewTextInput) — captures 2D CMOS scanners (e.g. Tovi Ta2) using Alt+Numpad / VK_PACKET Unicode injection
    /// With built-in deduplication so a single physical scan ALWAYS fires BarcodeScanned exactly once.
    /// </summary>
    public sealed class DualChannelBarcodeScanner
    {
        private readonly BarcodeScannerBuffer _physicalBuffer;
        private readonly BarcodeScannerBuffer _textBuffer;
        private readonly long _dedupCooldownMs;
        private string _lastEmittedCode = string.Empty;
        private long _lastEmittedAtMs = -10_000;
        private long _latestTimestampMs = 0;

        private static readonly Regex TrailingRawScanRegex = new(
            @"(?:\]C\d)?(?:RM|قة|قـة|قل|ٌ’|ٌ'|ٌ‘|ٌ/|ٌة|ق’|ق'|ق/|R’|R'|Rة|قM|ٌM|لإ’|لإ'|لإ/|لإة)[-_\s]?[\d٠-٩۰-۹]{6,10}\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public event Action<string>? BarcodeScanned;

        public bool HasPendingInput => _physicalBuffer.HasPendingInput || _textBuffer.HasPendingInput;

        public bool HasCompleteExplicitCardCode =>
            _physicalBuffer.HasCompleteExplicitCardCode || _textBuffer.HasCompleteExplicitCardCode;

        public DualChannelBarcodeScanner(long maxInterKeyMs = 95, long dedupCooldownMs = 650)
        {
            _physicalBuffer = new BarcodeScannerBuffer(maxInterKeyMs);
            _textBuffer = new BarcodeScannerBuffer(maxInterKeyMs);
            _dedupCooldownMs = Math.Max(150, dedupCooldownMs);

            _physicalBuffer.BarcodeScanned += code => EmitOnce(code);
            _textBuffer.BarcodeScanned += code => EmitOnce(code);
        }

        public void Reset()
        {
            _physicalBuffer.Reset();
            _textBuffer.Reset();
        }

        public bool FeedKeyDown(Key key, ModifierKeys modifiers, long timestampMs)
        {
            _latestTimestampMs = timestampMs;

            // Terminators: Enter, Return, Tab, LineFeed, or Ctrl+J (scanner LF)
            bool isCtrlJ = key == Key.J && modifiers.HasFlag(ModifierKeys.Control);
            if (key == Key.Return || key == Key.Enter || key == Key.Tab || key == Key.LineFeed || isCtrlJ)
            {
                return FeedTerminator(timestampMs, requireExplicitPrefix: key == Key.Tab);
            }

            // Never wipe scan state on modifier, IME, or Unicode packet keys
            if (IsIgnoredControlOrModifierKey(key))
            {
                return false;
            }

            // When Alt or Ctrl is held (e.g. 2D scanner Alt+Numpad injection), leave the key to PreviewTextInput
            if (modifiers.HasFlag(ModifierKeys.Alt) || modifiers.HasFlag(ModifierKeys.Control))
            {
                return false;
            }

            char? mapped = BarcodeScannerBuffer.MapPhysicalKeyToBarcodeChar(key);
            if (mapped.HasValue)
            {
                _physicalBuffer.FeedChar(mapped.Value, timestampMs);
            }
            else if (key == Key.Escape || key == Key.Back || key == Key.Delete)
            {
                Reset();
            }

            return false;
        }

        public bool FeedTextInput(string? text, long timestampMs)
        {
            _latestTimestampMs = timestampMs;
            if (string.IsNullOrEmpty(text)) return false;

            long beforeEmit = _lastEmittedAtMs;
            bool dispatched = _textBuffer.FeedText(text, timestampMs);
            return dispatched && _lastEmittedAtMs != beforeEmit;
        }

        public bool FeedTerminator(long timestampMs, bool requireExplicitPrefix = false)
        {
            _latestTimestampMs = timestampMs;
            long beforeEmit = _lastEmittedAtMs;

            if (_physicalBuffer.FeedTerminator(timestampMs, requireExplicitPrefix))
            {
                _textBuffer.Reset();
                return _lastEmittedAtMs != beforeEmit;
            }

            if (_textBuffer.FeedTerminator(timestampMs, requireExplicitPrefix))
            {
                _physicalBuffer.Reset();
                return _lastEmittedAtMs != beforeEmit;
            }

            return false;
        }

        public bool TryFlushIdle(long timestampMs)
        {
            _latestTimestampMs = timestampMs;
            long beforeEmit = _lastEmittedAtMs;

            if (_physicalBuffer.TryFlushIdle(timestampMs))
            {
                _textBuffer.Reset();
                return _lastEmittedAtMs != beforeEmit;
            }

            if (_textBuffer.TryFlushIdle(timestampMs))
            {
                _physicalBuffer.Reset();
                return _lastEmittedAtMs != beforeEmit;
            }

            return false;
        }

        /// <summary>
        /// Strips an accidental raw scanned barcode suffix from a focused TextBox (such as POS product search)
        /// when a laser scan was intercepted globally while the cashier had focus in that input.
        /// </summary>
        public static string StripScannedSuffix(string? currentText, string cardCode)
        {
            if (string.IsNullOrEmpty(currentText) || string.IsNullOrWhiteSpace(cardCode))
                return currentText ?? string.Empty;

            var match = TrailingRawScanRegex.Match(currentText);
            if (match.Success)
            {
                string extracted = LoyaltyService.ExtractExplicitCardCode(match.Value);
                if (string.Equals(extracted, cardCode, StringComparison.OrdinalIgnoreCase))
                {
                    return currentText[..match.Index].TrimEnd();
                }
            }

            if (currentText.EndsWith(cardCode, StringComparison.OrdinalIgnoreCase))
            {
                return currentText[..^cardCode.Length].TrimEnd();
            }

            return currentText;
        }

        private void EmitOnce(string cardCode)
        {
            if (string.IsNullOrWhiteSpace(cardCode)) return;

            if (string.Equals(_lastEmittedCode, cardCode, StringComparison.OrdinalIgnoreCase) &&
                (_latestTimestampMs - _lastEmittedAtMs) < _dedupCooldownMs)
            {
                return;
            }

            _lastEmittedCode = cardCode;
            _lastEmittedAtMs = _latestTimestampMs;
            _physicalBuffer.Reset();
            _textBuffer.Reset();
            BarcodeScanned?.Invoke(cardCode);
        }

        private static bool IsIgnoredControlOrModifierKey(Key key) =>
            key == Key.LeftShift || key == Key.RightShift ||
            key == Key.LeftAlt || key == Key.RightAlt ||
            key == Key.LeftCtrl || key == Key.RightCtrl ||
            key == Key.CapsLock || key == Key.NumLock ||
            key == Key.LWin || key == Key.RWin ||
            key == Key.System || key == Key.ImeProcessed ||
            key == Key.DeadCharProcessed || key == Key.None;
    }
}
