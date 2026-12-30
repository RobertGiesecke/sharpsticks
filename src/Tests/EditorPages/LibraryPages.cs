using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the tests of the device library in the editor share.</summary>
internal static class LibraryPages
{
	public static readonly ImmutableSortedDictionary<string, DeviceDto> Library = EditorProfiles.Flight.Devices!;

	/// <summary>The library knows where the twist of the right stick rests. Two routes read it, and a profile with its own devices doesn't say that.</summary>
	public static readonly ImmutableSortedDictionary<string, DeviceDto> LibraryWithRest = Library.SetItem("right", Library["right"] with
	{
		Axes = Library["right"].Axes!.SetItem("z", Library["right"].Axes!["z"] with { Neutral = new() { Kind = NeutralKind.Min } }),
	});

	public const string BehaveDifferently = "2 routes now behave differently.";

	/// <summary>The library knows where the brake lever rests.</summary>
	public static readonly ImmutableSortedDictionary<string, DeviceDto> LibraryWithLever = Library.SetItem("left", Library["left"] with
	{
		Axes = Library["left"].Axes!.SetItem("slider1", Library["left"].Axes!["slider1"] with { Neutral = new() { Kind = NeutralKind.Min } }),
	});

	/// <summary>
	/// Every route with the curve "stick" (roll, pitch and yaw) gets a blend that the brake lever moves. No other route reads that lever.
	/// </summary>
	public static ProfileDocument WithSharedBlend(ProfileDocument profile) => profile with
	{
		Routes = [..profile.Routes!.Value.Where(static route => route.Id is not ("zoom" or "landing-brake"))],
		Curves = profile.Curves!.SetItem("stick", new BlendedCurveDto
		{
			Name = "Stick", Normal = new CurveDto { Exponent = 1.8 }, Precision = new CurveReferenceDto { Curve = "precision" },
			Factors = [new AxisValueDto { Source = new DeviceAxisSourceDto { Device = "left", Axis = SharpSticks.InputAbstractions.Axis.Slider1 } }],
		}),
	};

	/// <summary>The flight profile with the library's devices.</summary>
	/// <param name="own">What it has itself. Null for a profile from before, which only names the file.</param>
	public static ProfileDocument Following(string? own, string name = "Flight") => EditorProfiles.Change(name) with
	{
		DeviceFile = DeviceLibrary.FileName,
		Devices = own is null ? null : ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "own", "deviceFile": "{{DeviceLibrary.FileName}}", "devices": {{own}} }""").Devices,
	};

	public static async Task<EditorPage> OpenAsync(params ProfileDocument[] profiles)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(profiles).WithLibrary(Library));
		await page.ClickAsync("#tab-devices");
		return page;
	}

	/// <summary>With the keys, as the list has them.</summary>
	public static async Task SelectAsync(EditorPage page, string name)
	{
		await page.FocusAsync("#devices-list");
		for (var step = 0; step < 10 && page.One("#device-details")["data-about"] != name; step++)
		{
			await page.PressAsync("ArrowDown");
		}

		Assert.Equal(name, page.One("#device-details")["data-about"]);
	}

	public static string Source(EditorPage page) => page.One("#device-source option[value=" + page.One("#device-source")["value"] + "]").Text;

	public static string[] Cells(PageElement row) => [..row.All(".nm").Select(static cell => cell.Text)];
}
