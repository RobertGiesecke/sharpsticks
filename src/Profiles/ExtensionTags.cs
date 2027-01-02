using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>
/// The tags of a package that say what the extension in it is for. They are only a hint for people who look for one. What a
/// class really works with is in its <c>[InputDevice]</c>.
/// </summary>
public static class ExtensionTags
{
	/// <summary>What a package has in its tags to be found at all. The projects that the app creates have it.</summary>
	// The only place with this text. Everything else, the README and the tests included, takes it from here.
	// The name is confirmed and stays as it is: a package that was published with it would not be found under another one.
	public const string Extension = "sharpsticks-extension";

	/// <summary>The extension reads the profiles of another program.</summary>
	public const string Import = "sharpsticks-import";

	/// <summary>The USB id of a maker follows, in four small hex digits.</summary>
	public const string Vendor = "sharpsticks-vendor-";

	/// <summary>The USB ids of a maker and of one of its products follow, in four small hex digits each.</summary>
	public const string Device = "sharpsticks-device-";

	/// <summary>The name of a program follows, without .exe, in small letters and with a - for each space.</summary>
	public const string Game = "sharpsticks-game-";

	private const string Ours = "sharpsticks-";
	private const int MaxLength = 100;

	/// <summary>Of one package. A stranger could write thousands.</summary>
	private const int MaxTags = 200;

	/// <summary>
	/// Many makers use these, because they came with a chip or were given away. So they say nothing about who made a device, and
	/// only count together with a product.
	/// </summary>
	public static ImmutableArray<int> SharedVendors { get; } = [0x0483, 0x1209, 0x16c0, 0x1d50];

	public static bool IsShared(int vendor) => SharedVendors.Contains(vendor);

	public static string ForVendor(int vendor) => string.Create(CultureInfo.InvariantCulture, $"{Vendor}{vendor:x4}");

	public static string ForDevice(int vendor, int product) => string.Create(CultureInfo.InvariantCulture, $"{Device}{vendor:x4}-{product:x4}");

	/// <param name="program">A file name such as <c>DCS.exe</c>, or the name of a game.</param>
	public static string ForGame(string program) => Game + NameOf(program);

	/// <summary>A program as it stands in a tag.</summary>
	public static string NameOf(string program) => WithoutExe(program).Replace(' ', '-').ToLowerInvariant();

	/// <summary>A program as people call it.</summary>
	public static string WithoutExe(string program)
	{
		var name = program.Trim();
		return (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).Trim();
	}

	/// <summary>Those of SharpSticks among the tags of a package, in small letters.</summary>
	/// <param name="tags">As the package has them: one each, or several in one text.</param>
	public static ImmutableArray<string> Of(IEnumerable<string> tags) =>
	[
		..tags.SelectMany(static text => text.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
			.Where(static tag => tag.Length <= MaxLength && tag.StartsWith(Ours, StringComparison.OrdinalIgnoreCase) && !tag.Any(char.IsControl))
			.Select(static tag => tag.ToLowerInvariant()).Distinct(StringComparer.Ordinal).Take(MaxTags),
	];

	/// <summary>
	/// The tags that a package should have for the makers and products that its classes ask for, and doesn't. Nothing for a maker of
	/// which it has any tag.
	/// </summary>
	/// <param name="tags">Those that it has.</param>
	/// <param name="devices">What the <c>[InputDevice]</c> of its classes say.</param>
	// The generator has the same rule for the warning while packing, see CustomTypesGenerator.
	public static ImmutableArray<string> Missing(ImmutableArray<string> tags, IEnumerable<(int Vendor, ImmutableArray<int> Products)> devices)
	{
		var missing = ImmutableArray.CreateBuilder<string>();
		foreach (var maker in devices.GroupBy(static device => device.Vendor).OrderBy(static maker => maker.Key))
		{
			if (tags.OrEmpty().Any(tag => tag == ForVendor(maker.Key) && !IsShared(maker.Key) || tag.StartsWith($"{Device}{maker.Key:x4}-", StringComparison.Ordinal)))
			{
				continue;
			}

			if (maker.Any(static device => device.Products.IsDefaultOrEmpty))
			{
				missing.Add(IsShared(maker.Key) ? $"{Device}{maker.Key:x4}-<product>" : ForVendor(maker.Key));
			}
			else
			{
				missing.AddRange(maker.SelectMany(static device => device.Products).Distinct().Order().Select(product => ForDevice(maker.Key, product)));
			}
		}

		return missing.ToImmutable();
	}
}

/// <summary>How well a package fits a device.</summary>
public enum DeviceFit
{
	None,

	/// <summary>It is for about everything of this maker.</summary>
	Maker,

	/// <summary>It names exactly this one.</summary>
	Device,
}

/// <summary>What a package says it is for, read from its tags.</summary>
public sealed record PackageFit
{
	public static PackageFit Nothing { get; } = new();

	/// <summary>Without those that many makers share.</summary>
	public ImmutableArray<int> Vendors { get; private init; } = [];

	public ImmutableArray<(int Vendor, int Product)> Devices { get; private init; } = [];

	/// <summary>As in the tags, so without .exe and with a - for each space.</summary>
	public ImmutableArray<string> Games { get; private init; } = [];

