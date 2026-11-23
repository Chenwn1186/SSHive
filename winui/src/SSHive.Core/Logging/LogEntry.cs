namespace SSHive.Core.Logging;

/// <summary>日志级别。顺序即严重度（Trace &lt; Debug &lt; Info &lt; Warn &lt; Error）。</summary>
public enum LogLevel
{
    Trace = 0,
    Debug = 1,
    Info = 2,
    Warn = 3,
    Error = 4,
}

/// <summary>一条日志。</summary>
public sealed record LogEntry(DateTime Time, LogLevel Level, string Tag, string Message)
{
    public string LevelName => Level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO",
        LogLevel.Warn => "WARN",
        LogLevel.Error => "ERROR",
        _ => "INFO",
    };

    /// <summary>单行格式化（毫秒精度，便于对齐跨线程/跨进程调用的时序）。</summary>
    public string Format() => $"{FormatTime(Time)} [{LevelName}] {Tag} {Message}";

    public static string FormatTime(DateTime t) =>
        $"{t.Hour:00}:{t.Minute:00}:{t.Second:00}.{t.Millisecond:000}";
}
