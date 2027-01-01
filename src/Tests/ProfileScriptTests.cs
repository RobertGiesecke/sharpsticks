using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>A profile as a C# script. That it does the same is in <see cref="ProfileExporterTests"/>.</summary>
public sealed class ProfileScriptTests
{
	private static ExportedScript Export(string json, CustomKinds? types = null) =>
		ProfileScript.Export(LoadedProfile.FromDocument(ProfileJson.Parse(json)), types, "1.2.3");

	private static string Profile(string parts, string name = "Test") =>
		$$"""{ "formatVersion": {{ProfileDocument.CurrentFormatVersion}}, "id": "p-1", "name": {{JsonSerializer.Serialize(name)}}, {{parts}} }""";

	[Theory]
	[InlineData("Left stick", "leftStick")]
	[InlineData("VPC-Stick (L)", "vPCStickL")]
	[InlineData("3rd", "_3rd")]
	[InlineData("event", "@event")]
	[InlineData("höhe", "höhe")]
	[InlineData("…", "kind1")]
	[InlineData(null, "kind1")]
	public void Names_FollowTheRule(string? name, string expected) => Assert.Equal(expected, new ScriptNames().Unique(name, "kind"));

	[Fact]
	public void Names_AreUnique()
	{
		var names = new ScriptNames();
		Assert.Equal(["fire", "fire2", "fire3", "@event", "event2", "kind1", "kind2"],
			((string[])["fire", "Fire", "fire!", "event", "Event", "-", "+"]).Select(name => names.Unique(name, "kind")));
	}

	/// <summary>A profile can come from somebody else, and its names must not become code.</summary>
	[Fact]
	public void TextOfTheProfile_NeverBecomesCode()
	{
		string[] nasty =
		[
			"\"); System.IO.File.Delete(\"x\"); (\"", "a\nthrow new Exception();\n//", "b\r\u2028throw null;\u2029\u0085throw null;", "*/ throw null; /*", "\\", "\\u0022); throw null; //",
			"{0}", "\u202Ereversed", "#:package Evil@1.0.0",
		];
		foreach (var text in nasty)
		{
			var name = JsonSerializer.Serialize(text);
			var script = Export(Profile(
				$$"""
				"packages": [{ "id": {{name}}, "version": "1.0.0" }, { "id": "Good", "version": {{name}} }],
				"devices": { "stick": { "name": {{name}}, "axes": { "x": { "name": {{name}} } }, "identities": { "windows": { "productName": {{name}} }, "linux": { "productName": {{name}} } } } },
				"outputs": { "out": { "deviceId": 1, "axisNames": { "x": {{name}} } } },
				"curves": { "c": { "kind": "curve", "name": {{name}}, "max": 0.5 } },
				"layers": [{ "id": "main" }, { "id": "m", "name": {{name}} }],
				"layerControls": [{ "kind": "hold", "id": "h", "source": { "kind": "process", "program": {{name}}, "condition": "running" }, "layer": "m" }],
				"routes": [
					{ "id": "r", "kind": "axis", "layer": "m", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "target": { "output": "out", "axis": "x" }, "modifier": { "kind": "ref", "curve": "c" } },
					{ "id": "u", "kind": "unsupported", "layer": "main", "description": {{name}} }
				]
				""", text));

			var run = CompiledScript.Run(script.Text);
			Assert.Equal(text, run.Name);
			Assert.Equal(text, Assert.Single(run.Layers).Name);
			Assert.Equal(text, Assert.Single(run.Inputs).Name);
			Assert.Equal(2, run.Routes.Length);
			Assert.Equal(["#:package SharpSticks.Editor@[1.2.3]"], script.Text.Split('\n').Where(static line => line.StartsWith("#:", StringComparison.Ordinal)));
		}
	}

	private const string Home = "$([System.Environment]::GetFolderPath(SpecialFolder.UserProfile))";

