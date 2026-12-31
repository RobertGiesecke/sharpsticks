using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Which value each tile of a grid has, and how large the tiles are.</summary>
public sealed class GridMathTests
{
	private static readonly CustomSettingSchema _Green = new() { Name = "green", Value = CustomValueKinds.Enum, Options = ["off", "low", "medium", "full"] };
	private static readonly CustomSettingSchema _Blue = _Green with { Name = "blue" };
	private static readonly CustomSettingSchema _Hue = new() { Name = "hue", Value = CustomValueKinds.Integer, Integer = true, Ranged = true, Min = 0, Max = 65535 };
	private static readonly CustomSettingSchema _Share = new() { Name = "share", Value = CustomValueKinds.Ratio, Ranged = true, Min = 0, Max = 1 };
	private static readonly CustomSettingSchema _Level = new() { Name = "level", Value = CustomValueKinds.Integer, Integer = true, Choices = [0, 20000, 65535], DefaultJson = "0" };

	private static string Values(GridSide side, long index)
	{
		var values = new JsonObject();
		side.Set(values, index);
		return values.ToJsonString();
	}

	[Fact]
	public void TheLastSetting_ChangesFirst()
	{
		var side = new GridSide([_Green, _Blue]);

		Assert.Equal(16, side.Count);
		Assert.Equal(["""{"blue":"off","green":"off"}""", """{"blue":"low","green":"off"}"""], [Values(side, 0), Values(side, 1)]);
		Assert.Equal(7, side.IndexOf(JsonNode.Parse("""{ "green": "low", "blue": "full" }""")!.AsObject()));
		Assert.Equal([0.0, 0.0, 1.0, 3.0], side.Numbers([0, 7]));
	}

	[Fact]
	public void MoreValuesThanPixels_AreEvenlySpaced_WithTheFirstAndTheLast()
	{
		var side = new GridSide([_Hue]);

		Assert.Equal(65536, side.Count);
		var shown = side.Shown(256);
		Assert.Equal((0, 257, 65535), (shown[0], shown[1], shown[^1]));
		Assert.All(Enumerable.Range(0, 256), tile => Assert.Equal(tile, side.TileOf(shown[tile], 256)));
	}

	[Fact]
	public void ANumberWithoutSteps_Has1001Values_AndASetItsOwn()
	{
		Assert.Equal((1001, 0.25), (new GridSide([_Share]).Count, new GridSide([_Share]).Numbers([250])[0]));
		Assert.Equal(5, new GridSide([_Share with { Step = 0.25 }]).Count);
		var level = new GridSide([_Level]);
		Assert.Equal((3, 0L, 1L, null), (level.Count, level.IndexOf([]), level.IndexOf(new() { ["level"] = 20000 }), level.IndexOf(new() { ["level"] = 5 })));
		// Not asked yet.
		Assert.Equal(0, new GridSide([_Level with { Choices = [] }]).Count);
	}

	[Fact]
	public void WhatIsTheDefaultAnyway_CanBeLeftOut()
	{
		var values = new JsonObject { ["level"] = 20000 };
		new GridSide([_Level]).Set(values, 0, leavesOutUsual: true);
		Assert.Empty(values);
	}

	[Theory]
	[InlineData(16, 4, 320, false, 16, 4, 20, 20)]
	[InlineData(3, 3, 320, false, 3, 3, 22, 22)]
	[InlineData(256, 16, 320, false, 256, 16, 1, 16)]
	[InlineData(65536, 65536, 320, false, 320, 256, 1, 1)]
	[InlineData(3, 2, 320, true, 3, 2, 96, 22)]
	[InlineData(8, 11, 320, true, 8, 11, 40, 22)]
	public void Tiles_AreAsLargeAsThereIsRoom(long across, long down, int room, bool isText, int columns, int rows, int width, int height) =>
		Assert.Equal(new GridLayout(columns, rows, width, height), GridLayout.Of(across, down, room, isText));

	[Fact]
	public void TheColors_AreAPictureThatStartsAtTheTop()
	{
		var url = GridImage.Url([1, 2, 3, 255, 4, 5, 6, 0], 1, 2);
		var bytes = Convert.FromBase64String(url["data:image/bmp;base64,".Length..]);

		Assert.Equal((130, 122), (BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(2)), BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(10))));
		Assert.Equal((1, -2), (BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18)), BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22))));
		Assert.Equal(new byte[] { 1, 2, 3, 255, 4, 5, 6, 0 }, bytes[122..]);
	}

	/// <summary>A range has a slider, also for whole numbers, which never get decimals.</summary>
	[Fact]
	public void ARange_HasASlider()
	{
		var hue = SliderMath.Of(_Hue)!;
		Assert.Equal((true, 0.0, 65535.0), (hue.HasSlider, hue.Low, hue.High));
		Assert.All(Enumerable.Range(0, SliderMath.Levels), level => Assert.Equal(0.0, SliderMath.Step(hue, level) % 1.0));
		Assert.False(SliderMath.HasFinerSteps(hue));
		Assert.Equal(7.0, SliderMath.Snap(SliderMath.Of(_Hue with { Min = 1, Step = 3 })!, 8.0, 3.0));
	}
}
