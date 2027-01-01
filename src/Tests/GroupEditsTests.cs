using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Making and changing the grouped inputs of a device, and filling their parts by pressing.</summary>
public sealed class GroupEditsTests
{
	private static readonly DeviceInput Hat1Up = DeviceInput.OfHat(1, HatDirection.Up);

	private static ProfileDocument Document(DeviceDto? device = null) => new()
	{
		FormatVersion = 1, Id = "p-1", Name = "Test", Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("stick", device ?? new() { Name = "Right stick" }),
	};

	private static DeviceDto Of(ProfileDocument document) => document.Devices!["stick"];
	private static DeviceInput Button(int number) => DeviceInput.OfButton(number);

	private static ProfileDocument New(ProfileDocument document, DeviceGroupKind kind, params (string Part, DeviceInput Input)[] parts)
	{
		var id = GroupEdits.NewId(Of(document), kind);
		document = GroupEdits.Add(document, "stick", id, kind);
		return parts.Aggregate(document, (now, part) => GroupEdits.Fill(now, "stick", id, part.Part, part.Input));
	}

	private static string Parts(ProfileDocument document, string id) =>
		string.Join(", ", GroupParts.InOrder(Of(document).Groups![id]).Select(static part => $"{part.Kind.Key}: {string.Join(" and ", part.Part.Inputs.Select(InputNames.Word))}"));

	[Fact]
	public void ANewGroup_HasANameAndNoParts()
	{
		var document = New(New(Document(), DeviceGroupKind.Hat), DeviceGroupKind.Hat);
		Assert.Equal(["hat1", "hat2"], Of(document).Groups!.Keys);
		Assert.Equal(("Hat 1", "Hat 2"), (Of(document).Groups!["hat1"].Name, Of(document).Groups!["hat2"].Name));
		Assert.Equal("trigger", GroupEdits.NewId(Of(document), DeviceGroupKind.Stages));

		// Nothing to change is no change.
		Assert.Same(document, GroupEdits.Add(document, "gone", "x", DeviceGroupKind.Hat));
		Assert.Same(document, GroupEdits.Fill(document, "stick", "gone", "up", Button(1)));
		Assert.Same(document, GroupEdits.Remove(document, "stick", "gone"));
	}

	[Fact]
	public void AnInput_LeavesThePartItWas()
	{
		var document = New(Document(), DeviceGroupKind.Stages, ("1", Button(1)), ("2", Button(2)));
		document = New(document, DeviceGroupKind.Wheel, ("up", Button(13)), ("press", Button(1)));
		Assert.Equal(("2: Button 2", "up: Button 13, press: Button 1"), (Parts(document, "trigger"), Parts(document, "wheel")));

		// From one part of a group to another, and out of it.
		document = GroupEdits.Fill(document, "stick", "wheel", "down", Button(13));
		Assert.Equal("down: Button 13, press: Button 1", Parts(document, "wheel"));
		document = GroupEdits.Clear(document, "stick", "wheel", "press");
		Assert.Equal("down: Button 13", Parts(document, "wheel"));
		Assert.Null(Of(GroupEdits.Clear(document, "stick", "wheel", "down")).Groups!["wheel"].Parts);
	}

	[Fact]
	public void OneOfTwoInputsOfAPart_CanLeaveAlone()
	{
		var document = GroupEdits.Fill(New(Document(), DeviceGroupKind.Hat), "stick", "hat1", "up", Button(16), Hat1Up);
		Assert.Equal("up: Button 16 and Hat 1 up", Parts(document, "hat1"));

		document = New(document, DeviceGroupKind.Switch, ("up", Button(16)));
		Assert.Equal(("up: Hat 1 up", "up: Button 16"), (Parts(document, "hat1"), Parts(document, "switch")));
		Assert.Null(Of(document).Groups!["hat1"].Name);
	}

