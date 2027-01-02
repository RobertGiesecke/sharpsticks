using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What has a shared modifier itself. What only reaches it through another one counts for that other one.</summary>
public sealed record SharedUses
{
	public static SharedUses None { get; } = new();

	/// <summary>The ids of the routes, in the order of the profile.</summary>
	public ImmutableArray<string> Routes { get; init; } = [];

	/// <summary>The ids of other shared modifiers.</summary>
	public ImmutableArray<string> Modifiers { get; init; } = [];

	/// <summary>Everything else, which are settings of extensions. Each is a path such as "computed.x" or "valueOutputs[2]".</summary>
	public ImmutableArray<string> Settings { get; init; } = [];

	public bool IsNone => Routes.IsEmpty && Modifiers.IsEmpty && Settings.IsEmpty;

	/// <summary>Such as "3 routes, 1 modifier".</summary>
	public string Text => IsNone ? "Not used" : string.Join(", ", new[] { Count(Routes, "route"), Count(Modifiers, "modifier"), Count(Settings, "setting") }.Where(static text => text.Length > 0));

	/// <summary>The same as part of a sentence: "3 routes and 1 modifier use it."</summary>
	public string Sentence
	{
		get
		{
			string[] all = [..new[] { Count(Routes, "route"), Count(Modifiers, "other modifier"), Count(Settings, "setting") }.Where(static text => text.Length > 0)];
			return all.Length == 0 ? "Nothing uses it."
				: $"{(all.Length == 1 ? all[0] : $"{string.Join(", ", all[..^1])} and {all[^1]}")} {(Routes.Length + Modifiers.Length + Settings.Length == 1 ? "uses" : "use")} it.";
		}
	}

	internal static string Count(ImmutableArray<string> ids, string word) => ids.IsEmpty ? string.Empty : Count(ids.Length, word);

	internal static string Count(int count, string word) => string.Create(CultureInfo.InvariantCulture, $"{count} {word}{(count == 1 ? null : "s")}");
}

/// <summary>Finds what names the shared modifiers, and changes that.</summary>
public static class SharedReferences
{
	private const string Kind = "kind";
	private const string Reference = "ref";
	private const string Curve = "curve";
	private const string Steps = "steps";
	private const string Curves = "curves";

	// What each part of a profile names. The parts are never changed, only exchanged, so while one dial moves only its own part is read again.
	private static readonly ConditionalWeakTable<object, string[]> _Named = [];

	private static (ProfileDocument Document, Dictionary<string, SharedUses> Uses)[]? _Last;

	/// <summary>What uses one of the shared modifiers of the profile.</summary>
	public static SharedUses Of(ProfileDocument document, string id)
	{
		if (_Last is not [var last] || !ReferenceEquals(last.Document, document))
		{
			last = (document, Find(document));
			_Last = [last];
		}

		return last.Uses.GetValueOrDefault(id) ?? SharedUses.None;
	}

	/// <summary>All routes that a change of it changes, also those that have it through another shared one.</summary>
	public static int RoutesReached(ProfileDocument document, string id) => DetailsCurves.Uses(document, id);

	private static Dictionary<string, SharedUses> Find(ProfileDocument document)
	{
		var found = new Dictionary<string, SharedUses>(ProfileIds.Comparer);
		if (document.Curves is not { IsEmpty: false } curves)
		{
			return found;
		}

		Read(document);
		foreach (var route in document.Routes.OrEmpty())
		{
			Add(route, uses => uses with { Routes = uses.Routes.Add(route.Id) });
		}

		foreach (var (id, modifier) in curves)
		{
			// One that names itself is a mistake in the file and no use.
			Add(modifier, uses => uses with { Modifiers = uses.Modifiers.Add(id) }, id);
		}

		foreach (var (path, item) in Others(document))
		{
			Add(item, uses => uses with { Settings = uses.Settings.Add(path) });
		}

		return found;

		void Add(object item, Func<SharedUses, SharedUses> change, string? except = null)
		{
			foreach (var id in _Named.TryGetValue(item, out var ids) ? ids : [])
			{
				if (!ProfileIds.Comparer.Equals(id, except))
				{
					found[id] = change(found.GetValueOrDefault(id) ?? SharedUses.None);
				}
			}
		}
	}

	// What is neither a route nor a shared modifier and can have a setting that names one.
	private static IEnumerable<(string Path, object Item)> Others(ProfileDocument document) =>
	[
		..(document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).Select(static entry => ($"{ComputedInputs.Group}.{entry.Key}", (object)entry.Value)),
		..document.ValueOutputs.OrEmpty().Select(static (output, index) => (At(ValueOutputEdits.Part, index), (object)output)),
		..document.Layers.OrEmpty().Select(static (layer, index) => (At("layers", index), (object)layer)),
		..document.LayerControls.OrEmpty().Select(static (control, index) => (At("layerControls", index), (object)control)),
	];

	private static string At(string list, int index) => string.Create(CultureInfo.InvariantCulture, $"{list}[{index}]");

