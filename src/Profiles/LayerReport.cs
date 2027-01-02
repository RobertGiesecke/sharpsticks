using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>Why an inherited route doesn't work in a layer. In the order in which reasons of one layer are listed.</summary>
public enum HideKind
{
	Replaced,
	RouteBlocked,
	InputBlocked,
	SameSource,
	SameTarget,
	OutputAxisTaken,
}

public sealed record HideReason
{
	public required HideKind Kind { get; init; }

	/// <summary>The layer that hides the route.</summary>
	public required LayerDto Layer { get; init; }

	/// <summary>How many steps the layer is above the one that was asked about.</summary>
	public required int Distance { get; init; }

	/// <summary>The route that hides the other one. Null for a block.</summary>
	public RouteDto? By { get; init; }

	/// <summary>Null unless it is a block.</summary>
	public BlockDto? Block { get; init; }
}

/// <summary>A route in a layer, or a part of one: each zone, and each output axis of a route with two.</summary>
public sealed record RouteStatus
{
	public required RouteDto Route { get; init; }
	public ZoneDto? Zone { get; init; }

	/// <summary>The layer the route is set in.</summary>
	public required LayerDto From { get; init; }

	public required int Distance { get; init; }

	/// <summary>All reasons, the nearest layer first. Without the first one, the next would still hide the route.</summary>
	public ImmutableArray<HideReason> HiddenBy { get; init; } = [];

	public bool IsActive => HiddenBy.IsEmpty;
}

/// <summary>
/// Which routes work in a layer, and why the others don't. Needs neither devices nor a runtime. These are
/// the rules of the runtime's LayerRoutingTable; a change to one belongs in the other.
/// </summary>
public sealed record LayerReport
{
	private sealed record Part(RouteStatus Status, object? Source, object? Target, bool IsExclusive)
	{
		/// <summary>A zone without an output is no route in the runtime, so it hides none.</summary>
		public bool SendsNothing => Status is { Zone.Target: null } || Status is { Zone: null, Route: not ZonesRouteDto } && Status.Route.SendsNothing();
	}

	/// <summary>The layer itself first, the main layer last. It ends at one that takes over nothing.</summary>
	public required ImmutableArray<LayerDto> Ancestry { get; init; }

	/// <summary>The routes of the layer and of all it is based on, the nearest layer first.</summary>
	public required ImmutableArray<RouteStatus> Routes { get; init; }

	public static LayerReport For(ProfileDocument document, LayerDto layer)
	{
		var layers = document.Layers.OrEmpty();
		var ancestry = Ancestors(layers, layer);
		var routes = document.Routes.OrEmpty().ToLookup(static route => route.Layer, ProfileIds.Comparer);
		var keys = new Keys(document.Computed);
		ImmutableArray<Level> levels =
		[
			..ancestry.Select((current, distance) => new Level(current, distance, [..routes[current.Id]],
				[..routes[current.Id].SelectMany(route => Parts(route, current, distance, keys))], keys)),
		];

		// The base layers first: what a layer takes out depends on what works in its base. Above the first
		// layer that takes something out there is nothing to find.
		var stillHidden = new Reasons<Part>(ReferenceEqualityComparer.Instance);
		var first = levels.LastOrDefault(static level => level.TakesOut)?.Distance ?? -1;
		for (var start = Math.Min(first + 1, levels.Length - 1); start > 0; start--)
		{
			KeepHidden(levels[start - 1], levels[start..], Find(levels[start..], stillHidden), stillHidden);
		}

		return new() { Ancestry = ancestry, Routes = Find(levels, stillHidden) };
	}

	/// <summary>One layer of the ancestry with its own routes.</summary>
	private sealed record Level(LayerDto Layer, int Distance, ImmutableArray<RouteDto> Routes, ImmutableArray<Part> Parts, Keys Keys)
	{
		public bool TakesOut => Layer.Blocks.OrEmpty().Length > 0 || Routes.Any(static route => route.Replaces is not null && !route.SendsNothing());
	}

