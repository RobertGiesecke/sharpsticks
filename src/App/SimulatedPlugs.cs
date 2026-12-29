using System.Text.Json;
using SharpSticks.OutputAbstractions;

namespace SharpSticks.App;

/// <summary>
/// Which devices of a profile the simulation treats as pulled out: those that the list of
/// SHARPSTICKS_DEVICES_FILE doesn't have. Changing that file is the simulated plug. Without such a list, nothing is
/// ever missing.
/// </summary>
internal sealed class SimulatedPlugs : IRunningDevices, IDisposable
{
	/// <summary>As long as a real profile needs for the first frame with a device that is back, and a bit more to be seen.</summary>
	private static readonly TimeSpan _FirstFrame = TimeSpan.FromMilliseconds(400);

	private readonly IDeviceSource? _Source;
	private readonly IProfileStore _Store;
	private readonly Func<string?> _Running;
	private readonly Lock _Gate = new();
	private readonly DeviceChanges _Changes = new();
	private readonly Dictionary<string, ImmutableHashSet<string>> _Missing = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>The devices that the list has had at some time. Only one of these can be pulled out.</summary>
	private readonly Dictionary<string, ImmutableHashSet<string>> _Seen = new(StringComparer.OrdinalIgnoreCase);

	/// <param name="source">What is "connected".</param>
	/// <param name="store">The profiles.</param>
	/// <param name="running">The id of the profile that "runs", or null.</param>
	public SimulatedPlugs(IDeviceSource? source, IProfileStore store, Func<string?> running)
	{
		(_Source, _Store, _Running) = (source, store, running);
		if (source is not null)
		{
			source.Changed += OnChanged;
			if (running() is { } profileId)
			{
				// So that the first plug is compared with something.
				Missing(profileId);
			}
		}
	}

	public event Action<string, string>? Reported;

	public bool IsRunning(string profileId) => string.Equals(_Running(), profileId, StringComparison.OrdinalIgnoreCase);

	public void Assign(string profileId, string alias, Guid instanceGuid) => _ = Task.Run(async () =>
	{
		// A real profile binds the device and says so after its first frame with it.
		await Task.Delay(_FirstFrame).ConfigureAwait(false);
		Reported?.Invoke(profileId, RunnerMessage.DeviceLine(new() { Kind = DeviceEventKind.Reconnected, Aliases = [alias], Match = DeviceRebind.Chosen }));
	});

	/// <summary>
	/// The devices of the profile that were there and are not anymore. Never waits: until the list is read, none is
	/// missing. One that the made-up list never had goes on moving: such a list need not know every device of a profile.
	/// </summary>
	public ImmutableHashSet<string> Missing(string profileId)
	{
		lock (_Gate)
		{
			if (_Missing.TryGetValue(profileId, out var known))
			{
				return known;
			}

			_Missing[profileId] = [];
		}

		_ = ReadAsync(profileId, tells: false);
		return [];
	}

	private void OnChanged()
	{
		string[] profiles;
		lock (_Gate)
		{
			profiles = [.._Missing.Keys.Append(_Running()).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
		}

		foreach (var profileId in profiles)
		{
			_ = ReadAsync(profileId, tells: true);
		}
	}

	private async Task ReadAsync(string profileId, bool tells)
	{
		try
		{
			var list = await _Source!.ReadAsync().ConfigureAwait(false);
			if (_Store.Read(profileId) is not { } text)
			{
				return;
			}

			var document = ProfileJson.Parse(text);
			var matches = DeviceMatch.Find(LoadedProfile.FromDocument(document, _Store.ReadDeviceFile).Devices, list);
			ImmutableArray<DeviceChange> changes;
			lock (_Gate)
			{
				var seen = _Seen.GetValueOrDefault(profileId, []).Union(matches
					.Where(static match => match is { Alias: not null, Ambiguous: false } and not { Match: DeviceMatchKind.Missing }).Select(static match => match.Alias!));
				_Seen[profileId] = seen;
				_Missing[profileId] = [..matches.Where(static match => match is { Alias: not null, Match: DeviceMatchKind.Missing } or { Alias: not null, Ambiguous: true })
					.Select(static match => match.Alias!).Where(seen.Contains)];
				changes = IsRunning(profileId) ? _Changes.Next(profileId, matches) : [];
			}

			foreach (var change in changes.Where(change => tells && change.Kind == DeviceEventKind.Reconnected))
			{
				// What the process of a real profile says after its first frame with the device.
				await Task.Delay(_FirstFrame).ConfigureAwait(false);
				Reported?.Invoke(profileId, RunnerMessage.DeviceLine(new()
				{
					Kind = DeviceEventKind.Reconnected,
					Aliases = change.Aliases,
					Match = change.Match == DeviceMatchKind.Exact ? DeviceRebind.Exact : DeviceRebind.Product,
				}));
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProfileException or JsonException or TimeoutException)
		{
			// The list or the profile can't be read right now: what was known stays.
		}
	}

	public void Dispose()
	{
		if (_Source is not null)
		{
			_Source.Changed -= OnChanged;
		}
	}
}
