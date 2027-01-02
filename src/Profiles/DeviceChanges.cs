namespace SharpSticks.Profiles;

/// <summary>What happened to a device of a profile between two looks at what is connected.</summary>
public sealed record DeviceChange
{
	public required DeviceEventKind Kind { get; init; }

	/// <summary>The device of the profile. For <see cref="DeviceEventKind.NeedsChoice"/>, every one that the same devices could be.</summary>
	public required ImmutableArray<string> Aliases { get; init; }

	/// <summary>Only for <see cref="DeviceEventKind.Reconnected"/>.</summary>
	public DeviceMatchKind? Match { get; init; }

	/// <summary>Only for <see cref="DeviceEventKind.NeedsChoice"/>: the connected devices that could be meant.</summary>
	public ImmutableArray<ConnectedDevice> Candidates { get; init; } = [];
}

/// <summary>
/// Compares each look at the connected devices with the one before, for one profile at a time. The first look at a
/// profile says nothing: what is missing then was not lost while anybody watched.
/// </summary>
public sealed class DeviceChanges
{
	private enum State
	{
		Missing,
		Found,
		Unclear,
	}

	private string? _ProfileId;
	private Dictionary<string, State> _Last = [];

	/// <param name="profileId">The profile that the matches are for.</param>
	/// <param name="matches">From <c>DeviceMatch.Find</c>, with a list of what is connected.</param>
	public ImmutableArray<DeviceChange> Next(string profileId, ImmutableArray<DeviceMatch> matches)
	{
		var now = new Dictionary<string, State>();
		foreach (var match in matches)
		{
			if (match.Alias is { } alias)
			{
				now[alias] = match switch
				{
					{ Ambiguous: true } => State.Unclear,
					{ Match: null or DeviceMatchKind.Missing } => State.Missing,
					_ => State.Found,
				};
			}
		}

		var isFirst = !ProfileIds.Comparer.Equals(_ProfileId, profileId);
		var last = _Last;
		(_ProfileId, _Last) = (profileId, now);
		if (isFirst)
		{
			return [];
		}

		var changes = ImmutableArray.CreateBuilder<DeviceChange>();
		List<string> unclear = [];
		foreach (var match in matches)
		{
			// A device that the profile has only now got was never lost.
			if (match.Alias is not { } alias || !last.TryGetValue(alias, out var before) || before == now[alias])
			{
				continue;
			}

			switch (now[alias])
			{
				case State.Found:
					changes.Add(new() { Kind = DeviceEventKind.Reconnected, Aliases = [alias], Match = match.Match });
					break;
				case State.Missing when before == State.Found:
					changes.Add(new() { Kind = DeviceEventKind.Lost, Aliases = [alias] });
					break;
				case State.Unclear:
					if (before == State.Found)
					{
						changes.Add(new() { Kind = DeviceEventKind.Lost, Aliases = [alias] });
					}

					unclear.Add(alias);
					break;
			}
		}

		// One question for the devices that the same hardware could be.
		foreach (var group in unclear.GroupBy(alias => ProductOf(matches, alias)))
		{
			changes.Add(new()
			{
				Kind = DeviceEventKind.NeedsChoice,
				Aliases = [..matches.Where(match => match is { Alias: not null, Ambiguous: true } && ProductOf(matches, match.Alias) == group.Key).Select(static match => match.Alias!)],
				Candidates =
				[
					..matches.Where(match => match.Current is { } current && (match.Alias is null || match.Ambiguous)
						&& (group.Key.Name is { } name ? current.ProductName == name : current.ProductGuid == group.Key.Product)).Select(static match => match.Current!),
				],
			});
		}

		return changes.ToImmutable();
	}

	/// <summary>By the name where there is no product id, or where the profile doesn't have it.</summary>
	private static (Guid? Product, string? Name) ProductOf(ImmutableArray<DeviceMatch> matches, string alias) =>
		matches.First(match => match.Alias == alias) is { Current: { } current }
			? (current.ProductGuid, current.ProductGuid is null ? current.ProductName : null)
			: (null, matches.First(match => match.Alias == alias).SoughtName);
}

/// <summary>What a profile that runs says about its devices, and the way to tell it which device is which.</summary>
public interface IRunningDevices
{
	/// <summary>
	/// A whole protocol message (<c>device.disconnected</c>, <c>device.reconnected</c>, <c>device.needsChoice</c>;
	/// library design, section 6b) from the process of the profile with this id. Raised on any thread.
	/// </summary>
	event Action<string, string>? Reported;

	/// <summary>
	/// Whether the profile runs for real. Then only its own process can say that a device works again, and it says so
	/// after the first frame that has read the device.
	/// </summary>
	bool IsRunning(string profileId);

	/// <summary>The user has chosen. Does nothing if the profile doesn't run.</summary>
	void Assign(string profileId, string alias, Guid instanceGuid);
}
