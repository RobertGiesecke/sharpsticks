using System.Collections.Immutable;
using System.Globalization;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>The output devices that the running profile and the paused ones hold, and which ones the driver may be asked about meanwhile.</summary>
internal sealed class RunningOutputs : IDisposable
{
	/// <summary>
	/// So long after a profile was started or has ended, the driver isn't asked at all. It is longer than a start may take,
	/// and one that restarts after an Apply is gone for a moment and has to find its devices free.
	/// </summary>
	public static readonly TimeSpan Pause = TimeSpan.FromSeconds(20);

	private readonly ProfileSupervisor _Supervisor;
	private readonly TimeProvider _Clock;

	/// <summary>Null if a profile has a process and nobody can say what it holds.</summary>
	private volatile ImmutableHashSet<uint>? _Slots = [];

	/// <summary>Null before the first change.</summary>
	private long? _ChangedAt;

	private readonly Lock _Gate = new();

	public RunningOutputs(ProfileSupervisor supervisor, TimeProvider? clock = null)
	{
		_Supervisor = supervisor;
		_Clock = clock ?? TimeProvider.System;
		supervisor.Changed += OnChanged;
	}

	/// <summary>Empty if no profile runs or is paused.</summary>
	public ImmutableHashSet<uint> Slots => _Slots ?? [];

	/// <summary>
	/// The devices that the driver isn't asked about, because the running profile holds them. Null: it isn't asked about any,
	/// because a profile starts or stops, or because nobody knows what the running one holds.
	/// </summary>
	public ImmutableHashSet<uint>? NotToAsk
	{
		get
		{
			lock (_Gate)
			{
				return _ChangedAt is { } at && _Clock.GetElapsedTime(at) <= Pause ? null : _Slots;
			}
		}
	}

	private void OnChanged()
	{
		lock (_Gate)
		{
			_ChangedAt = _Clock.GetTimestamp();
			try
			{
				_Slots = [.._Supervisor.Open.SelectMany(static entry => LoadedProfile.Load(entry.Path).Document.Outputs?.Values.Select(static output => output.DeviceId) ?? [])];
			}
			catch (ProfileException)
			{
				// The file was changed since it started. Its devices then count as unknown.
				_Slots = null;
			}
		}
	}

	public void Dispose() => _Supervisor.Changed -= OnChanged;
}

/// <summary>How <c>sharpsticks devices</c> is told which output devices to ask the driver about.</summary>
internal static class DeviceArguments
{
	public const string Verb = "devices";

	/// <summary>Also asks the vJoy driver which devices are in use, but not about those whose numbers follow: "1,3".</summary>
	public const string StatusOption = "--output-status";

	/// <param name="notToAsk">See <see cref="RunningOutputs.NotToAsk"/>.</param>
	public static string[] Of(ImmutableHashSet<uint>? notToAsk) => notToAsk switch
	{
		null => [Verb],
		{ IsEmpty: true } => [Verb, StatusOption],
		_ => [Verb, StatusOption, string.Join(',', notToAsk.Order().Select(static id => id.ToString(CultureInfo.InvariantCulture)))],
	};

	/// <returns>Null if the text is something else. Then nothing may be asked.</returns>
	public static ImmutableHashSet<uint>? ReadNotToAsk(string text)
	{
		var ids = ImmutableHashSet.CreateBuilder<uint>();
		foreach (var part in text.Split(','))
		{
			if (!uint.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
			{
				return null;
			}

			ids.Add(id);
		}

		return ids.ToImmutable();
	}
}
