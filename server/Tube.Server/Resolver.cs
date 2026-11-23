namespace Tube.Server;

/// <summary>Thrown when audio could not be fetched (yt-resolver refused or failed).</summary>
public sealed class ResolveException(string message) : Exception(message);

/// <summary>
/// Audio is never extracted in this server: it always goes through the shared yt-resolver sidecar
/// (<see cref="RemoteResolver"/>, TUBE_RESOLVER_URL), which runs yt-dlp.
/// </summary>
public static class Resolver
{
    /// <summary>Message of the 503 when TUBE_RESOLVER_URL is unset.</summary>
    public const string NotConfigured = "yt-resolver is not configured (TUBE_RESOLVER_URL)";

    /// <summary>Audio hosts are only ever YouTube's media hosts.</summary>
    internal static bool IsYouTubeMedia(string host) =>
        host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase);
}
