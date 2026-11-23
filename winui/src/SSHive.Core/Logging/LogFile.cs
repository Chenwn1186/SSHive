using System.Threading.Channels;

namespace SSHive.Core.Logging;

/// <summary>
/// 日志落盘（默认关闭，由应用启动时 <see cref="Initialize"/> 打开）：
/// GUI 程序没有控制台，出问题时光有内存日志在进程退出后就没了。
/// 用有界队列 + 后台写线程，日志量再大也不阻塞调用线程。
/// </summary>
public static class LogFile
{
    private const int MaxQueue = 20_000;

    private static readonly object Gate = new();
    private static Channel<string>? _channel;
    private static Task? _writer;
    private static string? _path;

    public static string? Path
    {
        get { lock (Gate) { return _path; } }
    }

    public static void Initialize(string path)
    {
        lock (Gate)
        {
            if (_channel is not null)
            {
                return;
            }

            _path = path;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path) ?? ".");
            var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(MaxQueue)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            });
            _channel = channel;
            _writer = Task.Run(() => WriteLoopAsync(path, channel.Reader));
        }
    }

    public static void Append(string line)
    {
        Channel<string>? channel;
        lock (Gate)
        {
            channel = _channel;
        }

        channel?.Writer.TryWrite(line);
    }

    private static async Task WriteLoopAsync(string path, ChannelReader<string> reader)
    {
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read,
                8192,
                useAsync: true);
            await using var writer = new StreamWriter(stream) { AutoFlush = true };
            await foreach (var line in reader.ReadAllAsync())
            {
                await writer.WriteLineAsync(line);
            }
        }
        catch
        {
            // 落盘失败不影响应用
        }
    }
}
