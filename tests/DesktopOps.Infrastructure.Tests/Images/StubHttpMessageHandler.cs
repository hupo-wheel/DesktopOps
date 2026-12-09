using System.Net.Http.Headers;

namespace DesktopOps.Infrastructure.Tests.Images;

internal sealed class StubHttpMessageHandler(
    Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    public List<RequestSnapshot> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ifRange = request.Headers.TryGetValues("If-Range", out var values)
            ? values.FirstOrDefault()
            : null;
        Requests.Add(new RequestSnapshot(
            request.Method.Method,
            request.Headers.Range?.ToString(),
            ifRange));
        return Task.FromResult(responder(request));
    }

    public static HttpResponseMessage CreatePartialResponse(
        byte[] remaining,
        long offset,
        long total,
        string etag)
    {
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(remaining)
        };
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(
            offset,
            total - 1,
            total);
        return response;
    }

    public sealed record RequestSnapshot(string Method, string? Range, string? IfRange);
}

internal sealed class CollectingTransferProgress : IProgress<DesktopOps.Core.Images.ImageTransferProgress>
{
    public List<DesktopOps.Core.Images.ImageTransferProgress> Items { get; } = [];

    public void Report(DesktopOps.Core.Images.ImageTransferProgress value) => Items.Add(value);
}
