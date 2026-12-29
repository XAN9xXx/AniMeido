using System.Diagnostics;

namespace AniMeido.Tests;

// 跨 await 可能换线程，因此采集进程分配量。比较数字时单独运行用例，排除并发测试干扰。
internal sealed class OperationSamples
{
    internal const int Warmups = 3;
    internal const int Rounds = 5;
    private readonly List<double> _times = new(Rounds);
    private readonly List<long> _allocations = new(Rounds);

    internal IReadOnlyList<double> Times => _times;
    internal IReadOnlyList<long> Allocations => _allocations;
    internal double MedianMilliseconds => _times.Order().ElementAt(_times.Count / 2);
    internal long MedianBytes => _allocations.Order().ElementAt(_allocations.Count / 2);

    internal static async Task<OperationSamples> MeasureAsync<T>(
        Func<Task<T>> read, Action<T> verify, int warmups = Warmups)
    {
        for (var i = 0; i < warmups; i++) verify(await read());

        var samples = new OperationSamples();
        for (var i = 0; i < Rounds; i++) verify(await samples.RecordAsync(read));
        return samples;
    }

    internal static async Task<OperationSamples> MeasureAsync(Func<Task> run, int warmups = Warmups)
    {
        for (var i = 0; i < warmups; i++) await run();

        var samples = new OperationSamples();
        for (var i = 0; i < Rounds; i++)
        {
            var start = Start();
            await run();
            samples.Record(start);
        }
        return samples;
    }

    // 需要交替测量两种读法、逐轮重设夹具或异步验证时，只包住本次读取。
    internal async Task<T> RecordAsync<T>(Func<Task<T>> read)
    {
        var start = Start();
        var result = await read();
        Record(start);
        return result;
    }

    private static (long Bytes, long Timestamp) Start()
        => (GC.GetTotalAllocatedBytes(precise: true), Stopwatch.GetTimestamp());

    private void Record((long Bytes, long Timestamp) start)
    {
        _times.Add(Stopwatch.GetElapsedTime(start.Timestamp).TotalMilliseconds);
        _allocations.Add(GC.GetTotalAllocatedBytes(precise: true) - start.Bytes);
    }
}