	/// <summary>
	/// A layer that replaces or blocks a route that worked in its base: what the route hid there stays
	/// hidden. Otherwise blocking a route would bring back the one that it took the place of.
	/// </summary>
	/// <param name="level">The layer that takes routes out.</param>
	/// <param name="bases">What it is based on.</param>
	/// <param name="statuses">What works in its base, in the order of <paramref name="bases"/>.</param>
	/// <param name="stillHidden">Gets the new reasons.</param>
	private static void KeepHidden(Level level, ImmutableArray<Level> bases, ImmutableArray<RouteStatus> statuses, Reasons<Part> stillHidden)
	{
		var takenOut = new TakenOut();
		takenOut.Add(level);
		Part[] inherited = [..bases.SelectMany(static other => other.Parts)];
		foreach (var (part, status) in inherited.Zip(statuses))
		{
			if (!status.IsActive || part.SendsNothing || !takenOut.Of(part).Any())
			{
				continue;
			}

			var home = part.Status.From;
			foreach (var other in inherited.Where(other => other.Status.Distance > part.Status.Distance))
			{
				if ((home.HideSameSource ?? true) && part.Status.Route.Replaces is null && part.Source is not null && part.Source.Equals(other.Source))
				{
					stillHidden.Add(other, By(part, HideKind.SameSource));
				}

				if (part.Target is null || !part.Target.Equals(other.Target))
				{
					continue;
				}

				if (home.HideSameTarget ?? false)
				{
					stillHidden.Add(other, By(part, HideKind.SameTarget));
				}

				if (part.IsExclusive && other.IsExclusive)
				{
					stillHidden.Add(other, By(part, HideKind.OutputAxisTaken));
				}
			}
		}
	}

	private static HideReason By(Part part, HideKind kind) =>
		new() { Kind = kind, Layer = part.Status.From, Distance = part.Status.Distance, By = part.Status.Route };

	/// <summary>What works in the first of the layers.</summary>
	private static ImmutableArray<RouteStatus> Find(ImmutableArray<Level> levels, Reasons<Part> stillHidden)
	{
		var result = ImmutableArray.CreateBuilder<RouteStatus>();

		// What the layers so far hide from the ones above them.
		var takenOut = new TakenOut();
		var sources = new Reasons<object>();
		var targets = new Reasons<object>();
		var claimedAxes = new Reasons<object>();
		foreach (var level in levels)
		{
			var working = new List<Part>();
			foreach (var part in level.Parts)
			{
				ImmutableArray<HideReason> hiddenBy =
				[
					..takenOut.Of(part)
						.Concat(stillHidden.Of(part))
						.Concat(sources.Of(part.Source))
						.Concat(targets.Of(part.Target))
						.Concat(part.IsExclusive ? claimedAxes.Of(part.Target) : [])
						.OrderBy(static reason => reason.Distance)
						.ThenBy(static reason => reason.Kind),
				];
				result.Add(part.Status with { HiddenBy = hiddenBy });
				if (hiddenBy.IsEmpty)
				{
					working.Add(part);
				}
			}

			foreach (var part in working.Where(static part => !part.SendsNothing))
			{
				if ((level.Layer.HideSameSource ?? true) && part.Status.Route.Replaces is null)
				{
					sources.Add(part.Source, By(part, HideKind.SameSource));
				}

				if (level.Layer.HideSameTarget ?? false)
				{
					targets.Add(part.Target, By(part, HideKind.SameTarget));
				}

				if (part.IsExclusive)
				{
					claimedAxes.Add(part.Target, By(part, HideKind.OutputAxisTaken));
				}
			}

			takenOut.Add(level);
		}

		return result.ToImmutable();
	}

	/// <summary>What layers replace or block by name or by input.</summary>
	private sealed class TakenOut
	{
		private readonly Reasons<string> _Named = new(ProfileIds.Comparer);
		private readonly Reasons<object> _BlockedSources = new();

		public void Add(Level level)
		{
			foreach (var route in level.Routes.Where(static route => !route.SendsNothing()))
			{
				foreach (var id in route.Replaces.OrEmpty())
				{
					_Named.Add(id, new() { Kind = HideKind.Replaced, Layer = level.Layer, Distance = level.Distance, By = route });
				}
			}

			foreach (var block in level.Layer.Blocks.OrEmpty())
			{
				_Named.Add(block.Route, new() { Kind = HideKind.RouteBlocked, Layer = level.Layer, Distance = level.Distance, Block = block });
				_BlockedSources.Add(
					block.Axis is { } axis ? level.Keys.KeyOf(axis) : block.Button is { } button ? level.Keys.KeyOf(button) : null,
					new() { Kind = HideKind.InputBlocked, Layer = level.Layer, Distance = level.Distance, Block = block });
			}
		}

