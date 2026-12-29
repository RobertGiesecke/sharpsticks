using System.Diagnostics;
using SharpSticks.OutputAbstractions;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Listens with a process for each editor that asks: <c>sharpsticks listen</c>, see <c>ListenCommand</c>.
/// The process prints whole messages, which go to the page as they are.
/// </summary>
/// <param name="start">Starts the process with these arguments.</param>
internal sealed class ListenProcess(Func<string[], IRunnerProcess> start) : IInputListener, IDisposable
{
	public const string Verb = "listen";

	/// <summary>A process that doesn't end by itself after it was told to gets this long, and is ended then. Nobody hears of that: it was stopped.</summary>
	public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(2);

	private sealed class Child(IRunnerProcess process)
	{
		public IRunnerProcess Process => process;
		public volatile bool IsStopped;
	}

	private readonly Lock _Gate = new();
	private readonly Dictionary<object, Child> _Children = new(ReferenceEqualityComparer.Instance);

	public static ListenProcess Of(string executable) => new(arguments => RunnerProcess.StartSelf(executable, arguments));

	public void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null)
	{
		Stop(receiver);
		Child child;
		try
		{
			var kinds = string.Join(',', accept.Select(ListenMessages.NameOf));
			child = new(start(ignored is null ? [Verb, kinds] : [Verb, kinds, ignored.ToJson()]));
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
		{
			send(ListenMessages.Ended(ListenMessages.Failed, exception.Message));
			return;
		}

		lock (_Gate)
		{
			_Children[receiver] = child;
		}

		_ = Task.Run(() => RelayAsync(receiver, child, send));
	}

	private async Task RelayAsync(object receiver, Child child, Action<string> send)
	{
		string? failure = null;
		try
		{
			var errors = child.Process.Errors.ReadToEndAsync();
			while (await child.Process.Output.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				if (!child.IsStopped && line.Length > 0)
				{
					send(line);
				}
			}

			await child.Process.WaitForExitAsync().ConfigureAwait(false);
			failure = (await errors.ConfigureAwait(false)).Trim() is { Length: > 0 } text ? text : "The devices can’t be read anymore.";
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
		{
			failure = exception.Message;
		}

		bool wasListening;
		lock (_Gate)
		{
			wasListening = _Children.TryGetValue(receiver, out var current) && current == child && _Children.Remove(receiver);
		}

		child.Process.Dispose();
		if (wasListening && !child.IsStopped)
		{
			// Nobody asked for the end.
			send(ListenMessages.Ended(ListenMessages.Failed, failure));
		}
	}

	public bool Restart(object receiver)
	{
		lock (_Gate)
		{
			return _Children.TryGetValue(receiver, out var child) && Tell(child, ListenPump.RestartLine);
		}
	}

	public bool Stop(object receiver)
	{
		Child? child;
		lock (_Gate)
		{
			if (!_Children.Remove(receiver, out child))
			{
				return false;
			}
		}

		End(child);
		return true;
	}

	public void Dispose()
	{
		Child[] children;
		lock (_Gate)
		{
			children = [.._Children.Values];
			_Children.Clear();
		}

		foreach (var child in children)
		{
			End(child);
		}
	}

	private void End(Child child)
	{
		child.IsStopped = true;
		Tell(child, ListenPump.StopLine);
		_ = Task.Run(async () =>
		{
			try
			{
				var ended = child.Process.WaitForExitAsync();
				if (await Task.WhenAny(ended, Task.Delay(Patience)).ConfigureAwait(false) != ended)
				{
					child.Process.Kill();
				}
			}
			catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
			{
				// It has just ended by itself.
			}
		});
	}

	private static bool Tell(Child child, string line)
	{
		try
		{
			child.Process.Input.WriteLine(line);
			child.Process.Input.Flush();
			return true;
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException)
		{
			return false;
		}
	}
}
