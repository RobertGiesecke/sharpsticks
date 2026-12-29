namespace SharpSticks.InputAbstractions;

/// <summary>
/// A condition that the program itself turns on and off, from any thread, such as
/// <c>BuildOptions.PauseWhen = pause</c> for a host that decides when its profile pauses.
/// </summary>
public sealed class PauseSwitch : IConditionSource, IDisposable
{
	private readonly AutoResetEvent _Changed = new(false);
	private volatile bool _IsOn;

	public bool IsOn
	{
		get => _IsOn;
		set
		{
			_IsOn = value;
			Wake();
		}
	}

	/// <summary>Makes the loop that waits for this look again, and run a frame if it isn't paused.</summary>
	public void Wake()
	{
		try
		{
			_Changed.Set();
		}
		catch (ObjectDisposedException)
		{
			// Whoever waited is gone.
		}
	}

	public IRuntimeCondition OpenCondition(IHostInputFactory? hostInput) => new Condition(this);

	public void Dispose() => _Changed.Dispose();

	/// <summary>The switch outlives the runtime, which closes what it has opened.</summary>
	private sealed class Condition(PauseSwitch owner) : IRuntimeCondition
	{
		public bool IsActive => owner._IsOn;
		public WaitHandle Changed => owner._Changed;

		public void Dispose()
		{
		}
	}
}
