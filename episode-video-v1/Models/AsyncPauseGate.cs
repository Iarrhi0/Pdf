using System.Threading;
using System.Threading.Tasks;

namespace EpisodeSearchVideo.Models;

public sealed class AsyncPauseGate
{
	private volatile TaskCompletionSource<bool>? _waiter;

	public bool IsPaused => _waiter != null;

	public void Pause()
	{
		Interlocked.CompareExchange(ref _waiter, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously), null);
	}

	public void Resume()
	{
		Interlocked.Exchange(ref _waiter, null)?.TrySetResult(result: true);
	}

	public async Task WaitAsync(CancellationToken token)
	{
		TaskCompletionSource<bool> waiter = _waiter;
		if (waiter != null)
		{
			await waiter.Task.WaitAsync(token);
		}
	}
}
