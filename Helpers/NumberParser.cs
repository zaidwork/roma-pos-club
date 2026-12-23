using System;
using System.Globalization;
using System.Text;

namespace DoubleShoter.Helpers
{
    public static class NumberParser
    {
        /// <summary>
        /// Normalizes Arabic-Indic (٠-٩) and Persian (۰-۹) digits to standard ASCII digits (0-9).
        /// </summary>
        public static string NormalizeDigits(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;

            var sb = new StringBuilder(input.Length);
            foreach (char c in input)
            {
                if (c >= '٠' && c <= '٩')
                {
                    sb.Append((char)('0' + (c - '٠')));
                }
                else if (c >= '۰' && c <= '۹')
                {
                    sb.Append((char)('0' + (c - '۰')));
                }
                else if (c == '٫' || c == '،') // Arabic decimal/comma separators
                {
                    sb.Append('.');
                }
                else if (c == '٬') // Arabic thousands separator
                {
                    sb.Append(',');
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString().Trim();
        }

        /// <summary>
        /// Safely parses a finite double value supporting Arabic/Persian numerals,
        /// comma decimals ("12,50" -> 12.50), dot decimals ("12.50" -> 12.50),
        /// and mixed thousands+decimal ("1,250.50" -> 1250.50). Rejects NaN and Infinity.
        /// </summary>
        public static bool TryParseDouble(string? input, out double value)
        {
            value = 0.0;
            if (string.IsNullOrWhiteSpace(input)) return false;

            string cleaned = NormalizeDigits(input).Replace(" ", "").Replace("\u00A0", "");
            if (string.IsNullOrEmpty(cleaned)) return false;

            int lastDot = cleaned.LastIndexOf('.');
            int lastComma = cleaned.LastIndexOf(',');

            string canonical;
            if (lastDot >= 0 && lastComma >= 0)
            {
                // Both separators present: whichever appears last is the decimal separator
                if (lastComma > lastDot)
                {
                    // e.g. "1.250,50" -> "1250.50"
                    canonical = cleaned.Replace(".", "").Replace(',', '.');
                }
                else
                {
                    // e.g. "1,250.50" -> "1250.50"
                    canonical = cleaned.Replace(",", "");
                }
            }
            else if (lastComma >= 0)
            {
                // Only comma(s) present
                int commaCount = 0;
                for (int i = 0; i < cleaned.Length; i++)
                {
                    if (cleaned[i] == ',') commaCount++;
                }

                if (commaCount == 1)
                {
                    // Single comma: treat as decimal separator (e.g. "12,50" -> 12.50, "0,75" -> 0.75)
                    // unless it's clearly a 3-digit grouping like "1,000" where digits before comma <= 3 and after == 3 AND user typed thousands
                    // In POS currency inputs (₪), "12,50" / "1,5" / "10,250" are almost always decimal; treat single comma as decimal point.
                    canonical = cleaned.Replace(',', '.');
                }
                else
                {
                    // Multiple commas (e.g. "1,000,000") -> thousands separators
                    canonical = cleaned.Replace(",", "");
                }
            }
            else
            {
                canonical = cleaned;
            }

            const NumberStyles safeStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (double.TryParse(canonical, safeStyles, CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed))
            {
                value = parsed;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Safely parses an integer supporting Arabic and Persian numerals, rejecting overflow/NaN/Infinity.
        /// </summary>
        public static bool TryParseInt(string? input, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(input)) return false;

            string cleaned = NormalizeDigits(input).Replace(" ", "").Replace("\u00A0", "");
            if (string.IsNullOrEmpty(cleaned)) return false;

            if (int.TryParse(cleaned, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            if (TryParseDouble(cleaned, out double dVal))
            {
                double rounded = Math.Round(dVal, MidpointRounding.AwayFromZero);
                if (double.IsFinite(rounded) && rounded >= int.MinValue && rounded <= int.MaxValue)
                {
                    value = (int)rounded;
                    return true;
                }
            }

            return false;
        }
    }
}
