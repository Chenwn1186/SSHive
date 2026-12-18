using SSHive.Core.Files;
using Xunit;

namespace SSHive.Tests;

public sealed class UploadPauseTests
{
    [Fact]
    public async Task PauseBlocksReadUntilResume()
    {
        var pause = new UploadPauseController();
        using var stream = new PausableFileStream(new MemoryStream(new byte[] { 1, 2, 3 }), pause, CancellationToken.None);
        pause.Pause();

        var readTask = Task.Run(() =>
        {
            var buffer = new byte[3];
            return stream.Read(buffer, 0, 3);
        });

        await Task.Delay(100);
        Assert.False(readTask.IsCompleted);
        pause.Resume();
        Assert.Equal(3, await readTask.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task CancelWhilePausedThrows()
    {
        var pause = new UploadPauseController();
        using var cts = new CancellationTokenSource();
        using var stream = new PausableFileStream(new MemoryStream(new byte[] { 1, 2, 3 }), pause, cts.Token);
        pause.Pause();

        var readTask = Task.Run(() =>
        {
            var buffer = new byte[3];
            return stream.Read(buffer, 0, 3);
        });

        await Task.Delay(100);
        Assert.False(readTask.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await readTask);
    }

    [Fact]
    public async Task AsyncReadRespectsPause()
    {
        var pause = new UploadPauseController();
        using var stream = new PausableFileStream(new MemoryStream(new byte[] { 1, 2, 3 }), pause, CancellationToken.None);
        pause.Pause();

        var readTask = stream.ReadAsync(new byte[3].AsMemory()).AsTask();
        await Task.Delay(100);
        Assert.False(readTask.IsCompleted);
        pause.Resume();
        Assert.Equal(3, await readTask.WaitAsync(TimeSpan.FromSeconds(2)));
    }
}
