using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The app's live values of axes, as they are while a profile doesn't run and its inputs are only watched. A test says where each axis is.</summary>
internal sealed class LiveInputs(IProfileStore store) : IProfileTelemetry
{
	private sealed record Subscriber(string ProfileId, TelemetrySink Send, bool Controls);

	private readonly Dictionary<object, Subscriber> _Subscribers = new(ReferenceEqualityComparer.Instance);
	private readonly SortedDictionary<(string Device, Axis Axis), double> _Values = [];

	/// <summary>Whether the page wants the values of the controls, and not only those of routes.</summary>
	public bool GivesControls => _Subscribers.Values.Any(static subscriber => subscriber.Controls);

	/// <summary>Moves an axis, from -1 to 1.</summary>
	public void Move(string device, Axis axis, double value)
	{
		_Values[(device, axis)] = value;
		foreach (var subscriber in _Subscribers.Values.Where(static subscriber => subscriber.Controls))
		{
			Send(subscriber, false);
		}
	}

	public void Subscribe(object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, TelemetrySink sendLive, bool controls = false, ImmutableArray<string> extensions = default)
	{
		_Subscribers[receiver] = new(profileId, sendLive, controls);
		if (controls)
		{
			Send(_Subscribers[receiver], true);
		}
	}

	public void Unsubscribe(object receiver) => _Subscribers.Remove(receiver);

	private void Send(Subscriber to, bool isFull)
	{
		var layout = new LiveLayout
		{
			Number = 1, Profile = to.ProfileId, Revision = store.Revision(to.ProfileId), IsWatch = true,
			Devices = [.._Values.Keys.GroupBy(static key => key.Device).Select(static device => new LiveDevice(device.Key, [..device.Select(static key => key.Axis)], [], []))],
		};
		to.Send.SendControls(layout, isFull, entry => new(true, (int)((_Values[(layout.Devices[entry.Group].Id, (Axis)entry.Number)] + 1.0) * 1000.0), 0, 2000));
	}
}