	private static string[] Header(Func<string, string, string?>? folderOf)
	{
		var profile = Profile("\"packages\": [{ \"id\": \"My.Extensions\", \"version\": \"1.0.0-debug.4\" }, { \"id\": \"Contoso.Smooth\", \"version\": \"2.1.0\" }], \"layers\": [{ \"id\": \"main\" }]");
		var script = ProfileScript.Export(LoadedProfile.FromDocument(ProfileJson.Parse(profile)), version: "0.1.0-debug27", folderOf: folderOf);
		return [..script.Text.Split('\n').Skip(1).TakeWhile(static line => line.Length > 0)];
	}

	private static readonly string[] _PackageLines =
		["#:package SharpSticks.Editor@[0.1.0-debug27]", "#:package My.Extensions@[1.0.0-debug.4]", "#:package Contoso.Smooth@[2.1.0]"];

	/// <summary>With another version than the one it names, a script may not even compile, or do something else.</summary>
	[Fact]
	public void Packages_AreNamedExactly_AndWithoutAFolderIfNuGetHasThem()
	{
		Assert.Equal(_PackageLines, Header(null));
		Assert.Equal(_PackageLines, Header(static (_, _) => null));
	}

	/// <summary>The script may be passed on, so it has no path with the name of the user in it.</summary>
	[Fact]
	public void PackagesOfTheApp_GetTheirFolder_WithoutTheNameOfTheUser()
	{
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var packages = Path.Combine(home, "sharpsticks", "packages");
		Assert.Equal(
			[
				"// Not on nuget.org: SharpSticks.Editor 0.1.0-debug27, My.Extensions 1.0.0-debug.4. The SharpSticks app keeps that in the folder below, and only a PC that has it there can build this script.",
				$"#:property RestoreAdditionalProjectSources={Home}/sharpsticks/packages;{Home}/sharpsticks/packages/dev",
				.._PackageLines,
			],
			Header((id, _) => id switch { "SharpSticks.Editor" => packages, "My.Extensions" => Path.Combine(packages, "dev"), _ => null }));
	}

	[Theory]
	[InlineData("elsewhere")]
	[InlineData("a;b")]
	[InlineData("$(x)")]
	[InlineData("a%20b")]
	public void AFolderThatCantBeWritten_IsOnlyMentioned(string name)
	{
		var home = Path.Combine(Path.GetTempPath(), "home");
		var folder = name == "elsewhere" ? Path.Combine(Path.GetTempPath(), "home2", "packages") : Path.Combine(home, name);
		var line = Assert.Single(ScriptPackages.SourceLines([("A.B", "1.0.0"), ("C", "2.0.0")], (id, _) => id == "A.B" ? folder : null, home: home));
		Assert.Equal("// Not on nuget.org: A.B 1.0.0. Name the folder that has them when you build: -p:RestoreAdditionalProjectSources=<folder>", line);
	}

	[Fact]
	public void Devices_AreDeclared_AndUnknownOnesKeepTheirNumber()
	{
		var known = OperatingSystem.IsWindows() ? "windows" : "linux";
		var script = Export(Profile(
			$$"""
			"devices": {
				"a": { "identities": { "{{known}}": { "productName": "Stick", "productGuid": "11111111-2222-3333-4444-555555555555" } } },
				"b": { "name": "Not here" }
			},
			"outputs": { "vjoy": { "deviceId": 3, "buttonCount": 12, "axes": ["x", "slider1"] } },
			"layers": [{ "id": "main" }]
			"""));

		var run = CompiledScript.Run(script.Text);
		Assert.Equal([(0, "Stick", new("11111111-2222-3333-4444-555555555555"), Guid.Empty), (1, "b (not assigned)", Guid.Empty, Guid.Empty)], run.Inputs);
		Assert.Equal([(3u, 12u, "X,Slider1")], run.Outputs);
		Assert.Contains("“b” is not assigned to a device.", script.Notes);
	}

