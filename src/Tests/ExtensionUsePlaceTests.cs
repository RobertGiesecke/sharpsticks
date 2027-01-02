using System.Collections.Immutable;
using System.Reflection;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>Where an extension is used, in words: nobody who uses the editor knows the paths of the file.</summary>
public class ExtensionUsePlaceTests
{
	private const string Custom = """ "type": "acme.one", "package": "Acme.All", "values": {} """;

	/// <summary>A custom type in every part that can have one.</summary>
	private static ProfileDocument Everywhere { get; } = WithLight(EditorProfiles.Change("Everywhere",
		$$"""
		"curves": { "soft": { "kind": "custom", "name": "Soft", {{Custom}} } },
		"computed": { "gear": { "name": "Gear", "type": "acme.one", "package": "Acme.All", "settings": {} } },
		"layers": [{ "id": "main" }, { "id": "landing", "name": "Landing", "onActivated": [{ "kind": "custom", {{Custom}} }], "onDeactivated": [{ "kind": "custom", {{Custom}} }] }],
		"layerControls": [],
		"routes": [{ "kind": "button", "id": "lamp", "layer": "main", "source": { "kind": "button", "device": "right", "button": 1 }, "target": { "kind": "custom", {{Custom}} } }],
		"valueOutputs": [
			{ "id": "green", "name": "Gear lamp", {{Custom}}, "rules": [
				{ "id": "a", "when": { "kind": "mode", "layer": "landing" }, "value": { "type": "acme.one", "package": "Acme.All" } },
				{ "id": "b", "when": { "kind": "mode", "layer": "main" }, "value": { "type": "acme.one", "package": "Acme.All" } }] },
			{ "id": "red", "name": "Fire lamp", {{Custom}} }],
		"companions": [{ "type": "acme.one", "package": "Acme.All", "settings": {} }]
		"""));

	private static readonly Extension _Row = new() { Id = "Acme.All" };

	[Fact]
	public void EveryUse_HasWords_AndLeadsToItsPlace()
	{
		var uses = PlaceText.OfUses(new("everywhere", 1, Everywhere), ExtensionUses.Of(Everywhere, _Row)).ToArray();

		Assert.All(uses, static use => Assert.DoesNotContain('[', use.Text));
		Assert.DoesNotContain(uses, static use => use.Text.StartsWith("Somewhere", StringComparison.Ordinal));
		Assert.Equal(["Output Fire lamp", "Output Gear lamp"], uses.Select(static use => use.Text).Where(static text => text.StartsWith("Output", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
		Assert.Equal((EditorTab.Outputs, ValueOutputEdits.Origin("green")), uses.Single(static use => use.Text == "Output Gear lamp").Place is { } lamp ? (lamp.Tab, lamp.Origin) : default);
		Assert.Equal((EditorTab.Devices, PlaceText.DeviceKey("left")), uses.Single(static use => use.Text == "Picture “Front” of Left stick").Place is { } picture ? (picture.Tab, picture.Device) : default);
	}

	/// <summary>A new part of the profile that can have a custom type has to be added above, and to the words.</summary>
	[Fact]
	public void ThePartsAbove_AreAllThatThereAre()
	{
		var parts = typeof(ProfileDocument).GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(static part => part.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null && HasCustom(part.PropertyType, []))
			.Select(static part => char.ToLowerInvariant(part.Name[0]) + part.Name[1..]).ToHashSet();
		// The lights in its pictures are free JSON.
		parts.Add("devices");

		Assert.Equal(parts.Order(), ExtensionUses.Of(Everywhere, _Row).Select(static use => use.Path[..use.Path.AsSpan().IndexOfAny('.', '[')]).Distinct().Order());
	}

	[Fact]
	public void AnUnknownPart_ShowsNoPath() =>
		Assert.Equal([("Somewhere in the profile", null)], PlaceText.OfUses(new("everywhere", 1, Everywhere), [new("later[3].thing", "acme.one", "Acme.All"), new("later[4]", "acme.one", "Acme.All")]));

	private static ProfileDocument WithLight(ProfileDocument document)
	{
		var zone = new PictureZone { Id = "z", X = 0.1, Y = 0.1, Width = 0.1, Height = 0.1, Light = new("acme.one", "Acme.All", "{}") };
		var picture = new DevicePicture { Id = "p", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = [zone] };
		return document with { Devices = document.Devices!.SetItem("left", DevicePictures.With(document.Devices["left"], [picture])) };
	}

	private static bool HasCustom(Type type, HashSet<Type> seen)
	{
		if (type.IsGenericType)
		{
			return type.GetGenericArguments().Any(argument => HasCustom(argument, seen));
		}

		if (type.Assembly != typeof(ProfileDocument).Assembly || !seen.Add(type))
		{
			return false;
		}

		return typeof(ICustomDto).IsAssignableFrom(type)
			|| type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(part => part.GetIndexParameters().Length == 0 && HasCustom(part.PropertyType, seen))
			|| type.IsAbstract && type.Assembly.GetTypes().Any(kind => kind.IsSubclassOf(type) && HasCustom(kind, seen));
	}
}
