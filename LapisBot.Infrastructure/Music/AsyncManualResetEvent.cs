namespace LapisBot.Infrastructure.Music;

internal sealed class AsyncManualResetEvent
{
    private readonly object _lock = new();
    private volatile TaskCompletionSource<bool> _tcs;

    public AsyncManualResetEvent(bool initialState)
    {
        _tcs = CreateTcs();
        if (initialState)
        {
            _tcs.TrySetResult(true);
        }
    }

    public bool IsSet => _tcs.Task.IsCompleted;

    public Task WaitAsync(CancellationToken cancellationToken = default)
    {
        var current = _tcs.Task;
        return current.IsCompleted ? Task.CompletedTask : current.WaitAsync(cancellationToken);
    }

    public void Set()
    {
        _tcs.TrySetResult(true);
    }

    public void Reset()
    {
        lock (_lock)
        {
            if (_tcs.Task.IsCompleted)
            {
                _tcs = CreateTcs();
            }
        }
    }

    private static TaskCompletionSource<bool> CreateTcs()
    {
        return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
