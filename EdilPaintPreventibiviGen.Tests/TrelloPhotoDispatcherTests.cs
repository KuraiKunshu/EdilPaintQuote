using System.Net;
using System.Net.Http;
using System.Text.Json;
using EdilPaintPreventibiviGen.Models;
using EdilPaintPreventibiviGen.Services;
using Xunit;

namespace EdilPaintPreventibiviGen.Tests;

public sealed class TrelloPhotoDispatcherTests
{
    [Theory]
    [InlineData("2026-11-23T05:59:59Z", false)]
    [InlineData("2026-11-23T06:00:00Z", true)]
    [InlineData("2026-11-23T16:59:59Z", true)]
    [InlineData("2026-11-23T17:00:00Z", false)]
    [InlineData("2026-11-21T12:00:00Z", false)]
    [InlineData("2026-11-22T12:00:00Z", false)]
    [InlineData("2026-07-20T04:59:59Z", false)]
    [InlineData("2026-07-20T05:00:00Z", true)]
    [InlineData("2026-07-20T16:00:00Z", false)]
    public void ItalianWorkHoursRespectWeekendsBoundariesAndDaylightSaving(string utc, bool expected) =>
        Assert.Equal(expected, TrelloPhotoDispatcher.IsBusinessTime(DateTimeOffset.Parse(utc)));

    [Fact]
    public async Task ClosedHoursDoNotMakeAnyHttpRequest()
    {
        var handler = new Handler();
        var dispatcher = new TrelloPhotoDispatcher(new HttpClient(handler), () => DateTimeOffset.Parse("2026-11-21T12:00:00Z"));
        Assert.False(await dispatcher.DispatchAsync(Request(), default));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task DispatchSendsOnlyTheExactQueuedCardAndTicket()
    {
        var handler = new Handler();
        var dispatcher = new TrelloPhotoDispatcher(new HttpClient(handler), () => DateTimeOffset.Parse("2026-11-23T10:00:00Z"));
        Assert.True(await dispatcher.DispatchAsync(Request(), default));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(HttpMethod.Post, handler.Method);
        using var json = JsonDocument.Parse(handler.Body!);
        Assert.Equal(Request().CardId, json.RootElement.GetProperty("cardId").GetString());
        Assert.Equal(Request().DispatchToken, json.RootElement.GetProperty("dispatchToken").GetString());
        Assert.Equal(2, json.RootElement.EnumerateObject().Count());
        Assert.DoesNotContain("DispatchToken", JsonSerializer.Serialize(Request()));
    }

    [Fact]
    public async Task MissingTicketsAndRejectedOrRedirectedCallsCannotBeReportedAsAccepted()
    {
        var handler = new Handler { Status = HttpStatusCode.Redirect };
        var dispatcher = new TrelloPhotoDispatcher(new HttpClient(handler), () => DateTimeOffset.Parse("2026-11-23T10:00:00Z"));
        var request = Request(); request.DispatchToken = "";
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(request, default));
        Assert.Equal(0, handler.Calls);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(Request(), default));
        Assert.DoesNotContain(Request().DispatchToken, error.Message);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("file:///C:/temp/file")]
    [InlineData("https://username:secret@example.test/webhook/photos")]
    [InlineData("https://example.test/webhook/photos?secret=value")]
    [InlineData("https://example.test/not-a-webhook")]
    public void EndpointCannotCarryCredentialsOrQueryStrings(string url) =>
        Assert.Throws<InvalidOperationException>(() => TrelloPhotoDispatcher.ValidateWebhookUrl(url));

    private static TrelloPhotoBatch Request() => new()
    {
        CardId = "64a111111111111111111111", DispatchToken = new string('A', 64), Status = "pending"
    };

    private sealed class Handler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpMethod? Method { get; private set; }
        public string? Body { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.Accepted;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; Method = request.Method; Body = await request.Content!.ReadAsStringAsync(token);
            return new HttpResponseMessage(Status);
        }
    }
}
