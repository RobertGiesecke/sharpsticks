using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Rules of an output that go from one value to another along an axis.</summary>
public sealed class AxisRuleTests : IDisposable
{
	internal enum Level { Off, Low, Medium, Full }

	internal readonly record struct Glow
	{
		public static int[] Speeds => [800, 400, 1600, 3200];

		[FollowsAxis] public Level Red { get; init; }
		[FollowsAxis, InRange(0, 100, Step = 10)] public int Percent { get; init; }
		[FollowsAxis, ChooseFrom(nameof(Speeds))] public int Speed { get; init; }
		public bool Blinks { get; init; }

		public override string ToString() => $"{Red} {Percent}% {Speed}{(Blinks ? " blinks" : "")}";
	}

	/// <summary>It only writes down what it is told.</summary>
	[DeriveConfig("test.glow")]
	internal sealed record GlowLight : OutputTarget<Glow>
	{
		public required string Name { get; init; }
		public override IOutputSink<Glow> CreateRuntimeSink(IOutputSinkContext context) => new Sink<Glow>(Name);
	}

	[DeriveConfig("test.needle"), FollowsAxis]
	internal sealed record Needle : OutputTarget<int>
	{
		public required string Name { get; init; }
		public override IOutputSink<int> CreateRuntimeSink(IOutputSinkContext context) => new Sink<int>(Name);
	}

	[DeriveConfig("test.stiff")]
	internal sealed record Stiff : OutputTarget<int>
	{
		public required string Name { get; init; }
		public override IOutputSink<int> CreateRuntimeSink(IOutputSinkContext context) => new Sink<int>(Name);
	}

	private static readonly ConcurrentDictionary<string, List<string>> _Logs = new();

	internal static List<string> LogOf(string name) => _Logs.GetOrAdd(name, static _ => []);

	private sealed class Sink<T>(string name) : IOutputSink<T> where T : struct
	{
		private readonly List<string> _Log = _Logs.GetOrAdd(name, static _ => []);

		public void Set(T value) => _Log.Add($"{value}");
		public void Release() => _Log.Add("back");
	}

	private readonly string _Name = Guid.NewGuid().ToString();
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private Runtime<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public AxisRuleTests() => _Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private static AxisBinding X => new(0, Axis.X);
	private static ButtonBinding Button(int number) => new(0, number);
	private Needle Dial => new() { Name = _Name };