	/// <summary>Looks into the parts that are new. They can have a reference anywhere, also in the settings of custom types, and the text has them all.</summary>
	private static void Read(ProfileDocument document)
	{
		ImmutableArray<RouteDto> routes = [..document.Routes.OrEmpty().Where(IsNew)];
		var curves = Fresh(document.Curves);
		var computed = Fresh(document.Computed);
		ImmutableArray<ValueOutputDto> outputs = [..document.ValueOutputs.OrEmpty().Where(IsNew)];
		ImmutableArray<LayerDto> layers = [..document.Layers.OrEmpty().Where(IsNew)];
		ImmutableArray<LayerControlDto> controls = [..document.LayerControls.OrEmpty().Where(IsNew)];
		if (routes.IsEmpty && curves is null && computed is null && outputs.IsEmpty && layers.IsEmpty && controls.IsEmpty)
		{
			return;
		}

		var json = JsonNode.Parse(ProfileJson.Write(new ProfileDocument
		{
			FormatVersion = document.FormatVersion, Id = document.Id, Routes = routes, Curves = curves, Computed = computed, ValueOutputs = outputs, Layers = layers, LayerControls = controls,
		}))!;
		List("routes", routes);
		List(ValueOutputEdits.Part, outputs);
		List("layers", layers);
		List("layerControls", controls);
		Map(Curves, curves);
		Map(ComputedInputs.Group, computed);

		static bool IsNew(object item) => !_Named.TryGetValue(item, out _);

		static ImmutableSortedDictionary<string, T>? Fresh<T>(ImmutableSortedDictionary<string, T>? all) where T : class
		{
			var old = all?.Where(static entry => !IsNew(entry.Value)).Select(static entry => entry.Key).ToList();
			return all is null || old!.Count == all.Count ? null : all.RemoveRange(old);
		}

		void List<T>(string name, ImmutableArray<T> items) where T : class
		{
			for (var index = 0; index < items.Length; index++)
			{
				_Named.AddOrUpdate(items[index], Names(json[name]?[index]));
			}
		}

		void Map<T>(string name, ImmutableSortedDictionary<string, T>? items) where T : class
		{
			foreach (var (id, item) in items ?? ImmutableSortedDictionary<string, T>.Empty)
			{
				_Named.AddOrUpdate(item, Names(json[name]?[id]));
			}
		}
	}

	private static string[] Names(JsonNode? node)
	{
		List<string>? found = null;
		Walk(node);
		return found is null ? [] : [..found.Distinct(ProfileIds.Comparer)];

		void Walk(JsonNode? at)
		{
			if (Named(at) is { } id)
			{
				(found ??= []).Add(id);
			}
			else if (at is JsonObject all)
			{
				foreach (var (_, value) in all)
				{
					Walk(value);
				}
			}
			else if (at is JsonArray items)
			{
				foreach (var item in items)
				{
					Walk(item);
				}
			}
		}
	}

	/// <summary>The id that a reference names. Null if it is something else.</summary>
	private static string? Named(JsonNode? node) => node is JsonObject reference && Text(reference, Kind) == Reference ? Text(reference, Curve) : null;

