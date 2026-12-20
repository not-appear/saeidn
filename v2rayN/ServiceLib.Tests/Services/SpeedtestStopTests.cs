using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Services;

/// <summary>
/// SaeidN S19 regressions from Saeid's screenshot: Stop did not stop a
/// running delay test, and a newly added subscription kept showing a
/// config count of 0 until restart.
/// </summary>
public class SpeedtestStopTests
{
    [Test]
    [NotInParallel("AppManager config")]
    public async Task ExitLoop_ShouldStopTcpingRunPromptly()
    {
        TestDatabase.Initialize();
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);

        // Synthetic profiles at an unroutable address: every connect
        // hangs until its own timeout unless Stop cancels it.
        var profiles = new List<ProfileItem>();
        for (var i = 0; i < 32; i++)
        {
            var profile = new ProfileItem
            {
                IndexId = $"s19-stop-{Guid.NewGuid():N}",
                ConfigType = EConfigType.VLESS,
                Address = "10.255.255.1",
                Port = 65000,
                Remarks = $"synthetic-{i}",
            };
            await SQLiteHelper.Instance.ReplaceAsync(profile);
            profiles.Add(profile);
        }

        var clock = Stopwatch.StartNew();
        var results = new ConcurrentBag<(SpeedTestResult Result, TimeSpan At)>();
        var service = new SpeedtestService(config, result =>
        {
            results.Add((result, clock.Elapsed));
            return Task.CompletedTask;
        });

        var run = service.RunLoop(ESpeedActionType.Tcping, profiles);
        // Let the first batch get in flight, then press Stop. (On a
        // network that rejects the connects at once the run may already
        // be done; then there is nothing left to stop.)
        await Task.WhenAny(run, Task.Delay(500));
        var stoppedAt = clock.Elapsed;
        service.ExitLoop();
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(4)));

        await (finished == run).Should().BeTrue()
            .Because("Stop must unwind the run, not wait out every connect timeout");
        await (clock.Elapsed - stoppedAt < TimeSpan.FromSeconds(4)).Should().BeTrue();

        // No delay may be reported after Stop (small grace for a result
        // that was already on its way when Stop was pressed): in-flight
        // connects are cancelled, not left to time out as -1.
        var lateDelays = results
            .Where(t => t.At > stoppedAt + TimeSpan.FromMilliseconds(500)
                        && t.Result.IndexId.IsNotEmpty()
                        && int.TryParse(t.Result.Delay, out _))
            .ToList();
        await lateDelays.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task FillServerCounts_ShouldUpdateInPlaceAndNotify()
    {
        TestDatabase.Initialize();
        var subId = $"s19-count-{Guid.NewGuid():N}";
        var sub = new SubItem { Id = subId, Remarks = "synthetic", Url = string.Empty };
        await SQLiteHelper.Instance.ReplaceAsync(sub);
        var items = new List<SubItem> { new() { Remarks = "all" }, sub };

        await ConfigDbQuery.FillServerCounts(items);
        await sub.ServerCount.Should().BeEqualTo(0);

        // The subscription update imports its configs...
        for (var i = 0; i < 3; i++)
        {
            await SQLiteHelper.Instance.ReplaceAsync(new ProfileItem
            {
                IndexId = $"s19-count-{Guid.NewGuid():N}",
                ConfigType = EConfigType.VLESS,
                Subid = subId,
                Address = "127.0.0.1",
                Port = 443,
            });
        }

        // ...and the next in-place refresh must move the count off 0 and
        // notify, so the dropdown/top box update without a restart.
        var notified = false;
        sub.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(SubItem.ServerCount);
        await ConfigDbQuery.FillServerCounts(items);

        await sub.ServerCount.Should().BeEqualTo(3);
        await notified.Should().BeTrue();
    }
}
