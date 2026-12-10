using System.Net;
using AcwrApp.Core.Garmin;

namespace AcwrApp.Core.Tests;

public class DetailFetchTests
{
    /// <summary>Answers each activity download with the status given for its id (200 = an unreadable file).</summary>
    private sealed class Files(Func<long, HttpStatusCode> status) : HttpMessageHandler
    {
        public int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Method == HttpMethod.Post)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("token") });
            Downloads++;
            long id = long.Parse(req.RequestUri!.AbsolutePath.Split('/')[^1]);
            var code = status(id);
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(code == HttpStatusCode.OK ? "not a fit file" : "") });
        }
    }

    private static GarminConnectService Service(Files f)
    {
        var s = new GarminConnectService(new HttpClient(f)) { MinGap = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask };
        s.SetKey("key");
        return s;
    }

    private static List<Workout> Rides(int n) => Enumerable.Range(1, n)
        .Select(i => new Workout { Source = WorkoutSource.Garmin, GarminActivityId = i, HasGps = true }).ToList();

    [Fact]
    public async Task ActivitiesWithoutAFileAreSkippedAndTheRestCarryOn()
    {
        var f = new Files(id => id is 1 or 3 ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        var rides = Rides(5);
        var r = await ActivityDetailFetcher.FetchAsync(Service(f), rides, null, CancellationToken.None);
        Assert.Equal(5, f.Downloads);
        Assert.Equal(2, r.NoFile);
        Assert.All(rides, w => Assert.True(w.TrackFetched)); // none of them is asked for again
    }

    [Fact]
    public async Task AServerErrorSkipsForNowAndTooManyInARowStop()
    {
        var some = Rides(4);
        var r = await ActivityDetailFetcher.FetchAsync(Service(new Files(id => id == 2 ? HttpStatusCode.BadGateway : HttpStatusCode.OK)),
            some, null, CancellationToken.None);
        Assert.Equal(1, r.Failed);
        Assert.False(some[1].TrackFetched); // tried again next time

        var all = new Files(_ => HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<GarminException>(() =>
            ActivityDetailFetcher.FetchAsync(Service(all), Rides(20), null, CancellationToken.None));
        Assert.Equal(ActivityDetailFetcher.MaxErrorsInARow, all.Downloads);
    }

    [Fact]
    public async Task AnErrorForEverythingStopsStraightAway()
    {
        var f = new Files(_ => HttpStatusCode.Forbidden);
        var ex = await Assert.ThrowsAsync<GarminException>(() =>
            ActivityDetailFetcher.FetchAsync(Service(f), Rides(10), null, CancellationToken.None));
        Assert.Equal(HttpStatusCode.Forbidden, ex.Status);
        Assert.Equal(1, f.Downloads);
    }
}