	[Fact]
	public void AReportedHat_HasTheName()
	{
		var device = new DeviceDto { Name = "Right stick", Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add("windows", new() { ProductName = "Stick", HatCount = 1 }) };

		// Its number was only the next free one.
		var document = New(Document(device), DeviceGroupKind.Hat, ("right", Button(12)));
		Assert.Equal("Hat 2", InputNames.OfGroup(Of(document), "hat2"));
		document = GroupEdits.Fill(document, "stick", "hat2", "up", Button(11), Hat1Up);
		Assert.Equal(("Hat 1", null), (InputNames.OfGroup(Of(document), "hat2"), Of(document).Groups!["hat2"].Name));
		Assert.Null(Of(document).Hats);

		// A name of the user's goes along, and is there only once.
		var named = GroupEdits.Rename(New(Document(device), DeviceGroupKind.Hat, ("right", Button(12))), "stick", "hat2", " Trim ");
		Assert.Equal("Trim", Of(named).Groups!["hat2"].Name);
		named = GroupEdits.Fill(named, "stick", "hat2", "up", Hat1Up);
		Assert.Equal((null, "Trim"), (Of(named).Groups!["hat2"].Name, Of(named).Hats!["1"].Name));
		named = GroupEdits.Rename(named, "stick", "hat2", "Look");
		Assert.Equal((null, "Look"), (Of(named).Groups!["hat2"].Name, Of(named).Hats!["1"].Name));
		Assert.Null(Of(GroupEdits.Rename(named, "stick", "hat2", "")).Hats);

		// Without the hat it needs one of its own again.
		Assert.Equal("Hat 2", Of(GroupEdits.Clear(document, "stick", "hat2", "up")).Groups!["hat2"].Name);
	}

	[Fact]
	public void NamesOfTheHat_AreNotLost()
	{
		var hats = ImmutableSortedDictionary<string, HatDto>.Empty.Add("1", new()
		{
			Name = "Look", Directions = ImmutableSortedDictionary<string, NamedControlDto>.Empty.Add("up", new() { Name = "Look up" }),
		});
		var document = GroupEdits.Rename(New(Document(new() { Name = "Right stick", Hats = hats }), DeviceGroupKind.Hat), "stick", "hat2", "Trim");
		document = GroupEdits.Fill(document, "stick", "hat2", "up", Hat1Up);
		Assert.Equal("Look", InputNames.OfGroup(Of(document), "hat2"));

		document = GroupEdits.Rename(document, "stick", "hat2", null);
		Assert.Equal(("Hat 1", "Look up"), (InputNames.OfGroup(Of(document), "hat2"), InputNames.Name(Of(document), Hat1Up)));
	}

	[Fact]
	public void AGroupWithoutAName_IsCalledAsIfItWasNew()
	{
		var document = New(New(Document(), DeviceGroupKind.Wheel), DeviceGroupKind.Wheel);
		document = GroupEdits.Rename(document, "stick", "wheel", "Zoom");
		Assert.Equal("Zoom", Of(document).Groups!["wheel"].Name);
		Assert.Equal("Wheel", Of(GroupEdits.Rename(document, "stick", "wheel", " ")).Groups!["wheel"].Name);
	}

	[Fact]
	public void ShowAs_IsOnlyWrittenIfItIsNotAsUsual()
	{
		var document = GroupEdits.SetShowAs(New(Document(), DeviceGroupKind.Wheel), "stick", "wheel", GroupShownAs.Input);
		Assert.Equal(GroupShownAs.Input, Of(document).Groups!["wheel"].ShowAs);
		Assert.Null(Of(GroupEdits.SetShowAs(document, "stick", "wheel", GroupShownAs.Part)).Groups!["wheel"].ShowAs);
	}

