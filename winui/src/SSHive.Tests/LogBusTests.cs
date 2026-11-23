using SSHive.Core.Logging;
using Xunit;

namespace SSHive.Tests;

public sealed class LogBusTests
{
    [Fact]
    public void 环形缓冲不超过上限()
    {
        var bus = new LogBus();
        for (var i = 0; i < LogBus.MaxEntries + 5; i++)
        {
            bus.Info("T", $"line {i}");
        }

        Assert.Equal(LogBus.MaxEntries, bus.Count);
        var snapshot = bus.Snapshot();
        Assert.Equal(LogBus.MaxEntries, snapshot.Count);
        Assert.Equal("line 5", snapshot[0].Message); // 最早的 5 条被挤掉
    }

    [Fact]
    public void 非诊断模式丢弃trace并计数()
    {
        var bus = new LogBus();
        bus.Trace("T", "x");
        Assert.Equal(0, bus.Count);
        Assert.Equal(1, bus.DroppedTrace);

        // SetVerbose 本身会写一条 INFO 日志
        bus.SetVerbose(true);
        Assert.Equal(1, bus.Count);
        bus.Trace("T", "y");
        Assert.Equal(2, bus.Count);

        bus.SetVerbose(false);
        Assert.Equal(3, bus.Count);
        Assert.Equal(0, bus.DroppedTrace); // 关闭时清零
        bus.Trace("T", "z");
        Assert.Equal(3, bus.Count);
        Assert.Equal(1, bus.DroppedTrace);
    }

    [Fact]
    public void 导出按级别与标签过滤且带头部()
    {
        var bus = new LogBus();
        bus.Debug("A", "d1");
        bus.Info("B", "i1");
        bus.Error("A", "e1");

        var text = bus.ExportText(LogLevel.Info, "A");
        Assert.Contains("=== SSHive 诊断日志 ===", text, StringComparison.Ordinal);
        Assert.Contains("e1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("d1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("i1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 标签按首现顺序去重()
    {
        var bus = new LogBus();
        bus.Info("B", "1");
        bus.Info("A", "2");
        bus.Info("B", "3");

        Assert.Equal(new[] { "B", "A" }, bus.Tags());
    }

    [Fact]
    public void 清空后计数归零()
    {
        var bus = new LogBus();
        bus.Info("T", "1");
        bus.Trace("T", "dropped");
        bus.Clear();

        Assert.Equal(0, bus.Count);
        Assert.Equal(0, bus.DroppedTrace);
    }
}
