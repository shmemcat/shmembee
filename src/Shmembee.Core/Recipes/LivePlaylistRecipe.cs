using System;
using System.Collections.Generic;
using System.Linq;

namespace Shmembee.Core.Recipes
{
    public enum LiveRecipeRuleKind
    {
        Group,
        Metadata,
        Membership
    }

    public sealed class LiveRecipeRuleNode
    {
        private LiveRecipeRuleNode(
            LiveRecipeRuleKind kind,
            string? match,
            IReadOnlyList<LiveRecipeRuleNode>? children,
            string? field,
            string? @operator,
            IReadOnlyList<string>? values,
            string? source,
            string? sourceName,
            bool present)
        {
            Kind = kind;
            Match = match;
            Children = children ?? Array.Empty<LiveRecipeRuleNode>();
            Field = field;
            Operator = @operator;
            Values = values ?? Array.Empty<string>();
            Source = source;
            SourceName = sourceName;
            Present = present;
        }

        public LiveRecipeRuleKind Kind { get; }

        public string? Match { get; }

        public IReadOnlyList<LiveRecipeRuleNode> Children { get; }

        public string? Field { get; }

        public string? Operator { get; }

        public IReadOnlyList<string> Values { get; }

        public string? Source { get; }

        public string? SourceName { get; }

        public bool Present { get; }

        public static LiveRecipeRuleNode Group(string match, IReadOnlyList<LiveRecipeRuleNode> children)
        {
            if (string.IsNullOrWhiteSpace(match))
            {
                throw new ArgumentException("Group match mode is required.", nameof(match));
            }

            if (children == null || children.Count == 0)
            {
                throw new ArgumentException("Group must contain at least one child rule.", nameof(children));
            }

            return new LiveRecipeRuleNode(
                LiveRecipeRuleKind.Group,
                match.Trim().ToUpperInvariant(),
                children.ToList(),
                null,
                null,
                null,
                null,
                null,
                true);
        }

        public static LiveRecipeRuleNode Metadata(string field, string @operator, IReadOnlyList<string> values)
        {
            if (string.IsNullOrWhiteSpace(field))
            {
                throw new ArgumentException("Metadata field is required.", nameof(field));
            }

            if (string.IsNullOrWhiteSpace(@operator))
            {
                throw new ArgumentException("Metadata operator is required.", nameof(@operator));
            }

            return new LiveRecipeRuleNode(
                LiveRecipeRuleKind.Metadata,
                null,
                null,
                field.Trim().ToUpperInvariant(),
                @operator.Trim().ToUpperInvariant(),
                values?.ToList() ?? new List<string>(),
                null,
                null,
                true);
        }

        public static LiveRecipeRuleNode Membership(string? source, string? sourceName, bool present)
        {
            if (string.IsNullOrWhiteSpace(source) && string.IsNullOrWhiteSpace(sourceName))
            {
                throw new ArgumentException("Membership rule requires a source or sourceName.");
            }

            return new LiveRecipeRuleNode(
                LiveRecipeRuleKind.Membership,
                null,
                null,
                null,
                null,
                null,
                string.IsNullOrWhiteSpace(source) ? string.Empty : source!.Trim(),
                string.IsNullOrWhiteSpace(sourceName) ? null : sourceName!.Trim(),
                present);
        }

        public string FormatSummary()
        {
            switch (Kind)
            {
                case LiveRecipeRuleKind.Group:
                    return (Match ?? "ALL") + "(" + string.Join(", ", Children.Select(c => c.FormatSummary())) + ")";
                case LiveRecipeRuleKind.Metadata:
                    if (string.Equals(Operator, "HAS_NO_VALUE", StringComparison.OrdinalIgnoreCase))
                    {
                        return Field + " is empty";
                    }

                    string valueText = Values.Count == 1
                        ? "\"" + Values[0] + "\""
                        : "[" + string.Join(", ", Values.Select(v => "\"" + v + "\"")) + "]";
                    return Field + " " + FormatOperator(Operator) + " " + valueText;
                case LiveRecipeRuleKind.Membership:
                    string target = !string.IsNullOrWhiteSpace(SourceName) ? SourceName! : (Source ?? string.Empty);
                    return (Present ? "in " : "not in ") + target;
                default:
                    return string.Empty;
            }
        }

        private static string FormatOperator(string? op)
        {
            switch (op)
            {
                case "IS":
                    return "is";
                case "IS_NOT":
                    return "is not";
                case "IS_ANY_OF":
                    return "is any of";
                case "CONTAINS":
                    return "contains";
                case "STARTS_WITH":
                    return "starts with";
                default:
                    return op ?? string.Empty;
            }
        }
    }

    public sealed class LiveRecipe
    {
        public const string OriginShmemplay = "shmemplay";
        public const string OriginMusicBeeAuto = "musicbee-auto";

        public LiveRecipe(
            string id,
            string name,
            LiveRecipeRuleNode rule,
            bool live = true,
            bool excludeDuplicates = true,
            string origin = OriginShmemplay,
            long updatedAtEpochMs = 0)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("Recipe ID is required.", nameof(id));
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Recipe name is required.", nameof(name));
            }

            Id = id.Trim();
            Name = name.Trim();
            Rule = rule ?? throw new ArgumentNullException(nameof(rule));
            Live = live;
            ExcludeDuplicates = excludeDuplicates;
            Origin = string.IsNullOrWhiteSpace(origin) ? OriginShmemplay : origin.Trim();
            UpdatedAtEpochMs = updatedAtEpochMs;
        }

        public string Id { get; }

        public string Name { get; }

        public LiveRecipeRuleNode Rule { get; }

        public bool Live { get; }

        public bool ExcludeDuplicates { get; }

        public string Origin { get; }

        public long UpdatedAtEpochMs { get; }
    }

    public sealed class LiveRecipeDocument
    {
        public const string FormatId = "shmemplay-live-recipes";
        public const int FormatVersion = 1;
        public const string SidecarFileName = "shmemplay-recipes.json";

        public LiveRecipeDocument(
            IReadOnlyList<LiveRecipe> recipes,
            long updatedAtEpochMs = 0,
            bool authoritative = false)
        {
            Recipes = recipes?.ToList() ?? new List<LiveRecipe>();
            UpdatedAtEpochMs = updatedAtEpochMs;
            Authoritative = authoritative;
        }

        public IReadOnlyList<LiveRecipe> Recipes { get; }

        public long UpdatedAtEpochMs { get; }

        public bool Authoritative { get; }

        public static LiveRecipeDocument MergePushedRecipes(
            LiveRecipeDocument? existingPhoneDocument,
            IReadOnlyList<LiveRecipe> pushedRecipes,
            long nowEpochMs)
        {
            var merged = existingPhoneDocument != null
                ? existingPhoneDocument.Recipes.ToList()
                : new List<LiveRecipe>();

            foreach (LiveRecipe pushed in pushedRecipes)
            {
                int byId = merged.FindIndex(r => string.Equals(r.Id, pushed.Id, StringComparison.Ordinal));
                if (byId >= 0)
                {
                    merged[byId] = pushed;
                    continue;
                }

                int byName = merged.FindIndex(r => string.Equals(r.Name, pushed.Name, StringComparison.OrdinalIgnoreCase));
                if (byName >= 0)
                {
                    merged[byName] = pushed;
                }
                else
                {
                    merged.Add(pushed);
                }
            }

            return new LiveRecipeDocument(merged, nowEpochMs);
        }
    }
}
