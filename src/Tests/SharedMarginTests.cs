using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using static SharpSticks.Tests.SharedSettingsProfileTests;

namespace SharpSticks.Tests;

/// <summary>
/// The margin of a zone is a part of the whole travel where it is set once. Without one, a script has 0.02 on every axis, and a profile 1 % of the travel.
/// Each can become the other and does the same then.
/// </summary>
public sealed class SharedMarginTests
{
	private const string OnePercent = """ "defaults": [{ "type": "zoneSettings", "values": { "margin": 0.01 } }] """;

	private static string Zone(string more = "") => $$"""{ "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "min": 0.2, "max": 0.5{{more}} } }""";
	private static string Steps(string more = "") => $$"""{ "kind": "steps", "id": "r2", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "every": 0.5, "pulseMs": 1{{more}}, "more": { "kind": "outputButton", "output": "vjoy", "button": 2 } }""";

	private static LoadedProfile Profile(bool isFromZero, string root = "", string more = "")
	{
		var json = Document($$""" "computed": { "s": {{Zone(more)}} }{{(root.Length > 0 ? "," + root : "")}} """, Press(1, "s") + "," + Steps(more));
		return Load(isFromZero ? json.Replace("\"name\":\"Right stick\",", "\"name\":\"Right stick\",\"axes\":{\"x\":{\"neutral\":{\"kind\":\"min\"}}},", StringComparison.Ordinal) : json);
	}

	private sealed record Made(ImmutableArray<IConfigurableRoute> Routes, ImmutableArray<SharedSettings> Defaults, SettingsOfThisPc? OfThisPc, int Device);

