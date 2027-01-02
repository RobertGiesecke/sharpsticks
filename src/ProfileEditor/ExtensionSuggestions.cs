using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The extensions that neither the profile nor all profiles have, and that are for some device or game.</summary>
public sealed class ExtensionSuggestions
{
	public static ExtensionSuggestions None { get; } = new();

	/// <summary>The user wants them.</summary>
	public bool IsOn { get; private init; }

	/// <summary>All of them, also those that the user doesn't want to be suggested.</summary>
	public ImmutableArray<SuggestedPackage> All { get; private init; } = [];

	private ImmutableArray<string> _Hidden = [];

	/// <param name="reply">The answer to extensions.list.</param>
	/// <param name="others">What is on this PC and not in use.</param>
	/// <param name="rows">What is in use.</param>
	internal static ExtensionSuggestions Read(JsonElement reply, ImmutableArray<Extension> others, ImmutableArray<Extension> rows)
	{
		if (!reply.TryGetProperty("suggestions", out var given))
		{
			return None;
		}

		ImmutableArray<SuggestedPackage> local = [..others.Where(static other => !other.IsTooNew && other.Newest is not null).Select(ExtensionFits.Of).Where(static package => package.Fit.IsForDevices || package.Fit.IsForGames)];
		return new()
		{
			IsOn = given.GetProperty("on").GetBoolean(),
			_Hidden = [..given.GetProperty("hidden").EnumerateArray().Select(static id => id.GetString()!)],
			All =
			[
				..local,
				..ExtensionList.ReadFound(given.GetProperty("online")).Where(found => !rows.Any(row => ProfileIds.Comparer.Equals(row.Id, found.Id)) && !others.Any(other => ProfileIds.Comparer.Equals(other.Id, found.Id)))
					.Select(ExtensionFits.Of),
			],
		};
	}

	/// <summary>What to suggest for a device, the best one first. Nothing if the user doesn't want any.</summary>
	public ImmutableArray<SuggestedPackage> For(ConnectedDevice? device) => IsOn && device is { VirtualOutput: false } && ExtensionFits.IdsOf(device.ProductGuid) is var (vendor, product)
		? [..SuggestedPackage.ForDevice(All, vendor, product).Where(package => !IsHidden(package.Id))]
		: [];

	/// <param name="program">A file name.</param>
	public ImmutableArray<SuggestedPackage> For(string program) => IsOn ? [..SuggestedPackage.ForProgram(All, program).Where(package => !IsHidden(package.Id))] : [];

	/// <summary>It is suggested, so the user can say that it shouldn't be.</summary>
	public bool CanHide(string id) => IsOn && !IsHidden(id);

	private bool IsHidden(string id) => _Hidden.Contains(id, ProfileIds.Comparer);
}

/// <summary>What extensions are for, seen from a profile.</summary>
internal static class ExtensionFits
{
	public static SuggestedPackage Of(Extension package) => new()
	{
		Id = package.Id, Version = package.HasSource ? null : package.Newest, IsLocal = true, IsOwnCode = package.HasSource, By = package.By ?? string.Empty, About = package.About ?? string.Empty,
		Title = package.Title, Fit = package.Fit,
	};

	public static SuggestedPackage Of(FoundExtension package) => new()
	{
		Id = package.Id, Version = package.Versions[0], By = package.By, About = package.About, Title = package.Title, Fit = package.Fit, IsVerified = package.IsVerified, Downloads = package.Downloads,
	};

	public static (int Vendor, int Product)? IdsOf(Guid? product) => product is { } guid && ProductGuidEncoder.TryDecode(guid, out var vendor, out var number) ? (vendor, number) : null;

	/// <summary>The programs that the profile names.</summary>
	public static ImmutableArray<string> ProgramsOf(Workspace work) => (work.Activation?.Programs).OrEmpty();

	/// <summary>The connected devices of the profile, and then the others that it doesn't ignore. Each with its key in the Devices tab.</summary>
	public static ImmutableArray<(string Name, string Key, ConnectedDevice Device)> Connected(Workspace work)
	{
		var view = DevicesView.Of(work);
		return
		[
			..view.Devices.Where(device => view.StateOf(device.Key) == DeviceState.Connected).Select(device => (Name: device.Value.Name ?? device.Key, Key: PlaceText.DeviceKey(device.Key), Device: view.Current(device.Key)))
				.Where(static device => device.Device is not null).Select(static device => (device.Name, device.Key, device.Device!)),
			..OtherDevices.Of(work).Select(static match => (OtherDevices.NameOf(match), DevicesChoices.HardwareKey(match.Current!), match.Current!)),
		];
	}

	/// <summary>The devices of the profile, connected or not, and what else is connected.</summary>
	private static ImmutableArray<(int Vendor, int Product)> DevicesOf(Workspace work)
	{
		var view = DevicesView.Of(work);
		return
		[
			..view.Devices.SelectMany(device => (device.Value.Identities?.Values ?? []).Select(static identity => identity.ProductGuid).Append(view.Current(device.Key)?.ProductGuid))
				.Concat(OtherDevices.Of(work).Select(static match => match.Current?.ProductGuid))
				.Select(static guid => IdsOf(guid)).OfType<(int, int)>().Distinct(),
		];
	}

	/// <summary>Says what an extension is for, see <see cref="PackageFit.Words"/>. Made once for a whole list.</summary>
	public static Func<PackageFit, ImmutableArray<string>> WordsFor(Workspace work)
	{
		var programs = ProgramsOf(work);
		(string, int, int)[] connected = [..Connected(work).Select(static device => (device.Name, Ids: IdsOf(device.Device.ProductGuid))).Where(static device => device.Ids is not null).Select(static device => (device.Name, device.Ids!.Value.Vendor, device.Ids.Value.Product))];
		return fit => fit.Words(programs, connected);
	}

	/// <summary>It is for a device or a program of the profile, or for a connected device.</summary>
	public static Func<PackageFit, bool> ForProfile(Workspace work)
	{
		var (devices, programs) = (DevicesOf(work), ProgramsOf(work));
		return fit => devices.Any(device => fit.ForDevice(device.Vendor, device.Product) != DeviceFit.None) || programs.Any(fit.IsForProgram);
	}

	/// <summary>Who has made it. Empty if nobody says so.</summary>
	public static string MakerOf(SuggestedPackage package) => package.IsOurs ? "SharpSticks" : package.By;

	/// <summary>Who has made it and where it is from, such as "made by acme, nuget.org".</summary>
	public static string Source(SuggestedPackage package) => package.IsOwnCode ? "your own code"
		: package.IsLocal ? package.By.Length > 0 ? $"made by {package.By}, a file on this PC" : "a file on this PC"
		: $"{(MakerOf(package) is { Length: > 0 } maker ? $"made by {maker}, " : null)}nuget.org{(package.IsPreview ? ", preview" : null)}";
}