	private void Build(OutputRules output, params ImmutableArray<IConfigurableRoute> routes) =>
		_Runtime = (Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "Test", ConnectedDevices = [_Stick], OutputDeviceFactory = new FakeOutputDeviceFactory(), DeviceOwnership = DeviceOwnership.Caller, Outputs = [output], Routes = routes,
		});

	private string[] At(double axis)
	{
		_Stick.SetAxisValue(Axis.X, axis);
		return Frame();
	}

	private string[] Frame()
	{
		_Runtime!.ProcessFrame();
		var log = _Logs[_Name];
		string[] lines = [..log];
		log.Clear();
		return lines;
	}

	[Theory]
	[InlineData(0, 100, 0.5, 0, 0, 50)]
	[InlineData(0, 100, 0.44, 10, 0, 40)]
	[InlineData(0, 100, 0.46, 10, 0, 50)]
	[InlineData(100, 0, 0.25, 0, 0, 75)]
	[InlineData(3, 97, 0, 10, 0, 3)]
	[InlineData(3, 97, 1, 10, 0, 97)]
	[InlineData(3, 97, 0.999, 10, 0, 97)]
	[InlineData(1, 9, 0.5, 4, 1, 5)]
	public void AValue_GoesInItsSteps(double low, double high, double at, double step, double origin, double expected) =>
		Assert.Equal(expected, AxisSteps.Between(low, high, at, step, origin), 6);

	/// <summary>A zone that doesn't fade has one value, so moving inside of it has nothing to say.</summary>
	[Fact]
	public void AZoneThatDoesNotFade_IsSetOnce()
	{
		Build(Dial.ShowAlong(X, [new(-1, 0, 5), new(0, 1, 6) { FadeTo = 8 }]));

		Assert.Equal(["5"], At(-0.9));
		Assert.Empty(At(-0.5));
		Assert.Empty(At(-0.2));
		Assert.Equal(["8"], At(1));
		Assert.Equal(["5"], At(-0.5));
		Assert.Empty(At(-0.6));
	}

	[Fact]
	public void AValueOfAFew_TakesTheNearestOne()
	{
		double[] choices = [800, 400, 1600, 3200];
		Assert.Equal([400, 400, 800, 1600, 1600], new[] { 0.0, 0.1, 0.25, 0.9, 1.0 }.Select(at => AxisSteps.Nearest(400, 1600, at, choices)));
	}

	[Fact]
	public void EachPart_GoesByItself_AndTheRestStays()
	{
		Build(new GlowLight { Name = _Name }.ShowAlong(X, new Glow { Percent = 100, Speed = 400, Blinks = true }, new Glow { Red = Level.Full, Speed = 1600, Blinks = true }));
		Assert.Equal(["Off 100% 400 blinks"], At(-1));
		Assert.Equal(["Medium 50% 800 blinks"], At(0));
		Assert.Equal(["Full 0% 1600 blinks"], At(1));
	}

	/// <summary>An axis from 0 to 1 and an inverted one go over their whole travel too.</summary>
	[Theory]
	[InlineData(AxisMode.Signed, false, "0", "50", "100")]
	[InlineData(AxisMode.Unsigned, false, "0", "50", "100")]
	[InlineData(AxisMode.Signed, true, "100", "50", "0")]
	[InlineData(AxisMode.Unsigned, true, "100", "50", "0")]
	public void TheLowEnd_IsWhereTheAxisReadsTheLowest(AxisMode mode, bool invert, params string[] expected)
	{
		Build(Dial.ShowAlong(X with { Mode = mode, Invert = invert }, new(), 100));
		string[] shown = mode == AxisMode.Signed ? [..At(-1), ..At(0), ..At(1)] : [..At(0), ..At(0.5), ..At(1)];
		Assert.Equal(expected, shown);
	}

	/// <summary>The editor works it out from the description, and the program from the code that the generator writes.</summary>
	[Fact]
	public void TheEditor_ShowsWhatTheProgramDoes()
	{
		var shown = CustomTypes.All.Find("test.glow")!.Schema.Shown!;
		Glow low = new() { Red = Level.Full, Percent = 7, Speed = 3200, Blinks = true }, high = new() { Red = Level.Low, Percent = 96, Speed = 400, Blinks = true };
		Build(new GlowLight { Name = _Name }.ShowAlong(X, low, high));
		_Logs[_Name].Clear();
		var last = "";
		for (var step = 0; step <= 200; step++)
		{
			last = At(step / 100.0 - 1.0).LastOrDefault() ?? last;
			var json = AxisValues.Between(shown, Json(low), Json(high), step / 200.0);
			// At the border of a step, the program stays where it is for a moment, so that nothing flickers.
			if (step % 50 == 0)
			{
				Assert.Equal(last, $"{json["red"]!.ToString() switch { "full" => Level.Full, "medium" => Level.Medium, "low" => Level.Low, _ => Level.Off }} {json["percent"]}% {json["speed"]} blinks");
			}
		}

		static JsonObject Json(Glow glow) => new() { ["red"] = glow.Red.ToString().ToLowerInvariant(), ["percent"] = glow.Percent, ["speed"] = glow.Speed, ["blinks"] = glow.Blinks };
	}

	[Fact]
	public void OnlyWhile_AndTheOrder_DecideWhichRuleCounts()
	{
		Build(Dial.Show(new(Button(1), 7), new(X, 0, 100) { OnlyWhile = Button(2) }, new(Button(3), 9)));
		Assert.Empty(At(0));
		_Stick.PressButton(3);
		Assert.Equal(["9"], Frame());
		_Stick.PressButton(2);
		Assert.Equal(["50"], Frame());
		_Stick.PressButton(1);
		Assert.Equal(["7"], Frame());
		Assert.Empty(At(1));
		_Stick.ReleaseButton(1);
		Assert.Equal(["100"], Frame());
		_Stick.ReleaseButton(2);
		_Stick.ReleaseButton(3);
		Assert.Equal(["back"], Frame());
	}

	/// <summary>The next rule gets its turn then, and not the value in the middle.</summary>
	[Fact]
	public void AnAxisWithoutData_DoesNotCount()
	{
		FakeGame.Named(_Name).HasData = false;
		Build(Dial.Show(new(new FakeGame.GameAxis { Game = _Name }, 0, 100), new(Layer.Main, 5)));
		Assert.Equal(["5"], Frame());
		FakeGame.Named(_Name).HasData = true;
		Assert.Equal(["50"], Frame());
	}

	/// <summary>Somebody can leave the axis just where one step ends and the next one begins.</summary>
	[Fact]
	public void AtTheBorderOfAStep_NothingFlickers()
	{
		Build(Dial.ShowAlong(X with { Mode = AxisMode.Unsigned }, 0, 4));
		// The border between 1 and 2 is at 0.375.
		Assert.Equal(["1"], At(0.37));
		Assert.Empty(At(0.38));
		Assert.Empty(At(0.37));
		Assert.Equal(["2"], At(0.39));
		Assert.Empty(At(0.37));
		Assert.Equal(["1"], At(0.36));
		Assert.Equal(["4"], At(1));
		Assert.Equal(["0"], At(0));
	}

	[Fact]
	public void AFineValue_FollowsSmallMovements()
	{
		Build(Dial.ShowAlong(X with { Mode = AxisMode.Unsigned }, 0, 10000));
		At(0.5);
		Assert.Empty(At(0.501));
		Assert.Equal(["5030"], At(0.503));
		Assert.Equal(["5060"], At(0.506));
	}

	[Fact]
	public void EachZone_HasItsValue_OrGoesOverIntoAnother_AndAGapLeavesItToTheNextRule()
	{
		Build(Dial.Show(new(X, [new(-1, -0.5, 10), new(-0.5, 0, 20) { FadeTo = 40 }, new(0.5, 1, 90)]), new(Button(1), 7)));
		Assert.Equal(["10"], At(-1));
		Assert.Empty(At(-0.6));
		Assert.Equal(["21"], At(-0.47));
		Assert.Equal(["30"], At(-0.25));
		Assert.Equal(["40"], At(0));

		// Nothing holds in the gap.
		Assert.Equal(["back"], At(0.2));
		_Stick.PressButton(1);
		Assert.Equal(["7"], Frame());
		Assert.Equal(["90"], At(0.6));
		Assert.Equal(["7"], At(0.1));
	}

	/// <summary>An axis can be left right at an edge, and always moves a little there.</summary>
	[Fact]
	public void AtTheEdgeOfAZone_NothingFlickers()
	{
		Build(Dial.ShowAlong(X with { Mode = AxisMode.Unsigned }, [new(0, 0.5, 1), new(0.5, 0.8, 2)]));
		Assert.Equal(["1"], At(0.49));
		Assert.Empty(At(0.515));
		Assert.Equal(["2"], At(0.53));
		Assert.Empty(At(0.485));
		Assert.Equal(["1"], At(0.47));

		Assert.Equal(["2"], At(0.79));
		Assert.Empty(At(0.815));
		Assert.Equal(["back"], At(0.83));
		Assert.Empty(At(0.81));
		Assert.Equal(["2"], At(0.79));
	}

	/// <summary>Otherwise the margin of the one before would reach over it.</summary>
	[Fact]
	public void ANarrowZone_IsFoundToo()
	{
		Build(Dial.ShowAlong(X with { Mode = AxisMode.Unsigned }, [new(0, 0.99, 1), new(0.99, 1, 2)]));
		Assert.Equal(["1"], At(0.5));
		Assert.Equal(["2"], At(1));
		Assert.Equal(["1"], At(0.9));
	}

	[Fact]
	public void ZonesThatDontFit_AreAnErrorWhileBuilding()
	{
		const string place = "that can't be there";
		Assert.Contains(place, Error(Dial.ShowAlong(X, [new(0, 1, 1), new(-1, 0, 2)])), StringComparison.Ordinal);
		Assert.Contains(place, Error(Dial.ShowAlong(X, [new(0, 0.5, 1), new(0.4, 1, 2)])), StringComparison.Ordinal);
		Assert.Contains(place, Error(Dial.ShowAlong(X with { Mode = AxisMode.Unsigned }, [new(-1, 1, 1)])), StringComparison.Ordinal);
		Assert.Contains(place, Error(Dial.ShowAlong(X, [new(0, double.NaN, 1)])), StringComparison.Ordinal);
		Assert.Throws<ArgumentException>(() => Dial.ShowAlong(X, []));
		Assert.EndsWith("Only what has [FollowsAxis] can change within a zone.", Error(new GlowLight { Name = _Name }.ShowAlong(X, [new(-1, 1, new()) { FadeTo = new() { Blinks = true } }])), StringComparison.Ordinal);

		// Only going over from one to another needs to know what is in between.
		var stiff = new Stiff { Name = _Name };
		Assert.Contains("because nothing in what it shows has [FollowsAxis]", Error(stiff.ShowAlong(X, [new(-1, 0, 1) { FadeTo = 2 }])), StringComparison.Ordinal);
		Build(stiff.ShowAlong(X, [new(-1, 0, 1), new(0, 1, 2)]));
		Assert.Equal(["2"], At(0.5));

		string Error(OutputRules output) => Assert.Throws<InvalidOperationException>(() => Build(output)).Message;
	}

	[Fact]
	public void WhatCantFollowAnAxis_IsAnErrorWhileBuilding()
	{
		Assert.Contains("movement of the mouse", Assert.Throws<InvalidOperationException>(() => Build(Dial.ShowAlong(new MouseAxisBinding { Axis = MouseAxis.X }.AsDelta(), 0, 9))).Message, StringComparison.Ordinal);
		Assert.Contains("because nothing in what it shows has [FollowsAxis]", Error(new Stiff { Name = _Name }.ShowAlong(X, 0, 1)), StringComparison.Ordinal);
		Assert.EndsWith("Only what has [FollowsAxis] can be different at the two ends.", Error(new GlowLight { Name = _Name }.ShowAlong(X, new Glow(), new Glow { Blinks = true })), StringComparison.Ordinal);

		string Error(OutputRules output) => Assert.Throws<InvalidOperationException>(() => Build(output)).Message;
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AFrame_MakesNoGarbage(bool withZones)
	{
		Build(withZones ? Dial.ShowAlong(X, [new(-1, -0.985, 3) { FadeTo = 3 }, new(-0.985, -0.98, 3), new(-0.98, 1, 3)], onlyWhile: Button(1)) : Dial.ShowAlong(X, 0, 10, onlyWhile: Button(1)));
		_Stick.PressButton(1);
		At(-1);
		_Logs[_Name].EnsureCapacity(100);
		for (var round = 0; round < 50; round++)
		{
			_Stick.SetAxisValue(Axis.X, -1 + round * 0.0001);
			_Runtime!.ProcessFrame();
		}

		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var round = 0; round < 1000; round++)
		{
			_Stick.SetAxisValue(Axis.X, -0.99 + round * 0.00002);
			_Runtime!.ProcessFrame();
		}

		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
	}
}
