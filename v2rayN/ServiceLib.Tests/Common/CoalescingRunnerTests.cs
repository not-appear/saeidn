using ServiceLib.Common;

namespace ServiceLib.Tests.Common;

// SaeidN: refresh requests during a refresh collapse into one extra run.
public class CoalescingRunnerTests
{
    [Test]
    public async Task RequestsDuringRun_CollapseIntoOneExtraRun()
    {
        var runs = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new CoalescingRunner(async () =>
        {
            Interlocked.Increment(ref runs);
            await gate.Task;
        });

        var first = runner.RequestAsync();
        var queued = Enumerable.Range(0, 20).Select(_ => runner.RequestAsync()).ToList();
        gate.SetResult();
        await first;
        await Task.WhenAll(queued);

        await runs.Should().BeEqualTo(2);
    }

    [Test]
    public async Task SequentialRequests_RunEachTime()
    {
        var runs = 0;
        var runner = new CoalescingRunner(() =>
        {
            Interlocked.Increment(ref runs);
            return Task.CompletedTask;
        });

        await runner.RequestAsync();
        await runner.RequestAsync();

        await runs.Should().BeEqualTo(2);
    }
}