	/// <summary>As somebody would write it: everything is bound on the device that its declaration returns.</summary>
	[Fact]
	public void InputsAndOutputs_AreBoundOnTheirDevices()
	{
		var script = Export(Profile(
			"""
			"devices": {
				"leftStick": {
					"name": "Left one", "axes": { "slider1": { "name": "Brake lever", "neutral": { "kind": "min" } } }, "buttons": { "3": { "name": "Trigger" } },
					"identities": {
						"windows": { "productName": "Stick", "productGuid": "11111111-2222-3333-4444-555555555555" },
						"linux": { "productName": "The stick" }
					}
				}
			},
			"outputs": { "vJoy1": { "deviceId": 1, "buttonCount": 128, "axes": ["x"], "axisNames": { "x": "Roll" }, "buttonNames": { "1": "Fire" } } },
			"layers": [{ "id": "main" }],
			"routes": [
				{ "id": "a", "kind": "axis", "layer": "main", "source": { "kind": "axis", "device": "leftStick", "axis": "slider1", "mode": "unsigned", "invert": true, "deadzone": 0.1 }, "target": { "output": "vJoy1", "axis": "x" } },
				{ "id": "b", "kind": "button", "layer": "main", "source": { "kind": "button", "device": "leftStick", "button": 2 }, "target": { "kind": "outputButton", "output": "vJoy1", "button": 1 } },
				{ "id": "c", "kind": "button", "layer": "main", "source": { "kind": "hat", "device": "leftStick", "hat": 1, "direction": "up" }, "target": { "kind": "outputButton", "output": "vJoy1", "button": 1 } },
				{ "id": "d", "kind": "button", "layer": "main", "source": { "kind": "button", "device": "leftStick", "button": 3 }, "target": { "kind": "outputButton", "output": "vJoy1", "button": 1 } }
			]
			"""));

		Assert.Contains(
			"""

			var (LeftStick, vJoy1) = (OperatingSystem.IsWindows(), OperatingSystem.IsLinux()) switch
			{
				(true, _) => (
					DeclaredInputDevices.Register(0, "Stick", new("11111111-2222-3333-4444-555555555555"), Guid.Empty), // Left one
					DeclaredOutputDevices.Register(1, 128, [Axis.X])
				),
				(_, true) => (
					DeclaredInputDevices.Register(0, "The stick", Guid.Empty, Guid.Empty), // Left one
					DeclaredOutputDevices.Register(1, 128, [Axis.X])
				),
				_ => throw new PlatformNotSupportedException("The devices are only known on Windows and Linux."),
			} switch
			{
				var (leftStick, vJoy1_) => (
					(
						Self: leftStick,
						Axes: new
						{
							BrakeLever = leftStick.BindAxis(Axis.Slider1).WithMode(AxisMode.Unsigned).Invert().WithDeadzone(0.1).FallbackTo(AxisDefault.Min),
						},
						Buttons: (
							Button2: leftStick.BindButton(2),
							Trigger: leftStick.BindButton(3)
						),
						Hats: new
						{
							Hat1Up = leftStick.BindHat(1, HatDirection.Up),
						}
					),
					(
						Self: vJoy1_,
						Axes: new
						{
							Roll = vJoy1_.BindAxis(Axis.X),
						},
						Buttons: new
						{
							Fire = vJoy1_.BindButton(1),
						}
					)
				),
			};

			""".ReplaceLineEndings("\n"), script.Text);
		Assert.Contains("\t\tLeftStick.Buttons.Trigger.RouteTo(vJoy1.Buttons.Fire),\n", script.Text);

		var run = CompiledScript.Run(script.Text);
		Assert.Equal([(0, OperatingSystem.IsWindows() ? "Stick" : "The stick", OperatingSystem.IsWindows() ? new("11111111-2222-3333-4444-555555555555") : Guid.Empty, Guid.Empty)], run.Inputs);
		var axis = Assert.IsType<AxisBinding>(Assert.IsType<AxisRoute>(run.Routes[0]).Source);
		Assert.Equal(new(0, Axis.Slider1, AxisMode.Unsigned, Invert: true, Deadzone: 0.1), axis);
		Assert.Equal(-1.0, axis.Neutral);
	}

