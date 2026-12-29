using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Says which properties of a device of the profile led to a connected device, or why none did.</summary>
public static class FoundBy
{
	/// <param name="match">From <see cref="DeviceMatch.Find"/>.</param>
	/// <param name="stored">What the profile has of the device on this system. Null if it is only known from the other one.</param>
	/// <param name="otherSystem">What the other system is called.</param>
	/// <param name="isStoredAnew">Whether the next save stores the id of today. Not for the devices of a shared file.</param>
	/// <returns>Null if nothing was looked for, or as long as nobody knows what is connected.</returns>
	public static string? Text(DeviceMatch match, DeviceIdentityDto? stored, string otherSystem, bool isStoredAnew)
	{
		// The other system's entry only counts with a product ID.
		var product = stored is { ProductGuid: null } ? "product name" : "product ID";
		var hasInstance = stored?.InstanceGuid is not null;
		return match switch
		{
			{ By: DeviceMatchBy.Instance, Fitting: > 1 } => $"Instance ID and {product}, but {Devices(match.Fitting)} have both",
			{ By: DeviceMatchBy.Instance } => $"Instance ID and {product}",
			{ By: DeviceMatchBy.FormerInstance, Fitting: > 1 } => $"Its former instance ID and {product}, but {Devices(match.Fitting)} have both",
			{ By: DeviceMatchBy.FormerInstance } => $"Its former instance ID and {product}.{(isStoredAnew ? " The next save stores the new one." : null)}",
			{ By: DeviceMatchBy.Product, Fitting: > 1 } => $"{Capital(product)} matches {Devices(match.Fitting)}. {WhyNoInstance()}",
			{ By: DeviceMatchBy.Product, Seeking: > 1 } => $"{Capital(product)} matches one connected device, but {Number(match.Seeking)} devices of the profile look for it. {WhyNoInstance()}",
			{ By: DeviceMatchBy.Product, OfProduct: > 1 } => $"{Capital(product)}, the only one left: the others were found by their instance ID. {WhyNoInstance()}",
			{ By: DeviceMatchBy.Product } => $"{Capital(product)}, the only one connected. {WhyNoInstance()}",
			{ Match: DeviceMatchKind.Missing, OfProduct: 0 } => hasInstance
				? $"Looked for its instance ID and {product}, then the {product} alone. No connected device has that {product}."
				: $"Looked for its {product}. No connected device has it.",
			{ Match: DeviceMatchKind.Missing, OfProduct: > 0 } => $"{Capital(product)} matches {Devices(match.OfProduct)}, but other devices of the profile were found there. {WhyNoInstance()}",
			_ => null,
		};

		string WhyNoInstance() => stored is null ? $"The profile knows it from {otherSystem} only, and instance IDs are different there."
			: hasInstance ? "No connected device has the saved instance ID."
			: "The profile has no instance ID of it.";
	}

	private static string Devices(int? count) => count == 1 ? "one connected device" : $"{Number(count)} connected devices";

	private static string Number(int? count) => count switch
	{
		2 => "two",
		3 => "three",
		_ => (count ?? 0).ToString(CultureInfo.InvariantCulture),
	};

	private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
