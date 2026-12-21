using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Shmembee.Core.Recipes;
using Shmembee.Infrastructure.Playlists;
using Shmembee.Infrastructure.Recipes;
using Xunit;

namespace Shmembee.Core.Tests.Recipes
{
    public sealed class LivePlaylistRecipeTests
    {
        [Fact]
        public void TranslatesSimpleMusicBeeSmartPlaylistWithNestedGroupsAndPlaylistMembership()
        {
            const string xml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<SmartPlaylist>
  <Source Type=""1"">
    <Conditions CombineMethod=""All"">
      <Condition Field=""Genre"" Comparison=""Contains"" Value=""Indie"" />
      <Condition Field=""Playlist"" Comparison=""Is"" Value=""Favorites"" />
      <Conditions CombineMethod=""Any"">
        <Condition Field=""Artist"" Comparison=""Is"" Value=""Phoenix"" />
        <Condition Field=""Title"" Comparison=""StartsWith"" Value=""Night"" />
      </Conditions>
    </Conditions>
  </Source>
</SmartPlaylist>";

            AutoPlaylistTranslationResult result = MusicBeeAutoPlaylistTranslator.TranslateXml(
                "Indie Night Mix",
                @"C:\MusicBee\Playlists\Indie Night Mix.xautopf",
                xml,
                nowEpochMs: 1766280000000);

            Assert.True(result.IsTranslatable);
            Assert.NotNull(result.Recipe);
            Assert.StartsWith("mb-auto:indie-night-mix-", result.Recipe!.Id, StringComparison.Ordinal);
            Assert.Equal("Indie Night Mix", result.Recipe.Name);
            Assert.Equal(LiveRecipe.OriginMusicBeeAuto, result.Recipe.Origin);
            Assert.Equal(LiveRecipeRuleKind.Group, result.Recipe.Rule.Kind);
            Assert.Equal("ALL", result.Recipe.Rule.Match);
            Assert.Equal(3, result.Recipe.Rule.Children.Count);

            LiveRecipeRuleNode genre = result.Recipe.Rule.Children[0];
            Assert.Equal("GENRE", genre.Field);
            Assert.Equal("CONTAINS", genre.Operator);
            Assert.Equal(new[] { "Indie" }, genre.Values);

            LiveRecipeRuleNode membership = result.Recipe.Rule.Children[1];
            Assert.Equal(LiveRecipeRuleKind.Membership, membership.Kind);
            Assert.Equal("Favorites.m3u", membership.SourceName);
            Assert.True(membership.Present);

            LiveRecipeRuleNode nested = result.Recipe.Rule.Children[2];
            Assert.Equal("ANY", nested.Match);
            Assert.Equal(2, nested.Children.Count);
        }

