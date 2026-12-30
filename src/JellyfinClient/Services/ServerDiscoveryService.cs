using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace JellyfinClient.Services;

public sealed class DiscoveredServer
{
    public string Address { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = "Jellyfin";
}

/// <summary>
/// Broadcasts the standard Jellyfin UDP discovery probe on LAN port 7359
/// to detect servers whose DHCP IP may have changed.
/// </summary>
public static class ServerDiscoveryService
{
    private const int DiscoveryPort = 7359;
    private const string DiscoveryMessage = "who is JellyfinServer?";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<List<DiscoveredServer>> DiscoverLocalServersAsync(
        int timeoutMs = 2200,
        CancellationToken ct = default)
    {
        var found = new Dictionary<string, DiscoveredServer>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

            var payload = Encoding.UTF8.GetBytes(DiscoveryMessage);
            await udp.SendAsync(payload, payload.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort))
                .ConfigureAwait(false);

            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) break;

                using var receiveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                receiveCts.CancelAfter(remaining);
                try
                {
                    var result = await udp.ReceiveAsync(receiveCts.Token).ConfigureAwait(false);
                    var text = Encoding.UTF8.GetString(result.Buffer).Trim();
                    var server = JsonSerializer.Deserialize<DiscoveredServer>(text, JsonOptions);
                    if (server is not null && !string.IsNullOrWhiteSpace(server.Address))
                    {
                        var normalized = JellyfinApiClient.NormalizeServerUrl(server.Address);
                        var key = string.IsNullOrWhiteSpace(server.Id) ? normalized : server.Id;
                        server.Address = normalized;
                        found[key] = server;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Ignore malformed UDP responses
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("UDP discovery failed", ex);
        }

        return found.Values.ToList();
    }
}
