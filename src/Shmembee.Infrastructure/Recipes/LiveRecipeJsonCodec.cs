using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Shmembee.Core.Recipes;

namespace Shmembee.Infrastructure.Recipes
{
    public static class LiveRecipeJsonCodec
    {
        private static readonly UTF8Encoding Utf8WithoutBom = new UTF8Encoding(false);
        private static readonly DataContractJsonSerializer Serializer = new DataContractJsonSerializer(
            typeof(DocumentDto),
            new DataContractJsonSerializerSettings
            {
                UseSimpleDictionaryFormat = true
            });

        public static byte[] Encode(LiveRecipeDocument document)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            var dto = new DocumentDto
            {
                Format = LiveRecipeDocument.FormatId,
                Version = LiveRecipeDocument.FormatVersion,
                UpdatedAtEpochMs = document.UpdatedAtEpochMs,
                Authoritative = document.Authoritative ? true : (bool?)null,
                Recipes = document.Recipes.Select(ToDto).ToList()
            };

            using (var memory = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(
                    memory,
                    Utf8WithoutBom,
                    ownsStream: false,
                    indent: true,
                    indentChars: "  "))
                {
                    Serializer.WriteObject(writer, dto);
                    writer.Flush();
                }

                string json = Utf8WithoutBom.GetString(memory.ToArray()).Replace("\r\n", "\n");
                if (!json.EndsWith("\n", StringComparison.Ordinal))
                {
                    json += "\n";
                }