        [Fact]
        public void RejectsAutoPlaylistsWithUnsupportedFieldsOrLimits()
        {
            const string ratingXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<SmartPlaylist>
  <Source Type=""1"">
    <Conditions CombineMethod=""All"">
      <Condition Field=""Rating"" Comparison=""GreaterOrEqual"" Value=""4"" />
    </Conditions>
  </Source>
</SmartPlaylist>";

            AutoPlaylistTranslationResult ratingResult = MusicBeeAutoPlaylistTranslator.TranslateXml(
                "Top Rated",
                "Top Rated.xautopf",
                ratingXml);
            Assert.False(ratingResult.IsTranslatable);
            Assert.Contains("Rating", ratingResult.UnsupportedReason!, StringComparison.OrdinalIgnoreCase);

            const string limitXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<SmartPlaylist>
  <Source Type=""1"">
    <Limit Enabled=""True"" Count=""50"" />
    <Conditions CombineMethod=""All"">
      <Condition Field=""Genre"" Comparison=""Is"" Value=""Jazz"" />
    </Conditions>
  </Source>
</SmartPlaylist>";

            AutoPlaylistTranslationResult limitResult = MusicBeeAutoPlaylistTranslator.TranslateXml(
                "Top 50 Jazz",
                "Top 50 Jazz.xautopf",
                limitXml);
            Assert.False(limitResult.IsTranslatable);
            Assert.Contains("limit", limitResult.UnsupportedReason!, StringComparison.OrdinalIgnoreCase);

            const string multiSourceXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<SmartPlaylist>
  <Source Type=""1"">
    <Conditions CombineMethod=""All"">
      <Condition Field=""Genre"" Comparison=""Is"" Value=""Jazz"" />
    </Conditions>
  </Source>
  <Source Type=""2"">
    <Conditions CombineMethod=""All"">
      <Condition Field=""Genre"" Comparison=""Is"" Value=""Blues"" />
    </Conditions>
  </Source>
</SmartPlaylist>";

            AutoPlaylistTranslationResult multiSourceResult = MusicBeeAutoPlaylistTranslator.TranslateXml(
                "Multi Source",
                "Multi Source.xautopf",
                multiSourceXml);
            Assert.False(multiSourceResult.IsTranslatable);
            Assert.Contains("Source", multiSourceResult.UnsupportedReason!, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void DistinctPunctuatedAutoPlaylistNamesProduceDistinctIds()
        {
            const string xml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<SmartPlaylist>
  <Source Type=""1"">
    <Conditions CombineMethod=""All"">
      <Condition Field=""Genre"" Comparison=""OneOf"" Value=""Rock; Punk"" />
    </Conditions>
  </Source>
</SmartPlaylist>";

            AutoPlaylistTranslationResult a = MusicBeeAutoPlaylistTranslator.TranslateXml("Rock!", "a.xautopf", xml);
            AutoPlaylistTranslationResult b = MusicBeeAutoPlaylistTranslator.TranslateXml("Rock?", "b.xautopf", xml);

            Assert.True(a.IsTranslatable);
            Assert.True(b.IsTranslatable);
            Assert.NotEqual(a.Recipe!.Id, b.Recipe!.Id);
            Assert.Equal("IS_ANY_OF", a.Recipe.Rule.Children[0].Operator);
            Assert.Equal(new[] { "Rock", "Punk" }, a.Recipe.Rule.Children[0].Values);
        }

        [Fact]
        public void JsonCodecPreservesFalseBooleansEmptyValuesAndShmemplayOriginPayload()
        {
            const string shmemplayJson = @"{
  ""format"": ""shmemplay-live-recipes"",
  ""version"": 1,
  ""updatedAtEpochMs"": 1766280000000,
  ""recipes"": [
    {
      ""id"": ""rec-42"",
      ""name"": ""No Genre Not In Skip"",
      ""live"": true,
      ""excludeDuplicates"": false,
      ""origin"": ""shmemplay"",
      ""updatedAtEpochMs"": 1766280000000,
      ""rule"": {
        ""match"": ""ALL"",
        ""children"": [
          {
            ""source"": ""content://tree/doc/skip"",
            ""sourceName"": ""Skip.m3u"",
            ""present"": false
          },
          {
            ""field"": ""GENRE"",
            ""operator"": ""HAS_NO_VALUE"",
            ""values"": []
          }
        ]
      }
    }
  ]
}";

            LiveRecipeDocument decoded = LiveRecipeJsonCodec.Decode(Encoding.UTF8.GetBytes(shmemplayJson));
            LiveRecipe recipe = Assert.Single(decoded.Recipes);
            Assert.False(recipe.ExcludeDuplicates);
            Assert.Equal("content://tree/doc/skip", recipe.Rule.Children[0].Source);
            Assert.Equal("Skip.m3u", recipe.Rule.Children[0].SourceName);
            Assert.False(recipe.Rule.Children[0].Present);
            Assert.Equal("HAS_NO_VALUE", recipe.Rule.Children[1].Operator);
            Assert.Empty(recipe.Rule.Children[1].Values);

            // Re-encode and decode again to confirm false flags are not dropped by EmitDefaultValue=false
            LiveRecipeDocument roundTrip = LiveRecipeJsonCodec.Decode(LiveRecipeJsonCodec.Encode(decoded));
            LiveRecipe rtRecipe = Assert.Single(roundTrip.Recipes);
            Assert.False(rtRecipe.ExcludeDuplicates);
            Assert.False(rtRecipe.Rule.Children[0].Present);
            Assert.Equal("Skip.m3u", rtRecipe.Rule.Children[0].SourceName);
            Assert.False(roundTrip.Authoritative);

            // Authoritative restore flag round-trips cleanly
            var authDoc = new LiveRecipeDocument(decoded.Recipes, 9999, authoritative: true);
            byte[] authBytes = LiveRecipeJsonCodec.Encode(authDoc);
            Assert.Contains("\"authoritative\": true", Encoding.UTF8.GetString(authBytes), StringComparison.Ordinal);
            LiveRecipeDocument decodedAuth = LiveRecipeJsonCodec.Decode(authBytes);
            Assert.True(decodedAuth.Authoritative);
        }

        [Fact]
        public void JsonCodecRoundTripsAndMergesWithoutDroppingPhoneAuthoredRecipes()
        {
            var phoneRecipe = new LiveRecipe(
                id: "phone-1",
                name: "Phone Custom",
                rule: LiveRecipeRuleNode.Group(
                    "ALL",
                    new[] { LiveRecipeRuleNode.Metadata("ARTIST", "IS", new[] { "M83" }) }),
                origin: LiveRecipe.OriginShmemplay,
                updatedAtEpochMs: 100);

            var mbRecipe = new LiveRecipe(
                id: "mb-auto:chill",
                name: "Chill Auto",
                rule: LiveRecipeRuleNode.Group(
                    "ALL",
                    new[]
                    {
                        LiveRecipeRuleNode.Metadata("GENRE", "CONTAINS", new[] { "Ambient" }),
                        LiveRecipeRuleNode.Membership(string.Empty, "Late Night.m3u", present: true)
                    }),
                origin: LiveRecipe.OriginMusicBeeAuto,
                updatedAtEpochMs: 200);

            var phoneDoc = new LiveRecipeDocument(new[] { phoneRecipe }, updatedAtEpochMs: 100);
            LiveRecipeDocument merged = LiveRecipeDocument.MergePushedRecipes(phoneDoc, new[] { mbRecipe }, nowEpochMs: 300);

            byte[] json = LiveRecipeJsonCodec.Encode(merged);
            string text = Encoding.UTF8.GetString(json);
            Assert.Contains("\"format\"", text, StringComparison.Ordinal);
            Assert.Contains("\"sourceName\"", text, StringComparison.Ordinal);
            Assert.Contains("Late Night.m3u", text, StringComparison.Ordinal);

            LiveRecipeDocument decoded = LiveRecipeJsonCodec.Decode(json);
            Assert.Equal(2, decoded.Recipes.Count);
            Assert.Equal("phone-1", decoded.Recipes[0].Id);
            Assert.Equal("mb-auto:chill", decoded.Recipes[1].Id);
            Assert.Equal("Late Night.m3u", decoded.Recipes[1].Rule.Children[1].SourceName);
        }

        [Fact]
        public void LiveRecipeBackupUsesSeparateFolderAndLeavesMusicBeeM3uBackupsUntouched()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "shmembee-recipe-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var fixedNow = new DateTimeOffset(2026, 12, 20, 20, 30, 0, TimeSpan.Zero);
                var mbBackup = new MusicBeePlaylistBackup(
                    () => new[] { new Application.Ports.MusicPlaylist("p1", "Favorites", new[] { @"C:\Music\a.mp3" }) },
                    tempRoot,
                    () => fixedNow);
                string mbPath = mbBackup.Create();

                var recipeBackup = new LiveRecipeBackup(tempRoot, () => fixedNow);
                byte[] sampleJson = LiveRecipeJsonCodec.Encode(new LiveRecipeDocument(Array.Empty<LiveRecipe>(), 1000));
                string recipePath = recipeBackup.Create(sampleJson);

                Assert.True(File.Exists(Path.Combine(mbPath, "Favorites.m3u")));
                Assert.False(File.Exists(Path.Combine(mbPath, LiveRecipeDocument.SidecarFileName)));
                Assert.True(File.Exists(recipePath));
                Assert.Contains("Live Recipe Backups", recipePath, StringComparison.Ordinal);
                Assert.Single(recipeBackup.ListBackups());
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }
    }
}
