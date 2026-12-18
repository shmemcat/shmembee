using System;
using System.Collections.Generic;
using System.Text;

namespace Shmembee.Core.Paths
{
    public static class TrackPathNormalizer
    {
        private const string AndroidStorageRootNoLeadingSlash = "storage/emulated/0/";
        private static readonly char[] PathSeparators = { '/' };

        public static string NormalizePhonePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A track path is required.", nameof(path));
            }

            string normalized = path.Trim()
                .Replace('\\', '/')
                .Normalize(NormalizationForm.FormC);
            normalized = CollapseSegments(normalized);
            if (normalized.StartsWith(AndroidStorageRootNoLeadingSlash, StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized.Substring(AndroidStorageRootNoLeadingSlash.Length);
            }

            return normalized.TrimStart('/');
        }

        public static string NormalizeWindowsPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A track path is required.", nameof(path));
            }

            string normalized = path.Trim()
                .Replace('/', '\\')
                .Normalize(NormalizationForm.FormC);
            bool isUnc = normalized.StartsWith("\\\\", StringComparison.Ordinal);
            while (normalized.Contains("\\\\"))
            {
                normalized = normalized.Replace("\\\\", "\\");
            }

            if (isUnc)
            {
                normalized = "\\" + normalized;
            }

            return normalized.TrimEnd('\\').ToUpperInvariant();
        }

        public static string GetFileNameKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            string normalized = path.Trim()
                .Replace('\\', '/')
                .Normalize(NormalizationForm.FormC);
            int separator = normalized.LastIndexOf('/');
            return (separator < 0 ? normalized : normalized.Substring(separator + 1))
                .ToUpperInvariant();
        }

        public static string GetNormalizedFileStemKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            string normalized = path.Trim()
                .Replace('\\', '/')
                .Normalize(NormalizationForm.FormC);
            int separator = normalized.LastIndexOf('/');
            string leaf = separator < 0 ? normalized : normalized.Substring(separator + 1);
            int dot = leaf.LastIndexOf('.');
            string stem = dot > 0 ? leaf.Substring(0, dot) : leaf;

            string decomposed = stem.Normalize(NormalizationForm.FormD);
            var key = new StringBuilder(decomposed.Length);
            for (int index = 0; index < decomposed.Length; index++)
            {
                if (char.IsSurrogatePair(decomposed, index))
                {
                    if (char.IsLetterOrDigit(decomposed, index))
                    {
                        key.Append(decomposed, index, 2);
                    }

                    index++;
                    continue;
                }

                char character = decomposed[index];
                if (char.IsLetterOrDigit(character))
                {
                    key.Append(char.ToUpperInvariant(character));
                }
            }

            return key.ToString().Normalize(NormalizationForm.FormC);
        }

        private static string CollapseSegments(string path)
        {
            var segments = new List<string>();
            foreach (string segment in path.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment == ".")
                {
                    continue;
                }

                if (segment == "..")
                {
                    if (segments.Count > 0)
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }

                    continue;
                }

                segments.Add(segment);
            }

            return string.Join("/", segments);
        }
    }
}
