using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What becomes of the keys and buttons that somebody presses while a macro is recorded. The clock and the presses are made up.</summary>
public sealed class MacroRecordingTests
{
	private static readonly Key A = NamedKey.A, B = NamedKey.B;
	private readonly MacroRecording _Recording = new();
	private readonly Dictionary<RuntimeControl, ListenCandidate> _Found = [];

	private static RuntimeControl OfKey(Key key) => new(RuntimeControlKind.Key, 0, key.Code & 0xFFFF);
	private static RuntimeControl OfMouse(NamedMouseButton button) => new(RuntimeControlKind.MouseButton, 0, (int)button);
	private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

	private void Down(RuntimeControl control, double at, bool isInPage = true) =>
		Take(control, found => found with { Presses = found.Presses + 1, Held = true, At = Ms(at) }, at, isInPage);

	private void Up(RuntimeControl control, double at, bool isInPage = true) => Take(control, found => found with { Held = false, ReleasedAt = Ms(at) }, at, isInPage);

	private void Take(RuntimeControl control, Func<ListenCandidate, ListenCandidate> change, double at, bool isInPage = true)
	{
		var found = _Found[control] = change(_Found.GetValueOrDefault(control, new(1, _Found.Count + 1, control)));
		_Recording.Take(found, control.Kind == RuntimeControlKind.Button ? EditorPages.EditorProfiles.Connected.Devices!.Value[0] : null, isInPage, Ms(at));
	}

	private string Steps(bool withTimes) => string.Join(" ", _Recording.Steps(static (control, _) => control.Kind switch
	{
		RuntimeControlKind.Key => new KeyTargetDto { Key = Key.FromKeyboard(control.Number) },
		RuntimeControlKind.MouseButton => new MouseButtonTargetDto { Button = (OutputMouseButton)control.Number },
		// Button 30 of the stick sends A.
		RuntimeControlKind.Button when control.Number == 30 => new KeyTargetDto { Key = A },
		_ => null,
	}, withTimes).Select(static step => step switch
	{
		PressKeyDto key => "+" + (key.Key == A ? "a" : key.Key == B ? "b" : "?"),
		ReleaseKeyDto key => "-" + (key.Key == A ? "a" : key.Key == B ? "b" : "?"),
		PressMouseButtonDto mouse => "+" + mouse.Button,
		ReleaseMouseButtonDto mouse => "-" + mouse.Button,
		WaitDto wait => $"{wait.DurationMs}",
		WaitHeldDto => "held",
		_ => "?",
	}));

	[Fact]
	public void WithTheTimes_ItWaitsAsLongAsTheUserDid()
	{
		Down(OfKey(A), 1000);
		Down(OfKey(B), 1120);
		Up(OfKey(A), 1200);
		Up(OfKey(B), 1250);
		Assert.Equal("+a 120 +b 80 -a 50 -b", Steps(withTimes: true));
	}

	[Fact]
	public void WithoutThem_OnlyTheOrderCounts_AndEveryKeyIsHeldLongEnough()
	{
		Down(OfKey(A), 1000);
		Up(OfKey(A), 1200);
		Down(OfKey(A), 1500);
		Up(OfKey(A), 1600);
		Down(OfKey(B), 1700);
		Down(OfKey(A), 1800);
		Up(OfKey(A), 1900);
		Up(OfKey(B), 2000);
		Assert.Equal("+a held -a held +a held -a +b held +a held -a -b", Steps(withTimes: false));
	}

	/// <summary>The two that are pressed together stay together: press Shift, tap A, release Shift.</summary>
	[Fact]
	public void AKeyWhileShiftIsHeld_IsATap_WithShiftAroundIt()
	{
		Down(OfKey(NamedKey.LeftShift), 1000);
		Down(OfKey(A), 1100);
		Up(OfKey(A), 1180);
		Up(OfKey(NamedKey.LeftShift), 1300);
		Assert.Equal("+? +a held -a -?", Steps(withTimes: false));
		Assert.Equal("+? 100 +a 80 -a 120 -?", Steps(withTimes: true));
	}