	/// <summary>A tuple needs two parts.</summary>
	[Theory]
	[InlineData("windows", "(true, _)", "Windows")]
	[InlineData("linux", "(_, true)", "Linux")]
	public void OneDevice_NeedsNoTuple(string platform, string pattern, string name)
	{
		var script = Export(Profile($$"""
			"devices": { "stick": { "identities": { "{{platform}}": { "productName": "Stick" } } } }, "layers": [{ "id": "main" }]
			"""));

		Assert.Contains(
			$$"""

			var Stick = (OperatingSystem.IsWindows(), OperatingSystem.IsLinux()) switch
			{
				{{pattern}} => DeclaredInputDevices.Register(0, "Stick", Guid.Empty, Guid.Empty),
				_ => throw new PlatformNotSupportedException("The devices are only known on {{name}}."),
			};

			""".ReplaceLineEndings("\n"), script.Text);
		if (OperatingSystem.IsWindows() == (platform == "windows"))
		{
			Assert.Equal((0, "Stick", Guid.Empty, Guid.Empty), Assert.Single(CompiledScript.Run(script.Text).Inputs));
		}
	}

	/// <summary>A device is a variable, and one that is called like a class would hide it. A tuple allows not every name either.</summary>
	[Fact]
	public void NamesThatTheScriptNeedsItself_AreLeftAlone()
	{
		string[] devices = [..ScriptNames.Types, "Stick", "leftStick", "left-stick", "event", "3rd", "…"];
		string[] controls = ["Item1", "Item2", "Item", "item", "Rest", "To string", "Equals", "3rd", "event", "…", "Self", "Axes"];
		var names = string.Join(", ", controls.Select(static (control, index) => $$"""
			"{{index + 1}}": { "name": {{JsonSerializer.Serialize(control)}} }
			"""));
		var inputs = string.Join(", ", devices.Select(device => $$"""
			{{JsonSerializer.Serialize(device)}}: { "buttons": { {{names}} } }
			"""));
		var routes = string.Join(", ", devices.SelectMany(device => controls.Select((_, index) => $$"""
			{ "id": {{JsonSerializer.Serialize($"{device} {index}")}}, "kind": "button", "layer": "main", "target": { "kind": "outputButton", "output": "layer 1", "button": 1 },
				"source": { "kind": "button", "device": {{JsonSerializer.Serialize(device)}}, "button": {{index + 1}} } }
			""")));
		var script = Export(Profile(
			$$"""
			"devices": { {{inputs}} },
			"outputs": { "layer 1": { "deviceId": 1 } },
			"layers": [{ "id": "main" }],
			"routes": [{{routes}}]
			"""));
		Assert.Equal(devices.Length * controls.Length, CompiledScript.Run(script.Text).Routes.Length);
	}

	/// <summary>One has no input that anything uses, and the name of another one ends like it.</summary>
	[Theory]
	[InlineData("stick", "leftStick")]
	[InlineData("leftStick", "stick")]
	[InlineData("stick", "stickLeft")]
	public void TheDeviceItself_IsTheVariable_OrSelf(string bound, string bare)
	{
		var types = CustomKinds.FromSchemas([new() { Type = "me.name", Category = CustomCategories.Modifier, Properties =
			[new() { Name = "first", Value = CustomValueKinds.InputDevice }, new() { Name = "second", Value = CustomValueKinds.InputDevice }] }]);
		var script = Export(Profile(
			$$"""
			"devices": { "{{bound}}": {}, "{{bare}}": {} },
			"outputs": { "out": { "deviceId": 1 } },
			"layers": [{ "id": "main" }],
			"routes": [{ "id": "r", "kind": "axis", "layer": "main", "source": { "kind": "axis", "device": "{{bound}}", "axis": "x" }, "target": { "output": "out", "axis": "x" },
				"modifier": { "kind": "custom", "type": "me.name", "values": { "first": "{{bound}}", "second": "{{bare}}" } } }]
			"""), types);

		Assert.Contains($"First = {Variable(bound)}.Self, Second = {Variable(bare)} ", script.Text);
		Assert.DoesNotContain('\0', script.Text);

		static string Variable(string alias) => char.ToUpperInvariant(alias[0]) + alias[1..];
	}

