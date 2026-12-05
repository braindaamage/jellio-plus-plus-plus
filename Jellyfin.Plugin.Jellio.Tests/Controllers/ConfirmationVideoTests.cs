using System.Text;
using Jellyfin.Plugin.Jellio.Helpers;

namespace Jellyfin.Plugin.Jellio.Tests.Controllers;

public class ConfirmationVideoTests
{
    [Theory]
    [InlineData(ConfirmationKind.Sent)]
    [InlineData(ConfirmationKind.Exists)]
    [InlineData(ConfirmationKind.Error)]
    public void Get_ReturnsEmbeddedMp4(ConfirmationKind kind)
    {
        var bytes = ConfirmationVideo.Get(kind);

        Assert.True(bytes.Length > 1000);
        Assert.Equal("ftyp", Encoding.ASCII.GetString(bytes, 4, 4));
    }

    [Fact]
    public void Get_EachKindIsADifferentClip()
    {
        var sent = ConfirmationVideo.Get(ConfirmationKind.Sent);
        var exists = ConfirmationVideo.Get(ConfirmationKind.Exists);
        var error = ConfirmationVideo.Get(ConfirmationKind.Error);

        Assert.NotEqual(sent, exists);
        Assert.NotEqual(sent, error);
        Assert.NotEqual(exists, error);
    }
}