		public IEnumerable<HideReason> Of(Part part) =>
			_Named.Of(part.Status.Route.Id).Concat(_Named.Of(part.Status.Zone?.Id)).Concat(_BlockedSources.Of(part.Source));
	}

	private sealed class Reasons<TKey>(IEqualityComparer<TKey>? comparer = null) where TKey : class
	{
		private readonly Dictionary<TKey, List<HideReason>> _Reasons = new(comparer);

		public void Add(TKey? key, HideReason reason)
		{
			if (key is null)
			{
				return;
			}

			if (!_Reasons.TryGetValue(key, out var reasons))
			{
				_Reasons.Add(key, reasons = []);
			}

			reasons.Add(reason);
		}

		public IEnumerable<HideReason> Of(TKey? key) => key is not null && _Reasons.TryGetValue(key, out var reasons) ? reasons : [];
	}

	/// <summary>Whose routes a mode uses. One that takes over nothing is active together with its base, but has none of it.</summary>
	private static ImmutableArray<LayerDto> Ancestors(ImmutableArray<LayerDto> layers, LayerDto layer)
	{
		var ancestry = ImmutableArray.CreateBuilder<LayerDto>();
		for (var current = layer; current is not null && !ancestry.Contains(current);)
		{
			ancestry.Add(current);
			var parent = current.Base ?? LayerDto.MainId;
			current = ProfileIds.IsMain(current.Id) || current.TakesOverNothing == true
				? null
				: layers.FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Id, parent));
		}

		return ancestry.ToImmutable();
	}

	private static IEnumerable<Part> Parts(RouteDto route, LayerDto from, int distance, Keys keys)
	{
		return route switch
		{
			ButtonRouteDto button => [Of(keys.KeyOf(button.Source), KeyOf(button.Target))],
			AxisRouteDto axis => [ToAxis(keys.KeyOf(axis.Source), axis.Target)],
			ZonesRouteDto zones => zones.Zones.OrEmpty().Select(zone => Of(keys.KeyOf(zones.Source), zone.Target is { } target ? KeyOf(target) : null, zone)),
			AxisToMouseRouteDto mouse => [Of(keys.KeyOf(mouse.Source), mouse.Direction)],
			AxisToScrollRouteDto scroll => [Of(keys.KeyOf(scroll.Source), (scroll.Axis, scroll.Unit ?? MouseScrollUnit.Notch))],
			MacroRouteDto macro => [Of(keys.KeyOf(macro.Source), null)],
			StepsRouteDto steps when steps.SendsNothing() => [Of(keys.KeyOf(steps.Source), null)],
			StepsRouteDto steps => [..((ButtonTargetDto?[])[steps.More, steps.Less]).OfType<ButtonTargetDto>().Select(target => Of(keys.KeyOf(steps.Source), KeyOf(target)))],
			// Only the first input counts as the route's input.
			MergedAxisRouteDto merged => [ToAxis(keys.KeyOf(merged.First.Source), merged.Target)],
			FineAxisRouteDto fine => [ToAxis(keys.KeyOf(fine.Source), fine.Coarse), ToAxis(keys.KeyOf(fine.Source), fine.Fine)],
			// Both directions on one axis are a single route.
			AbsoluteRelativeRouteDto relative when KeyOf(relative.Increase).Equals(KeyOf(relative.Decrease)) =>
				[ToAxis(keys.KeyOf(relative.Source), relative.Increase)],
			AbsoluteRelativeRouteDto relative =>
				[ToAxis(keys.KeyOf(relative.Source), relative.Increase), ToAxis(keys.KeyOf(relative.Source), relative.Decrease)],
			SplitAxisRouteDto split when split.SendsNothing() => [Of(keys.KeyOf(split.Source), null)],
			SplitAxisRouteDto split =>
				[..((AxisTargetDto?[])[split.Lower.Target, split.Upper.Target]).OfType<AxisTargetDto>().Select(target => ToAxis(keys.KeyOf(split.Source), target))],
			_ => [Of(null, null)],
		};

		Part Of(object? source, object? target, ZoneDto? zone = null) =>
			new(new() { Route = route, Zone = zone, From = from, Distance = distance }, source, target, false);

		Part ToAxis(object? source, AxisTargetDto target) => Of(source, KeyOf(target)) with { IsExclusive = true };
	}

	// What the runtime compares. It fills in the usual values that a profile leaves out, and compares a
	// joystick axis or a computed one without its settings. Computed sources are records, also those of the user, so two
	// with the same type and settings are one source.
	private sealed class Keys(ImmutableSortedDictionary<string, ComputedSourceDto>? computed)
	{
		public object KeyOf(AxisSourceDto source) => source switch
		{
			ComputedAxisSourceDto axis => ComputedKey(axis.Source, computed?.Count ?? 0),
			DeviceAxisSourceDto axis => (ProfileIds.Normalize(axis.Device), axis.Axis),
			MouseAxisSourceDto mouse =>
				(mouse.Axis, mouse.Mode ?? MouseAxisMode.VirtualStick, mouse.CountsPerUnit ?? MouseAxisBinding.DefaultCountsPerUnit,
					mouse.Invert ?? false, mouse.Recenter is { } recenter ? KeyOf(recenter) : null),
			_ => source,
		};

		public object KeyOf(ButtonSourceDto source) => BuiltInSources.Resolve(source, computed) switch
		{
			// Another way to press the same button is another input: a tap doesn't hide a route of the button itself.
			PressSourceDto press => (press.How, press.Ms, press.PulseMs, press.Settings, KeyOf(press.Source), press.While is { } condition ? KeyOf(condition) : null),
			DeviceButtonSourceDto button => button with { Device = ProfileIds.Normalize(button.Device) },
			HatSourceDto hat => hat with { Device = ProfileIds.Normalize(hat.Device) },
			ProcessSourceDto process => process with { Program = process.Program.Trim() },
			ComputedButtonSourceDto state => ComputedKey(state.Source, computed?.Count ?? 0),
			var other => other,
		};

		/// <param name="id">Of the entry.</param>
		/// <param name="depth">How far to follow sources that read others. One that leads back to itself is an error, but this has to end for it too.</param>
		private string ComputedKey(string id, int depth)
		{
			if (depth <= 0 || computed is null || !computed.TryGetValue(id, out var source))
			{
				return $"unknown {id}";
			}

			var text = new StringBuilder().Append(source.Type).Append('|').Append(source.Package?.ToLowerInvariant()).Append('|').Append(source.Inverted == true);
			Add(text, source.Settings, depth - 1);
			return text.ToString();
		}

		// The settings in one order and way of writing. A setting that has its usual value counts as other than one that is left out.
		private void Add(StringBuilder text, JsonNode? node, int depth)
		{
			switch (node)
			{
				case JsonObject other when other["kind"] is JsonValue kind && kind.TryGetValue<string>(out var name) && name == ComputedSourceDto.Kind
				                           && other["source"] is JsonValue source && source.TryGetValue<string>(out var id):
					text.Append('(').Append(ComputedKey(id, depth)).Append(')');
					foreach (var (key, value) in other.Where(static setting => setting.Key is not ("kind" or "source")).OrderBy(static setting => setting.Key, StringComparer.Ordinal))
					{
						Add(text.Append(key).Append(':'), value, depth);
					}

					break;
				case JsonObject settings:
					text.Append('{');
					foreach (var (key, value) in settings.OrderBy(static setting => setting.Key, StringComparer.Ordinal))
					{
						Add(text.Append(key).Append(':'), value, depth);
						text.Append(',');
					}

					text.Append('}');
					break;
				case JsonArray items:
					text.Append('[');
					foreach (var item in items)
					{
						Add(text, item, depth);
						text.Append(',');
					}

					text.Append(']');
					break;
				case JsonValue value when value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<double>(out var number):
					text.Append(number.ToString("R", CultureInfo.InvariantCulture));
					break;
				default:
					text.Append(node?.ToJsonString() ?? "null");
					break;
			}
		}
	}

	private static object KeyOf(AxisTargetDto target) => target with { Output = ProfileIds.Normalize(target.Output) };

	private static object KeyOf(ButtonTargetDto target) => target switch
	{
		OutputButtonTargetDto button => button with { Output = ProfileIds.Normalize(button.Output) },
		OutputHatTargetDto hat => hat with { Output = ProfileIds.Normalize(hat.Output) },
		ScrollTargetDto scroll => scroll with { Amount = scroll.Amount ?? 1, Unit = scroll.Unit ?? MouseScrollUnit.Notch },
		_ => target,
	};
}