	[Fact]
	public void KeysMouseAndWaiting_AreWrittenShort()
	{
		var script = Export(Profile(
			"""
			"outputs": { "vjoy": { "deviceId": 1, "buttonNames": { "2": "Fire" } } },
			"layers": [{ "id": "main" }],
			"routes": [
				{ "id": "a", "kind": "macro", "layer": "main", "source": { "kind": "key", "key": "F18" },
					"onPress": [{ "kind": "press", "output": "vjoy", "button": 2 }, { "kind": "wait", "durationMs": 15 }, { "kind": "release", "output": "vjoy", "button": 2 }] },
				{ "id": "b", "kind": "button", "layer": "main", "source": { "kind": "mouseButton", "button": "x1" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } }
			]
			"""));

		Assert.Contains("Binding = Keyboard.Key(NamedKey.F18)", script.Text);
		Assert.Contains("[Vjoy.Buttons.Fire.Press(), WaitFor(TimeSpan.FromMilliseconds(15)), Vjoy.Buttons.Fire.Release()]", script.Text);
		Assert.Contains("Mouse.X1.RouteTo(Vjoy.Buttons.Fire)", script.Text);
		Assert.Equal(2, CompiledScript.Run(script.Text).Routes.Length);
	}

	[Fact]
	public void ActionsOfTheMainLayer_AndLayersThatNameEachOther()
	{
		var run = CompiledScript.Run(Export(Profile(
			"""
			"layers": [
				{ "id": "main", "onActivated": [{ "kind": "activateLayer", "layer": "one" }] },
				{ "id": "one", "name": "Same", "onActivated": [{ "kind": "cycleLayers", "layers": ["two", "main"] }] },
				{ "id": "two", "name": "same", "base": "one", "onDeactivated": [{ "kind": "deactivateLayer", "layer": "one" }] }
			]
			""")).Text);

		Assert.Single(run.MainLayer!.OnActivated);
		Assert.Equal(["Same", "same 2"], run.Layers.Select(static layer => layer.Name));
		Assert.Equal("Same", run.Layers[1].BaseLayer!.Value.LayerName);
	}

	[Fact]
	public void WhatCantBeWritten_IsACommentAndANote()
	{
		var script = Export(Profile(
			"""
			"devices": { "stick": {} },
			"outputs": { "out": { "deviceId": 1 } },
			"layers": [{ "id": "main" }],
			"curves": { "loop": { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "modifier": { "kind": "ref", "curve": "loop" } } },
			"routes": [
				{ "id": "wheel", "kind": "button", "layer": "main", "source": { "kind": "unsupported", "description": "a wheel", "reason": "Not known." }, "target": { "kind": "outputButton", "output": "out", "button": 1 } },
				{ "id": "good", "kind": "button", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "target": { "kind": "outputButton", "output": "out", "button": 1 } },
				{ "id": "custom", "kind": "axis", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "target": { "output": "out", "axis": "x" }, "modifier": { "kind": "custom", "type": "no.idea", "values": {} } }
			]
			"""));

		Assert.Single(CompiledScript.Run(script.Text).Routes);
		Assert.Equal(2, script.Text.Split("\t//TODO: ").Length - 1);
		Assert.Contains(script.Notes, static note => note.Contains("“loop”"));
	}

