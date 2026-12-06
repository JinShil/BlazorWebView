using Microsoft.AspNetCore.Components;

namespace WebKitGtk;

internal sealed class GtkDispatcher : Dispatcher
{
	readonly int _gtkThreadId = Environment.CurrentManagedThreadId;
	readonly SynchronizationContext _context;

	// The WebView creates this dispatcher on the GTK thread, which iterates GLib's default context.
	internal GtkDispatcher()
	{
		_context = new GtkSynchronizationContext(this);
	}

	bool IsGtkThread => Environment.CurrentManagedThreadId == _gtkThreadId;

	public override bool CheckAccess() => IsGtkThread && SynchronizationContext.Current == _context;

	public override Task InvokeAsync(Action workItem)
	{
		ArgumentNullException.ThrowIfNull(workItem);
		return InvokeAsync(() =>
		{
			workItem();
			return true;
		});
	}

	public override Task InvokeAsync(Func<Task> workItem) => InvokeAsync<Task>(workItem).Unwrap();

	public override Task<TResult> InvokeAsync<TResult>(Func<Task<TResult>> workItem) =>
		InvokeAsync<Task<TResult>>(workItem).Unwrap();

	public override Task<TResult> InvokeAsync<TResult>(Func<TResult> workItem)
	{
		ArgumentNullException.ThrowIfNull(workItem);
		var completion = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);

		void Execute()
		{
			try
			{
				completion.SetResult(workItem());
			}
			catch (OperationCanceledException exception)
			{
				completion.SetCanceled(exception.CancellationToken);
			}
			catch (Exception exception)
			{
				completion.SetException(exception);
			}
		}

		if (IsGtkThread)
		{
			RunWithContext(Execute);
		}
		else
		{
			Post(Execute);
		}

		return completion.Task;
	}

	void Post(Action workItem)
	{
		var executionContext = ExecutionContext.Capture();
		// A one-shot GLib source lets the GTK loop keep running while an async callback awaits.
		GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT, () =>
		{
			try
			{
				if (executionContext is null)
				{
					RunWithContext(workItem);
				}
				else
				{
					ExecutionContext.Run(executionContext, _ => RunWithContext(workItem), null);
				}
			}
			catch (Exception exception)
			{
				RunWithContext(() => OnUnhandledException(new UnhandledExceptionEventArgs(exception, false)));
			}

			return false;
		});
	}

	void RunWithContext(Action workItem)
	{
		var previousContext = SynchronizationContext.Current;
		SynchronizationContext.SetSynchronizationContext(_context);
		try
		{
			workItem();
		}
		finally
		{
			SynchronizationContext.SetSynchronizationContext(previousContext);
		}
	}

	sealed class GtkSynchronizationContext(GtkDispatcher dispatcher) : SynchronizationContext
	{
		public override SynchronizationContext CreateCopy() => this;

		public override void Post(SendOrPostCallback callback, object? state) =>
			dispatcher.Post(() => callback(state));

		public override void Send(SendOrPostCallback callback, object? state) =>
			dispatcher.InvokeAsync(() => callback(state)).GetAwaiter().GetResult();
	}
}