                return Utf8WithoutBom.GetBytes(json);
            }
        }

        public static LiveRecipeDocument Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
            {
                throw new InvalidDataException("Live recipes JSON is empty.");
            }

            using (var memory = new MemoryStream(bytes))
            {
                var dto = Serializer.ReadObject(memory) as DocumentDto
                    ?? throw new InvalidDataException("Could not parse live recipes JSON.");

                if (!string.Equals(dto.Format, LiveRecipeDocument.FormatId, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Unrecognized live recipes format: " + dto.Format);
                }

                if (dto.Version != LiveRecipeDocument.FormatVersion)
                {
                    throw new InvalidDataException("Unsupported live recipes version: " + dto.Version);
                }

                var recipes = new List<LiveRecipe>();
                if (dto.Recipes != null)
                {
                    foreach (RecipeDto r in dto.Recipes)
                    {
                        if (string.IsNullOrWhiteSpace(r.Id)
                            || string.IsNullOrWhiteSpace(r.Name)
                            || r.Rule == null)
                        {
                            continue;
                        }

                        recipes.Add(new LiveRecipe(
                            id: r.Id!,
                            name: r.Name!,
                            rule: FromDto(r.Rule, 0),
                            live: r.Live ?? true,
                            excludeDuplicates: r.ExcludeDuplicates ?? true,
                            origin: string.IsNullOrWhiteSpace(r.Origin) ? LiveRecipe.OriginShmemplay : r.Origin!,
                            updatedAtEpochMs: r.UpdatedAtEpochMs ?? 0));
                    }
                }

                return new LiveRecipeDocument(recipes, dto.UpdatedAtEpochMs ?? 0, dto.Authoritative ?? false);
            }
        }

        private static RecipeDto ToDto(LiveRecipe recipe) =>
            new RecipeDto
            {
                Id = recipe.Id,
                Name = recipe.Name,
                Live = recipe.Live,
                ExcludeDuplicates = recipe.ExcludeDuplicates,
                Origin = recipe.Origin,
                UpdatedAtEpochMs = recipe.UpdatedAtEpochMs,
                Rule = ToDto(recipe.Rule)
            };

        private static RuleDto ToDto(LiveRecipeRuleNode node)
        {
            switch (node.Kind)
            {
                case LiveRecipeRuleKind.Group:
                    return new RuleDto
                    {
                        Match = node.Match,
                        Children = node.Children.Select(ToDto).ToList()
                    };
                case LiveRecipeRuleKind.Metadata:
                    return new RuleDto
                    {
                        Field = node.Field,
                        Operator = node.Operator,
                        Values = node.Values.ToList()
                    };
                case LiveRecipeRuleKind.Membership:
                    return new RuleDto
                    {
                        Source = node.Source ?? string.Empty,
                        SourceName = node.SourceName,
                        Present = node.Present
                    };
                default:
                    throw new InvalidOperationException("Unknown rule kind: " + node.Kind);
            }
        }

        private static LiveRecipeRuleNode FromDto(RuleDto dto, int depth)
        {
            if (depth > 8)
            {
                throw new InvalidDataException("Rule nesting exceeds maximum depth.");
            }

            if (dto.Source != null || dto.SourceName != null)
            {
                return LiveRecipeRuleNode.Membership(dto.Source, dto.SourceName, dto.Present ?? true);
            }

            if (!string.IsNullOrWhiteSpace(dto.Field))
            {
                return LiveRecipeRuleNode.Metadata(
                    dto.Field!,
                    dto.Operator ?? "IS",
                    dto.Values ?? new List<string>());
            }

            if (dto.Children == null || dto.Children.Count == 0)
            {
                throw new InvalidDataException("Rule group has no children.");
            }

            return LiveRecipeRuleNode.Group(
                dto.Match ?? "ALL",
                dto.Children.Select(c => FromDto(c, depth + 1)).ToList());
        }

        [DataContract]
        private sealed class DocumentDto
        {
            [DataMember(Name = "format", Order = 1)]
            public string? Format { get; set; }

            [DataMember(Name = "version", Order = 2)]
            public int Version { get; set; }

            [DataMember(Name = "updatedAtEpochMs", Order = 3, EmitDefaultValue = false)]
            public long? UpdatedAtEpochMs { get; set; }

            [DataMember(Name = "authoritative", Order = 4, EmitDefaultValue = false)]
            public bool? Authoritative { get; set; }

            [DataMember(Name = "recipes", Order = 5)]
            public List<RecipeDto>? Recipes { get; set; }
        }

        [DataContract]
        private sealed class RecipeDto
        {
            [DataMember(Name = "id", Order = 1)]
            public string? Id { get; set; }

            [DataMember(Name = "name", Order = 2)]
            public string? Name { get; set; }

            [DataMember(Name = "live", Order = 3, EmitDefaultValue = false)]
            public bool? Live { get; set; }

            [DataMember(Name = "excludeDuplicates", Order = 4, EmitDefaultValue = false)]
            public bool? ExcludeDuplicates { get; set; }

            [DataMember(Name = "origin", Order = 5, EmitDefaultValue = false)]
            public string? Origin { get; set; }

            [DataMember(Name = "updatedAtEpochMs", Order = 6, EmitDefaultValue = false)]
            public long? UpdatedAtEpochMs { get; set; }

            [DataMember(Name = "rule", Order = 7)]
            public RuleDto? Rule { get; set; }
        }

        [DataContract]
        private sealed class RuleDto
        {
            [DataMember(Name = "match", Order = 1, EmitDefaultValue = false)]
            public string? Match { get; set; }

            [DataMember(Name = "children", Order = 2, EmitDefaultValue = false)]
            public List<RuleDto>? Children { get; set; }

            [DataMember(Name = "field", Order = 3, EmitDefaultValue = false)]
            public string? Field { get; set; }

            [DataMember(Name = "operator", Order = 4, EmitDefaultValue = false)]
            public string? Operator { get; set; }

            [DataMember(Name = "values", Order = 5, EmitDefaultValue = false)]
            public List<string>? Values { get; set; }

            [DataMember(Name = "source", Order = 6, EmitDefaultValue = false)]
            public string? Source { get; set; }

            [DataMember(Name = "sourceName", Order = 7, EmitDefaultValue = false)]
            public string? SourceName { get; set; }

            [DataMember(Name = "present", Order = 8, EmitDefaultValue = false)]
            public bool? Present { get; set; }
        }
    }
}
