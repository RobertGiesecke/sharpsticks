using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What a package says it is for, and which ones come first for a device or a program.</summary>
public sealed class ExtensionTagsTests
{
	private static PackageFit Fit(params string[] tags) => PackageFit.Of(ExtensionTags.Of(tags));

	[Fact]
	public void TagsOfOthers_AreLeftOut_AndOneTextCanHaveSeveral() =>
		Assert.Equal(["sharpsticks-extension", "sharpsticks-vendor-3344"], ExtensionTags.Of(["Joystick SharpSticks-Extension", "sharpsticks-vendor-3344;virpil", "sharpsticks-VENDOR-3344"]));

	[Fact]
	public void AMaker_OrExactlyOneDevice()
	{
		var maker = Fit("sharpsticks-vendor-3344");
		Assert.Equal((DeviceFit.Maker, DeviceFit.None), (maker.ForDevice(0x3344, 1), maker.ForDevice(0x3345, 1)));
		var one = Fit("sharpsticks-device-044f-0404");
		Assert.Equal((DeviceFit.Device, DeviceFit.None), (one.ForDevice(0x044f, 0x0404), one.ForDevice(0x044f, 0x0405)));
		Assert.True(maker.IsForDevices && one.IsForDevices && !maker.IsForGames);
	}

	/// <summary>Half of all hobby devices have such a number. A tag for it would suggest the package to all of them.</summary>
	[Theory]
	[InlineData("0483")]
	[InlineData("1209")]
	[InlineData("16c0")]
	[InlineData("1d50")]
	public void ANumberOfManyMakers_CountsOnlyWithAProduct(string vendor)
	{
		var number = Convert.ToInt32(vendor, 16);
		Assert.False(Fit($"sharpsticks-vendor-{vendor}").IsForDevices);
		Assert.Equal(DeviceFit.Device, Fit($"sharpsticks-device-{vendor}-0001").ForDevice(number, 1));
		Assert.Equal([$"sharpsticks-device-{vendor}-<product>"], ExtensionTags.Missing([$"sharpsticks-vendor-{vendor}"], [(number, [])]));
	}

	[Theory]
	[InlineData("sharpsticks-vendor-33")]
	[InlineData("sharpsticks-vendor-33445")]
	[InlineData("sharpsticks-vendor-+344")]
	[InlineData("sharpsticks-vendor-zzzz")]
	[InlineData("sharpsticks-device-3344")]
	[InlineData("sharpsticks-device-3344:0001")]
	[InlineData("sharpsticks-game-")]
	[InlineData("sharpsticks-game-.exe")]
	public void AWrongTag_SaysNothing(string tag) => Assert.True(Fit(tag) is { IsForDevices: false, IsForGames: false });

	[Theory]
	[InlineData("sharpsticks-game-dcs", "DCS.exe", true)]
	[InlineData("sharpsticks-game-dcs.exe", "DCS", true)]
	[InlineData("sharpsticks-game-into-the-black", "Into The Black.exe", true)]
	[InlineData("sharpsticks-game-dcs", "DCS_updater.exe", false)]
	public void AProgram_IsComparedWithoutExe(string tag, string program, bool fits) => Assert.Equal(fits, Fit(tag).IsForProgram(program));

	[Fact]
	public void TheWords_SayWhatItIsFor()
	{
		var fit = Fit("sharpsticks-device-3344-0001", "sharpsticks-device-3344-0002", "sharpsticks-game-dcs", "sharpsticks-device-1209-0001", "sharpsticks-vendor-0abc");
		Assert.Equal(["dcs", "Virpil devices", "devices of maker 0abc", "1 device"], fit.Words([], []));
		// A connected one is called by its name, unless that of its maker says enough.
		Assert.Equal(["DCS", "Virpil devices", "Button box"], fit.Words(["DCS.exe"], [("Button box", 0x1209, 1), ("Left stick", 0x3344, 1), ("Pedals", 0x1209, 7)]));
		Assert.Equal(["3 devices"], Fit("sharpsticks-device-1209-0001", "sharpsticks-device-1209-0002", "sharpsticks-device-0483-0001").Words([], []));
	}

	[Fact]
	public void MissingTags_NameTheMaker_OrItsDevices()
	{
		Assert.Equal(["sharpsticks-vendor-3344"], ExtensionTags.Missing([ExtensionTags.Extension], [(0x3344, []), (0x3344, [1])]));
		Assert.Equal(["sharpsticks-device-044f-0402", "sharpsticks-device-044f-0404"], ExtensionTags.Missing([], [(0x044f, [0x0404]), (0x044f, [0x0402, 0x0404])]));
		// One of them is enough: the maker of the package has thought about it.
		Assert.Empty(ExtensionTags.Missing(["sharpsticks-device-044f-0404"], [(0x044f, [])]));
		Assert.Empty(ExtensionTags.Missing(["sharpsticks-vendor-044f"], [(0x044f, [0x0402])]));
	}

	[Fact]
	public void TheBest_ComesFirst()
	{
		SuggestedPackage Of(string id, string tag = "sharpsticks-vendor-3344") => new() { Id = id, Version = "1.0.0", Fit = Fit(tag) };
		const string Exact = "sharpsticks-device-3344-0001";
		SuggestedPackage[] all =
		[
			Of("Few.Downloads") with { Downloads = 1 },
			Of("Much.Preview") with { Version = "2.0.0-beta.1", Downloads = 900 },
			Of("Many.Downloads") with { Downloads = 90 },
			Of("SharpSticks.False") with { Downloads = 2 },
			Of("SharpSticks.Virpil") with { IsVerified = true },
			Of("Exact.One", Exact),
			Of("On.Disk") with { IsLocal = true },
			Of("For.Others", "sharpsticks-vendor-3345"),
			Of("many.downloads"),
		];
		Assert.Equal(["On.Disk", "Exact.One", "SharpSticks.Virpil", "Many.Downloads", "SharpSticks.False", "Few.Downloads", "Much.Preview"],
			SuggestedPackage.ForDevice(all, 0x3344, 1).Select(static package => package.Id));
		Assert.Empty(SuggestedPackage.ForProgram(all, "DCS.exe"));
		Assert.Equal((false, true), (all[3].IsOurs, all[4].IsOurs));
		Assert.False((all[4] with { IsLocal = true }).IsOurs);
	}
}
