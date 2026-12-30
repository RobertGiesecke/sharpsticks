using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A stick with X, Y, twist and press as one zone of a picture, while it moves.</summary>
public sealed class StickZonePageTests
{
	/// <summary>Says where the axes of the right stick are, from -1 to 1, and whether button 22 is pressed.</summary>
	private sealed class Stick(Func<int> revision) : IProfileTelemetry
	{
		private Action<string>? _Send;
		private string _Axes = Axes(0.0, 0.0, 0.0);
		private string _Pressed = "false";

		/// <summary>The page has the first values. Where an axis is then is where it rests.</summary>
		public bool IsSeen { get; private set; }

		public void Subscribe(object receiver, string profileId, ImmutableArray<string> watched, int maxHz, Action<string> send, bool controls = false)
		{
			_Send = controls ? send : null;
			Send();
			IsSeen |= controls;
		}

		public void Unsubscribe(object receiver) => _Send = null;

		public void Move(double x = 0.0, double y = 0.0, double twist = 0.0)
		{
			_Axes = Axes(x, y, twist);
			Send();
		}

		public void Press(bool pressed)
		{
			_Pressed = pressed ? "true" : "false";
			Send();
		}

		private void Send() => _Send?.Invoke(
			$$"""{ "type": "controls", "revision": {{revision()}}, "t": 1, "full": true, "devices": [ { "device": "right", "available": true, "axes": [ {{_Axes}} ], "buttons": [ { "button": 22, "pressed": {{_Pressed}} } ] } ] }""");

		private static string Axes(double x, double y, double twist) => $"{Axis("x", x)}, {Axis("y", y)}, {Axis("z", twist)}";

		private static string Axis(string name, double value) => string.Create(CultureInfo.InvariantCulture, $$"""{ "axis": "{{name}}", "raw": {{value}}, "rawMin": -1, "rawMax": 1 }""");
	}

	private static async Task<(EditorPage Page, Stick Stick)> OpenAsync(params PictureZone[] zones)
	{
		var group = new DeviceGroupDto
		{
			Kind = DeviceGroupKind.Thumbstick, Name = "Stick",
			Parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty
				.Add("x", new() { Axis = Axis.X }).Add("y", new() { Axis = Axis.Y }).Add("twist", new() { Axis = Axis.Z }).Add("press", new() { Button = 22 }),
		};
		var right = EditorProfiles.Flight.Devices!["right"] with { Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("stick", group) };
		var host = new EditorHost(EditorProfiles.Flight with
		{
			Devices = EditorProfiles.Flight.Devices!.SetItem("right", DevicePictures.With(right, [new() { Id = "p1", File = $"{1:x64}.webp", Name = "Front", Width = 800, Height = 600, Zones = [..zones] }])),
		}) { IsRunning = true };
		var stick = new Stick(() => host.Store.Revision("flight"));
		host.Services = host.Services with { Telemetry = stick };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.UntilAsync(() => page.Has(".pz") && stick.IsSeen);
		return (page, stick);
	}

	private static string Lit(EditorPage page) => string.Join(' ', page.All(".pz.whole .pz-sign").Where(static sign => sign.All(".live").Any()).Select(static sign => sign["data-part"]));
	private static string LitRows(EditorPage page) => string.Join(' ', page.All("#pictures .pz-row.lit").Select(static row => row["data-part"]));

	private static readonly PictureZone Whole = new() { Id = "z1", X = 0.4, Y = 0.4, Width = 0.2, Height = 0.2, Group = "stick" };

	[Fact]
	public async Task EachAxis_LightsItsSymbolAndItsRow_WhileItIsAwayFromItsRest()
	{
		var (page, stick) = await OpenAsync(Whole);
		await using var _ = page;

		Assert.Equal(["x", "y", "twist", "press"], page.All("#pictures .pz-row").Select(static row => row["data-part"]));
		Assert.Equal("Stick", page.Text("#pictures .pz-rows .pz-name"));
		stick.Move(x: 0.5);
		await page.UntilAsync(() => Lit(page) == "x" && LitRows(page) == "x");
		stick.Move(y: -0.5, twist: 0.3);
		await page.UntilAsync(() => Lit(page) == "y twist" && LitRows(page) == "y twist");

		// A hand that lies on it.
		stick.Move(x: 0.03, y: 0.03);
		await page.UntilAsync(() => Lit(page).Length == 0 && LitRows(page).Length == 0);
	}

