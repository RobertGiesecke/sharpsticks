using System.Buffers.Binary;
using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Grids to choose from, for several kinds of values: what their description says, and what their code gives for each tile.</summary>
public sealed class ChoiceGridTests
{
	internal enum Level { Off, Low, High, Full }
	internal enum Side { Left, Right }
	internal enum Position { Top, Middle, Bottom }

	/// <summary>A color of three levels, with something beside it that the grid doesn't know.</summary>
	[ChoiceGrid(Across = [nameof(Green), nameof(Blue)], Down = [nameof(Red)], Show = nameof(Preview))]
	internal readonly record struct LevelColor
	{
		public Level Red { get; init; }
		public Level Green { get; init; }
		public Level Blue { get; init; }
		public bool Blinks { get; init; }

		[Preview(PreviewAs.Color)] public string? Preview => (Red, Green, Blue) == default ? null : $"#{(int)Red * 85:X2}{(int)Green * 85:X2}{(int)Blue * 85:X2}";
	}

	[ChoiceGrid(Across = [nameof(Hue)], Down = [nameof(Saturation)], Show = nameof(Preview))]
	internal readonly record struct Hsv()
	{
		[InRange(0, 65535)] public ushort Hue { get; init; }
		[InRange(0, 65535)] public ushort Saturation { get; init; }

		/// <summary>Without a default, a new color would be black, and so would be all tiles.</summary>
		[ChooseFrom(nameof(Levels))] public ushort Value { get; init; } = 65535;

		public static ReadOnlySpan<ushort> Levels => [0, 20000, 40000, 65535];

		/// <summary>Not a real conversion: each setting is in a byte of its own.</summary>
		[Preview(PreviewAs.Color)] public Color Preview => Color.FromArgb(Hue >> 8, Saturation >> 8, Value >> 8);
	}

	/// <summary>16 values each, so there are 4096 tiles.</summary>
	[ChoiceGrid(Across = [nameof(A), nameof(B)], Down = [nameof(C)], Show = nameof(Preview))]
	internal readonly record struct Sets
	{
		[ChooseFrom(nameof(Steps))] public byte A { get; init; }
		[ChooseFrom(nameof(Steps))] public byte B { get; init; }
		[ChooseFrom(nameof(Steps))] public byte C { get; init; }
		public static IReadOnlyList<byte> Steps { get; } = [..Enumerable.Range(0, 16).Select(static step => (byte)(step * 17))];

		[Preview(PreviewAs.Color)] public Color Preview => A == 17 && B == 34 ? throw new InvalidOperationException("Not this one.") : Color.FromArgb(A, B, C);
	}

	[DeriveConfig("test.grid.level")]
	internal sealed record LevelLamp : OutputTarget<LevelColor>
	{
		public override IOutputSink<LevelColor> CreateRuntimeSink(IOutputSinkContext context) => throw new NotSupportedException();
	}

	[DeriveConfig("test.grid.hsv")]
	internal sealed record HsvLamp : OutputTarget<Hsv>
	{
		public override IOutputSink<Hsv> CreateRuntimeSink(IOutputSinkContext context) => throw new NotSupportedException();
	}

	/// <summary>Its settings are the grid's, and one of them is a struct with a grid of its own.</summary>
	[ChoiceGrid(Across = [nameof(Side)], Down = [nameof(Position)], Show = nameof(Preview))]
	[DeriveConfig("test.grid.panel")]
	internal sealed record PanelButton : IComputedButtonSource
	{
		[InputDevice] public required string Device { get; init; }
		public Side Side { get; init; }
		public Position Position { get; init; }
		public Sets Color { get; init; }
		public IButtonSource? Blocker { get; init; }

		[Preview] public string Preview => $"{Side.ToString()[0]}{(int)Position + 1}";

		public void FillDevices(ICollection<int> deviceIds) => Blocker?.FillDevices(deviceIds);
		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice => throw new NotSupportedException();
	}

	private static readonly CustomKinds Kinds = CustomTypes.All;

	private static CustomSettingSchema Shown(string type) => Kinds.Find(type)!.Schema.Shown!;

	private static (string Across, string Down, bool Shows) Said(CustomGridSchema grid) => (string.Join(",", grid.Across), string.Join(",", grid.Down), grid.Shows);

	private static GridAnswer Ask(string type, string place, string values, ImmutableArray<double> across, ImmutableArray<double> down) =>
		CustomGrid.Answer(Kinds, new() { Type = type, Place = place, Values = JsonNode.Parse(values)!.AsObject(), Across = across, Down = down }, TestContext.Current.CancellationToken);

	private static string[] Colors(GridAnswer answer) =>
	[
		..answer.Colors!.Chunk(4).Select(static color => BinaryPrimitives.ReadUInt32LittleEndian(color).ToString("X8", System.Globalization.CultureInfo.InvariantCulture)),
	];

	/// <summary>One question for the whole strip of a rule along an axis, with the steps that the device has.</summary>
	[Fact]
	public void AStripAlongAnAxis_HasTheColorsFromOneEndToTheOther()
	{
		var answer = CustomGrid.Answer(Kinds, new()
		{
			Type = "test.lamp", Place = CustomPreview.OfShown, Values = JsonNode.Parse("""{ "green": "full" }""")!.AsObject(), HighEnd = JsonNode.Parse("""{ "red": "full" }""")!.AsObject(), Steps = 4,
		}, TestContext.Current.CancellationToken);

		Assert.Equal(["FF00FE00", "FF7F7F00", "FF7F7F00", "FFFE0000"], Colors(answer));
		Assert.Throws<InvalidOperationException>(() => CustomGrid.Answer(Kinds, new() { Type = "test.lamp", Place = CustomPreview.OfShown, Values = [], HighEnd = [], Steps = 1_000_000 }, TestContext.Current.CancellationToken));
	}

