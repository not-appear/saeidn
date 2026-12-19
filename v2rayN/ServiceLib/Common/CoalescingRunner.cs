namespace ServiceLib.Common;

// SaeidN: latest-wins coalescing for expensive refreshes. While a run is in
// flight, further requests do not queue one run each (with 10k+ profiles that
// was a refresh storm on the UI thread); they collapse into a single extra
// run after the current one, so the final state is always re-read once.
public sealed class CoalescingRunner(Func<Task> run)
{
    private readonly object _lock = new();
    private bool _running;
    private bool _pending;
    private List<TaskCompletionSource> _waiters = [];

    public Task RequestAsync()
    {
        lock (_lock)
        {
            if (_running)
            {
                _pending = true;
                var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add(waiter);
                return waiter.Task;
            }
            _running = true;
        }
        return RunLoopAsync();
    }

    private async Task RunLoopAsync()
    {
        List<TaskCompletionSource> toComplete = [];
        while (true)
        {
            Exception? error = null;
            try
            {
                await run().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex;
            }

            List<TaskCompletionSource> completing;
            bool again;
            lock (_lock)
            {
                completing = toComplete;
                toComplete = [];
                again = _pending;
                _pending = false;
                if (again)
                {
                    // The waiters asked during the run that just finished;
                    // they complete after the extra run below re-reads state.
                    toComplete = _waiters;
                    _waiters = [];
                }
                else
                {
                    _running = false;
                }
            }

            foreach (var waiter in completing)
            {
                if (error == null)
                {
                    waiter.TrySetResult();
                }
                else
                {
                    waiter.TrySetException(error);
                }
            }

            if (!again)
            {
                if (error != null)
                {
                    throw error;
                }
                return;
            }
        }
    }
}