	/// <summary>It reads the profiles of another program.</summary>
	public bool Imports { get; private init; }

	public bool IsForDevices => Vendors.Length > 0 || Devices.Length > 0;
	public bool IsForGames => Games.Length > 0;

	/// <param name="tags">What <see cref="ExtensionTags.Of"/> has left.</param>
	public static PackageFit Of(ImmutableArray<string> tags)
	{
		if (tags.IsDefaultOrEmpty)
		{
			return Nothing;
		}

		var vendors = ImmutableArray.CreateBuilder<int>();
		var devices = ImmutableArray.CreateBuilder<(int, int)>();
		var games = ImmutableArray.CreateBuilder<string>();
		foreach (var tag in tags)
		{
			if (tag.StartsWith(ExtensionTags.Vendor, StringComparison.Ordinal))
			{
				if (Number(tag.AsSpan(ExtensionTags.Vendor.Length)) is { } vendor && !ExtensionTags.IsShared(vendor))
				{
					vendors.Add(vendor);
				}
			}
			else if (tag.StartsWith(ExtensionTags.Device, StringComparison.Ordinal))
			{
				var ids = tag.AsSpan(ExtensionTags.Device.Length);
				if (ids.Length == 9 && ids[4] == '-' && Number(ids[..4]) is { } maker && Number(ids[5..]) is { } product)
				{
					devices.Add((maker, product));
				}
			}
			else if (tag.StartsWith(ExtensionTags.Game, StringComparison.Ordinal) && ExtensionTags.NameOf(tag[ExtensionTags.Game.Length..]) is { Length: > 0 } game)
			{
				games.Add(game);
			}
		}

		return new()
		{
			Vendors = vendors.ToImmutable(), Devices = devices.ToImmutable(), Games = [..games.Distinct(StringComparer.Ordinal)],
			Imports = tags.Contains(ExtensionTags.Import),
		};

		static int? Number(ReadOnlySpan<char> text) =>
			text.Length == 4 && int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number) ? number : null;
	}

	public DeviceFit ForDevice(int vendor, int product) => Devices.Contains((vendor, product)) ? DeviceFit.Device
		: Vendors.Contains(vendor) ? DeviceFit.Maker
		: DeviceFit.None;

	/// <param name="program">A file name, with or without .exe.</param>
	public bool IsForProgram(string program) => Games.Length > 0 && Games.Contains(ExtensionTags.NameOf(program));

	/// <summary>The makers that it is for in a few words each, such as "Virpil devices". One without a name here only if it is for all that it makes.</summary>
	public ImmutableArray<string> Makers => [..KnownMakers, ..OtherMakers];

	/// <summary>What it is for in a few words each, such as "DCS" and "Virpil devices". The games first.</summary>
	/// <param name="programs">Those of the profile. A game that is among them is spelled as there.</param>
	/// <param name="connected">The devices that are connected. One whose maker has no name here is called by its own.</param>
	public ImmutableArray<string> Words(IReadOnlyCollection<string> programs, IReadOnlyCollection<(string Name, int Vendor, int Product)> connected)
	{
		ImmutableArray<string> names = [..connected.Where(device => DeviceMakers.NameOf(device.Vendor) is null && ForDevice(device.Vendor, device.Product) != DeviceFit.None).Select(static device => device.Name).Distinct()];
		var others = Devices.Count(device => DeviceMakers.NameOf(device.Vendor) is null && !Vendors.Contains(device.Vendor));
		return
		[
			..Games.Select(game => programs.FirstOrDefault(program => ExtensionTags.NameOf(program) == game) is { } program ? ExtensionTags.WithoutExe(program) : game),
			..KnownMakers,
			..names,
			..names.IsEmpty ? OtherMakers : [],
			..names.IsEmpty && others > 0 ? [others == 1 ? "1 device" : $"{others} devices"] : Array.Empty<string>(),
		];
	}

	private IEnumerable<string> KnownMakers => Vendors.Concat(Devices.Select(static device => device.Vendor)).Distinct().Select(DeviceMakers.NameOf).OfType<string>().Select(static name => $"{name} devices");

	private IEnumerable<string> OtherMakers => Vendors.Where(static vendor => DeviceMakers.NameOf(vendor) is null).Distinct().Select(static vendor => string.Create(CultureInfo.InvariantCulture, $"devices of maker {vendor:x4}"));
}

/// <summary>Names of makers that many players know. What isn't here is called by its number.</summary>
public static class DeviceMakers
{
	private static readonly ImmutableDictionary<int, string> _Names = new Dictionary<int, string>
	{
		[0x044f] = "Thrustmaster", [0x045e] = "Microsoft", [0x046d] = "Logitech", [0x054c] = "Sony", [0x068e] = "CH Products", [0x06a3] = "Saitek",
		[0x0738] = "Mad Catz", [0x0eb7] = "Fanatec", [0x10f5] = "Turtle Beach", [0x231d] = "VKB", [0x294b] = "Honeycomb", [0x3344] = "Virpil",
		[0x346e] = "Moza", [0x4098] = "Winwing",
	}.ToImmutableDictionary();

	/// <returns>Null if nobody here knows it, or if several makers share the number.</returns>
	public static string? NameOf(int vendor) => _Names.GetValueOrDefault(vendor);
}
