using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;

namespace Jellyfin.Plugin.Jellio.Helpers;

/// <summary>
/// Short embedded MP4 clips returned to Stremio after a Jellyseerr request, so the
/// player shows a confirmation instead of a playback error.
/// </summary>
public static class ConfirmationVideo
{
    public const string ContentType = "video/mp4";

    private static readonly ConcurrentDictionary<ConfirmationKind, byte[]> _cache = new();

    public static string ResourceName(ConfirmationKind kind) => kind switch
    {
        ConfirmationKind.Sent => "Jellyfin.Plugin.Jellio.Web.videos.request-sent.mp4",
        ConfirmationKind.Exists => "Jellyfin.Plugin.Jellio.Web.videos.request-exists.mp4",
        _ => "Jellyfin.Plugin.Jellio.Web.videos.request-error.mp4",
    };

    public static byte[] Get(ConfirmationKind kind)
    {
        return _cache.GetOrAdd(kind, k =>
        {
            using var stream = typeof(ConfirmationVideo).Assembly.GetManifestResourceStream(ResourceName(k))
                ?? throw new InvalidOperationException($"Missing embedded resource {ResourceName(k)}");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        });
    }
}

public enum ConfirmationKind
{
    Sent,
    Exists,
    Error,
}
