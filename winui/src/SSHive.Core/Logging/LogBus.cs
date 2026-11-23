using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace SSHive.Core.Logging;

/// <summary>
/// 全局环形日志总线（与 Flutter 版 <c>lib/services/log_bus.dart</c> 语义一致）：
/// <list type="bullet">
/// <item>环形缓冲 4000 条；</item>
/// <item>TRACE 级只在"诊断模式"下记录，否则只计数（<see cref="DroppedTrace"/>）；</item>
/// <item>120ms 内的多条日志合并为一次 <see cref="Changed"/>，避免日志页拖慢 UI；</item>
/// <item>无订阅者时不排定时器。</item>
/// </list>
/// </summary>
public sealed class LogBus : IDisposable
{
    public const int MaxEntries = 4000;

    private static readonly Lazy<LogBus> Lazy = new(() => new LogBus());

    private readonly object _gate = new();
    private readonly List<LogEntry> _entries = new(MaxEntries);
    private readonly System.Threading.Timer _flushTimer;
    private bool _flushScheduled;
    private bool _verbose;
    private int _droppedTrace;

    internal LogBus()
    {
        _flushTimer = new System.Threading.Timer(
            static state => ((LogBus)state!).Flush(),
            this,
            Timeout.Infinite,
            Timeout.Infinite);
    }

    public static LogBus Instance => Lazy.Value;

    /// <summary>日志变化（已按 120ms 合并）。可能在任意线程触发，UI 侧需自行切回 UI 线程。</summary>
    public event EventHandler? Changed;

    public bool Verbose
    {
        get { lock (_gate) { return _verbose; } }
    }

    public int DroppedTrace
    {
        get { lock (_gate) { return _droppedTrace; } }
    }

    public int Count
    {
        get { lock (_gate) { return _entries.Count; } }
    }

    /// <summary>当前快照（复制，调用方随便持有）。</summary>
    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    /// <summary>出现过的标签（按首次出现顺序），供 UI 过滤。</summary>
    public IReadOnlyList<string> Tags()
    {
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var entry in _entries)
            {
                if (seen.Add(entry.Tag))
                {
                    result.Add(entry.Tag);
                }
            }

            return result;
        }
    }

    /// <summary>打开/关闭诊断模式（关闭时清零丢弃计数）。</summary>
    public void SetVerbose(bool on)
    {
        lock (_gate)
        {
            _verbose = on;
            if (!on)
            {
                _droppedTrace = 0;
            }
        }

        Add(LogLevel.Info, "Log", on ? "诊断模式已开启（记录 TRACE 级日志）" : "诊断模式已关闭");
    }

    public void Trace(string tag, string message) => Add(LogLevel.Trace, tag, message);

    public void Debug(string tag, string message) => Add(LogLevel.Debug, tag, message);

    public void Info(string tag, string message) => Add(LogLevel.Info, tag, message);

    public void Warn(string tag, string message) => Add(LogLevel.Warn, tag, message);

    public void Error(string tag, string message) => Add(LogLevel.Error, tag, message);

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _droppedTrace = 0;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>运行环境头部信息：贴日志给人排查时最需要的上下文。</summary>
    public string EnvironmentHeader()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== SSHive 诊断日志 ===");
        sb.AppendLine($"导出时间: {DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ss.fffzzz}");
        sb.AppendLine($"平台: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"应用版本: {AppVersion()}");
        sb.AppendLine($"verbose: {Verbose}  丢弃的 trace: {DroppedTrace}  条目数: {Count}");
        sb.AppendLine("--- 日志 ---");
        return sb.ToString();
    }

    /// <summary>导出为可粘贴文本（可按级别/标签过滤）。</summary>
    public string ExportText(LogLevel minLevel = LogLevel.Trace, string? tag = null, bool withHeader = true)
    {
        var sb = new StringBuilder();
        if (withHeader)
        {
            sb.Append(EnvironmentHeader());
        }

        foreach (var entry in Snapshot())
        {
            if (entry.Level < minLevel)
            {
                continue;
            }

            if (tag is not null && !string.Equals(entry.Tag, tag, StringComparison.Ordinal))
            {
                continue;
            }

            sb.AppendLine(entry.Format());
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        _flushTimer.Dispose();
    }

    private void Add(LogLevel level, string tag, string message)
    {
        lock (_gate)
        {
            if (level == LogLevel.Trace && !_verbose)
            {
                _droppedTrace++;
                return;
            }

            var entry = new LogEntry(DateTime.Now, level, tag, message);
            _entries.Add(entry);
            LogFile.Append(entry.Format());
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveRange(0, _entries.Count - MaxEntries);
            }

            // 没有订阅者时不排定时器：测试环境/日志页未打开时不留挂起 Timer。
            if (Changed is not null && !_flushScheduled)
            {
                _flushScheduled = true;
                try
                {
                    _flushTimer.Change(120, Timeout.Infinite);
                }
                catch (ObjectDisposedException)
                {
                    _flushScheduled = false;
                }
            }
        }
    }

    private void Flush()
    {
        lock (_gate)
        {
            _flushScheduled = false;
        }

        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // 订阅方（UI）异常不应影响日志写入；也不在此递归记日志。
        }
    }

    private static string AppVersion()
    {
        var asm = typeof(LogBus).Assembly;
        var informational = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            // 去掉 SourceLink 追加的 "+<commit>"
            var plus = informational.IndexOf('+', StringComparison.Ordinal);
            return plus > 0 ? informational[..plus] : informational;
        }

        return asm.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