	private static Made Compile(LoadedProfile profile)
	{
		Assert.Empty(ProfileValidator.Validate(profile));
		var compiled = ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomKinds.Empty);
		return new(compiled.Routes, compiled.Defaults, compiled.DefaultsOfThisPc, 0);
	}

	private static ProfileDocument Export(ImmutableArray<IConfigurableRoute> routes, ImmutableArray<SharedSettings> defaults, SettingsOfThisPc? ofThisPc = null) =>
		ProfileExporter.Export(new() { Name = "Test", Routes = routes, Defaults = defaults, DefaultsOfThisPc = ofThisPc }).Document;

	/// <summary>How far past the edge at 0.5 the zone lets go, and how far past that at a quarter of the travel the first step comes.</summary>
	private static (double Zone, double Steps) Margins(Made made, bool isFromZero)
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: made.Device).AddAxis(Axis.X).AddButtons(8).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, OutputDeviceFactory = fakes.OutputDeviceFactory, TimeSource = fakes.TimeSource, HostInput = fakes.HostInput,
			Routes = made.Routes, Defaults = made.Defaults, DefaultsOfThisPc = made.OfThisPc,
		});
		var lowest = isFromZero ? 0.0 : -1.0;
		At(lowest);
		At(0.4);
		var zone = Past(0.5, () => !output.GetButtonState(1));
		for (var index = 0; index < 50; index++)
		{
			At(lowest);
		}

		return (zone, Past(lowest + (1.0 - lowest) / 4.0, () => output.GetButtonState(2)));

		void At(double position)
		{
			stick.SetAxisValue(Axis.X, position);
			fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
			runtime.ProcessFrame();
		}

		double Past(double edge, Func<bool> isOver)
		{
			for (var past = 0; past < 200; past++)
			{
				At(edge + past * 0.001 + 0.0005);
				if (isOver())
				{
					return past * 0.001;
				}
			}

			throw new Xunit.Sdk.XunitException("It never ended.");
		}
	}

	private static Made Script(bool isFromZero, double? shared = null)
	{
		var axis = new AxisBinding(0, Axis.X, isFromZero ? AxisMode.Unsigned : AxisMode.Signed);
		return new([axis.InZone(0.2, 0.5).RouteTo(new OutputButtonBinding(1, 1)), axis.RouteSteps(new() { Every = 0.5, PulseDuration = TimeSpan.FromMilliseconds(1), More = new OutputButtonBinding(1, 2) })],
			shared is { } margin ? [new ZoneSettings { Margin = margin }] : [], null, 0);
	}

	[Theory]
	[InlineData(false, null, 0.02)]
	[InlineData(true, null, 0.02)]
	[InlineData(false, 0.03, 0.06)]
	[InlineData(true, 0.03, 0.03)]
	public void AScript_KeepsTheFixedMargin_UntilItSetsOne(bool isFromZero, double? shared, double expected) =>
		Assert.Equal((expected, expected), Margins(Script(isFromZero, shared), isFromZero));

	[Theory]
	[InlineData(false, "", "", 0.02)]
	[InlineData(true, "", "", 0.01)]
	[InlineData(true, OnePercent, "", 0.01)]
	[InlineData(true, """ "defaults": [{ "type": "zoneSettings", "values": { "margin": 0.04 } }] """, "", 0.04)]
	[InlineData(true, "", ", \"margin\": 0.05", 0.05)]
	public void AProfile_HasAPartOfTheTravel(bool isFromZero, string root, string more, double expected) =>
		Assert.Equal((expected, expected), Margins(Compile(Profile(isFromZero, root, more)), isFromZero));

	/// <summary>With the margin written only where a profile would have another one.</summary>
	[Theory]
	[InlineData(false, null, null)]
	[InlineData(true, null, 0.02)]
	[InlineData(true, 0.03, null)]
	public void AScript_BecomesAProfileThatDoesTheSame(bool isFromZero, double? shared, double? written)
	{
		var script = Script(isFromZero, shared);
		var made = Export(script.Routes, script.Defaults);
		Assert.Equal(written, made.Computed!.Values.Single().Settings["margin"]?.GetValue<double>());
		Assert.Equal(written, made.Routes!.Value.OfType<StepsRouteDto>().Single().Margin);

		var compiled = ProfileCompiler.Compile(Load(ProfileJson.Write(made)), made.Devices!.Keys.ToDictionary(static id => id, static _ => 0), CustomKinds.Empty);
		Assert.Equal(Margins(script, isFromZero), Margins(new(compiled.Routes, compiled.Defaults, compiled.DefaultsOfThisPc, 0), isFromZero));
	}

	/// <summary>The script says what it takes from the profile, if it would do something else without that.</summary>
	[Theory]
	[InlineData(false, "", "")]
	[InlineData(true, "", "SharedSettings.AsInProfiles")]
	[InlineData(true, OnePercent, "Margin = 0.01")]
	public void AProfile_BecomesAScriptThatDoesTheSame(bool isFromZero, string root, string says)
	{
		var profile = Profile(isFromZero, root);
		var text = ProfileScript.Export(profile, CustomKinds.Empty, "1.2.3").Text;
		Assert.Contains(says, text, StringComparison.Ordinal);
		Assert.Equal(says.StartsWith("Shared", StringComparison.Ordinal), text.Contains("AsInProfiles", StringComparison.Ordinal));

		var run = CompiledScript.Run(text);
		Assert.Equal(Margins(Compile(profile), isFromZero), Margins(new(run.Routes, run.Defaults, run.DefaultsOfThisPc, run.Inputs.Single().Id), isFromZero));
		// And back, still without a margin at the places.
		var back = Export(run.Routes, run.Defaults, run.DefaultsOfThisPc);
		Assert.Null(back.Computed!.Values.Single().Settings["margin"]);
		Assert.Null(back.Routes!.Value.OfType<StepsRouteDto>().Single().Margin);
	}

	/// <summary>A comparison can't have a margin of its own, so a script couldn't become a profile that does the same if the two had different ones.</summary>
	[Theory]
	[InlineData("", 0.02)]
	[InlineData(OnePercent, 0.01)]
	public void AComparison_HasTheFixedMargin_UntilOneIsSet(string root, double expected)
	{
		const string state = """ "computed": { "s": { "type": "expression", "settings": { "condition": { "kind": "compare", "value": { "kind": "axis", "device": "stick", "axis": "x" }, "sign": "greater", "number": 0.5 } } } } """;
		var json = Document(root.Length > 0 ? state + "," + root : state, Press(1, "s")).Replace("\"name\":\"Right stick\",", "\"name\":\"Right stick\",\"axes\":{\"x\":{\"neutral\":{\"kind\":\"min\"}}},", StringComparison.Ordinal);
		var made = Compile(Load(json));
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, OutputDeviceFactory = fakes.OutputDeviceFactory, TimeSource = fakes.TimeSource, HostInput = fakes.HostInput,
			Routes = made.Routes, Defaults = made.Defaults, DefaultsOfThisPc = made.OfThisPc,
		});
		Assert.True(IsOn(0.6));
		Assert.True(IsOn(0.5 - expected + 0.002));
		Assert.False(IsOn(0.5 - expected - 0.002));

		bool IsOn(double position)
		{
			stick.SetAxisValue(Axis.X, position);
			runtime.ProcessFrame();
			return output.GetButtonState(1);
		}
	}

	[Theory]
	[InlineData(0.01, null, "1 %")]
	[InlineData(0.01, 2.0, "1 % of the travel, here 0.02")]
	[InlineData(0.025, 1.0, "2.5 % of the travel, here 0.025")]
	public void TheEditor_SaysItInPercent_AndInTheUnitOfTheAxis(double share, double? travel, string expected)
	{
		var of = SharedValue.Of(SharedSettingTypes.Zones, BuiltInSharedSettings.Margin) with { Travel = travel };
		Assert.Equal(expected, SharedSettingLevels.Text(Load(Json()).Document, of, System.Text.Json.Nodes.JsonValue.Create(share)));
		Assert.Equal(share, SharedSettingLevels.Number(of.WithOwn(of.Here(share)).Own));
	}
}
