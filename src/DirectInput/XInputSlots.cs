namespace SharpSticks.DirectInput;

/// <summary>
/// Which controller has which of the four places of XInput. Nothing in Windows says it, so <see cref="XboxTriggers"/> finds it out, and it
/// is kept here for as long as the controller stays: a profile that is applied opens its devices again while the old state still runs.
/// </summary>
internal sealed class XInputSlots(IXInput input)
{
	public const int Count = 4;

	public static XInputSlots Shared { get; } = new(WindowsXInput.Instance);

	private sealed record Owner(Guid Controller);

	private readonly Owner?[] _Owners = new Owner?[Count];

	public IXInput Input => input;

	/// <summary>-1 if nobody knows it yet.</summary>
	public int Find(Guid controller)
	{
		for (var slot = 0; slot < Count; slot++)
		{
			if (Volatile.Read(ref _Owners[slot]) is { } owner && owner.Controller == controller)
			{
				return slot;
			}
		}

		return -1;
	}

	public bool IsFree(int slot) => Volatile.Read(ref _Owners[slot]) is null;

	/// <summary>False if another controller has it.</summary>
	public bool TryTake(int slot, Guid controller) =>
		Interlocked.CompareExchange(ref _Owners[slot], new(controller), null) is not { } owner || owner.Controller == controller;

	/// <summary>The controller is gone, or it was the wrong one.</summary>
	public void Free(int slot, Guid controller)
	{
		if (Volatile.Read(ref _Owners[slot]) is { } owner && owner.Controller == controller)
		{
			Interlocked.CompareExchange(ref _Owners[slot], null, owner);
		}
	}
}