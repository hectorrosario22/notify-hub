using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace NotifyHub.Tests.Integration.Fixtures;

internal sealed class RabbitMqManagementClient : IDisposable
{
    private readonly HttpClient _http;

    public RabbitMqManagementClient()
    {
        _http = new HttpClient { BaseAddress = new Uri("http://localhost:15672/") };
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes("notifyhub:notifyhub"));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
    }

    public async Task<IReadOnlyList<JsonElement>> GetMessagesAsync(string queue, int count = 1000)
    {
        using var response = await _http.PostAsJsonAsync(
            $"api/queues/%2F/{Uri.EscapeDataString(queue)}/get",
            new { count, ackmode = "ack_requeue_true", encoding = "auto" });

        if (response.StatusCode == HttpStatusCode.NotFound)
            return Array.Empty<JsonElement>();

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (body.ValueKind != JsonValueKind.Array)
            return Array.Empty<JsonElement>();

        return body.EnumerateArray().ToList();
    }

    public static bool ContainsDelivery(IEnumerable<JsonElement> messages, Guid notificationId, Guid deliveryId)
    {
        var notificationText = notificationId.ToString("D");
        var deliveryText = deliveryId.ToString("D");

        return messages.Any(message =>
            message.TryGetProperty("payload", out var payload) &&
            payload.ValueKind == JsonValueKind.String &&
            payload.GetString() is { } text &&
            (text.Contains(notificationText, StringComparison.OrdinalIgnoreCase) ||
             text.Contains(deliveryText, StringComparison.OrdinalIgnoreCase)));
    }

    public void Dispose() => _http.Dispose();
}
