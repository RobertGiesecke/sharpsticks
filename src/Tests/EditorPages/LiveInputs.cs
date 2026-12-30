using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The app's live values of axes, as they are while a profile doesn't run and its inputs are only watched. A test says where each axis is.</summary>
internal sealed class LiveInputs(IProfileStore store) : IProfileTelemetry
{
	private sealed record Subscriber(string ProfileId, Action<string> Send, bool Controls);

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

	public void Subscribe(object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, bool controls = false)
	{
		_Subscribers[receiver] = new(profileId, send, controls);
		if (controls)
		{
			Send(_Subscribers[receiver], true);
		}
	}

	public void Unsubscribe(object receiver) => _Subscribers.Remove(receiver);

	private void Send(Subscriber to, bool isFull)
	{
		var devices = _Values.GroupBy(static entry => entry.Key.Device).Select(static device =>
			$$"""{ "device": "{{device.Key}}", "available": true, "axes": [{{string.Join(", ", device.Select(static entry =>
				string.Create(CultureInfo.InvariantCulture, $$"""{ "axis": "{{entry.Key.Axis.ToString().ToLowerInvariant()}}", "raw": {{(int)((entry.Value + 1.0) * 1000.0)}}, "rawMin": 0, "rawMax": 2000 }""")))}}], "buttons": [] }""");
		to.Send($$"""{ "type": "controls", "source": "watch", "revision": {{store.Revision(to.ProfileId)}}, "t": 0, "full": {{(isFull ? "true" : "false")}}, "devices": [{{string.Join(", ", devices)}}] }""");
	}
}
