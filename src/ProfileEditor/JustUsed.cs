using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Finds the controls that the user presses or moves in what the running profile reports of its devices, by the
/// same rules as the app's own listening (<see cref="ListenDetector"/>). That one sees every connected device
/// (<see cref="ListenClient"/>); this one needs no second look at the devices, is there at once, and is all there
/// is with an app that can't listen.
/// </summary>
public sealed class JustUsed
{
	private readonly ListenDetector _Detector = new(ListenMessages.Usual);

	// By reference: the value is a part of what makes two of these records equal.
	private readonly Dictionary<LiveControl, RuntimeControl> _Ids = new(ReferenceEqualityComparer.Instance);
	private readonly Dictionary<RuntimeControl, LiveControl> _Controls = [];
	private readonly List<string> _Groups = [];
	private readonly List<ListenCandidate> _Due = [];

	/// <summary>Looks at the controls once more.</summary>
	/// <param name="controls">Everything that is reported now.</param>
	/// <param name="now">Any clock that only goes forward.</param>
	/// <param name="pressed">Gets a button that went down or up, and how often it has done so.</param>
	/// <param name="moved">Gets an axis that was moved, and the share of its travel that it got away from where it was at first.</param>
	public void Update(IEnumerable<LiveControl> controls, TimeSpan now, Action<LiveControl, ListenCandidate> pressed, Action<LiveControl, double> moved)
	{
		if (_Detector.Round == 0)
		{
			_Detector.Restart(now);
		}

		foreach (var control in controls)
		{
			// Not mouse, keyboard, computed inputs and whole hats, and no device that can't be read.
			if (control is { Axis: null, IsSwitch: false } || control.Value is not { } value)
			{
				continue;
			}

			// A hat pushed to a diagonal presses the two beside it as well. What was used is the diagonal alone.
			if (control.Direction is not null)
			{
				value = control.IsPushedTo ? 1.0 : 0.0;
			}

			var isNew = !_Ids.TryGetValue(control, out var id);
			if (isNew)
			{
				var device = _Groups.IndexOf(control.Group);
				if (device < 0)
				{
					device = _Groups.Count;
					_Groups.Add(control.Group);
				}

				id = control.Axis is { } axis ? new(RuntimeControlKind.Axis, device, (int)axis)
					// Each direction of a hat is found by itself, like a button.
					: control is { Hat: { } hat, Direction: { } direction } ? ListenMessages.HatControl(device, hat, direction)
					: new(RuntimeControlKind.Button, device, control.Button!.Value);
				_Ids[control] = id;
				_Controls[id] = control;
			}

			if (control.Axis is not null)
			{
				_Detector.Axis(id, (value + 1.0) / 2.0, now);
			}
			else
			{
				// A switch that is on all the time is no press.
				if (isNew && value != 0.0)
				{
					_Detector.Held(id);
				}

				if (control.IsUnsure && value != 0.0)
				{
					_Detector.Unsure(id, now);
				}

				_Detector.Button(id, value != 0.0, now);
			}
		}

		_Due.Clear();
		_Detector.Collect(now, _Due);
		foreach (var candidate in _Due)
		{
			var control = _Controls[candidate.Control];
			if (candidate.Travel is { } travel)
			{
				moved(control, travel);
			}
			else
			{
				pressed(control, candidate);
			}
		}
	}

	/// <summary>Forgets what was found. What is held or away from its place now is where everything starts again.</summary>
	public void Clear(TimeSpan now)
	{
		_Detector.Restart(now);
		foreach (var (control, id) in _Ids)
		{
			if (control is { Button: not null, Value: not null and not 0.0 } or { IsPushedTo: true })
			{
				_Detector.Held(id);
			}
		}
	}
}