	[Fact]
	public void CustomTypes_AreWrittenWithTheNamesOfTheirSettings()
	{
		var types = CustomKinds.FromSchemas(
		[
			new()
			{
				Type = "me.softEdge", Category = CustomCategories.Modifier,
				Properties =
				[
					new() { Name = "strength", Value = CustomValueKinds.Ratio }, new() { Name = "wait", Value = CustomValueKinds.Duration },
					new() { Name = "shape", Value = CustomValueKinds.Enum, Options = ["veryRound"] }, new() { Name = "inner", Value = CustomValueKinds.Modifier, List = true },
					new() { Name = "stick", Value = CustomValueKinds.InputDevice }, new() { Name = "label", Value = CustomValueKinds.Text, Nullable = true },
				],
			},
		]);
		var script = Export(Profile(
			"""
			"devices": { "stick": {} },
			"outputs": { "out": { "deviceId": 1 } },
			"layers": [{ "id": "main" }],
			"routes": [{ "id": "r", "kind": "axis", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "target": { "output": "out", "axis": "x" },
				"modifier": { "kind": "custom", "type": "me.softEdge", "values": { "strength": 0.25, "wait": 30, "shape": "veryRound", "inner": [{ "kind": "curve", "max": 0.5 }], "stick": "stick", "label": null } } }]
			"""), types);

		Assert.Contains(script.Notes, static note => note.Contains("[DeriveConfig(\"me.softEdge\")]"));
		var run = CompiledScript.Run(script.Text,
			"""
			using System.Collections.Immutable;
			public enum Shape { VeryRound }
			public sealed record SoftEdge : IAxisModifier
			{
				public double Strength { get; init; }
				public TimeSpan Wait { get; init; }
				public Shape Shape { get; init; }
				public ImmutableArray<IAxisModifier> Inner { get; init; }
				public InputDeviceRef Stick { get; init; }
				public string? Label { get; init; }
				public void FillDevices(ICollection<int> deviceIds) { }
				public IRuntimeAxisModifier CreateModifierRuntimeContext<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
			}
			""");
		var modifier = Assert.IsType<AxisRoute>(Assert.Single(run.Routes)).Modifier!;
		Assert.Equal(0.25, modifier.GetType().GetProperty("Strength")!.GetValue(modifier));
		var stick = (InputDeviceRef)modifier.GetType().GetProperty("Stick")!.GetValue(modifier)!;
		Assert.Equal((0, run.Inputs[0].Name), (stick.DeviceId, stick.Name));
	}

	/// <summary>The description of a package has the names of its code, so nobody has to change the script.</summary>
	[Fact]
	public void CustomTypes_AreWrittenWithTheNamesOfTheirCode()
	{
		var schema = new CustomSchema
		{
			Type = "contoso.shift", Package = "Contoso.Stick", Category = CustomCategories.Output, Code = "Contoso.Stick.StickShift",
			Properties =
			[
				new() { Name = "state", Value = CustomValueKinds.Enum, Options = ["shift1", "ext"], Code = "Contoso.Stick.ShiftState", OptionCodes = ["Shift1", "EXT"] },
				new() { Name = "id", Value = CustomValueKinds.Text, PropertyCode = "ID" },
			],
		};
		var script = Export(Profile(
			"""
			"packages": [{ "id": "Contoso.Stick", "version": "1.0.0" }],
			"devices": { "stick": {} },
			"layers": [{ "id": "main" }],
			"routes": [{ "id": "r", "kind": "button", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 },
				"target": { "kind": "custom", "type": "contoso.shift", "package": "Contoso.Stick", "values": { "state": "ext", "id": "a" } } }]
			"""), CustomKinds.FromSchemas([schema]));

		Assert.Contains("new Contoso.Stick.StickShift", script.Text, StringComparison.Ordinal);
		Assert.Contains("State = Contoso.Stick.ShiftState.EXT", script.Text, StringComparison.Ordinal);
		Assert.Contains("ID = \"a\"", script.Text, StringComparison.Ordinal);
		Assert.DoesNotContain(script.Notes, static note => note.Contains("contoso.shift", StringComparison.Ordinal) || note.Contains("enum", StringComparison.Ordinal));
	}

