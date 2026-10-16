using System;
using System.Net;
using System.Text;

namespace Game.Net
{
    /// <summary>
    /// A host's address (IPv4 + port) as a short code a player can read out or
    /// paste — "7K2Q-M9XA-4TFC" instead of "203.0.113.45:7777".
    ///
    /// 4 address bytes + 2 port bytes + 1 check byte = 56 bits, written as 12
    /// Crockford base-32 symbols (digits and letters minus I, L, O, U, so
    /// nothing reads ambiguously; when decoding, O is taken as 0 and I/L as 1).
    /// The check byte (a CRC-8) catches a mistyped or swapped symbol, so a bad
    /// code says "check the code" instead of quietly dialling a stranger.
    ///
    /// No server is involved: the code IS the address. So it works wherever the
    /// address would — over the internet once the host's router lets the game
    /// through (PortMapper does that automatically when the router allows it).
    /// </summary>
    public static class InviteCode
    {
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        private const int Symbols = 12;

        public static string Encode(IPAddress address, int port)
        {
            byte[] ip = address.GetAddressBytes();
            if (ip.Length != 4) throw new ArgumentException("invite codes hold IPv4 addresses only", nameof(address));
            if (port <= 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));

            var bytes = new byte[] { ip[0], ip[1], ip[2], ip[3], (byte)(port >> 8), (byte)port, 0 };
            bytes[6] = Crc8(bytes, 6);

            ulong value = 0;
            foreach (byte b in bytes) value = (value << 8) | b;   // 56 bits; the top 4 of 60 stay zero

            var chars = new char[Symbols];
            for (int i = Symbols - 1; i >= 0; i--)
            {
                chars[i] = Alphabet[(int)(value & 31)];
                value >>= 5;
            }
            return $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}-{new string(chars, 8, 4)}";
        }

        /// <summary>Reads a code typed or pasted any old way (case, spaces and
        /// dashes don't matter). False if it isn't a well-formed, intact code.</summary>
        public static bool TryDecode(string text, out IPAddress address, out int port)
        {
            address = null;
            port = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            var clean = new StringBuilder();
            foreach (char raw in text.Trim().ToUpperInvariant())
            {
                if (raw == '-' || raw == ' ') continue;
                char c = raw == 'O' ? '0' : raw == 'I' || raw == 'L' ? '1' : raw;
                if (Alphabet.IndexOf(c) < 0) return false;
                clean.Append(c);
            }
            if (clean.Length != Symbols) return false;

            ulong value = 0;
            foreach (char c in clean.ToString()) value = (value << 5) | (uint)Alphabet.IndexOf(c);
            if (value >> 56 != 0) return false;   // the 4 spare bits are always zero in a real code

            var bytes = new byte[7];
            for (int i = 6; i >= 0; i--)
            {
                bytes[i] = (byte)(value & 0xFF);
                value >>= 8;
            }
            if (Crc8(bytes, 6) != bytes[6]) return false;

            port = (bytes[4] << 8) | bytes[5];
            if (port == 0) return false;
            address = new IPAddress(new[] { bytes[0], bytes[1], bytes[2], bytes[3] });
            return true;
        }

        /// <summary>True if the text looks like an attempt at a code rather than an
        /// address or computer name (no dots or colons, and dashed or code-length)
        /// — so a typo gets "check the code" instead of a failed name lookup.</summary>
        public static bool LooksLikeCode(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.IndexOf('.') >= 0 || text.IndexOf(':') >= 0) return false;
            int symbols = 0;
            foreach (char c in text) if (char.IsLetterOrDigit(c)) symbols++;
            return text.IndexOf('-') >= 0 || symbols >= 10;
        }

        /// <summary>CRC-8 (poly 0x07) over the first <paramref name="count"/> bytes.</summary>
        private static byte Crc8(byte[] data, int count)
        {
            byte crc = 0;
            for (int i = 0; i < count; i++)
            {
                crc ^= data[i];
                for (int bit = 0; bit < 8; bit++)
                    crc = (byte)((crc & 0x80) != 0 ? (crc << 1) ^ 0x07 : crc << 1);
            }
            return crc;
        }
    }
}