	/// <summary>While the profile runs, the app hears the button and the key that it sends, in any order.</summary>
	[Theory]
	[InlineData(1000, 1200, 1006, 1206)]
	[InlineData(1000, 1200, 998, 1197)]
	[InlineData(1000, 1010, 1014, 1030)]
	[InlineData(1020, 1030, 1000, 1015)]
	public void AButtonAndTheKeyThatItSends_AreOnePress(double down, double up, double keyDown, double keyUp)
	{
		var button = new RuntimeControl(RuntimeControlKind.Button, 0, 30);
		Down(button, down);
		Down(OfKey(A), keyDown);
		Up(button, up);
		Up(OfKey(A), keyUp);
		// Somebody presses the key too, soon after that.
		Down(OfKey(A), 1290);
		Up(OfKey(A), 1310);
		Assert.Equal("+a held -a held +a held -a", Steps(withTimes: false));
	}

	[Fact]
	public void WhatIsStillHeldAtTheEnd_IsLetGo()
	{
		Down(OfKey(A), 1000);
		Assert.Equal("+a -a", Steps(withTimes: true).Replace("held ", "", StringComparison.Ordinal));
	}

	[Fact]
	public void APressAndItsRelease_CanComeInOneMessage()
	{
		Take(OfKey(A), found => found with { Presses = 1, At = Ms(1000), ReleasedAt = Ms(1030) }, 1050);
		Assert.Equal("+a 30 -a", Steps(withTimes: true));
	}

	[Fact]
	public void WhatWasOnAtTheStart_IsNoPress()
	{
		Take(OfKey(A), found => found with { Held = true, Unsure = true }, 900);
		Take(OfKey(A), found => found with { Held = false, Unsure = false, Presses = 1, ReleasedAt = Ms(1000) }, 1000);
		Down(OfKey(B), 1100);
		Assert.StartsWith("+b", Steps(withTimes: true), StringComparison.Ordinal);
	}

	[Fact]
	public void AClick_BelongsToThePage_WhileThatHasTheFocus()
	{
		Down(OfMouse(NamedMouseButton.Left), 1000);
		Up(OfMouse(NamedMouseButton.Left), 1050);
		Down(OfMouse(NamedMouseButton.Right), 1100);
		Up(OfMouse(NamedMouseButton.Right), 1150);
		Down(OfMouse(NamedMouseButton.Right), 1900, isInPage: false);
		Up(OfMouse(NamedMouseButton.Right), 1950, isInPage: false);
		Down(OfMouse(NamedMouseButton.Left), 2000, isInPage: false);
		Up(OfMouse(NamedMouseButton.Left), 2050, isInPage: false);
		Assert.Equal("+Right held -Right +Left held -Left", Steps(withTimes: false));
	}

	[Fact]
	public void TheWayToAnotherWindow_IsNoStep()
	{
		Down(OfKey(A), 500);
		Up(OfKey(A), 550);
		Down(OfKey(NamedKey.LeftAlt), 1000);
		Down(OfKey(NamedKey.Tab), 1050);
		_Recording.OnFocusChanged(Ms(1100));
		Up(OfKey(NamedKey.Tab), 1120);
		Up(OfKey(NamedKey.LeftAlt), 1150);
		Assert.Equal("+a held -a", Steps(withTimes: false));
	}

	[Fact]
	public void HoldingEscapeForASecond_EndsIt_AndAShortOneIsAStep()
	{
		Down(OfKey(NamedKey.Escape), 1000);
		Up(OfKey(NamedKey.Escape), 1100);
		Assert.False(_Recording.IsEnded(Ms(3000)));
		Assert.Equal("+? held -?", Steps(withTimes: false));
		Down(OfKey(NamedKey.Escape), 4000);
		Assert.False(_Recording.IsEnded(Ms(4990)));
		Assert.True(_Recording.IsEnded(Ms(5000)));
		Assert.Equal("+? held -?", Steps(withTimes: false));
	}

	[Fact]
	public void ThereIsAnEndToWhatItTakes()
	{
		for (var press = 0; press < MacroRecording.MaxPresses + 10; press++)
		{
			Down(OfKey(A), press * 100);
			Up(OfKey(A), press * 100 + 50);
		}

		Assert.True(_Recording.IsFull);
		Assert.Equal(MacroRecording.MaxPresses, _Recording.Presses);
	}
}
