using Xunit;

// 这些测试会临时改 AppPaths 的静态重定向、共享 LogBus 单例，串行执行避免互相干扰。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
