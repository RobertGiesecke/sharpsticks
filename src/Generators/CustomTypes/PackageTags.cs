using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SharpSticks.Generators.CustomTypes;

/// <summary>
/// The tags of a package that say for which devices it is. SharpSticks suggests it to people who have one of them, so the
/// package needs those of the makers that its classes ask for.
/// </summary>
/// <remarks>The same rule as in ExtensionTags of SharpSticks.Profiles, which this project can't use. A test compares them.</remarks>
internal static class PackageTags
{
	private const string Vendor = "sharpsticks-vendor-";
	private const string Device = "sharpsticks-device-";

	/// <summary>Many makers use these, so a tag for one of them alone says nothing.</summary>
	private static readonly int[] Shared = [0x0483, 0x1209, 0x16c0, 0x1d50];

	/// <summary>The makers of which the package has no tag, each with the tags to add and a class that asks for it.</summary>
	/// <param name="tags">Those of the package, with spaces between them.</param>
	public static IEnumerable<(CustomTypeModel Type, string Maker, string Missing)> Missing(string tags, IEnumerable<CustomTypeModel> types)
	{
		var known = tags.ToLowerInvariant().Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
		foreach (var maker in types.SelectMany(static type => type.Settings.Where(static setting => setting.Vendor is not null).Select(setting => (Type: type, Vendor: setting.Vendor!.Value, setting.Products)))
			         .GroupBy(static asks => asks.Vendor).OrderBy(static maker => maker.Key))
		{
			var number = Hex(maker.Key);
			if (known.Any(tag => tag == Vendor + number && !Shared.Contains(maker.Key) || tag.StartsWith($"{Device}{number}-", StringComparison.Ordinal)))
			{
				continue;
			}

			var missing = !maker.All(static asks => asks.Products is not null) ? Shared.Contains(maker.Key) ? $"{Device}{number}-<product>" : Vendor + number
				: string.Join(" ", maker.SelectMany(static asks => asks.Products!.Split([','], StringSplitOptions.RemoveEmptyEntries))
					.Select(static product => int.Parse(product.Trim(), CultureInfo.InvariantCulture)).Distinct().OrderBy(static product => product).Select(product => $"{Device}{number}-{Hex(product)}"));
			yield return (maker.First().Type, number, missing);
		}

		static string Hex(int id) => id.ToString("x4", CultureInfo.InvariantCulture);
	}
}
