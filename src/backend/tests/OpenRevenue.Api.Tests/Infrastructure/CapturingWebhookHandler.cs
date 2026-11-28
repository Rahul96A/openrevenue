using System.Collections.Concurrent;
using System.Net;

namespace OpenRevenue.Api.Tests.Infrastructure;

/// <summary>Stands in for webhook receivers: records every request; URLs containing "fail" get a 500.</summary>
public sealed class CapturingWebhookHandler : HttpMessageHandler
{
    public sealed record Received(Uri Url, string EventType, string Signature, string DeliveryId, string Body);

    private readonly ConcurrentQueue<Received> _received = new();

    public IReadOnlyList<Received> Requests => _received.ToArray();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        _received.Enqueue(new Received(request.RequestUri!, Header(request, "OpenRevenue-Event"), Header(request, "OpenRevenue-Signature"), Header(request, "OpenRevenue-Delivery"), body));
        return new HttpResponseMessage(request.RequestUri!.AbsoluteUri.Contains("fail") ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);
    }

    private static string Header(HttpRequestMessage request, string name) => request.Headers.TryGetValues(name, out var values) ? values.First() : "";
}
