using System.Threading.Channels;

namespace SafeTransfer_API.Services;

public interface IEncryptionQueue
{
    void Enqueue(Guid batchId);
    IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct);
}

public class EncryptionQueue : IEncryptionQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions
    {
        SingleReader = true
    });

    public void Enqueue(Guid batchId) => _channel.Writer.TryWrite(batchId);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}
