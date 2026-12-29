using System.Threading.Channels;

namespace VirtualCameraHost;

internal sealed class AcquisitionSession : IDisposable
{
    public long Id { get; }
    public bool FreeRunning { get; }
    public uint TriggerSource { get; }
    public CancellationTokenSource Stop { get; } = new();
    public CancellationTokenSource Abort { get; } = new();
    public Channel<TaskCompletionSource<bool>> Triggers { get; } =
        Channel.CreateBounded<TaskCompletionSource<bool>>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
    public Task Worker { get; set; } = Task.CompletedTask;
    public bool Stopping { get; set; }
    public bool Faulted { get; set; }
    public long TriggerBudget { get; set; }

    public AcquisitionSession(long id, bool freeRunning, uint triggerSource, long triggerBudget)
    {
        Id = id;
        FreeRunning = freeRunning;
        TriggerSource = triggerSource;
        TriggerBudget = triggerBudget;
    }

    public void Dispose()
    {
        Stop.Dispose();
        Abort.Dispose();
    }
}
