using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Shmembee.Core.Paths;

namespace Shmembee.Infrastructure.Playlists
{
    public sealed class DeterministicM3uWriter
    {
        private static readonly UTF8Encoding Utf8WithoutBom = new UTF8Encoding(false);
        private static readonly char[] ForbiddenChars = { '\r', '\n', '\0' };
        private readonly bool includeTrailingNewline;
        private readonly string pathPrefix;

        public DeterministicM3uWriter(
            bool includeTrailingNewline = true,
            string? pathPrefix = null)
        {
            this.includeTrailingNewline = includeTrailingNewline;
            if (TrackPathNormalizer.IsNullOrAsciiWhiteSpace(pathPrefix))
            {
                this.pathPrefix = string.Empty;
            }
            else
            {
                if (pathPrefix!.IndexOfAny(ForbiddenChars) >= 0)
                {
                    throw new ArgumentException(
                        "Playlist path prefix cannot contain line breaks or NUL characters.",
                        nameof(pathPrefix));
                }

                string normalizedPrefix = TrackPathNormalizer.TrimAsciiWhitespace(pathPrefix)
                    .Replace('\\', '/')
                    .Normalize(NormalizationForm.FormC);
                string trimmedEnd = normalizedPrefix.TrimEnd('/');
                this.pathPrefix = trimmedEnd.Length == 0 ? "/" : trimmedEnd + "/";
            }
        }

        public string PathPrefix => pathPrefix;

        public byte[] Write(IEnumerable<string> orderedPhonePaths)
        {
            if (orderedPhonePaths == null)
            {
                throw new ArgumentNullException(nameof(orderedPhonePaths));
            }

            string content = string.Join(
                "\n",
                orderedPhonePaths.Select(NormalizeLine));
            if (content.Length > 0 && includeTrailingNewline)
            {
                content += "\n";
            }

            return Utf8WithoutBom.GetBytes(content);
        }

        private string NormalizeLine(string value)
        {
            if (TrackPathNormalizer.IsNullOrAsciiWhiteSpace(value))
            {
                throw new ArgumentException(
                    "Playlist paths cannot be empty.",
                    nameof(value));
            }

            if (value.IndexOfAny(ForbiddenChars) >= 0)
            {
                throw new ArgumentException(
                    "Playlist paths cannot contain line breaks or NUL characters.",
                    nameof(value));
            }

            string normalized = TrackPathNormalizer.TrimAsciiWhitespace(value)
                .Replace('\\', '/')
                .Normalize(NormalizationForm.FormC);
            if (normalized.Trim('/').Length == 0)
            {
                throw new ArgumentException(
                    "Playlist paths cannot contain only path separators.",
                    nameof(value));
            }

            if (pathPrefix.Length == 0)
            {
                return normalized;
            }

            if (pathPrefix == "/")
            {
                return normalized[0] == '/' ? normalized : "/" + normalized;
            }

            string prefixWithoutSlash = pathPrefix.TrimEnd('/');
            if (normalized.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, prefixWithoutSlash, StringComparison.OrdinalIgnoreCase))
            {
                return normalized;
            }

            // Preserve non-primary Android /storage/<volume>/... paths without double-prefixing.
            if (pathPrefix.StartsWith("/storage/", StringComparison.OrdinalIgnoreCase))
            {
                if (IsAbsoluteAndroidStoragePath(normalized))
                {
                    return normalized;
                }

                if (IsRelativeAndroidStoragePath(normalized))
                {
                    return "/" + normalized;
                }
            }

            return pathPrefix + normalized.TrimStart('/');
        }

        private static bool IsAbsoluteAndroidStoragePath(string value)
        {
            if (!value.StartsWith("/storage/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int nextSlash = value.IndexOf('/', "/storage/".Length);
            return nextSlash > "/storage/".Length && nextSlash < value.Length - 1;
        }

        private static bool IsRelativeAndroidStoragePath(string value)
        {
            if (!value.StartsWith("storage/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int nextSlash = value.IndexOf('/', "storage/".Length);
            if (nextSlash <= "storage/".Length || nextSlash >= value.Length - 1)
            {
                return false;
            }

            string volumeSegment = value.Substring("storage/".Length, nextSlash - "storage/".Length);
            return IsRemovableVolumeId(volumeSegment);
        }

        private static bool IsRemovableVolumeId(string segment)
        {
            if (segment.Length != 9 || segment[4] != '-')
            {
                return false;
            }

            for (int index = 0; index < segment.Length; index++)
            {
                if (index == 4)
                {
                    continue;
                }

                char ch = segment[index];
                bool isHex = (ch >= '0' && ch <= '9')
                    || (ch >= 'a' && ch <= 'f')
                    || (ch >= 'A' && ch <= 'F');
                if (!isHex)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
