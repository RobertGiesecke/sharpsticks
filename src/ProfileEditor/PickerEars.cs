using System.Diagnostics;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The answers to a question that the user gives on a device: what the running profile reports of its devices, and what the app hears
/// on all that are connected. Both find controls for one list.
/// </summary>
internal sealed class PickerEars : IDisposable
{
	private readonly PickerPage _Page;
	private readonly LiveValues _Values;
	private readonly TimeProvider _Clock;
	private readonly Action _Changed;
	private readonly JustUsed? _Used;
	private readonly ListenClient? _Client;
	private bool _IsDisposed;

	// The line of each control, made once: it stays the same as long as the question is open. Null if the control is no answer.
	private readonly Dictionary<LiveControl, PickerItem?> _UsedItems = new(ReferenceEqualityComparer.Instance);
	private readonly Dictionary<RuntimeControl, PickerItem?> _HeardItems = [];

	/// <param name="page">The question.</param>
	/// <param name="values">What is reported.</param>
	/// <param name="clock">The time.</param>
	/// <param name="focus">Where keys and clicks go, see <see cref="ModeDom.FocusOf"/>.</param>
	/// <param name="changed">Something may have changed. Then <see cref="Update"/> says it.</param>
	public PickerEars(PickerPage page, LiveValues values, TimeProvider clock, Func<PageFocus> focus, Action changed)
	{
		(_Page, _Values, _Clock, _Changed) = (page, values, clock, changed);
		Heard = new(clock);
		if (page.Listen is not null)
		{
			_Used = new();
			values.ControlsRead += changed;
			_ = LookAsync();
		}

		if (page.Hear is not null && !page.Hears.IsEmpty)
		{
			_Client = new(values.Host, focus, clock) { Before = new(values) };
			_Client.Changed += changed;
			_Client.Start(page.Hears);
		}
	}

	public HeardList<PickerItem> Heard { get; }

	public bool IsListening => _Used is not null && _Values.Controls.DeviceIds.Any() || _Client is { State: ListenState.Listening };

	/// <summary>The devices can't be listened to, and why, if that is known.</summary>
	public (bool HasFailed, string? Why) Failure => _Client is { State: ListenState.Failed } client ? (true, client.Failure) : default;

	/// <summary>The app listens, and not only the running profile.</summary>
	public bool AsksApp => _Client is not null;

	/// <returns>Whether a control was used.</returns>
	public bool Update()
	{
		var hasChanged = false;
		if (_Used is not null && _Page.Listen is { } find)
		{
			_Used.Update(_Values.Controls.All, Stopwatch.GetElapsedTime(0),
				(control, did) => hasChanged |= Line(control) is { } item && Heard.Press(Key(item), did.Presses, () => item, did.Held, did.Unsure),
				(control, amount) => hasChanged |= Line(control) is { } item && Heard.Move(Key(item), amount, () => item));

			PickerItem? Line(LiveControl control) => _UsedItems.TryGetValue(control, out var known) ? known : _UsedItems[control] = find(_Values.Controls, control);
		}

		if (_Client is { Devices: { } devices } && _Page.Hear is { } hear)
		{
			foreach (var heard in _Client.Heard)
			{
				if (!_HeardItems.TryGetValue(heard.Control, out var item))
				{
					_HeardItems[heard.Control] = item = hear(devices, heard);
				}

				if (item is not null)
				{
					hasChanged |= heard.IsButton
						? Heard.Press(Key(item), heard.Candidate.Presses, () => item, heard.Candidate.Held, heard.Candidate.Unsure)
						: Heard.Move(Key(item), heard.Candidate.Travel ?? 0.0, () => item);
				}
			}
		}

		return hasChanged;
	}

	/// <summary>Forgets what reacted, and listens anew.</summary>
	public void Clear()
	{
		Heard.Clear();
		_UsedItems.Clear();
		_HeardItems.Clear();
		_Used?.Clear(Stopwatch.GetElapsedTime(0));
		_Client?.Clear();
	}

	/// <summary>The rules count time: an axis has to stay away from its place for a moment. The devices only report what changes.</summary>
	private async Task LookAsync()
	{
		while (!_IsDisposed)
		{
			await Task.Delay(ListenDetector.UpdatePause, _Clock);
			if (!_IsDisposed)
			{
				_Changed();
			}
		}
	}

	// The same for the same control, whoever has found it.
	private static string Key(PickerItem item) => item.Live is var (group, line) ? LiveControl.KeyOf(group, line.Origin) : $"\0{item.Outside}\n{item.Text}";

	public void Dispose()
	{
		if (_IsDisposed)
		{
			return;
		}

		_IsDisposed = true;
		if (_Used is not null)
		{
			_Values.ControlsRead -= _Changed;
		}

		if (_Client is not null)
		{
			_Client.Changed -= _Changed;
			_Client.Dispose();
		}
	}
}
