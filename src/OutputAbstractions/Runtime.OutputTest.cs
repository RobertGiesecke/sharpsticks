namespace SharpSticks.OutputAbstractions;

/// <summary>A runtime whose outputs with values can be tried while it runs.</summary>
public interface IOutputTestRuntime
{
	/// <summary>
	/// Shows a value at an output from the next frame on, whatever its rules say. The output doesn't have to be part of the setup: it is opened
	/// for the test then. Only one is tested at a time. A pause and the end of the runtime end the test too. Not on the frame loop, because
	/// opening an output can take a moment. Throws what the code of the output throws.
	/// </summary>
	/// <param name="shown">The output, with the value as its only rule. When that holds doesn't count. Null ends the test.</param>
	/// <returns>False if the runtime is paused or has ended.</returns>
	bool TestOutput(OutputRules? shown);

	/// <summary>Why the output that is tested can't show it, if its code says so. From any thread.</summary>
	string? TestProblem { get; }
}

// A frame pays nothing for it: a new test comes in the same way as a new device.
public sealed partial class Runtime<TInputDevice, TOutputDevice> : IOutputTestRuntime
{
	/// <param name="Shown">What it shows.</param>
	/// <param name="Output">One of the setup, or one that was opened for the test.</param>
	/// <param name="IsOwn">Opened for the test, so it is closed after it.</param>
	private sealed record OutputTest(OutputRules Shown, ExtensionOutputs.ValueOutput Output, bool IsOwn)
	{
		/// <summary>Gives the output back to its rules, or to its device.</summary>
		public void End()
		{
			if (IsOwn)
			{
				Output.Release();
			}
			else
			{
				Output.EndTest();
			}
		}

		/// <summary>Can wait until the last value has reached the device.</summary>
		public void Close()
		{
			if (!IsOwn)
			{
				return;
			}

			try
			{
				Output.Dispose();
			}
			catch (Exception)
			{
				// Somebody else's code, on a thread where nobody can catch it. The test is over either way.
			}
		}
	}

	private readonly Lock _TestGate = new();
	private OutputTest? _NextTest;

	/// <summary>What is shown. Only changed on the frame loop, or when that has ended.</summary>
	private OutputTest? _ShownTest;
	private bool _HasNextTest;
	private bool _TakesNoTest;

	/// <inheritdoc/>
	public bool TestOutput(OutputRules? shown)
	{
		lock (_TestGate)
		{
			if (_TakesNoTest || IsPaused)
			{
				return false;
			}

			if (shown is null ? _NextTest is null : _NextTest is { } same && same.Shown.Of.Equals(shown.Of) && same.Shown.Values[0].Equals(shown.Values[0]))
			{
				// Whoever holds the button says so again and again.
				return true;
			}

			var old = _NextTest;
			_NextTest = shown is null ? null : ToTest(shown, old);
			if (old is not null && !ReferenceEquals(old.Output, _ShownTest?.Output) && !ReferenceEquals(old.Output, _NextTest?.Output))
			{
				// No frame has seen it.
				old.Close();
			}

			Volatile.Write(ref _HasNextTest, true);
			lock (_PendingDevicesGate)
			{
				Volatile.Write(ref _HasPendingDevices, true);
			}

			// Not after the end of the runtime, which closes it.
			_DevicesChanged.Set();
			return true;
		}
	}

	/// <inheritdoc/>
	public string? TestProblem
	{
		get
		{
			// It is only closed after it has gone from here.
			lock (_TestGate)
			{
				if (_NextTest?.Output.Sink is not IReportsProblem reporter)
				{
					return null;
				}

				try
				{
					return reporter.Problem;
				}
				// It is somebody else's code, and what is wrong with it is just what the user wants to know.
				catch (Exception exception)
				{
					return exception.Message;
				}
			}
		}
	}

	private OutputTest ToTest(OutputRules shown, OutputTest? old)
	{
		foreach (var slot in _ValueOutputs ?? [])
		{
			if (slot.Output is { } output && slot.Target.Equals(shown.Of))
			{
				return new(shown, output, IsOwn: false);
			}
		}

		return old is { IsOwn: true } && old.Shown.Of.Equals(shown.Of) ? old with { Shown = shown } : new(shown, ExtensionOutputs.OpenAlone(shown), IsOwn: true);
	}

	/// <summary>On the frame loop.</summary>
	private void ApplyNextTest()
	{
		OutputTest? old, next;
		lock (_TestGate)
		{
			(old, next, _HasNextTest) = (_ShownTest, _NextTest, false);
			_ShownTest = next;
		}

		if (old is not null && !ReferenceEquals(old.Output, next?.Output))
		{
			// First, because it can be the same light with other settings.
			old.End();
			if (old.IsOwn)
			{
				ThreadPool.UnsafeQueueUserWorkItem(static test => test.Close(), old, preferLocal: false);
			}
		}

		next?.Output.Test(next.Shown);
	}

	/// <summary>While no frame runs.</summary>
	/// <param name="isLast">Nothing can be tested after it.</param>
	private void EndTest(bool isLast)
	{
		OutputTest? shown, next;
		lock (_TestGate)
		{
			(shown, next) = (_ShownTest, _NextTest);
			(_ShownTest, _NextTest, _HasNextTest) = (null, null, false);
			_TakesNoTest |= isLast;
		}

		shown?.End();
		shown?.Close();
		if (!ReferenceEquals(next?.Output, shown?.Output))
		{
			next?.Close();
		}
	}
}
