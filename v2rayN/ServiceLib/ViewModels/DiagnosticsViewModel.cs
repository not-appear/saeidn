namespace ServiceLib.ViewModels;

// SaeidN S7: one row of the diagnostics report.
public partial class DiagRowViewModel : MyReactiveObject
{
    public DiagCheckResult Result { get; }
    public string Group => Result.Group;
    public string Title => Result.Title;
    public string Detail => Result.Detail;
    public string Verdict => Result.Verdict;
    public string Symbol => Result.Symbol;
    public string StatusText => Result.Status.ToString();
    public bool IsOk => Result.Status == DiagStatus.Ok;
    public bool IsWarn => Result.Status == DiagStatus.Warn;
    public bool IsFail => Result.Status == DiagStatus.Fail;

    public DiagRowViewModel(DiagCheckResult result) => Result = result;
}

// SaeidN S7: diagnostics window. One click (it also starts on open),
// cancellable, results stream in as probes finish; the UI never blocks —
// all probing happens in DiagnosticsService off the UI thread.
public partial class DiagnosticsViewModel : MyReactiveObject, ICloseable
{
    public event EventHandler? RequestClose;

    public Interaction<string, RxVoid> SetClipboardDataInteraction { get; } = new();

    public BulkObservableCollection<DiagRowViewModel> Rows { get; } = [];

    [Reactive]
    public partial bool IsRunning { get; set; }

    [Reactive]
    public partial bool IsIdle { get; set; } = true;

    [Reactive]
    public partial string SummaryText { get; set; }

    [Reactive]
    public partial string StatusLineText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> RunCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CancelCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CopyCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseCmd { get; }

    private CancellationTokenSource? _cts;
    private readonly List<DiagCheckResult> _results = [];

    public DiagnosticsViewModel()
    {
        _config = ConfigTextHandler.Config;
        SummaryText = string.Empty;
        StatusLineText = ResUI.TbDiagnosticsHint;
        RunCmd = ReactiveCommand.CreateFromTask(RunAsync, this.WhenAnyValue(x => x.IsIdle));
        CancelCmd = ReactiveCommand.Create(Cancel, this.WhenAnyValue(x => x.IsRunning));
        CopyCmd = ReactiveCommand.CreateFromTask(CopyReportAsync);
        CloseCmd = ReactiveCommand.Create(() =>
        {
            Cancel();
            RequestClose?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>Called by the view when the window opens / closes.</summary>
    public void StartOnOpen()
    {
        if (!IsRunning && Rows.Count == 0)
        {
            _ = RunAsync();
        }
    }

    public void Cancel() => _cts?.Cancel();

    private async Task RunAsync()
    {
        if (IsRunning)
        {
            return;
        }
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        void SetRunning(bool running) => RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            IsRunning = running;
            IsIdle = !running;
        });

        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            Rows.Clear();
            SummaryText = string.Empty;
            StatusLineText = ResUI.TbDiagnosticsRunning;
        });
        _results.Clear();
        SetRunning(true);

        var progress = new Progress<DiagCheckResult>(result =>
        {
            // Progress<T> already marshals to the captured (UI) context when
            // created there; schedule anyway so a background start is safe.
            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                _results.Add(result);
                Rows.Add(new DiagRowViewModel(result));
                StatusLineText = $"{ResUI.TbDiagnosticsRunning} ({Rows.Count})";
            });
        });

        try
        {
            var service = new DiagnosticsService();
            await Task.Run(
                () => service.RunAsync(ConfigDbQuery.DiagnosticsProfileSample, progress, ct),
                ct).ConfigureAwait(false);

            // Let queued progress callbacks land before summarizing.
            await Task.Delay(150).ConfigureAwait(false);
            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                var (overall, lines) = DiagnosticsLogic.BuildSummary(_results);
                SummaryText = string.Join(Environment.NewLine, lines.Select(l => $"• {l}"));
                StatusLineText = overall switch
                {
                    DiagStatus.Ok => ResUI.TbDiagnosticsDoneOk,
                    DiagStatus.Warn => ResUI.TbDiagnosticsDoneWarn,
                    _ => ResUI.TbDiagnosticsDoneFail,
                };
            });
        }
        catch (OperationCanceledException)
        {
            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                StatusLineText = ResUI.TbDiagnosticsCancelled;
                if (_results.Count > 0)
                {
                    var (_, lines) = DiagnosticsLogic.BuildSummary(_results);
                    SummaryText = string.Join(Environment.NewLine, lines.Select(l => $"• {l}"));
                }
            });
        }
        catch (Exception ex)
        {
            RxSchedulers.MainThreadScheduler.Schedule(() =>
                StatusLineText = $"{ResUI.TbDiagnosticsDoneFail}: {ex.Message}");
        }
        finally
        {
            SetRunning(false);
        }
    }

    private async Task CopyReportAsync()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"SaeidN diagnostics — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        foreach (var group in _results.GroupBy(r => r.Group))
        {
            sb.AppendLine();
            sb.AppendLine($"[{group.Key}]");
            foreach (var r in group)
            {
                sb.AppendLine($"{r.Symbol} {r.Title}");
                sb.AppendLine($"    {r.Detail}");
                sb.AppendLine($"    {r.Verdict}");
            }
        }
        if (SummaryText.IsNotEmpty())
        {
            sb.AppendLine();
            sb.AppendLine("[Summary]");
            sb.AppendLine(SummaryText);
        }
        await SetClipboardDataInteraction.HandleSafe(sb.ToString());
    }
}
