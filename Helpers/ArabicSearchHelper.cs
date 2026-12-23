using System;
using System.Text;

namespace DoubleShoter.Helpers
{
    public static class ArabicSearchHelper
    {
        public static string Normalize(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;

            var sb = new StringBuilder(input.Length);
            foreach (char c in input)
            {
                // Ignore Arabic Tashkeel / Harakat (Fatha, Damma, Kasra, Sukun, Tanween, Shadda, etc.)
                if (c >= '\u064B' && c <= '\u0652') continue;
                if (c == '\u0670') continue; // Dagger Alif
                if (c == '\u0640') continue; // Tatweel

                // Normalize Alef variants (أ, إ, آ, ٱ -> ا)
                if (c == 'أ' || c == 'إ' || c == 'آ' || c == 'ٱ')
                {
                    sb.Append('ا');
                }
                // Normalize Taa Marbuta (ة -> ه)
                else if (c == 'ة')
                {
                    sb.Append('ه');
                }
                // Normalize Yaa variants (ى, ئ -> ي)
                else if (c == 'ى' || c == 'ئ')
                {
                    sb.Append('ي');
                }
                // Normalize Waw with Hamza (ؤ -> و)
                else if (c == 'ؤ')
                {
                    sb.Append('و');
                }
                else
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }

            return sb.ToString().Trim();
        }

        public static bool MatchesTokens(string normalizedSource, string[] normalizedTokens)
        {
            if (normalizedTokens.Length == 0) return true;
            for (int i = 0; i < normalizedTokens.Length; i++)
            {
                if (!normalizedSource.Contains(normalizedTokens[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        public static bool IsMatch(string? source, string? query)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            if (string.IsNullOrWhiteSpace(source)) return false;

            string normalizedSource = Normalize(source);
            string[] queryTokens = Normalize(query).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return MatchesTokens(normalizedSource, queryTokens);
        }
    }
}
