using System;

namespace SqlLogAnalyzer.Core.Primitives
{
    /// <summary>Helpers for converting between hex strings and byte arrays.</summary>
    public static class Hex
    {
        /// <summary>
        /// Decodes a hex string into bytes. Tolerates a leading <c>0x</c>, whitespace,
        /// and dash separators so values pasted from SSMS, fn_dblog, or a hex editor
        /// all work.
        /// </summary>
        public static byte[] Decode(string hex)
        {
            if (hex == null) throw new ArgumentNullException(nameof(hex));

            // Strip common decorations.
            Span<char> cleaned = hex.Length <= 4096 ? stackalloc char[hex.Length] : new char[hex.Length];
            int n = 0;
            for (int i = 0; i < hex.Length; i++)
            {
                char c = hex[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '-') continue;
                if (c == '0' && i + 1 < hex.Length && (hex[i + 1] == 'x' || hex[i + 1] == 'X'))
                {
                    i++; // skip the "0x" prefix
                    continue;
                }

                cleaned[n++] = c;
            }

            if ((n & 1) != 0)
            {
                throw new FormatException($"Hex string has an odd number of digits ({n}).");
            }

            var result = new byte[n / 2];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = (byte)((FromHexDigit(cleaned[i * 2]) << 4) | FromHexDigit(cleaned[i * 2 + 1]));
            }

            return result;
        }

        private static int FromHexDigit(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            throw new FormatException($"Invalid hex digit '{c}'.");
        }
    }
}
