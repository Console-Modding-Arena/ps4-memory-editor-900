using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PS4_Elf_Loader.Core
{
    // Pure helpers kept free of WinForms/libdebug so they can be unit tested on any OS.
    public static class MemoryMath
    {
        // Where eboot.bin loads when ASLR is off (jkpatch on 4.55/5.05). Old trainer addresses assume it.
        public const ulong NoAslrBase = 0x400000;

        public static ulong Rebase(ulong noAslrAddress, ulong imageBase)
        {
            if (noAslrAddress < NoAslrBase)
                throw new ArgumentOutOfRangeException(nameof(noAslrAddress), "Address is below the eboot image base 0x400000.");
            return checked(imageBase + (noAslrAddress - NoAslrBase));
        }

        public static bool TryParseHex(string text, out ulong value)
        {
            value = 0;
            if (text == null) return false;
            var s = text.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            return s.Length > 0 && s.All(Uri.IsHexDigit)
                && ulong.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        public static bool TryParseLength(string text, int max, out int length)
        {
            length = 0;
            if (!TryParseHex(text, out var v) || v == 0 || v > (ulong)max) return false;
            length = (int)v;
            return true;
        }

        public static IEnumerable<(ulong Address, int Length)> Chunks(ulong address, ulong total, int chunkSize)
        {
            while (total > 0)
            {
                int n = (int)Math.Min((ulong)chunkSize, total);
                yield return (address, n);
                address += (ulong)n;
                total -= (ulong)n;
            }
        }

        // True when [start, start+length) is fully covered by mapped entries (adjacent entries may be chained).
        public static bool IsRangeMapped(ulong start, int length, IEnumerable<(ulong Start, ulong End)> entries)
        {
            if (length <= 0) return false;
            ulong end = start + (ulong)length;
            if (end < start) return false;
            ulong cursor = start;
            foreach (var e in entries.OrderBy(e => e.Start))
            {
                if (e.Start > cursor) break;
                if (e.End > cursor) cursor = e.End;
                if (cursor >= end) return true;
            }
            return false;
        }

        // ps4debug names the game's own mappings after the eboot; the lowest one is the image base.
        public static ulong? FindImageBase(IEnumerable<(string Name, ulong Start)> entries)
        {
            var hits = entries.Where(e => e.Name != null &&
                (e.Name.IndexOf("eboot.bin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 e.Name.IndexOf("executable", StringComparison.OrdinalIgnoreCase) >= 0))
                .Select(e => e.Start).ToList();
            return hits.Count == 0 ? (ulong?)null : hits.Min();
        }

        public static bool IsAllZero(byte[] data) => data.All(b => b == 0);
    }
}
