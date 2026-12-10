using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace AcwrApp.Core.Garmin;

/// <summary>An error from Garmin worded so it can be shown to the user as-is. Never contains the API key.</summary>
public sealed class GarminException : Exception
{
    public GarminException(string message, Exception? inner = null) : base(message, inner) { }

    /// <summary>Garmin said "too many requests" (HTTP 429) and kept saying it after the app waited and retried.</summary>
    public bool RateLimited { get; init; }

    /// <summary>The HTTP status Garmin answered with, if it answered.</summary>
    public HttpStatusCode? Status { get; init; }

    /// <summary>Garmin answered, but its download had no activity file in it.</summary>
    public bool NoFile { get; init; }
}

/// <summary>
/// Reads your own activities through Garmin's Personal API (read-only, your data only, no partner approval).
/// The Personal API key is exchanged for a bearer token that lasts 24 hours; the token is kept in memory only and
/// replaced automatically when it's close to expiring or Garmin rejects it. Same approach as SpinToRide.
/// </summary>
public sealed class GarminConnectService
{
    public const string KeyPageUrl = "https://connect.garmin.com/app/settings/personalApiToken";

    private const string BaseUrl = "https://personal.connectapi.garmin.com";
    private const string TokenPath = "/personalapitoken-service/personal-api/personal-api-key/token";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _key;
    private string? _token;
    private DateTimeOffset _tokenExpiry;
    private readonly SemaphoreSlim _paceLock = new(1, 1);
    private DateTime _lastRequestUtc = DateTime.MinValue;

    /// <summary>
    /// How long to wait before each retry when Garmin says "too many requests" (unless it says how long itself).
    /// After the last one, the error is shown.
    /// </summary>
    public static readonly TimeSpan[] RateLimitWaits =
        { TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(90) };

