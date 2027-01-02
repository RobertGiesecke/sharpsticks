using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the pickers hear, without devices. The devices are those of <see cref="EditorProfiles.Connected"/>, in their order.</summary>
internal sealed class MadeUpListener : IInputListener
{
	private readonly Dictionary<RuntimeControl, ListenCandidate> _Found = [];
	private Action<string>? _Send;
	private ImmutableArray<RuntimeControlKind> _Accept = [];
	private int _Round;

	public bool IsListening => _Send is not null;

	public void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null)
	{
		(_Send, _Accept) = (send, accept);
		Begin();
	}

	public bool Restart(object receiver)
	{
		if (IsListening)
		{
			Begin();
		}

		return IsListening;
	}

	public bool Stop(object receiver)
	{
		var listened = IsListening;
		_Send = null;
		return listened;
	}

	public void Press(int device, int button, bool isHeld = true) =>
		Tell(new(RuntimeControlKind.Button, device, button), found => found with { Held = isHeld, Presses = isHeld ? found.Presses + 1 : found.Presses });

	/// <param name="atMs">When it happens, by the clock of the app.</param>
	public void Key(Key key, bool isHeld, double atMs) => Tell(new(RuntimeControlKind.Key, 0, key.Code & 0xFFFF), found => isHeld
		? found with { Held = true, Presses = found.Presses + 1, At = TimeSpan.FromMilliseconds(atMs) }
		: found with { Held = false, ReleasedAt = TimeSpan.FromMilliseconds(atMs) });

	/// <summary>It is on in the first report of the device.</summary>
	public void WasOn(int device, int button) => Tell(new(RuntimeControlKind.Button, device, button), static found => found with { Held = true, Unsure = true });

	/// <param name="travel">The share of its way that it went.</param>
	public void Move(int device, Axis axis, double travel) => Tell(new(RuntimeControlKind.Axis, device, (int)axis), found => found with { Travel = travel });

	/// <param name="hat">From 1.</param>
	public void Push(int device, int hat, HatDirection direction) => Tell(ListenMessages.HatControl(device, hat, direction), static found => found with { Held = true, Presses = found.Presses + 1 });

	/// <param name="counts">How far it went since the start.</param>
	public void MoveMouse(MouseAxis axis, int counts) => Tell(new(RuntimeControlKind.MouseAxis, 0, (int)axis), found => found with { Counts = counts });

	private void Begin()
	{
		_Found.Clear();
		_Send!(ListenMessages.Listening(++_Round, "windows", Connected.Devices!.Value));
	}

	private void Tell(RuntimeControl control, Func<ListenCandidate, ListenCandidate> change)
	{
		if (_Send is null || !_Accept.Contains(control.Kind))
		{
			return;
		}

		var found = _Found[control] = change(_Found.GetValueOrDefault(control, new(_Round, _Found.Count + 1, control)));
		_Send(ListenMessages.Candidate(found, control.Kind is RuntimeControlKind.MouseAxis or RuntimeControlKind.Key ? null : Connected.Devices!.Value[control.DeviceId]));
	}
}
