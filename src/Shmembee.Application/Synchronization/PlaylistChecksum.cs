using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Shmembee.Application.Synchronization
{
    public static class PlaylistChecksum
    {
        private static readonly char[] LineBreaks = { '\r', '\n' };

        public static string Compute(IEnumerable<string> orderedEntries)
        {
            if (orderedEntries == null)
            {
                throw new ArgumentNullException(nameof(orderedEntries));
            }

            var validated = new List<string>();
            foreach (string entry in orderedEntries)
            {
                if (string.IsNullOrEmpty(entry))
                {
                    throw new ArgumentException(
                        "Playlist checksum entries cannot be null or empty.",
                        nameof(orderedEntries));
                }

                if (entry.IndexOfAny(LineBreaks) >= 0)
                {
                    throw new ArgumentException(
                        "Playlist checksum entries cannot contain line breaks.",
                        nameof(orderedEntries));
                }

                validated.Add(entry);
            }

            string canonical = string.Join("\n", validated);
            using (SHA256 sha256 = SHA256.Create())
            {
                byte[] hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(canonical));
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte value in hash)
                {
                    builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
                }

                return builder.ToString();
            }
        }
    }
}
