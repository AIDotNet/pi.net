using Pi.Tui;
using Xunit;

namespace Pi.Tui.Tests;

/// <summary>
/// .NET 的 Timer/ThreadPool 渲染回调可能并发调用 DoRender；上游单线程事件循环不会。主屏差分
/// 渲染依赖上一帧的光标位置，并发帧会交错写出并产生重复行（issue #7）。
/// </summary>
public class RenderConcurrencyTests
{
    private sealed class BlockingRenderComponent : IComponent
    {
        private int _renderCalls;
        private int _active;
        private int _maxActive;

        public ManualResetEventSlim BlockEntered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);
        public ManualResetEventSlim AnotherRenderEntered { get; } = new(false);
        public int ActiveCount => Volatile.Read(ref _active);
        public int MaxActive => Volatile.Read(ref _maxActive);

        public string[] Render(int width)
        {
            var call = Interlocked.Increment(ref _renderCalls);
            var active = Interlocked.Increment(ref _active);
            UpdateMax(ref _maxActive, active);
            try
            {
                if (call == 2)
                {
                    BlockEntered.Set();
                    Release.Wait(TimeSpan.FromSeconds(10));
                }
                else if (call >= 3)
                {
                    AnotherRenderEntered.Set();
                }
                return [$"call-{call}"];
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        private static void UpdateMax(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target))
                && Interlocked.CompareExchange(ref target, value, current) != current)
            {
            }
        }
    }

    [Fact]
    public void ConcurrentRenderRequestsDoNotEnterDoRenderTogether()
    {
        var terminal = new StringTerminal(40, 10);
        var tui = new TuiMainScreen(terminal);
        var component = new BlockingRenderComponent();
        tui.AddChild(component);
        tui.RenderNow(); // call 1

        tui.RequestRender();
        Assert.True(component.BlockEntered.Wait(TimeSpan.FromSeconds(5)));

        // force 渲染走 ThreadPool 立即执行；没有串行化时它会和正在阻塞的第 2 帧同时进入 DoRender。
        tui.RequestRender(force: true);
        var overlapped = component.AnotherRenderEntered.Wait(TimeSpan.FromMilliseconds(300));
        component.Release.Set();

        try
        {
            Assert.False(overlapped, "a second render entered the component while the first was still running");
            var deadline = Environment.TickCount64 + 5000;
            while (component.ActiveCount > 0 && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(10);
            }
            Assert.Equal(1, component.MaxActive);
        }
        finally
        {
            component.Release.Set();
            tui.Stop();
        }
    }
}