	[Fact]
	public async Task TheDot_IsWhereTheStickIs_AndGoneAtRest()
	{
		var (page, stick) = await OpenAsync(Whole);
		await using var _ = page;

		stick.Move(x: 1.0);
		await page.UntilAsync(() => page.Has(".pz.whole .pz-dot"));
		var right = page.One(".pz-dot")["style"];
		stick.Move(y: -1.0);
		await page.UntilAsync(() => page.Has(".pz-dot") && page.One(".pz-dot")["style"] != right);
		Assert.EndsWith("top:5px", page.One(".pz-dot")["style"], StringComparison.Ordinal);

		// Twist has its symbol.
		stick.Move(twist: 1.0);
		await page.UntilAsync(() => Lit(page) == "twist" && !page.Has(".pz-dot"));
	}

	[Fact]
	public async Task APress_LightsItsRow_AndTheZoneOrTheSymbolInIt()
	{
		foreach (var (zone, lit) in ((PictureZone, string)[])[(Whole, "[data-zone=z1] .pz-sign[data-part=press] .live"), (Whole with { Group = null, Button = 22 }, "[data-zone=z1].lit")])
		{
			var (page, stick) = await OpenAsync(zone, new() { Id = "x", X = 0.1, Y = 0.1, Width = 0.05, Height = 0.05, Axis = Axis.X });
			await using var _ = page;

			Assert.False(page.Has(lit));
			stick.Press(true);
			await page.UntilAsync(() => page.Has(lit) && LitRows(page) == "press");
			stick.Press(false);
			await page.UntilAsync(() => !page.Has(lit) && LitRows(page).Length == 0);
		}
	}

	[Fact]
	public async Task ASmallZone_HasNoDot()
	{
		var (page, stick) = await OpenAsync(Whole with { Width = 0.01, Height = 0.01 });
		await using var _ = page;

		stick.Move(x: 1.0);
		await page.UntilAsync(() => LitRows(page) == "x");
		Assert.False(page.Has(".pz-dot"));
	}

	[Fact]
	public async Task AZoneOnTheStick_IsAboveIt_AndTheStickHasNoFill()
	{
		// The small one was made first.
		var (page, _) = await OpenAsync(new() { Id = "small", X = 0.49, Y = 0.49, Width = 0.02, Height = 0.02, Button = 5 }, Whole);
		await using var _ = page;

		Assert.Contains("--z:1", page.One("[data-zone=small]")["style"], StringComparison.Ordinal);
		Assert.DoesNotContain("--z", page.One("[data-zone=z1]")["style"], StringComparison.Ordinal);
		Assert.True(page.Has("[data-zone=z1].under.hollow"));
		Assert.False(page.Has("[data-zone=small].under") || page.Has("[data-zone=small].hollow"));

		// It is in the middle, where only the press can be.
		Assert.Equal(["press"], page.All("[data-zone=z1] .pz-sign.covered").Select(static sign => sign["data-part"]));
	}

	[Theory]
	[InlineData(0.05, false)]
	[InlineData(0.2, true)]
	public async Task AZoneWithNothingOnIt_HasNoFill_OnlyIfItIsLarge(double size, bool isHollow)
	{
		var (page, _) = await OpenAsync(Whole with { Width = size, Height = size });
		await using var _ = page;

		Assert.Equal(isHollow, page.Has("[data-zone=z1].hollow"));
	}

	[Theory]
	[InlineData("#undo")]
	[InlineData("#zone-join")]
	public async Task OneZoneEach_MakesRoundOnes_AndThereAreTwoWaysBack(string back)
	{
		// Round on the screen, for a picture of 800 by 600.
		var (page, _) = await OpenAsync(Whole with { Width = 0.15, Height = 0.2, Shape = PictureZoneShape.Ellipse });
		await using var _ = page;
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-split");
		Assert.Equal(4, page.All("#pictures .pz.round").Count);
		Assert.False(page.Has(".pz.whole"));

		await page.ClickAsync(back);
		Assert.True(page.Has(".pz.whole"));
		await page.UntilAsync(() => DevicePictures.Of(page.Host.Stored("flight").Devices!["right"])[0].Zones.Length == 1);
		var whole = Assert.Single(DevicePictures.Of(page.Host.Stored("flight").Devices!["right"])[0].Zones);
		Assert.Equal((0.4, 0.4, 0.15, 0.2), (Math.Round(whole.X, 3), Math.Round(whole.Y, 3), Math.Round(whole.Width, 3), Math.Round(whole.Height, 3)));
	}

	[Theory]
	[InlineData(0.0, 0.0, false, 50, 30)]
	[InlineData(-1.0, -1.0, false, 5, 5)]
	[InlineData(1.0, 1.0, false, 95, 55)]
	[InlineData(1.0, 0.0, true, 95, 30)]
	[InlineData(-1.0, 1.0, true, 18, 48)]
	public void ACorner_IsOnTheEdgeOfARoundZone(double x, double y, bool isRound, double left, double top) => Assert.Equal((left, top), StickDot.Place(x, y, 100.0, 60.0, isRound));
}
