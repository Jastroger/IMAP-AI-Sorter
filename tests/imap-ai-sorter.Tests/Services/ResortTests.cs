using imap_ai_sorter.Services;
using Xunit;

namespace imap_ai_sorter.Tests.Services;

public class ResortTests
{
    [Fact]
    public async Task RescanIsConsumedOnceAndStopCancelsPendingWork()
    {
        var control = new SorterControlService(new AppStatusService());
        Assert.False(control.TakeResortRequest());
        Assert.True(control.RequestResort());
        Assert.False(control.RequestResort());
        await control.WaitForDelayOrSignalAsync(TimeSpan.FromMinutes(1), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(control.TakeResortRequest());
        Assert.False(control.TakeResortRequest());
        Assert.True(control.RequestResort());
        control.Stop();
        Assert.False(control.RequestResort());
        control.Start();
        Assert.False(control.TakeResortRequest());
    }
}
