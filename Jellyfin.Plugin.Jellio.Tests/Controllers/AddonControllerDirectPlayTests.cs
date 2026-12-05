using Jellyfin.Plugin.Jellio.Controllers;
using Jellyfin.Plugin.Jellio.Models;
using MediaBrowser.Model.Dto;

namespace Jellyfin.Plugin.Jellio.Tests.Controllers;

public class AddonControllerDirectPlayTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void BuildDirectPlayStream_UsesStaticOriginalFileWithApiKey()
    {
        var itemId = Guid.Parse("89af61de-18bd-8a5a-dadf-6c2e54d4282b");
        var dto = new BaseItemDto { Id = itemId, Name = "Blade Runner" };
        var source = new MediaSourceInfo
        {
            Id = "89af61de18bd8a5adadf6c2e54d4282b",
            Name = "Blade Runner (1982) Remux-2160p",
            Container = "mkv",
            Path = "/data/movies/Blade Runner (1982)/Blade Runner (1982) Remux-2160p.mkv",
            Size = 1234,
        };

        var stream = AddonController.BuildDirectPlayStream(
            dto, source, "https://jellyfin.example.com", Token, new List<SubtitleDto>());

        Assert.Equal(
            $"https://jellyfin.example.com/Videos/{itemId}/stream.mkv?static=true&mediaSourceId=89af61de18bd8a5adadf6c2e54d4282b&ApiKey={Token}",
            stream.Url);
        Assert.DoesNotContain("api_key", stream.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("master.m3u8", stream.Url, StringComparison.Ordinal);
        Assert.Equal("Jellio++ - Direct Play", stream.Name);
        Assert.Equal("Blade Runner (1982) Remux-2160p.mkv", stream.BehaviorHints?.Filename);
        Assert.Null(stream.Subtitles);
    }

    [Fact]
    public void BuildDirectPlayStream_MultiValueContainer_UsesFirstExtension()
    {
        var dto = new BaseItemDto { Id = Guid.NewGuid() };
        var source = new MediaSourceInfo { Id = "abc", Container = "mov,mp4,m4a" };

        var stream = AddonController.BuildDirectPlayStream(
            dto, source, "https://x", Token, new List<SubtitleDto>());

        Assert.Contains("/stream.mov?static=true", stream.Url, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildDirectPlayStream_NoContainer_OmitsExtension()
    {
        var dto = new BaseItemDto { Id = Guid.NewGuid() };
        var source = new MediaSourceInfo { Id = "abc" };

        var stream = AddonController.BuildDirectPlayStream(
            dto, source, "https://x", Token, new List<SubtitleDto>());

        Assert.Contains("/stream?static=true", stream.Url, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactToken_HidesTokenInUrl()
    {
        var url = $"https://x/Videos/1/master.m3u8?ApiKey={Token}&mediaSourceId=1";

        var redacted = AddonController.RedactToken(url, Token);

        Assert.DoesNotContain(Token, redacted, StringComparison.Ordinal);
        Assert.Contains("ApiKey=***", redacted, StringComparison.Ordinal);
    }
}
