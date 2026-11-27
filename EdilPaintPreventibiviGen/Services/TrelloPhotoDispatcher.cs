using System.Net.Http;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using EdilPaintPreventibiviGen.Models;

namespace EdilPaintPreventibiviGen.Services;

internal interface ITrelloPhotoDispatcher
{
    Task<bool> DispatchAsync(TrelloPhotoBatch request, CancellationToken token);
}

internal sealed class TrelloPhotoDispatcher : ITrelloPhotoDispatcher
{
    public const string OfficeWebhookUrl = "http://edilpaint-nas.tailac717e.ts.net:5678/webhook/edilpaint-trello-photos";
    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _client;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _url;

    internal TrelloPhotoDispatcher(HttpClient? client = null, Func<DateTimeOffset>? clock = null, string? url = null)
    {
        _client = client ?? SharedClient;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _url = url ?? App.AppSettings?.App.TrelloPhotoWebhookUrl ?? OfficeWebhookUrl;
    }

    internal static bool IsBusinessTime(DateTimeOffset utc)
    {
        var local = TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome"));
        return local.DayOfWeek is >= DayOfWeek.Monday and <= DayOfWeek.Friday && local.Hour is >= 7 and < 18;
    }

    internal static Uri ValidateWebhookUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || !uri.AbsolutePath.StartsWith("/webhook/", StringComparison.Ordinal))
            throw new InvalidOperationException("Configura l'indirizzo del servizio fotografie n8n nelle impostazioni della scheda lavoro.");
        return uri;
    }

    public async Task<bool> DispatchAsync(TrelloPhotoBatch request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsBusinessTime(_clock())) return false;
        if (request.Status == "processing" && request.StartedAtUtc is { } started &&
            _clock().UtcDateTime - started < TimeSpan.FromMinutes(15)) return true;
        if (!Regex.IsMatch(request.CardId, "^[a-f0-9]{24}$") ||
            !Regex.IsMatch(request.DispatchToken, "^[A-Fa-f0-9]{64}$"))
            throw new InvalidOperationException("La richiesta delle fotografie non è pronta. Aggiorna il programma e riprova.");
        var uri = ValidateWebhookUrl(_url);
        try
        {
            using var response = await _client.PostAsJsonAsync(uri,
                new { cardId = request.CardId, dispatchToken = request.DispatchToken }, token).ConfigureAwait(false);
            if (response.StatusCode != System.Net.HttpStatusCode.Accepted)
                throw new InvalidOperationException("Il servizio fotografie sul NAS non ha accettato la richiesta. Controlla il collegamento a n8n e riprova.");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // Never include a request ticket, payload, URL with credentials, or raw HTTP response in an error.
            throw new InvalidOperationException("Il servizio fotografie sul NAS non è raggiungibile. La richiesta resta in coda; controlla il collegamento dell'ufficio e riprova.");
        }
    }
}