	[Fact]
	public void RemovingAGroup_LeavesTheRest()
	{
		var before = Document(new() { Name = "Right stick", Buttons = ImmutableSortedDictionary<string, NamedControlDto>.Empty.Add("1", new() { Name = "Fire" }) });
		var document = New(before, DeviceGroupKind.Stages, ("1", Button(1)));
		Assert.Equal(ProfileJson.Write(before), ProfileJson.Write(GroupEdits.Remove(document, "stick", "trigger")));

		// A zone of the whole control stands for nothing then.
		var zones = new PictureZone { Id = "z1", X = 0.1, Y = 0.1, Width = 0.1, Height = 0.1, Group = "trigger" };
		var picture = new DevicePicture { Id = "p1", File = new string('a', 64) + ".webp", Zones = [zones, zones with { Id = "z2", Group = null, Button = 1 }] };
		document = document with { Devices = document.Devices!.SetItem("stick", DevicePictures.With(Of(document), [picture])) };
		Assert.Equal([false, true], Assert.Single(DevicePictures.Of(Of(GroupEdits.Remove(document, "stick", "trigger")))).Zones.Select(static zone => zone.IsAssigned));
	}

	[Fact]
	public void Parts_AreListedAndAskedForInOrder()
	{
		var hat = Of(New(Document(), DeviceGroupKind.Hat, ("right", Button(2)))).Groups!["hat1"];
		Assert.Equal(["up", "right", "down", "left", "press"], GroupEdits.Listed(hat).Select(static part => part.Key));
		Assert.Contains("upLeft", GroupEdits.Listed(hat, "upLeft").Select(static part => part.Key));
		Assert.Equal(["upRight", "downRight", "downLeft"], GroupEdits.Extra(hat, "upLeft").Select(static part => part.Key));
		Assert.Equal(("up", "down", "press"), (GroupEdits.Next(hat, null), GroupEdits.Next(hat, "up"), GroupEdits.Next(hat, "left")));
		Assert.Null(GroupEdits.Next(hat, "press"));
		Assert.Null(GroupEdits.Next(hat, "upLeft"));

		var stages = Of(New(Document(), DeviceGroupKind.Stages, ("1", Button(1)), ("3", Button(3)))).Groups!["trigger"];
		Assert.Equal(["1", "2", "3"], GroupEdits.Listed(stages).Select(static part => part.Key));
		Assert.Equal("4", Assert.Single(GroupEdits.Extra(stages)).Key);
		Assert.Empty(GroupEdits.Extra(Of(New(Document(), DeviceGroupKind.Wheel)).Groups!["wheel"]));
	}


	// ---- Asking ----

	/// <summary>A group whose parts are filled as the page does it.</summary>
	private sealed class Filling
	{
		private readonly GroupAsking _Asking = new();
		private readonly Dictionary<RuntimeControl, ListenCandidate> _Heard = [];
		private readonly string _Id;

		public Filling(ProfileDocument document, DeviceGroupKind kind)
		{
			_Id = GroupEdits.NewId(Of(document), kind);
			Document = GroupEdits.Add(document, "stick", _Id, kind);
			_Asking.Ask(GroupEdits.Next(Of(Document).Groups![_Id], null));
		}

		public ProfileDocument Document { get; private set; }
		public string? Part => _Asking.Part;
		public string? Refusal => _Asking.Refusal;
		public bool IsStuck => _Asking.IsStuck;
		public string Now => Parts(Document, _Id);

		public Filling Skip()
		{
			_Asking.Ask(GroupEdits.Next(Of(Document).Groups![_Id], Part));
			return this;
		}

		public Filling Ask(string part)
		{
			_Asking.Ask(part);
			return this;
		}

		public Filling Press(int button, double at) => Hear(new(RuntimeControlKind.Button, 0, button), at, static known => known with { Presses = known.Presses + 1, Held = true });
		public Filling WasOn(int button, double at) => Hear(new(RuntimeControlKind.Button, 0, button), at, static known => known with { Held = true, Unsure = true });
		public Filling Release(int button, double at) => Hear(new(RuntimeControlKind.Button, 0, button), at, static known => known with { Held = false });
		public Filling Push(HatDirection direction, double at) => Hear(new(RuntimeControlKind.Hat, 0, 8 + (int)direction), at, static known => known with { Presses = known.Presses + 1, Held = true });
		public Filling LetGo(HatDirection direction, double at) => Hear(new(RuntimeControlKind.Hat, 0, 8 + (int)direction), at, static known => known with { Held = false });
		public Filling Move(Axis axis, double travel, double at) => MoveTogether(at, (axis, travel));