	/// <summary>An attribute gives a device to a property that is a number or a text.</summary>
	[Fact]
	public void DevicesOfCustomTypes_AreWrittenAsWhatThePropertyHas()
	{
		CustomSettingSchema Setting(string name, string value, string? holds) => new() { Name = name, Value = value, Holds = holds };
		var schema = new CustomSchema
		{
			Type = "me.devices", Category = CustomCategories.Modifier,
			Properties =
			[
				Setting("stick", CustomValueKinds.InputDevice, null), Setting("stickNumber", CustomValueKinds.InputDevice, CustomHeldValues.Number),
				Setting("stickName", CustomValueKinds.InputDevice, CustomHeldValues.Text), Setting("output", CustomValueKinds.OutputDevice, null),
				Setting("outputNumber", CustomValueKinds.OutputDevice, CustomHeldValues.Number), Setting("outputId", CustomValueKinds.OutputDevice, CustomHeldValues.Text),
			],
		};
		var script = Export(Profile(
			"""
			"devices": { "stick": {} },
			"outputs": { "out": { "deviceId": 3 } },
			"layers": [{ "id": "main" }],
			"routes": [{ "id": "r", "kind": "axis", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "target": { "output": "out", "axis": "x" },
				"modifier": { "kind": "custom", "type": "me.devices", "values": { "stick": "stick", "stickNumber": "stick", "stickName": "stick", "output": "out", "outputNumber": "out", "outputId": "out" } } }]
			"""), CustomKinds.FromSchemas([schema]));

		var run = CompiledScript.Run(script.Text,
			"""
			public sealed record Devices : IAxisModifier
			{
				public InputDeviceRef Stick { get; init; }
				public int StickNumber { get; init; }
				public string? StickName { get; init; }
				public OutputDeviceRef Output { get; init; }
				public uint OutputNumber { get; init; }
				public string? OutputId { get; init; }
				public void FillDevices(ICollection<int> deviceIds) { }
				public IRuntimeAxisModifier CreateModifierRuntimeContext<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
			}
			""");
		var modifier = Assert.IsType<AxisRoute>(Assert.Single(run.Routes)).Modifier!;
		var stick = run.Inputs[0];
		Assert.Equal([new InputDeviceRef(0) { Identity = new() { ProductName = stick.Name, ProductGuid = stick.Product, InstanceGuid = stick.Instance } }, 0, run.Inputs[0].Name, new OutputDeviceRef(3), 3u, "out"],
			schema.Properties.Select(setting => modifier.GetType().GetProperty(char.ToUpperInvariant(setting.Name[0]) + setting.Name[1..])!.GetValue(modifier)));
	}

	[Fact]
	public void ReadBack_IsKept()
	{
		var script = Export(Profile(
			"""
			"outputs": { "out": { "deviceId": 1 } },
			"layers": [{ "id": "main" }],
			"readBack": [{ "kind": "key", "key": "A" }, { "kind": "mouseButton", "button": "left" }, { "kind": "mouseAxis", "axis": "x" }, { "kind": "outputButton", "output": "out", "button": 3 },
				{ "kind": "outputAxis", "output": "out", "axis": "y" }, { "kind": "outside", "state": "Shift \"1\"" }]
			"""));

		Assert.Empty(script.Notes);
		Assert.Equal([NamedKey.A, OutputMouseButton.Left, MouseAxis.X, new OutputButtonBinding(1, 3), new OutputAxisBinding(1, Axis.Y), new OutsideState("Shift \"1\"")], CompiledScript.Run(script.Text).ReadBack);
	}

	[Theory]
	[InlineData("My: \"profile\"", "My   profile.cs")]
	[InlineData("..", "profile.cs")]
	[InlineData("a/../../b", "a .. .. b.cs")]
	public void FileName_HasNoPath(string name, string expected) =>
		Assert.Equal(expected, ProfileScript.FileName(LoadedProfile.FromDocument(ProfileJson.Parse(Profile("\"layers\": [{ \"id\": \"main\" }]", name)))));
}