	[Fact]
	public void TheDescription_SaysWhatTheGridIsMadeOf()
	{
		var level = Shown("test.grid.level");
		Assert.Equal(("green,blue", "red", true), Said(level.Grid!));
		Assert.Null(level.Parts[0].Choices);

		var hsv = Shown("test.grid.hsv");
		Assert.Equal((0.0, 65535.0, true, true), (hsv.Parts[0].Min, hsv.Parts[0].Max, hsv.Parts[0].Ranged, hsv.Parts[0].Integer));
		Assert.Equal([0.0, 20000.0, 40000.0, 65535.0], hsv.Parts[2].Choices!.Value);

		var panel = Kinds.Find("test.grid.panel")!.Schema;
		Assert.Equal(["side"], panel.Grid!.Across);
		Assert.Equal(16, panel.Find("color")!.Parts[0].Choices!.Value.Length);
	}

	/// <summary>The page only has what was written.</summary>
	[Fact]
	public void TheDescription_IsTheSame_AfterItWasSent()
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			Kinds.WriteSchemas(writer);
		}

		using var json = JsonDocument.Parse(stream.ToArray());
		var sent = CustomKinds.ReadSchemas(json.RootElement);

		var hsv = sent.Find("test.grid.hsv")!.Schema.Shown!;
		Assert.Equal(("hue", "saturation", true), Said(hsv.Grid!));
		Assert.Equal([0.0, 20000.0, 40000.0, 65535.0], hsv.Parts[2].Choices!.Value);
		Assert.True(hsv.Parts[0].Ranged);
		// Too many to know them all, so the page asks. A short list comes along.
		Assert.Null(hsv.Previews);
		Assert.Equal(127, sent.Find("test.grid.level")!.Schema.Shown!.Previews!.Count + 1);
		Assert.Null(sent.Find("test.grid.panel")!.Schema.Find("color")!.Previews);
	}

	/// <summary>Green and blue go across, blue first. What the grid doesn't name stays.</summary>
	[Fact]
	public void ATile_IsWhatIsSetNow_WithTheNamedSettings()
	{
		var answer = Ask("test.grid.level", "shown", """{ "red": "full", "blinks": true }""", [0, 0, 0, 3, 3, 0], [0, 1]);

		Assert.Equal(["00000000", "FF0000FF", "FF00FF00", "FF550000", "FF5500FF", "FF55FF00"], Colors(answer));
		Assert.Equal((0, null), (answer.Failed, answer.Error));
	}

	[Fact]
	public void WhatIsBesideTheGrid_CountsForEachTile()
	{
		Assert.Equal(["FF0000FF", "FFFF00FF"], Colors(Ask("test.grid.hsv", "shown", "{}", [0, 65535], [0])));
		Assert.Equal(["FF00009C", "FFFF009C"], Colors(Ask("test.grid.hsv", "shown", """{ "value": 40000 }""", [0, 65535], [0])));
		// Without numbers it is what is set now.
		Assert.Equal(["FF01009C"], Colors(Ask("test.grid.hsv", "shown", """{ "hue": 256, "value": 40000 }""", [], [])));
	}

	[Fact]
	public void ATileWhoseCodeThrows_IsEmpty_AndIsCounted()
	{
		var answer = Ask("test.grid.panel", "properties.color", "{}", [17, 17, 17, 34], [0, 255]);

		Assert.Equal(["FF111100", "00000000", "FF1111FF", "00000000"], Colors(answer));
		Assert.Equal((2, "Not this one."), (answer.Failed, answer.Error));
	}

	/// <summary>It needs a device, and a button can't be made without a profile. Neither says how it looks.</summary>
	[Fact]
	public void ATypeItself_CanHaveAGridOfTexts()
	{
		var answer = Ask("test.grid.panel", "", """{ "device": "left", "blocker": { "kind": "button", "device": "left", "button": 1 } }""", [0, 1], [0, 1, 2]);

		Assert.Null(answer.Colors);
		Assert.Equal(["L1", "R1", "L2", "R2", "L3", "R3"], answer.Texts!.Value);
	}

	[Fact]
	public void AQuestionThatDoesNotFit_IsRefused()
	{
		Assert.Throws<InvalidOperationException>(() => Ask("test.grid.level", "shown", "{}", [0, 0, 0], [0]));
		Assert.Throws<InvalidOperationException>(() => Ask("test.grid.level", "properties.other", "{}", [], []));
		Assert.Throws<InvalidOperationException>(() => Ask("test.grid.hsv", "shown", "{}", [..new double[1024]], [..new double[1024]]));
	}

	/// <summary>In the profile and when it is loaded, not only in the editor.</summary>
	[Theory]
	[InlineData("""{ "hue": 65535, "value": 20000 }""", null)]
	[InlineData("""{ "hue": 65536 }""", "value.range")]
	[InlineData("""{ "hue": 1.5 }""", "value.type")]
	[InlineData("""{ "value": 5 }""", "value.option")]
	public void ANumber_OutsideOfItsRangeOrSet_IsAProblem(string value, string? code)
	{
		var document = ProfileJson.Parse($$"""
			{ "formatVersion": 5, "id": "test", "name": "Test", "devices": { "left": { "name": "Left" } },
			  "valueOutputs": [{ "id": "one", "type": "test.grid.hsv", "values": {}, "rules": [{ "id": "r", "when": { "kind": "mode", "layer": "main" }, "value": {{value}} }] }] }
			""");

		var problems = ProfileValidator.Validate(LoadedProfile.FromDocument(document), Kinds).Where(static problem => problem.Path.Contains(".value", StringComparison.Ordinal));

		Assert.Equal(code is null ? [] : [code], problems.Select(static problem => problem.Code));
	}
}