		/// <summary>Each of them is reported by itself, and the page decides after the last.</summary>
		public Filling MoveTogether(double at, params ReadOnlySpan<(Axis Axis, double Travel)> moves)
		{
			foreach (var (axis, travel) in moves)
			{
				Hear(new(RuntimeControlKind.Axis, 0, (int)axis), at, known => known with { Travel = travel });
			}

			Take(_Asking.Decide(Of(Document), _Id));
			return this;
		}

		private Filling Hear(RuntimeControl control, double at, Func<ListenCandidate, ListenCandidate> change)
		{
			var candidate = _Heard[control] = change(_Heard.TryGetValue(control, out var known) ? known : new(1, _Heard.Count + 1, control)) with { At = TimeSpan.FromMilliseconds(at) };
			Take(_Asking.Hear(Of(Document), _Id, candidate));
			return this;
		}

		private void Take(GroupAnswer? answer)
		{
			if (answer is not null)
			{
				Document = GroupEdits.Fill(Document, "stick", _Id, answer.Part, answer.Inputs);
				if (!answer.Joins)
				{
					_Asking.Ask(GroupEdits.Next(Of(Document).Groups![_Id], answer.Part));
				}
			}
		}
	}

	[Fact]
	public void EachPress_FillsTheNextPart()
	{
		var hat = new Filling(Document(), DeviceGroupKind.Hat).Press(16, 1000).Release(16, 1100).Press(18, 2000).Skip().Press(19, 3000);
		Assert.Equal(("up: Button 16, right: Button 18, left: Button 19", "press"), (hat.Now, hat.Part));

		hat.Press(22, 4000).Press(23, 5000);
		Assert.Equal(("up: Button 16, right: Button 18, left: Button 19, press: Button 22", null), (hat.Now, hat.Part));
	}

	[Theory]
	[InlineData(0, true)]
	[InlineData(150, true)]
	[InlineData(-150, true)]
	[InlineData(1001, false)]
	public void AButtonAndAHat_AreOnePart_IfTheyComeTogether(double later, bool isOne)
	{
		var buttonFirst = new Filling(Document(), DeviceGroupKind.Hat).Press(16, 1000).Release(16, 1000).Push(HatDirection.Up, 1000 + later);
		Assert.Equal((isOne ? "up: Button 16 and Hat 1 up" : "up: Button 16, right: Hat 1 up", isOne ? "right" : "down"), (buttonFirst.Now, buttonFirst.Part));

		var hatFirst = new Filling(Document(), DeviceGroupKind.Hat).Push(HatDirection.Up, 1000).LetGo(HatDirection.Up, 1000).Press(16, 1000 + later);
		Assert.Equal(isOne ? "up: Button 16 and Hat 1 up" : "up: Hat 1 up, right: Button 16", hatFirst.Now);
	}

	[Fact]
	public void ADirectionThatComesMuchLater_IsPartOfTheOneWithItsName_AndOtherwiseTheNextAnswer()
	{
		var hat = new Filling(Document(), DeviceGroupKind.Hat).Press(16, 1000).Release(16, 1050).Push(HatDirection.Up, 1700).LetGo(HatDirection.Up, 1900);
		Assert.Equal(("up: Button 16 and Hat 1 up", "right"), (hat.Now, hat.Part));

		hat.Push(HatDirection.Right, 2300).LetGo(HatDirection.Right, 2400).Press(17, 2600);
		Assert.Equal(("up: Button 16 and Hat 1 up, right: Hat 1 right, down: Button 17", "left"), (hat.Now, hat.Part));
	}

