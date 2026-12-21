using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Shmembee.Core.Recipes
{
    public sealed class AutoPlaylistTranslationResult
    {
        private AutoPlaylistTranslationResult(
            string playlistName,
            string playlistUrl,
            LiveRecipe? recipe,
            string? unsupportedReason)
        {
            PlaylistName = playlistName;
            PlaylistUrl = playlistUrl;
            Recipe = recipe;
            UnsupportedReason = unsupportedReason;
        }

        public string PlaylistName { get; }

        public string PlaylistUrl { get; }

        public LiveRecipe? Recipe { get; }

        public string? UnsupportedReason { get; }

        public bool IsTranslatable => Recipe != null;

        public static AutoPlaylistTranslationResult Success(string playlistName, string playlistUrl, LiveRecipe recipe) =>
            new AutoPlaylistTranslationResult(playlistName, playlistUrl, recipe, null);

        public static AutoPlaylistTranslationResult Unsupported(string playlistName, string playlistUrl, string reason) =>
            new AutoPlaylistTranslationResult(playlistName, playlistUrl, null, reason);
    }

    /// <summary>
    /// Translates simple MusicBee .xautopf Auto-Playlist XML definitions into shmemplay live recipes.
    /// Rejects rules that use fields, operators, or track limits shmemplay does not yet support so
    /// conditions are never silently dropped.
    /// </summary>
    public static class MusicBeeAutoPlaylistTranslator
    {
        private static readonly char[] SemicolonSeparator = { ';' };

        public static AutoPlaylistTranslationResult TranslateFile(
            string playlistName,
            string playlistUrl,
            long nowEpochMs = 0)
        {
            if (string.IsNullOrWhiteSpace(playlistUrl) || !File.Exists(playlistUrl))
            {
                return AutoPlaylistTranslationResult.Unsupported(
                    playlistName,
                    playlistUrl ?? string.Empty,
                    "Auto-Playlist XML file was not found on disk.");
            }

            try
            {
                string xml = File.ReadAllText(playlistUrl, Encoding.UTF8);
                return TranslateXml(playlistName, playlistUrl, xml, nowEpochMs);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException)
            {
                return AutoPlaylistTranslationResult.Unsupported(
                    playlistName,
                    playlistUrl,
                    "Could not read Auto-Playlist XML: " + ex.Message);
            }
        }

        public static AutoPlaylistTranslationResult TranslateXml(
            string playlistName,
            string playlistUrl,
            string xmlContent,
            long nowEpochMs = 0)
        {
            if (string.IsNullOrWhiteSpace(xmlContent))
            {
                return AutoPlaylistTranslationResult.Unsupported(playlistName, playlistUrl, "Empty Auto-Playlist XML.");
            }

            XDocument doc;
            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                using (var stringReader = new StringReader(xmlContent))
                using (var xmlReader = XmlReader.Create(stringReader, settings))
                {
                    doc = XDocument.Load(xmlReader);
                }
            }
            catch (XmlException ex)
            {
                return AutoPlaylistTranslationResult.Unsupported(
                    playlistName,
                    playlistUrl,
                    "Invalid Auto-Playlist XML: " + ex.Message);
            }

            XElement? root = doc.Root;
            if (root == null)
            {
                return AutoPlaylistTranslationResult.Unsupported(playlistName, playlistUrl, "Missing XML root element.");
            }

            string? limitReason = CheckUnsupportedLimits(root);
            if (limitReason != null)
            {
                return AutoPlaylistTranslationResult.Unsupported(playlistName, playlistUrl, limitReason);
            }

            List<XElement> sourcesWithConditions = root.Elements()
                .Where(e => string.Equals(e.Name.LocalName, "Source", StringComparison.OrdinalIgnoreCase))
                .Where(e => e.Elements().Any(c => string.Equals(c.Name.LocalName, "Conditions", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (sourcesWithConditions.Count > 1)
            {
                return AutoPlaylistTranslationResult.Unsupported(
                    playlistName,
                    playlistUrl,
                    "Uses multiple <Source> rule blocks, which cannot be translated into a single shmemplay live recipe.");
            }

            XElement? conditionsElement = FindTopConditionsElement(root);
            if (conditionsElement == null)
            {
                return AutoPlaylistTranslationResult.Unsupported(
                    playlistName,
                    playlistUrl,
                    "No <Conditions> block found in Auto-Playlist definition.");
            }

            if (!TryParseConditionsGroup(conditionsElement, depth: 0, out LiveRecipeRuleNode? group, out string? error))
            {
                return AutoPlaylistTranslationResult.Unsupported(
                    playlistName,
                    playlistUrl,
                    error ?? "Unsupported Auto-Playlist condition.");
            }

            string id = BuildDeterministicId(playlistName);
            var recipe = new LiveRecipe(
                id: id,
                name: playlistName.Trim(),
                rule: group!,
                live: true,
                excludeDuplicates: true,
                origin: LiveRecipe.OriginMusicBeeAuto,
                updatedAtEpochMs: nowEpochMs);

            return AutoPlaylistTranslationResult.Success(playlistName, playlistUrl, recipe);
        }

        private static string? CheckUnsupportedLimits(XElement root)
        {
            XElement? limitElement = root.DescendantsAndSelf()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Limit", StringComparison.OrdinalIgnoreCase));
            if (limitElement != null)
            {
                string? count = GetAttr(limitElement, "Count") ?? GetAttr(limitElement, "Value") ?? limitElement.Value;
                string? enabled = GetAttr(limitElement, "Enabled");
                if (!string.Equals(enabled, "False", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(count?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int limitVal)
                    && limitVal > 0)
                {
                    return "Uses a track/size/duration limit (Limit=" + limitVal + "), which shmemplay live rules do not support yet.";
                }
            }

            foreach (XElement candidate in root.DescendantsAndSelf())
            {
                string? limitType = GetAttr(candidate, "LimitType");
                string? limitCount = GetAttr(candidate, "LimitCount");
                if (!string.IsNullOrWhiteSpace(limitType)
                    && !string.Equals(limitType, "None", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(limitCount?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int attrLimit)
                    && attrLimit > 0)
                {
                    return "Uses a track/size/duration limit (" + limitType + "=" + attrLimit + "), which shmemplay live rules do not support yet.";
                }
            }

            return null;
        }

        private static XElement? FindTopConditionsElement(XElement root)
        {
            XElement? source = root.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Source", StringComparison.OrdinalIgnoreCase));
            if (source != null)
            {
                XElement? insideSource = source.Elements()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Conditions", StringComparison.OrdinalIgnoreCase));
                if (insideSource != null)
                {
                    return insideSource;
                }
            }

            return root.Descendants()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Conditions", StringComparison.OrdinalIgnoreCase));
        }

        private static bool TryParseConditionsGroup(
            XElement groupElement,
            int depth,
            out LiveRecipeRuleNode? node,
            out string? error)
        {
            node = null;
            error = null;
            if (depth > 8)
            {
                error = "Rule nesting exceeds shmemplay's maximum depth of 8.";
                return false;
            }

            string rawCombine = GetAttr(groupElement, "CombineMethod")
                ?? GetAttr(groupElement, "MatchType")
                ?? GetAttr(groupElement.Parent, "MatchType")
                ?? "All";
            string match;
            if (string.Equals(rawCombine, "All", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawCombine, "And", StringComparison.OrdinalIgnoreCase))
            {
                match = "ALL";
            }
            else if (string.Equals(rawCombine, "Any", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawCombine, "Or", StringComparison.OrdinalIgnoreCase))
            {
                match = "ANY";
            }
            else
            {
                error = "Unsupported group combine method '" + rawCombine + "'.";
                return false;
            }

            var children = new List<LiveRecipeRuleNode>();
            foreach (XElement child in groupElement.Elements())
            {
                string localName = child.Name.LocalName;
                if (string.Equals(localName, "Conditions", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseConditionsGroup(child, depth + 1, out LiveRecipeRuleNode? nested, out error))
                    {
                        return false;
                    }

                    children.Add(nested!);
                }
                else if (string.Equals(localName, "Condition", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseCondition(child, out LiveRecipeRuleNode? leaf, out error))
                    {
                        return false;
                    }

                    children.Add(leaf!);
                }
            }

            if (children.Count == 0)
            {
                error = "Auto-Playlist contains no filter conditions.";
                return false;
            }

            node = LiveRecipeRuleNode.Group(match, children);
            return true;
        }

        private static bool TryParseCondition(
            XElement element,
            out LiveRecipeRuleNode? node,
            out string? error)
        {
            node = null;
            error = null;
            string fieldRaw = (GetAttr(element, "Field") ?? string.Empty).Trim();
            string comparisonRaw = (GetAttr(element, "Comparison") ?? GetAttr(element, "Operator") ?? string.Empty).Trim();
            string valueRaw = (GetAttr(element, "Value") ?? string.Empty).Trim();

            if (string.IsNullOrEmpty(fieldRaw))
            {
                error = "Condition is missing a Field attribute.";
                return false;
            }

            // Playlist membership rule
            if (string.Equals(fieldRaw, "Playlist", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fieldRaw, "Playlists", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(valueRaw))
                {
                    error = "Playlist membership rule has no playlist value.";
                    return false;
                }

                string sourceName = NormalizePlaylistBackingName(valueRaw);
                if (string.Equals(comparisonRaw, "Is", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(comparisonRaw, "In", StringComparison.OrdinalIgnoreCase))
                {
                    node = LiveRecipeRuleNode.Membership(source: string.Empty, sourceName: sourceName, present: true);
                    return true;
                }

                if (string.Equals(comparisonRaw, "IsNot", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(comparisonRaw, "NotIn", StringComparison.OrdinalIgnoreCase))
                {
                    node = LiveRecipeRuleNode.Membership(source: string.Empty, sourceName: sourceName, present: false);
                    return true;
                }

                error = "Unsupported Playlist comparison '" + comparisonRaw + "'.";
                return false;
            }

            string? mappedField = MapMetadataField(fieldRaw);
            if (mappedField == null)
            {
                error = "Uses unsupported field '" + fieldRaw + "' (shmemplay supports Artist, Genre, Title, and Playlist).";
                return false;
            }

            string? mappedOperator = MapOperator(comparisonRaw);
            if (mappedOperator == null)
            {
                error = "Uses unsupported comparison '" + comparisonRaw + "' on field '" + fieldRaw + "'.";
                return false;
            }

            if (string.Equals(mappedOperator, "HAS_NO_VALUE", StringComparison.Ordinal))
            {
                node = LiveRecipeRuleNode.Metadata(mappedField, mappedOperator, Array.Empty<string>());
                return true;
            }

            if (string.IsNullOrEmpty(valueRaw))
            {
                error = "Condition on '" + fieldRaw + "' has an empty value.";
                return false;
            }

            IReadOnlyList<string> values = string.Equals(mappedOperator, "IS_ANY_OF", StringComparison.Ordinal)
                ? valueRaw.Split(SemicolonSeparator, StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => v.Trim())
                    .Where(v => v.Length > 0)
                    .ToList()
                : new[] { valueRaw };

            if (values.Count == 0)
            {
                error = "Condition on '" + fieldRaw + "' has no values.";
                return false;
            }

            node = LiveRecipeRuleNode.Metadata(mappedField, mappedOperator, values);
            return true;
        }

        private static string? MapMetadataField(string fieldRaw)
        {
            switch (fieldRaw.Replace(" ", string.Empty).ToLowerInvariant())
            {
                case "artist":
                case "artists":
                case "artistpeople":
                    return "ARTIST";
                case "genre":
                case "genres":
                    return "GENRE";
                case "title":
                case "tracktitle":
                    return "TITLE";
                default:
                    return null;
            }
        }

        private static string? MapOperator(string comparisonRaw)
        {
            switch (comparisonRaw.Replace(" ", string.Empty).ToLowerInvariant())
            {
                case "is":
                case "equals":
                    return "IS";
                case "isnot":
                case "doesnotequal":
                case "notequal":
                    return "IS_NOT";
                case "isanyof":
                case "isoneof":
                case "oneof":
                    return "IS_ANY_OF";
                case "contains":
                    return "CONTAINS";
                case "startswith":
                    return "STARTS_WITH";
                case "isempty":
                case "isblank":
                case "hasnovalue":
                    return "HAS_NO_VALUE";
                default:
                    return null;
            }
        }

        private static string NormalizePlaylistBackingName(string value)
        {
            string trimmed = value.Trim();
            int slash = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
            if (slash >= 0 && slash + 1 < trimmed.Length)
            {
                trimmed = trimmed.Substring(slash + 1);
            }

            if (trimmed.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase)
                || trimmed.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            if (trimmed.EndsWith(".mbp", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 4);
            }

            return trimmed + ".m3u";
        }

        private static string BuildDeterministicId(string playlistName)
        {
            string normalized = playlistName.Trim().ToLowerInvariant();
            var sb = new StringBuilder("mb-auto:");
            foreach (char c in normalized)
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                }
                else if (c == ' ' || c == '-' || c == '_')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != '-')
                    {
                        sb.Append('-');
                    }
                }
            }

            string slug = sb.ToString().TrimEnd('-');
            if (slug == "mb-auto:")
            {
                slug = "mb-auto:playlist";
            }

            byte[] hash;
            using (var sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            }

            string suffix = hash[0].ToString("x2", CultureInfo.InvariantCulture)
                + hash[1].ToString("x2", CultureInfo.InvariantCulture)
                + hash[2].ToString("x2", CultureInfo.InvariantCulture);
            return slug + "-" + suffix;
        }

        private static string? GetAttr(XElement? element, string name) =>
            element?.Attributes()
                .FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
                ?.Value;
    }
}
