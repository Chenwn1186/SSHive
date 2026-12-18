namespace SSHive.Core.Files;

/// <summary>上传暂停控制器：暂停时读取会阻塞，恢复后继续，取消时抛出取消异常。</summary>
public sealed class UploadPauseController
{
    private readonly object _lock = new();
    private TaskCompletionSource? _resume;
    private volatile bool _paused;

    public bool IsPaused => _paused;

    public void Pause()
    {
        lock (_lock)
        {
            if (_paused)
            {
                return;
            }

            _paused = true;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        TaskCompletionSource? resume;
        lock (_lock)
        {
            if (!_paused)
            {
                return;
            }

            _paused = false;
            resume = _resume;
            _resume = null;
        }

        resume?.TrySetResult();
    }

    public async ValueTask WaitIfPausedAsync(CancellationToken ct)
    {
        while (true)
        {
            Task? wait;
            lock (_lock)
            {
                if (!_paused)
                {
                    return;
                }

                wait = _resume!.Task;
            }

            await wait.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    public void WaitIfPaused(CancellationToken ct)
    {
        while (true)
        {
            Task? wait;
            lock (_lock)
            {
                if (!_paused)
                {
                    return;
                }

                wait = _resume!.Task;
            }

            wait.Wait(ct);
        }
    }
}

/// <summary>
/// 包在本地文件流外层的只读流：在每次读取前等待暂停控制器，
/// 这样 SSH.NET 的 UploadFileAsync 不需要支持暂停也能真正暂停/继续传输。
/// </summary>
public sealed class PausableFileStream : Stream
{
    private readonly Stream _inner;
    private readonly UploadPauseController? _pause;
    private readonly CancellationToken _ct;

    public PausableFileStream(Stream inner, UploadPauseController? pause, CancellationToken ct)
    {
        _inner = inner;
        _pause = pause;
        _ct = ct;
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    private void Gate()
    {
        _ct.ThrowIfCancellationRequested();
        _pause?.WaitIfPaused(_ct);
        _ct.ThrowIfCancellationRequested();
    }

    private async ValueTask GateAsync(CancellationToken ct)
    {
        _ct.ThrowIfCancellationRequested();
        ct.ThrowIfCancellationRequested();
        if (_pause is not null)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_ct, ct);
            await _pause.WaitIfPausedAsync(linked.Token).ConfigureAwait(false);
        }

        _ct.ThrowIfCancellationRequested();
        ct.ThrowIfCancellationRequested();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        Gate();
        return _inner.Read(buffer, offset, count);
    }

    public override int Read(Span<byte> buffer)
    {
        Gate();
        return _inner.Read(buffer);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        await GateAsync(ct).ConfigureAwait(false);
        return await _inner.ReadAsync(buffer, ct).ConfigureAwait(false);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void Flush() => _inner.Flush();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
