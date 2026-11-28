using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Jobs;

/// <summary>
/// <see cref="IModelGate"/>: at most <c>Ai:Ollama:Parallel</c> callers inside at once. A caller that cannot enter waits
/// in the queue of its <see cref="ModelPriority"/>; a leaving caller hands its place to the oldest waiter of the most
/// urgent priority. A waiter whose token is cancelled leaves the queue. One per replica (singleton): the Ai pool has one
/// replica, which owns the GPU.
/// </summary>
public sealed class PriorityModelGate : IModelGate
{
    private readonly Lock _lock = new();
    private readonly LinkedList<TaskCompletionSource>[] _waiting = [new(), new(), new()];
    private readonly int _capacity;
    private int _inside;

    public PriorityModelGate(IOptions<AiOptions> options) : this(options.Value.Ollama.Parallel) { }

    public PriorityModelGate(int capacity) => _capacity = Math.Max(1, capacity);

    public int Waiting
    {
        get { lock (_lock) return _waiting.Sum(q => q.Count); }
    }

    public int Inside
    {
        get { lock (_lock) return _inside; }
    }

    public async ValueTask<IAsyncDisposable> EnterAsync(ModelPriority priority, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        TaskCompletionSource waiter;
        LinkedListNode<TaskCompletionSource> node;
        lock (_lock)
        {
            if (_inside < _capacity)
            {
                _inside++;
                return new Slot(this);
            }

            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            node = _waiting[(int)priority].AddLast(waiter);
        }

        await using (ct.Register(() =>
                     {
                         bool removed;
                         lock (_lock)
                         {
                             removed = node.List is not null;
                             if (removed) node.List!.Remove(node);
                         }

                         if (removed) waiter.TrySetCanceled(ct);
                     }))
        {
            await waiter.Task.ConfigureAwait(false);
        }

        return new Slot(this);
    }

    private void Leave()
    {
        TaskCompletionSource? next = null;
        lock (_lock)
        {
            foreach (var queue in _waiting)
            {
                if (queue.First is not { } first) continue;
                queue.RemoveFirst();
                next = first.Value;
                break;
            }

            if (next is null) _inside--; // nobody waits: the place is free; else it passes to the waiter as it is
        }

        next?.TrySetResult();
    }

    private sealed class Slot(PriorityModelGate gate) : IAsyncDisposable
    {
        private int _left;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _left, 1) == 0) gate.Leave();
            return ValueTask.CompletedTask;
        }
    }
}