	[Fact]
	public void AButtonThatBlinksWhileTheHatIsHeld_IsPartOfIt_WheneverItBegins()
	{
		var hat = new Filling(Document(), DeviceGroupKind.Hat).Push(HatDirection.Up, 1000).Press(16, 2500).Release(16, 2600).Press(16, 2700).Release(16, 2800);
		Assert.Equal(("up: Button 16 and Hat 1 up", "right"), (hat.Now, hat.Part));

		// The other way round, with the hat after several blinks.
		hat.Press(17, 5000).Release(17, 5100).Press(17, 5200).Release(17, 5300).Press(17, 5400).Push(HatDirection.Right, 5450);
		Assert.Equal(("up: Button 16 and Hat 1 up, right: Button 17 and Hat 1 right", "down"), (hat.Now, hat.Part));
	}

	[Fact]
	public void ASwitch_IsNeverFilledByItself_AndNoPartByAButtonThatMayHaveBeenOn()
	{
		var two = new Filling(Document(), DeviceGroupKind.Switch).Press(26, 1000).Release(26, 1500).Press(27, 1500);
		Assert.Equal((string.Empty, "up", null), (two.Now, two.Part, two.Refusal));

		// It is a press once it was let go.
		var wheel = new Filling(Document(), DeviceGroupKind.Wheel).WasOn(5, 1000);
		Assert.Equal((string.Empty, "up"), (wheel.Now, wheel.Part));
		Assert.Equal("up: Button 5", wheel.Press(5, 2000).Now);
	}

	[Fact]
	public void ATriggerPulledThrough_FillsBothStages()
	{
		var trigger = new Filling(Document(), DeviceGroupKind.Stages).Press(1, 1000).Press(2, 1020);
		Assert.Equal(("1: Button 1, 2: Button 2", null), (trigger.Now, trigger.Part));

		// Pulled again for a third stage: those before it are held on the way there.
		trigger.Ask("3").Release(2, 1500).Release(1, 1500).Press(1, 2000).Press(2, 2050);
		Assert.Equal(("3", null), (trigger.Part, trigger.Refusal));
		Assert.Equal("1: Button 1, 2: Button 2, 3: Button 3", trigger.Press(3, 2100).Now);
	}

	[Fact]
	public void AnInputOfAnotherGroup_IsRefused()
	{
		var document = New(Document(), DeviceGroupKind.Stages, ("1", Button(1)));
		var wheel = new Filling(document, DeviceGroupKind.Wheel).Press(1, 1000);
		Assert.Equal(("Button 1 is Trigger stage 1. Press another", "up", string.Empty), (wheel.Refusal, wheel.Part, wheel.Now));
		wheel.Press(13, 2000);
		Assert.Equal((null, "down", "up: Button 13"), (wheel.Refusal, wheel.Part, wheel.Now));
		Assert.Equal("1: Button 1", Parts(wheel.Document, "trigger"));
	}

	[Fact]
	public void TheOtherInputOfAPush_FillsNothing_IfItIsInAnotherGroup()
	{
		var document = New(Document(), DeviceGroupKind.Hat, ("up", Hat1Up));
		var wheel = new Filling(document, DeviceGroupKind.Wheel).Press(16, 1000).Push(HatDirection.Up, 1010);
		Assert.Equal((null, "down", "up: Button 16"), (wheel.Refusal, wheel.Part, wheel.Now));
	}

	[Fact]
	public void AStick_IsMovedFarEnough_ThenPressed()
	{
		var stick = new Filling(Document(), DeviceGroupKind.Thumbstick).Press(6, 500).Move(Axis.Rx, 0.2, 1000).Move(Axis.Ry, 0.1, 1010);
		Assert.Equal(("x", string.Empty), (stick.Part, stick.Now));

		// Going back moves the first one again.
		stick.Move(Axis.Rx, 0.5, 1100).Move(Axis.Rx, 0.9, 1200).Move(Axis.Ry, 0.6, 2000).Skip().Release(6, 2100).Press(6, 3000);
		Assert.Equal((null, "x: Rx, y: Ry, press: Button 6"), (stick.Part, stick.Now));
	}