    /// <summary>Shortest gap between two requests, so a big import or download doesn't arrive as one burst.</summary>
    public TimeSpan MinGap { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How the service waits (replaceable in tests).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>Raised (on a worker thread) when Garmin asked the app to slow down and it's waiting this long to retry.</summary>
    public event Action<TimeSpan>? RateLimitWaiting;

    public GarminConnectService(HttpClient http) => _http = http;

    public bool HasKey => _key != null;

    /// <summary>Sets (or clears, with null) the Personal API key. Any cached token is discarded.</summary>
    public void SetKey(string? key)
    {
        _key = string.IsNullOrWhiteSpace(key) ? null : key;
        _token = null;
        _tokenExpiry = default;
    }

    /// <summary>Exchanges the key for a token, proving the key works.</summary>
    public async Task VerifyKeyAsync(CancellationToken ct) => await GetTokenAsync(forceNew: true, ct).ConfigureAwait(false);

    /// <summary>A page of your activities, newest first. <paramref name="start"/> is an offset into that list.</summary>
    public async Task<GarminActivityPage> GetActivitiesAsync(int start, int limit, CancellationToken ct)
    {
        var path = $"/activitylist-service/activities/search/activities?start={start}&limit={limit}";
        var body = await GetBytesAsync(path, "application/json", ct).ConfigureAwait(false);
        try
        {
            return GarminActivityParser.Parse(System.Text.Encoding.UTF8.GetString(body));
        }
        catch (JsonException ex)
        {
            throw new GarminException("Garmin's activity list wasn't in the expected format.", ex);
        }
    }

    /// <summary>The activity's original .fit file (Garmin sends it inside a ZIP).</summary>
    public async Task<byte[]> DownloadFitAsync(long activityId, CancellationToken ct)
    {
        var data = await GetBytesAsync($"/download-service/files/activity/{activityId}",
            "application/zip, application/x-zip-compressed, application/octet-stream", ct).ConfigureAwait(false);
        if (data.Length >= 2 && data[0] == (byte)'P' && data[1] == (byte)'K')
        {
            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(data), System.IO.Compression.ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".fit", StringComparison.OrdinalIgnoreCase))
                        ?? throw new GarminException("Garmin's download didn't contain a .fit file.") { NoFile = true };
            using var s = entry.Open();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms, ct).ConfigureAwait(false);
            return ms.ToArray();
        }
        return data; // some activities come back as a bare .fit
    }

    /// <summary>
    /// Where Garmin Connect keeps your cycling FTP, tried in order. Which of these the Personal API serves isn't
    /// documented, so each is tried and the first one with a <c>functionalThresholdPower</c> wins.
    /// </summary>
    public static readonly string[] FtpPaths =
    {
        "/biometric-service/biometric/latestFunctionalThresholdPower/CYCLING",
        "/userprofile-service/userprofile/user-settings",
        "/userprofile-service/userprofile/settings",
    };

    /// <summary>
    /// Your cycling FTP from Garmin Connect, or null if Garmin answered but has none. Throws a
    /// <see cref="GarminException"/> only if none of the places it looks could be read at all.
    /// </summary>
    public async Task<int?> GetFtpAsync(CancellationToken ct)
    {
        GarminException? lastError = null;
        bool anyAnswered = false;
        foreach (var path in FtpPaths)
        {
            try
            {
                var body = await GetBytesAsync(path, "application/json", ct).ConfigureAwait(false);
                anyAnswered = true;
                if (GarminFtpParser.Find(body) is { } ftp) return ftp;
            }
            catch (GarminException ex)
            {
                lastError = ex;
            }
        }
        if (!anyAnswered && lastError != null)
            throw new GarminException("Couldn't read your FTP from Garmin. " + lastError.Message, lastError);
        return null;
    }

    // ------------------------------------------------------------------

    private async Task<string> GetTokenAsync(bool forceNew, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_key == null) throw new GarminException("No Garmin API key is saved yet.");
            if (!forceNew && _token != null && _tokenExpiry - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(5))
                return _token;

            using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + TokenPath);
            req.Headers.TryAddWithoutValidation("Authorization", "ApiKey " + _key);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");

            using var resp = await SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw ErrorFor(resp.StatusCode, tokenRequest: true);

            // The body is the bearer token itself (a JWT), as plain text.
            var token = (await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            if (token.Length == 0) throw new GarminException("Garmin didn't return an access token.");

            _token = token;
            _tokenExpiry = GarminKey.TryGetJwtExpiry(token, out var exp) ? exp : DateTimeOffset.UtcNow.AddHours(23);
            return token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    /// <summary>GET with the bearer token; if Garmin says the token is bad, gets a fresh one and tries once more.</summary>
    /// <remarks>When Garmin says "too many requests", waits and tries again (see <see cref="RateLimitWaits"/>).</remarks>
    private async Task<byte[]> GetBytesAsync(string pathAndQuery, string accept, CancellationToken ct)
    {
        bool renewed = false;
        for (int limited = 0; ; )
        {
            var token = await GetTokenAsync(forceNew: renewed, ct).ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + pathAndQuery);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.TryAddWithoutValidation("Accept", accept);

            await PaceAsync(ct).ConfigureAwait(false);
            using var resp = await SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized && !renewed) { renewed = true; continue; }
            if (resp.StatusCode == HttpStatusCode.TooManyRequests && limited < RateLimitWaits.Length)
            {
                var wait = RetryAfter(resp) ?? RateLimitWaits[limited];
                limited++;
                RateLimitWaiting?.Invoke(wait);
                await Delay(wait, ct).ConfigureAwait(false);
                continue;
            }
            if (!resp.IsSuccessStatusCode) throw ErrorFor(resp.StatusCode, tokenRequest: false);
            return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Garmin's own Retry-After, if it sent one (capped at two minutes).</summary>
    private static TimeSpan? RetryAfter(HttpResponseMessage resp)
    {
        var ra = resp.Headers.RetryAfter;
        TimeSpan? t = ra?.Delta ?? (ra?.Date is { } d ? d - DateTimeOffset.UtcNow : null);
        if (t is not { } v || v <= TimeSpan.Zero) return null;
        return v > TimeSpan.FromMinutes(2) ? TimeSpan.FromMinutes(2) : v;
    }

    /// <summary>Keeps at least <see cref="MinGap"/> between requests (from every caller together).</summary>
    private async Task PaceAsync(CancellationToken ct)
    {
        if (MinGap <= TimeSpan.Zero) return;
        await _paceLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var gap = _lastRequestUtc + MinGap - DateTime.UtcNow;
            if (gap > TimeSpan.Zero) await Delay(gap, ct).ConfigureAwait(false);
            _lastRequestUtc = DateTime.UtcNow;
        }
        finally
        {
            _paceLock.Release();
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        try
        {
            return await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new GarminException("Couldn't reach Garmin Connect. Check your internet connection.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new GarminException("Garmin Connect took too long to respond.", ex);
        }
    }

    private static GarminException ErrorFor(HttpStatusCode status, bool tokenRequest)
    {
        var ex = ErrorMessageFor(status, tokenRequest);
        return new GarminException(ex.Message) { RateLimited = ex.RateLimited, Status = status };
    }

    private static GarminException ErrorMessageFor(HttpStatusCode status, bool tokenRequest)
    {
        int code = (int)status;
        if (tokenRequest && status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return new GarminException("Garmin didn't accept that API key. It may have expired or been deleted. " +
                                       "Create a new key on Garmin Connect and save it here.");
        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new GarminException($"Garmin refused the request (HTTP {code}). Your API key may have expired."),
            HttpStatusCode.TooManyRequests => new GarminException(
                "Garmin is still limiting requests after the app waited and retried for a few minutes. Try again later.")
                { RateLimited = true },
            >= HttpStatusCode.InternalServerError =>
                new GarminException($"Garmin Connect isn't responding properly (HTTP {code}). Try again later."),
            _ => new GarminException($"Garmin returned an unexpected response (HTTP {code})."),
        };
    }
}
