namespace SharpSticks.InputAbstractions;

/// <summary>
/// Modes that are held by something that depends on which mode is active. One that keeps itself on is fine. One that takes away what
/// holds it goes on and off with each frame.
/// </summary>
internal static class HeldModes
{
	/// <param name="Id">Another mode, or the same one.</param>
	/// <param name="Name">What a text calls it.</param>
	/// <param name="IsInverted">It holds the mode by not being active.</param>
	/// <param name="StaysOn">Whether it is active while the held one is: it is the same one, or the held one is based on it.</param>
	public readonly record struct Read(string Id, string Name, bool IsInverted, bool StaysOn);

	public static FoundCircle? Find(string id, string name, IEnumerable<Read> reads)
	{
		FoundCircle? ends = null;
		foreach (var read in reads)
		{
			if (read is { IsInverted: true, StaysOn: true })
			{
				return new()
				{
					Code = FoundCircle.HeldWithoutItself, Ids = [id],
					Text = read.Id == id
						? $"'{name}' is on only while it is off, so it would switch on and off all the time. Choose something else for it."
						: $"'{name}' is on only while '{read.Name}' is off, but it is based on '{read.Name}', so it would switch on and off all the time. Choose something else for it.",
				};
			}

			if (read is { IsInverted: false, StaysOn: false })
			{
				ends ??= new()
				{
					Code = FoundCircle.HeldByEnded, Ids = [id, read.Id],
					Text = $"'{name}' needs '{read.Name}', but switches '{read.Name}' off, and then goes off itself. Base '{name}' on '{read.Name}' to keep both on.",
				};
			}
		}

		return ends;
	}
}