	[Fact]
	public void AStickMovedDiagonally_WaitsForTheAxisThatGoesClearlyFarther()
	{
		var stick = new Filling(Document(), DeviceGroupKind.Thumbstick).Move(Axis.Y, 0.25, 1000).Move(Axis.X, 0.3, 1010).Move(Axis.Z, 0.1, 1020).Move(Axis.Y, 0.3, 1050).Move(Axis.X, 0.41, 1060);
		Assert.Equal(("x", string.Empty, null, false), (stick.Part, stick.Now, stick.Refusal, stick.IsStuck));

		// A stick that rests in the middle gets no farther than this, and Y has gone too far for X to be clear.
		stick.Move(Axis.Y, 0.45, 1070).Move(Axis.X, 0.5, 1080);
		Assert.Equal(("x", string.Empty, "Two axes moved. Move it left and right", true), (stick.Part, stick.Now, stick.Refusal, stick.IsStuck));

		stick.Move(Axis.X, 0.8, 1100);
		Assert.Equal(("y", "x: X", null, false), (stick.Part, stick.Now, stick.Refusal, stick.IsStuck));

		// Back to the middle, and then forward: the axis that the group has already is no answer, and nothing to wait for.
		stick.Move(Axis.X, 1.0, 1200).Move(Axis.Y, 0.5, 2000).Move(Axis.Y, 0.9, 2100).Move(Axis.Z, 0.5, 3000);
		Assert.Equal(("press", "x: X, y: Y, twist: Z"), (stick.Part, stick.Now));
	}

	[Fact]
	public void AFastMovement_IsDecidedAfterAllAxesWereHeard()
	{
		// The first one that is heard is not the one that went farthest.
		var stick = new Filling(Document(), DeviceGroupKind.Thumbstick).MoveTogether(1000, (Axis.Y, 0.45), (Axis.X, 0.5));
		Assert.Equal(("x", string.Empty, true), (stick.Part, stick.Now, stick.IsStuck));

		stick = new Filling(Document(), DeviceGroupKind.Thumbstick).MoveTogether(1000, (Axis.Y, 0.42), (Axis.X, 0.9));
		Assert.Equal(("y", "x: X"), (stick.Part, stick.Now));
	}

	[Theory]
	[InlineData("Stick", DeviceGroupKind.Thumbstick, null)]
	[InlineData("THUMBSTICK 2", DeviceGroupKind.Thumbstick, null)]
	[InlineData("Hat 2", DeviceGroupKind.Hat, null)]
	[InlineData("Hat switch", DeviceGroupKind.Hat, null)]
	[InlineData("Kill switch", DeviceGroupKind.Hat, "hat switch")]
	[InlineData("Kill switch", DeviceGroupKind.Switch, null)]
	[InlineData("Scroll wheel", DeviceGroupKind.Wheel, null)]
	[InlineData("Wheel of fortune", DeviceGroupKind.Wheel, "scroll wheel")]
	[InlineData("Castle", DeviceGroupKind.Hat, "hat switch")]
	[InlineData("Trigger", DeviceGroupKind.Stages, "button with stages")]
	[InlineData("2", DeviceGroupKind.Switch, "two-way switch")]
	public void TheKind_IsLeftOut_WhereTheNameSaysIt(string name, DeviceGroupKind kind, string? text) => Assert.Equal(text, PickerGroups.KindBeside(name, kind));

