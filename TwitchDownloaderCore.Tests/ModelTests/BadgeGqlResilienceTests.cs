using TwitchDownloaderCore.Models;
using TwitchDownloaderCore.TwitchObjects;
using TwitchDownloaderCore.TwitchObjects.Gql;

namespace TwitchDownloaderCore.Tests.ModelTests
{
    public class BadgeGqlResilienceTests
    {
        private const string PNG_2X2 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8z8Dwn4GBgYGJAQoAHxcCAk+Uzr4AAAAASUVORK5CYII=";

        [Fact]
        public void BuildBadgeLookup_HandlesNullSourceAndMalformedEntriesSafely()
        {
            var emptyFromNull = TwitchHelper.BuildBadgeLookup(null);
            Assert.Empty(emptyFromNull);

            var lookup = TwitchHelper.BuildBadgeLookup(
            [
                null,
                new TwitchChatBadge { name = null, version = "1", image_url_2x = "https://example.invalid/1" },
                new TwitchChatBadge { name = "moderator", version = "", image_url_2x = "https://example.invalid/2" },
                new TwitchChatBadge { name = "moderator", version = "1", image_url_2x = "https://example.invalid/3" },
                new TwitchChatBadge { name = "subscriber", version = "12", image_url_2x = "https://example.invalid/4" }
            ]);

            Assert.Equal(2, lookup.Count);
            Assert.Single(lookup["moderator"]);
            Assert.Equal("1", lookup["moderator"][0].version);
            Assert.Single(lookup["subscriber"]);
            Assert.Equal("12", lookup["subscriber"][0].version);
        }

        [Fact]
        public void HasMissingChatBadges_DetectsFullCoverageVsMissingVersion()
        {
            byte[] pngBytes = Convert.FromBase64String(PNG_2X2);
            using var modBadge = new ChatBadge("moderator", new Dictionary<string, ChatBadgeData>
            {
                ["1"] = new ChatBadgeData { bytes = pngBytes }
            });
            using var subBadge = new ChatBadge("subscriber", new Dictionary<string, ChatBadgeData>
            {
                ["12"] = new ChatBadgeData { bytes = pngBytes }
            });

            var loaded = new Dictionary<string, ChatBadge>
            {
                ["moderator"] = modBadge,
                ["subscriber"] = subBadge
            };

            var coveredComments = new List<Comment>
            {
                new()
                {
                    message = new Message
                    {
                        user_badges =
                        [
                            new UserBadge { _id = "moderator", version = "1" },
                            new UserBadge { _id = "subscriber", version = "12" }
                        ]
                    }
                }
            };

            Assert.False(TwitchHelper.HasMissingChatBadges(coveredComments, loaded));

            var missingVersionComments = new List<Comment>
            {
                new()
                {
                    message = new Message
                    {
                        user_badges =
                        [
                            new UserBadge { _id = "subscriber", version = "24" }
                        ]
                    }
                }
            };

            Assert.True(TwitchHelper.HasMissingChatBadges(missingVersionComments, loaded));
        }

        [Fact]
        public async Task GetChatBadges_SkipsNetworkWhenAllUsedBadgesAreEmbedded()
        {
            byte[] pngBytes = Convert.FromBase64String(PNG_2X2);
            var comments = new List<Comment>
            {
                new()
                {
                    message = new Message
                    {
                        user_badges = [new UserBadge { _id = "moderator", version = "1" }]
                    }
                }
            };

            var embedded = new EmbeddedData
            {
                twitchBadges =
                [
                    new EmbedChatBadge
                    {
                        name = "moderator",
                        versions = new Dictionary<string, ChatBadgeData>
                        {
                            ["1"] = new ChatBadgeData { bytes = pngBytes }
                        }
                    }
                ]
            };

            // Even with offline = false and streamerId = 0, full embedded coverage must return immediately without GQL calls.
            var result = await TwitchHelper.GetChatBadges(
                comments,
                streamerId: 0,
                cacheFolder: Path.GetTempPath(),
                logger: StubTaskProgress.Instance,
                embeddedData: embedded,
                offline: false);

            try
            {
                Assert.Single(result);
                Assert.Equal("moderator", result[0].Name);
            }
            finally
            {
                foreach (var badge in result)
                {
                    badge.Dispose();
                }
            }
        }
    }
}
