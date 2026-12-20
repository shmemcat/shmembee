using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Shmembee.Core.Paths
{
    public static class PlaylistFileNameRules
    {
        public const int DefaultMaxUtf8Bytes = 200;
        public const int HardMaxUtf8Bytes = 240;

        private static readonly char[] DirectorySeparators = { '/', '\\' };
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(
            new[]
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            },
            StringComparer.OrdinalIgnoreCase);

        public static bool IsReservedDeviceName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string stem = name!.Split('.')[0].TrimEnd(' ');
            return ReservedDeviceNames.Contains(stem);
        }

        public static bool IsValidBackingName(string? backingName)
        {
            if (string.IsNullOrWhiteSpace(backingName))
            {
                return false;
            }

            string value = backingName!;
            if (!string.Equals(value, value.Trim(), StringComparison.Ordinal)
                || value == "."
                || value == ".."
                || value.IndexOfAny(DirectorySeparators) >= 0
                || ContainsInvalidOrControlChar(value)
                || Encoding.UTF8.GetByteCount(value) > HardMaxUtf8Bytes)
            {
                return false;
            }

            string extension = GetExtensionSafe(value);
            if (!string.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string baseName = value.Substring(0, value.Length - extension.Length);
            if (string.IsNullOrWhiteSpace(baseName)
                || baseName.EndsWith(" ", StringComparison.Ordinal)
                || baseName.EndsWith(".", StringComparison.Ordinal)
                || IsReservedDeviceName(baseName))
            {
                return false;
            }

            return true;
        }

        public static void ValidateBackingName(string backingName, string parameterName = "backingName")
        {
            if (string.IsNullOrWhiteSpace(backingName)
                || backingName == "."
                || backingName == ".."
                || backingName.IndexOfAny(DirectorySeparators) >= 0
                || ContainsInvalidOrControlChar(backingName))
            {
                throw new ArgumentException(
                    "The backing name must be a single playlist filename.",
                    parameterName);
            }

            if (!IsValidBackingName(backingName))
            {
                throw new ArgumentException(
                    "The backing name must be a valid .m3u or .m3u8 filename.",
                    parameterName);
            }
        }

        public static string CreateSafeBackingName(
            string leafName,
            int maxUtf8Bytes = DefaultMaxUtf8Bytes)
        {
            if (string.IsNullOrWhiteSpace(leafName))
            {
                throw new ArgumentException(
                    "A playlist leaf name is required.",
                    nameof(leafName));
            }

            string sanitized = SanitizeFileNameSegment(leafName.Normalize(NormalizationForm.FormC));
            if (sanitized.Length == 0)
            {
                throw new ArgumentException(
                    "A playlist leaf name is required.",
                    nameof(leafName));
            }

            string extension = GetExtensionSafe(sanitized);
            string targetExtension;
            string stem;
            if (string.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                targetExtension = extension;
                stem = sanitized.Substring(0, sanitized.Length - extension.Length).TrimEnd(' ', '.');
            }
            else
            {
                targetExtension = ".m3u";
                stem = sanitized;
            }

            if (stem.Length == 0)
            {
                throw new ArgumentException(
                    "A playlist leaf name is required.",
                    nameof(leafName));
            }

            if (IsReservedDeviceName(stem))
            {
                stem = "_" + stem;
            }

            int maxStemBytes = Math.Max(16, maxUtf8Bytes - Encoding.UTF8.GetByteCount(targetExtension));
            stem = TruncateUtf8Safe(stem, maxStemBytes).TrimEnd(' ', '.');
            if (stem.Length == 0)
            {
                stem = "_playlist";
            }

            if (IsReservedDeviceName(stem))
            {
                stem = "_" + stem;
            }

            return stem + targetExtension;
        }

        public static string SanitizeFileNameSegment(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (char character in value)
            {
                builder.Append(IsInvalidFileNameChar(character) ? '_' : character);
            }

            return builder.ToString().Trim().TrimEnd(' ', '.');
        }

        public static string TruncateUtf8Safe(string value, int maxBytes)
        {
            if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
            {
                return value;
            }

            var builder = new StringBuilder(value.Length);
            char[] buffer = new char[2];
            int bytes = 0;
            for (int index = 0; index < value.Length; index++)
            {
                int charCount = char.IsSurrogatePair(value, index) ? 2 : 1;
                buffer[0] = value[index];
                if (charCount == 2)
                {
                    buffer[1] = value[index + 1];
                }

                int unitBytes = Encoding.UTF8.GetByteCount(buffer, 0, charCount);
                if (bytes + unitBytes > maxBytes)
                {
                    break;
                }

                builder.Append(value, index, charCount);
                bytes += unitBytes;
                if (charCount == 2)
                {
                    index++;
                }
            }

            return builder.ToString();
        }

        private static bool ContainsInvalidOrControlChar(string value)
        {
            foreach (char character in value)
            {
                if (IsInvalidFileNameChar(character))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsInvalidFileNameChar(char character) =>
            character == ':'
            || character == '*'
            || character == '?'
            || character == '"'
            || character == '<'
            || character == '>'
            || character == '|'
            || character == '/'
            || character == '\\'
            || character <= '\u001F'
            || char.IsControl(character)
            || Array.IndexOf(InvalidFileNameChars, character) >= 0;

        private static string GetExtensionSafe(string value)
        {
            int dot = value.LastIndexOf('.');
            return dot <= 0 || dot == value.Length - 1
                ? string.Empty
                : value.Substring(dot);
        }
    }
}
