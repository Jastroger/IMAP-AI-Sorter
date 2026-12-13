namespace imap_ai_sorter.Services;

public enum SorterRunState
{
    Running,
    Paused,
    Stopped
}

public sealed class SorterControlService
{
    private readonly object _sync = new();
    private readonly AppStatusService _statusService;
    private TaskCompletionSource<bool> _signal = CreateSignal();
    private SorterRunState _state = SorterRunState.Running;

    public SorterControlService(AppStatusService statusService)
    {
        _statusService = statusService;
    }

    public event EventHandler<SorterRunState>? StateChanged;

    public SorterRunState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public bool IsRunning => State == SorterRunState.Running;

    public bool IsStopped => State == SorterRunState.Stopped;

    public void Start()
        => ChangeState(SorterRunState.Running);

    public void Pause()
        => ChangeState(SorterRunState.Paused);

    public void Stop()
        => ChangeState(SorterRunState.Stopped);

    private bool _resortRequested;

    public bool RequestResort()
    {
        lock (_sync)
        {
            if (_state != SorterRunState.Running || _resortRequested) return false;
            _resortRequested = true;
            ReplaceSignalCore().TrySetResult(true);
            return true;
        }
    }

    public bool TakeResortRequest()
    {
        lock (_sync)
        {
            var pending = _resortRequested;
            _resortRequested = false;
            return pending;
        }
    }

    public void WakeWorker()
    {
        var signal = ReplaceSignal();
        signal.TrySetResult(true);
    }

    public async Task WaitUntilRunningAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task signalTask;
            lock (_sync)
            {
                if (_state == SorterRunState.Running)
                {
                    return;
                }

                signalTask = _signal.Task;
            }

            await signalTask.WaitAsync(cancellationToken);
        }
    }

    public async Task<bool> WaitForCycleContinuationAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task signalTask;
            lock (_sync)
            {
                if (_state == SorterRunState.Running)
                {
                    return true;
                }

                if (_state == SorterRunState.Stopped)
                {
                    return false;
                }

                signalTask = _signal.Task;
            }

            await signalTask.WaitAsync(cancellationToken);
        }
    }

    public async Task WaitForDelayOrSignalAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        Task signalTask;
        lock (_sync)
        {
            if (_resortRequested) return;
            signalTask = _signal.Task;
        }

        var delayTask = Task.Delay(delay, cancellationToken);
        var completedTask = await Task.WhenAny(delayTask, signalTask);
        if (completedTask == delayTask)
        {
            await delayTask;
        }
    }

    private void ChangeState(SorterRunState newState)
    {
        TaskCompletionSource<bool> signal;
        lock (_sync)
        {
            if (_state == newState)
            {
                return;
            }

            _state = newState;
            if (newState == SorterRunState.Stopped) _resortRequested = false;
            signal = ReplaceSignalCore();
        }

        signal.TrySetResult(true);
        _statusService.SorterStateChanged(newState);
        StateChanged?.Invoke(this, newState);
    }

    private TaskCompletionSource<bool> ReplaceSignal()
    {
        lock (_sync)
        {
            return ReplaceSignalCore();
        }
    }

    private TaskCompletionSource<bool> ReplaceSignalCore()
    {
        var signal = _signal;
        _signal = CreateSignal();
        return signal;
    }

    private static TaskCompletionSource<bool> CreateSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