	[Theory]
	[InlineData(Axis.X, "Stick")]
	[InlineData(Axis.Y, "Stick")]
	[InlineData(Axis.Rx, "Thumbstick")]
	public void TheFirstAxisOfAStick_SaysWhichOneItIs(Axis first, string name)
	{
		var document = GroupEdits.Add(Document(), "stick", "s", DeviceGroupKind.Thumbstick);
		Assert.Equal("Thumbstick", Of(document).Groups!["s"].Name);

		document = GroupEdits.Fill(GroupEdits.Fill(document, "stick", "s", "press", Button(6)), "stick", "s", "x", DeviceInput.Of(first));
		Assert.Equal(name, Of(document).Groups!["s"].Name);

		// Once: another axis changes nothing, and neither does it a name that somebody gave.
		Assert.Equal(name, Of(GroupEdits.Fill(document, "stick", "s", "x", DeviceInput.Of(first == Axis.Rx ? Axis.X : Axis.Rx))).Groups!["s"].Name);
		var named = GroupEdits.Rename(GroupEdits.Add(Document(), "stick", "s", DeviceGroupKind.Thumbstick), "stick", "s", "Ministick");
		Assert.Equal("Ministick", Of(GroupEdits.Fill(named, "stick", "s", "x", DeviceInput.Of(first))).Groups!["s"].Name);

		// A second one of its kind has a number, and a name taken away is made anew.
		var second = GroupEdits.Fill(GroupEdits.Add(document, "stick", "t", DeviceGroupKind.Thumbstick), "stick", "t", "x", DeviceInput.Of(Axis.Ry));
		Assert.Equal(name == "Stick" ? "Thumbstick" : "Thumbstick 2", Of(second).Groups!["t"].Name);
		Assert.Equal(name, Of(GroupEdits.Rename(GroupEdits.Rename(document, "stick", "s", "Other"), "stick", "s", null)).Groups!["s"].Name);
	}

	[Fact]
	public void ADiagonal_IsOnlyForADiagonal()
	{
		var hat = new Filling(Document(), DeviceGroupKind.Hat).Push(HatDirection.UpRight, 1000);
		Assert.Equal(("up", string.Empty), (hat.Part, hat.Now));
		hat.Ask("press").Push(HatDirection.Down, 2000);
		Assert.Equal(("press", string.Empty), (hat.Part, hat.Now));
		hat.Ask("upRight").Push(HatDirection.Up, 3000).Push(HatDirection.UpRight, 3050);
		Assert.Equal((null, "upRight: Hat 1 up right"), (hat.Part, hat.Now));
	}

	[Fact]
	public void WhatIsNotAsked_FillsNothing()
	{
		var hat = new Filling(Document(), DeviceGroupKind.Hat).Skip().Skip().Skip().Skip().Skip().Press(4, 1000);
		Assert.Equal((null, string.Empty), (hat.Part, hat.Now));
	}

	[Fact]
	public void ThePartsForAnInput_AreTheUsualOnesFirst_ThenNewGroups_ThenTheRareOnes()
	{
		var document = New(Document(), DeviceGroupKind.Hat, ("up", Hat1Up), ("right", Button(18)));
		document = New(New(document, DeviceGroupKind.Stages, ("1", Button(1))), DeviceGroupKind.Wheel, ("up", Button(13)));

		var parts = GroupEdits.PartsFor(Of(document), Button(11)).Select(static place => $"{place.Group ?? "new " + place.Kind} {place.Part.Word}").ToList();

		// Empty ones and the one that a button can still join.
		Assert.Equal(["hat1 up", "hat1 down", "hat1 left", "hat1 press", "trigger stage 2", "wheel down", "wheel press", "wheel press harder"], parts.Take(8));
		Assert.Equal("new Hat up", parts[8]);
		var rare = parts.IndexOf("hat1 up right");
		Assert.DoesNotContain(parts.Take(rare), static part => part.EndsWith("stage 3") || part.EndsWith("stage 4") || part.Contains("up left") || part == "new Switch press");
		Assert.All(parts.Skip(rare).SkipWhile(static part => !part.StartsWith("new")), static part => Assert.StartsWith("new", part));
		Assert.Equal("new Switch press", parts[^1]);

		// An axis is only an axis.
		Assert.Equal(["new Thumbstick X", "new Thumbstick Y", "new Thumbstick twist"], GroupEdits.PartsFor(Of(document), DeviceInput.Of(Axis.X)).Select(static place => $"{place.Group ?? "new " + place.Kind} {place.Part.Word}"));
	}
}