	private static string? Text(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

	/// <summary>Removes a shared modifier. Everything that had it has a copy of its own then, and does what it did.</summary>
	public static ProfileDocument RemoveWithCopies(ProfileDocument document, string id)
	{
		if (document.Curves?.GetValueOrDefault(id) is not { } modifier)
		{
			return document;
		}

		var name = SharedModifiers.Name(document, modifier);
		var copy = Json(modifier with { Name = name, AutoName = null });
		return Remove(document, id, () => copy.DeepClone());
	}

	/// <summary>Removes a shared modifier, and another one takes its place everywhere.</summary>
	/// <param name="other">The id of the other one. Null for a straight line.</param>
	public static ProfileDocument RemoveFor(ProfileDocument document, string id, string? other) =>
		Remove(document, id, () => other is null ? null : new JsonObject { [Kind] = Reference, [Curve] = other });

	/// <summary>Whether the other one can take its place. One that has it inside would have itself inside then.</summary>
	public static bool CanReplace(ProfileDocument document, string id, string other) => !ProfileIds.Comparer.Equals(id, other)
		&& document.Curves?.GetValueOrDefault(other) is { } modifier && !DetailsCurves.IsUsedBy(document, modifier, id);

	/// <param name="replacement">What takes the place of one reference. Null is a straight line.</param>
	private static ProfileDocument Remove(ProfileDocument document, string id, Func<JsonNode?> replacement)
	{
		if (document.Curves?.ContainsKey(id) != true)
		{
			return document;
		}

		var uses = Of(document, id);
		if (!uses.IsNone)
		{
			var json = JsonNode.Parse(ProfileJson.Write(document with { Devices = null, Outputs = null, Ui = null }))!;
			foreach (var (name, part) in json.AsObject().ToList())
			{
				if (name != Curves)
				{
					Exchange(part, isSetting: false);
				}
			}

			foreach (var user in uses.Modifiers)
			{
				ExchangeIn(json[Curves]!.AsObject(), user, isSetting: false, isEntry: true);
			}

			var changed = ProfileJson.Parse(json.ToJsonString());

			// What doesn't use it stays the same instance, so that nothing else looks changed.
			document = document with
			{
				Routes = Kept(document.Routes, changed.Routes),
				Curves = KeptEntries(document.Curves, changed.Curves),
				Computed = KeptEntries(document.Computed, changed.Computed),
				ValueOutputs = Kept(document.ValueOutputs, changed.ValueOutputs),
				Layers = Kept(document.Layers, changed.Layers),
				LayerControls = Kept(document.LayerControls, changed.LayerControls),
			};
		}

		var left = document.Curves!.Remove(id);
		return document with { Curves = left.IsEmpty ? null : left };

		bool Uses(object item) => _Named.TryGetValue(item, out var ids) && ids.Contains(id, ProfileIds.Comparer);

		ImmutableArray<T>? Kept<T>(ImmutableArray<T>? before, ImmutableArray<T>? after) where T : class =>
			before is { } old && after is { } made && old.Length == made.Length ? [..old.Select((item, index) => Uses(item) ? made[index] : item)] : before;

		ImmutableSortedDictionary<string, T>? KeptEntries<T>(ImmutableSortedDictionary<string, T>? before, ImmutableSortedDictionary<string, T>? after) where T : class =>
			before is null || after is null ? before : before.SetItems(before.Where(entry => Uses(entry.Value) && after.ContainsKey(entry.Key)).Select(entry => new KeyValuePair<string, T>(entry.Key, after[entry.Key])));

		void Exchange(JsonNode? node, bool isSetting)
		{
			if (node is JsonObject all)
			{
				foreach (var name in all.Select(static entry => entry.Key).ToList())
				{
					ExchangeIn(all, name, isSetting || name is "values" or "settings", isEntry: false);
				}
			}
			else if (node is JsonArray items)
			{
				for (var index = items.Count - 1; index >= 0; index--)
				{
					if (IsIt(items[index]))
					{
						items[index] = replacement() ?? Straight();
					}
					else
					{
						Exchange(items[index], isSetting);
					}
				}
			}
		}

		void ExchangeIn(JsonObject all, string name, bool isSetting, bool isEntry)
		{
			var value = all[name];
			if (IsIt(value))
			{
				if (replacement() is { } other)
				{
					all[name] = isEntry ? WithName(other, value!) : other;
				}
				else if (!isEntry && !isSetting && name is "modifier" or "notPressed" or "factorCurve")
				{
					// Without one, these are a straight line. Everywhere else the line has to be there.
					_ = all.Remove(name);
				}
				else
				{
					all[name] = isEntry ? WithName(Straight(), value!) : Straight();
				}
			}
			else if (value is JsonObject list && list[Steps] is JsonArray steps && Text(list, Kind) == ModifierChainDto.Kind)
			{
				ExchangeSteps(list, steps, isSetting);
				if (steps.Count < 2)
				{
					all[name] = Only(list, steps);
				}
			}
			else
			{
				Exchange(value, isSetting);
			}
		}

		// A straight line as a step does nothing, so that step goes.
		void ExchangeSteps(JsonObject list, JsonArray steps, bool isSetting)
		{
			for (var index = steps.Count - 1; index >= 0; index--)
			{
				if (IsIt(steps[index]))
				{
					if (replacement() is { } other)
					{
						steps[index] = other;
					}
					else
					{
						steps.RemoveAt(index);
					}
				}
				else if (steps[index] is JsonObject inner && inner[Steps] is JsonArray innerSteps && Text(inner, Kind) == ModifierChainDto.Kind)
				{
					ExchangeSteps(inner, innerSteps, isSetting);
					if (innerSteps.Count < 2)
					{
						steps[index] = Only(inner, innerSteps);
					}
				}
				else
				{
					Exchange(steps[index], isSetting);
				}
			}
		}

		bool IsIt(JsonNode? node) => Named(node) is { } named && ProfileIds.Comparer.Equals(named, id);

		static JsonObject Straight() => new() { [Kind] = Curve };

		// What is left of a list with one step. The list's name stays, and a name needs something of its own behind it.
		JsonNode Only(JsonObject list, JsonArray steps)
		{
			var only = steps.Count == 0 ? Straight() : steps[0]!.DeepClone();
			if (list["name"] is null)
			{
				return only;
			}

			for (var depth = 0; Named(only) is { } named && document.Curves!.GetValueOrDefault(named) is { } shared && depth < 8; depth++)
			{
				only = Json(shared);
			}

			return WithName(only, list);
		}

		static JsonNode WithName(JsonNode node, JsonNode from)
		{
			node["name"] = from["name"]?.DeepClone();
			if (node["name"] is null)
			{
				_ = node.AsObject().Remove("name");
			}

			return node;
		}
	}

	private static JsonNode Json(ModifierDto modifier)
	{
		var json = JsonNode.Parse(ProfileJson.Write(new ProfileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, Id = string.Empty, Curves = ImmutableSortedDictionary<string, ModifierDto>.Empty.Add(Curve, modifier) }))!;
		return json[Curves]![Curve]!.DeepClone();
	}
}
