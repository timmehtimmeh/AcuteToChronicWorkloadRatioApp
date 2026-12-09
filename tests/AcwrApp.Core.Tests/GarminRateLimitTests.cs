using System.Net;
using AcwrApp.Core.Garmin;

namespace AcwrApp.Core.Tests;

public class GarminRateLimitTests
{
    /// <summary>Answers the token request, then gives the queued statuses for the activity list in turn.</summary>
    private sealed class Handler(params (HttpStatusCode Code, TimeSpan? RetryAfter)[] list) : HttpMessageHandler
    {
        private int _next;
        public int ListRequests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Method == HttpMethod.Post)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("token") });
            ListRequests++;
            var (code, after) = _next < list.Length ? list[_next++] : (HttpStatusCode.OK, null);
            var resp = new HttpResponseMessage(code) { Content = new StringContent(code == HttpStatusCode.OK ? "[]" : "") };
            if (after is { } a) resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(a);
            return Task.FromResult(resp);
        }
    }

    private static (GarminConnectService Service, List<TimeSpan> Waits, List<TimeSpan> Announced) Make(Handler h)
    {
        var waits = new List<TimeSpan>();
        var s = new GarminConnectService(new HttpClient(h))
        {
            MinGap = TimeSpan.Zero,
            Delay = (t, _) => { waits.Add(t); return Task.CompletedTask; },
        };
        s.SetKey("key");
        var announced = new List<TimeSpan>();
        s.RateLimitWaiting += announced.Add;
        return (s, waits, announced);
    }

    [Fact]
    public async Task WaitsAndRetriesWhenGarminSaysTooManyRequests()
    {
        var h = new Handler((HttpStatusCode.TooManyRequests, null), (HttpStatusCode.TooManyRequests, null));
        var (s, waits, announced) = Make(h);
        var page = await s.GetActivitiesAsync(0, 50, CancellationToken.None);
        Assert.Empty(page.Items);
        Assert.Equal(3, h.ListRequests);
        Assert.Equal(GarminConnectService.RateLimitWaits.Take(2), waits);
        Assert.Equal(waits, announced);
    }

    [Fact]
    public async Task UsesGarminsRetryAfter()
    {
        var h = new Handler((HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(7)));
        var (s, waits, _) = Make(h);
        await s.GetActivitiesAsync(0, 50, CancellationToken.None);
        Assert.Equal(new[] { TimeSpan.FromSeconds(7) }, waits);
    }

    [Fact]
    public async Task GivesUpAfterTheLastWait()
    {
        var many = Enumerable.Repeat((HttpStatusCode.TooManyRequests, (TimeSpan?)null), 10).ToArray();
        var h = new Handler(many);
        var (s, waits, _) = Make(h);
        var ex = await Assert.ThrowsAsync<GarminException>(() => s.GetActivitiesAsync(0, 50, CancellationToken.None));
        Assert.True(ex.RateLimited);
        Assert.Equal(GarminConnectService.RateLimitWaits.Length, waits.Count);
        Assert.Equal(GarminConnectService.RateLimitWaits.Length + 1, h.ListRequests);
    }

    [Fact]
    public async Task SpacesRequestsOut()
    {
        var h = new Handler();
        var waits = new List<TimeSpan>();
        var s = new GarminConnectService(new HttpClient(h))
        {
            MinGap = TimeSpan.FromSeconds(1),
            Delay = (t, _) => { waits.Add(t); return Task.CompletedTask; },
        };
        s.SetKey("key");
        await s.GetActivitiesAsync(0, 50, CancellationToken.None);
        await s.GetActivitiesAsync(50, 50, CancellationToken.None);
        Assert.Single(waits); // the second request waited for the gap; the first didn't
        Assert.InRange(waits[0], TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1));
    }
}
