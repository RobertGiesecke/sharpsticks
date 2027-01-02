using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace SharpSticks.Profiles;

/// <summary>A profile as a C# script.</summary>
public sealed record ExportedScript
{
	public required string Text { get; init; }

	/// <summary>What the script does not contain, or what somebody has to look at before it can run. It is in the script as comments too.</summary>
	public required ImmutableArray<string> Notes { get; init; }
}

/// <summary>
/// Writes a profile as a C# script that does the same (library design, "C# export"). The way back is the import of a
/// script, which makes a new profile. Needs neither the devices nor the code of custom types.
/// </summary>
public static partial class ProfileScript
{
	/// <param name="profile">Best one without errors. What can't be written becomes a comment at its place.</param>
	/// <param name="customTypes">Tells what the settings of custom types mean.</param>
	/// <param name="version">Of the library that the script asks for. Null: the version of this one.</param>
	/// <param name="folderOf">See <see cref="EditorServices.PackageFolder"/>.</param>
	public static ExportedScript Export(LoadedProfile profile, CustomKinds? customTypes = null, string? version = null, Func<string, string, string?>? folderOf = null) =>
		new Writer(profile, customTypes ?? CustomKinds.Empty, version ?? LibraryVersion, folderOf).Run();

	/// <summary>Without the commit that the SDK appends after a plus sign.</summary>
	private static string? LibraryVersion =>
		typeof(ProfileScript).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];

	/// <summary>A name for the file.</summary>
	public static string FileName(LoadedProfile profile)
	{
		var name = ScriptNames.Comment(string.Concat(profile.Name.Select(static c => "\\/:*?\"<>|".Contains(c) ? ' ' : c))).TrimEnd('.', ' ');
		return (name.Length > 0 ? name : "profile") + ".cs";
	}

	[GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*$")]
	private static partial Regex PackageId { get; }

	[GeneratedRegex(@"^[0-9][A-Za-z0-9.+\-]*$")]
	private static partial Regex PackageVersion { get; }

	/// <summary>One part can't be written. The rest of the script can.</summary>
	private sealed class NotWrittenException(string message) : Exception(message);

	private sealed partial class Writer(LoadedProfile profile, CustomKinds customTypes, string? version, Func<string, string, string?>? folderOf)
	{
		private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

		private readonly ProfileDocument _Document = profile.Document;
		private readonly ScriptNames _Names = new();
		private readonly List<string> _Notes = [];
		private readonly Dictionary<string, ScriptDevice> _Devices = new(ProfileIds.Comparer);
		private readonly Dictionary<string, ScriptDevice> _Outputs = new(ProfileIds.Comparer);
		private readonly Dictionary<string, string> _Layers = new(ProfileIds.Comparer);
		private readonly Dictionary<string, string> _LayerTitles = new(ProfileIds.Comparer);

		/// <summary>What the routes call the inputs and outputs that something uses.</summary>
		private readonly Dictionary<string, string> _Controls = new(StringComparer.Ordinal);

		private const string StatesVariable = "states";
		private const string ModesVariable = "modes";

		/// <summary>Curves, connections and computed sources. One that uses another one comes after it.</summary>
		private readonly List<Common> _Shared = [];

		private readonly Dictionary<string, Common?> _SharedNames = new(StringComparer.Ordinal);

		/// <summary>The routes that something refers to. Only they need a name.</summary>
		private readonly HashSet<string> _NamedRoutes = new(
			profile.Document.Routes.OrEmpty().SelectMany(static route => route.Replaces.OrEmpty())
				.Concat(profile.Document.Layers.OrEmpty().SelectMany(static layer => layer.Blocks.OrEmpty()).Select(static block => block.Route).OfType<string>()),
			ProfileIds.Comparer);

		public ExportedScript Run()
		{
			foreach (var setting in customTypes.SelectMany(static kind => SettingsOf(kind.Schema)).Where(static setting => setting.Value == CustomValueKinds.Enum))
			{
				_Names.Reserve(ScriptNames.Pascal(setting.Name, "Option"));
			}

			_Names.Reserve(StatesVariable);
			_Names.Reserve(ModesVariable);
			// A variable with the name of a namespace or a type would hide it.
			foreach (var code in customTypes.SelectMany(static kind => SettingsOf(kind.Schema).Select(static setting => setting.Code).Prepend(kind.Schema.Code)).OfType<string>())
			{
				_Names.Reserve(code.Split('.')[0]);
			}

			foreach (var (alias, _) in profile.Devices)
			{
				_Devices.Add(alias, new() { Variable = _Names.Device(alias, "Device") });
			}

			foreach (var (id, _) in _Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
			{
				_Outputs.Add(id, new() { Variable = _Names.Device(id, "Output") });
			}

			foreach (var device in _Devices.Values.Concat(_Outputs.Values))
			{
				device.Inner = _Names.Inner(device.Variable);
			}

			NameLayers();

			// From the end to the start, because each part says what the ones before it need.
			var routes = Lines(_Document.LayerControls.OrEmpty().Select(control => Try(() => [Control(control)], $"the button for a mode “{control.Id}”"))
				.Concat(_Document.Routes.OrEmpty().Select(route => Try(() => [..Route(route), ..Zones(route), ..route is SplitAxisRouteDto split ? HalvesWithoutOutput(split) : []], $"the route “{route.Id}”"))));
			var valueOutputs = Lines(_Document.ValueOutputs.OrEmpty().Select(output => Try(() => [ValueOutput(output)], $"the output “{output.Name ?? output.Id}”")));
			var layers = Grouped(ModesVariable, _Document.Layers.OrEmpty().Where(static layer => !ProfileIds.IsMain(layer.Id)).Select(layer => (_Layers[layer.Id][(ModesVariable.Length + 1)..], Layer(layer))));
			var readBack = Lines(_Document.ReadBack.OrEmpty().Select((entry, index) => Try(() => [ReadBack(entry)], $"entry {index + 1} of what is read again on purpose")));
			var paused = Lines((_Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty).SelectMany(output => (output.Value.WhilePaused ?? ImmutableSortedDictionary<string, PausedAxisDto>.Empty).Select(axis => Try(() => [WhilePaused(output.Key, axis.Key, axis.Value)], $"where “{axis.Key}” stays while the profile is paused"))));
			var smoothed = Lines((_Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty).SelectMany(output => (output.Value.Smoothed ?? ImmutableSortedDictionary<string, SmoothingDto>.Empty).Select(axis => Try(() => [SmoothedOutput(output.Key, axis.Key, axis.Value)], $"how “{axis.Key}” is smoothed"))));
			var main = _Document.Layers.OrEmpty().FirstOrDefault(static layer => ProfileIds.IsMain(layer.Id)) is { } mainLayer ? MainLayer(mainLayer) : null;
			foreach (var (id, _) in _Document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty)
			{
				// Also those that no route uses, or they would be lost.
				Try(() => [Curve(id)], $"the curve “{id}”");
			}

			AddNamedSettings();
			var whole = Lines(WholeProfile(), 1);
			foreach (var output in (_Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty).Values)
			{
				Try(() => [HatCount(output)], $"the number of hats of “{output.ShownName}”");
			}

			foreach (var part in NotImported.In(_Document))
			{
				_Notes.Add(NotImported.Text(_Document, part));
			}

			var script = new StringBuilder();
			AppendHeader(script);
			Section(script, string.Concat(_Shared.Where(static shared => shared.IsBeforeDevices).Select(static shared => $"var {shared.Variable} = {shared.Expression};\n")));
			AppendDevices(script);
			Section(script, string.Concat(_Shared.Where(static shared => shared.Variable is not null && !shared.IsBeforeDevices).Select(static shared => $"var {shared.Variable} = {shared.Expression};\n")));
			Section(script, Grouped(StatesVariable, _Shared.Where(static shared => shared.Member is not null).Select(static shared => (shared.Member!, shared.Variable ?? shared.Expression))));
			Section(script, layers);
			script.Append("\nBuildAndRunAsConsole(new()\n{\n\tName = ").Append(ScriptNames.Literal(profile.Name)).Append(",\n");
			script.Append(main);
			if (_Layers.Count > 0)
			{
				script.Append("\tLayers = [").AppendJoin(", ", _Document.Layers.OrEmpty().Where(static layer => !ProfileIds.IsMain(layer.Id)).Select(layer => _Layers[layer.Id])).Append("],\n");
			}

			script.Append("\tRoutes =\n\t[\n").Append(routes).Append("\t],\n");
			if (valueOutputs.Length > 0)
			{
				script.Append("\tOutputs =\n\t[\n").Append(valueOutputs).Append("\t],\n");
			}

			if (readBack.Length > 0)
			{
				script.Append("\t// Sent and also read again on purpose.\n\tReadBack =\n\t[\n").Append(readBack).Append("\t],\n");
			}

			if (paused.Length > 0)
			{
				script.Append("\t// Where these axes stay while the script is paused. To let it pause by itself: PauseUnless = ProcessEvents.For(\"Game.exe\").Focused\n\tWhilePaused =\n\t[\n").Append(paused).Append("\t],\n");
			}

			if (smoothed.Length > 0)
			{
				script.Append("\t// Smoothed whatever drives them.\n\tSmoothedOutputs =\n\t[\n").Append(smoothed).Append("\t],\n");
			}

			script.Append(whole);
			script.Append("});\n");
			return new() { Text = _Devices.Values.Concat(_Outputs.Values).Aggregate(script, static (text, device) => device.WriteSelf(text)).ToString(), Notes = [.._Notes.Distinct()] };
		}

		/// <summary>Also the parts of values, and what an output shows.</summary>
		private static IEnumerable<CustomSettingSchema> SettingsOf(CustomSchema schema) =>
			schema.Properties.OrEmpty().Concat(schema.Shown is { } shown ? [shown] : []).SelectMany(static setting => setting.Parts.OrEmpty().Prepend(setting));

		/// <summary>One variable for all of a kind, such as <c>states.GearDown</c>.</summary>
		private static string Grouped(string variable, IEnumerable<(string Name, string Expression)> members) =>
			members.ToList() is { Count: > 0 } some ? $"var {variable} = {ScriptDevice.Group(some)};\n" : "";

		private static void Section(StringBuilder script, object text)
		{
			if (text.ToString() is { Length: > 0 } lines)
			{
				script.Append('\n').Append(lines);
			}
		}

		// ---- The start --------------------------------------------------------------------------

		private void AppendHeader(StringBuilder script)
		{
			script.Append("#!/usr/bin/env dotnet\n");
			var own = _Document.Packages.OrEmpty().Where(static package => !package.Global).Select(static package => (package.Id, (string?)package.Version));
			(string Id, string? Version)[] packages = [..own.Prepend(("SharpSticks.Editor", version)).Where(IsValid)];
			foreach (var line in ScriptPackages.SourceLines(packages.Where(static package => package.Version is not null).Select(static package => (package.Id, package.Version!)), folderOf))
			{
				script.Append(line).Append('\n');
			}

			foreach (var (id, packageVersion) in packages)
			{
				script.Append(packageVersion is null ? $"#:package {id}@*" : ScriptPackages.Line(id, packageVersion)).Append('\n');
			}

			script.Append("\nusing SharpSticks.InputSynthesis.Keyboard;\nusing SharpSticks.InputSynthesis.Mouse;\n");
			script.Append("\n// ").Append(ScriptNames.Comment(profile.Name))
				.Append(": made from a profile of SharpSticks. Changes here don't go back to that profile.\n");
			if (_Document.Activation is not null)
			{
				_Notes.Add("A script always runs. When the profile starts by itself is not in it.");
			}

			foreach (var note in _Notes.Distinct())
			{
				script.Append("// ").Append(ScriptNames.Comment(note)).Append('\n');
			}
		}

		// Both go into a line for the build tool, and no C# rule holds in there.
		private bool IsValid((string Id, string? Version) package)
		{
			if (PackageId.IsMatch(package.Id) && (package.Version is null || PackageVersion.IsMatch(package.Version)))
			{
				return true;
			}

			_Notes.Add($"The package “{package.Id}” {package.Version} has no valid name or version.");
			return false;
		}

		private void AppendDevices(StringBuilder script)
		{
			foreach (var (alias, _) in profile.Devices.Where(static device => device.Value.Identities is null or { Count: 0 }))
			{
				_Notes.Add($"“{alias}” is not assigned to a device.");
			}

			(string Platform, string Name, string Pattern)[] platforms = [(DeviceMatching.Windows, "Windows", "(true, _)"), (DeviceMatching.Linux, "Linux", "(_, true)")];
			platforms = [..platforms.Where(platform => profile.Devices.Values.Any(device => device.Identities?.ContainsKey(platform.Platform) == true))];
			ScriptDevice[] devices = [.._Devices.Values, .._Outputs.Values];
			if (devices.Length == 0)
			{
				return;
			}

			script.Append("\nvar ").Append(Names(static device => device.Variable)).Append(" = ");
			if (platforms.Length == 0)
			{
				AppendDeclared(DeviceMatching.Windows, 0, null);
			}
			else
			{
				// Each system has a part of its own, because a device can have other names there.
				script.Append("(OperatingSystem.IsWindows(), OperatingSystem.IsLinux()) switch\n{\n");
				foreach (var platform in platforms)
				{
					script.Append('\t').Append(platform.Pattern).Append(" => ");
					AppendDeclared(platform.Platform, 1, ",");
					script.Append('\n');
				}

				script.Append("\t_ => throw new PlatformNotSupportedException(\"The devices are only known on ").AppendJoin(" and ", platforms.Select(static platform => platform.Name)).Append(".\"),\n}");
			}

			if (devices.Any(static device => device.HasControls))
			{
				// A second step, because the inputs and outputs are bound on what the first one gives.
				script.Append(" switch\n{\n\tvar ").Append(Names(static device => device.Inner)).Append(" => ")
					.Append(Indent(devices is [var single] ? single.Bound() : ScriptDevice.Tuple(devices.Select(static device => device.Bound())))).Append(",\n}");
			}

			script.Append(";\n");

			string Names(Func<ScriptDevice, string> name) => devices is [var single] ? name(single) : $"({string.Join(", ", devices.Select(name))})";

			void AppendDeclared(string platform, int depth, string? end)
			{
				(string Call, string? Comment)[] calls = [..Registrations(platform)];
				if (calls is [var (only, onlyComment)])
				{
					// A comment in a line would take the rest of it along.
					script.Append(only).Append(end).Append(end is null && onlyComment is not null ? onlyComment + "\n" : onlyComment);
					return;
				}

				var indent = new string('\t', depth);
				script.Append("(\n");
				for (var index = 0; index < calls.Length; index++)
				{
					script.Append(indent).Append('\t').Append(calls[index].Call).Append(index < calls.Length - 1 ? "," : null).Append(calls[index].Comment).Append('\n');
				}

				script.Append(indent).Append(')').Append(end);
			}
		}
		/// <summary>What declares the devices and then the outputs, in the order of their variables.</summary>
		private IEnumerable<(string Call, string? Comment)> Registrations(string platform)
		{
			var number = 0;
			foreach (var (alias, device) in profile.Devices)
			{
				yield return (Registration(number++, alias, device, platform),
					device.Name is { } name && !name.Equals(alias, StringComparison.OrdinalIgnoreCase) ? $" // {ScriptNames.Comment(name)}" : null);
			}

			foreach (var (_, output) in _Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
			{
				// On Linux the device is made with these.
				var axes = string.Join(", ", output.Axes.OrEmpty().Select(static axis => $"Axis.{axis.ToStringFast()}"));
				yield return (string.Create(Invariant, $"DeclaredOutputDevices.Register({output.DeviceId}, {output.ButtonCount ?? 0}, [{axes}])"), null);
			}
		}

		private static string Registration(int number, string alias, DeviceDto device, string platform)
		{
			// One that isn't known here is declared too. Its number would go to any other device otherwise.
			var identity = device.Identities?.GetValueOrDefault(platform) ?? new() { ProductName = $"{alias} (not assigned)" };
			return string.Create(Invariant, $"DeclaredInputDevices.Register({number}, {ScriptNames.Literal(identity.ProductName)}, {Id(identity.ProductGuid)}, {Id(identity.InstanceGuid)})");

			static string Id(Guid? guid) => guid is { } id && id != Guid.Empty ? $"new(\"{id:D}\")" : "Guid.Empty";
		}

		// ---- Layers -----------------------------------------------------------------------------

		private void NameLayers()
		{
			var titles = new HashSet<string>(ProfileIds.Comparer) { LayerDto.MainId };
			var members = new ScriptNames();
			foreach (var layer in _Document.Layers.OrEmpty().Where(static layer => !ProfileIds.IsMain(layer.Id)))
			{
				// Two can have the same title, and a script knows them by nothing else.
				var name = string.IsNullOrWhiteSpace(layer.Name) ? layer.Id : layer.Name;
				var title = name;
				for (var number = 2; !titles.Add(title); number++)
				{
					title = string.Create(Invariant, $"{name} {number}");
				}

				_LayerTitles[layer.Id] = title;
				_Layers[layer.Id] = $"{ModesVariable}.{members.Member(title, "Mode")}";
			}
		}

		/// <summary>In a route. The definition of a layer can't use it, because layers can name each other in a circle.</summary>
		private string LayerVariable(string id) => ProfileIds.IsMain(id) ? "Layer.Main" : _Layers.GetValueOrDefault(id) ?? throw Unknown($"the mode “{id}”");

		private string LayerTitle(string id) =>
			ScriptNames.Literal(ProfileIds.IsMain(id) ? LayerDto.MainId : _LayerTitles.GetValueOrDefault(id) ?? throw Unknown($"the mode “{id}”"));

		private string Layer(LayerDto layer)
		{
			var start = $"new Layer({LayerTitle(layer.Id)}{(layer.Base is { } parent && !ProfileIds.IsMain(parent) ? ", " + LayerTitle(parent) : null)})";
			var blocks = layer.Blocks.OrEmpty().Select(block => Try(() => [..Block(block)], $"a block of the mode “{layer.Name ?? layer.Id}”")).ToArray();
			var body = Lines(
			[
				[Setting("HideSameSource", layer.HideSameSource == false ? "false" : null)],
				[Setting("HideSameTarget", layer.HideSameTarget == true ? "true" : null)],
				Try(() => [TakesOverNothing(layer)], $"that the mode “{layer.Name ?? layer.Id}” takes over nothing"),
				[blocks.Length > 0 ? $"Blocks =\n[\n{Lines(blocks, 1)}]" : null],
				..Actions(layer),
			], 1);
			return start + (body.Length > 0 ? $"\n{{\n{body}}}" : null) + DefaultsOf(layer);
		}

		private string? MainLayer(LayerDto layer)
		{
			var body = Lines(Actions(layer), 2);
			return body.Length > 0 ? $"\tMainLayer = new Layer(Layer.Main.Name)\n\t{{\n{body}\t}},\n" : null;
		}

		private IEnumerable<string?[]> Actions(LayerDto layer) =>
		[
			Try(() => [Setting("OnActivated", ActionList(layer.OnActivated))], $"what the mode “{layer.Name ?? layer.Id}” does when it starts"),
			Try(() => [Setting("OnDeactivated", ActionList(layer.OnDeactivated))], $"what the mode “{layer.Name ?? layer.Id}” does when it ends"),
		];

		private string WhilePaused(string output, string name, PausedAxisDto paused) => !ControlNames.TryParseAxis(name, out var axis) ? throw new FormatException($"There is no axis “{name}”.")
			: $"new() {{ Output = {Target(new AxisTargetDto { Output = output, Axis = axis })}, Position = {Position(paused.Output, paused.Value) ?? "BlockedAxisOutput.Center"} }}";

		private string SmoothedOutput(string output, string name, SmoothingDto smoothing) => !ControlNames.TryParseAxis(name, out var axis) ? throw new FormatException($"There is no axis “{name}”.")
			: Target(new AxisTargetDto { Output = output, Axis = axis }) + Smoothed(smoothing);

		/// <returns>Null for the middle.</returns>
		private static string? Position(BlockedAxisBehavior? output, double? value) => output switch
		{
			BlockedAxisBehavior.Keep => "BlockedAxisOutput.Keep",
			BlockedAxisBehavior.Min => "BlockedAxisOutput.Min",
			BlockedAxisBehavior.Max => "BlockedAxisOutput.Max",
			BlockedAxisBehavior.Value => $"BlockedAxisOutput.At({ScriptNames.Number(value ?? 0)})",
			_ => null,
		};

		private IEnumerable<string> Block(BlockDto block)
		{
			var output = Position(block.Output, block.Value) is { } position ? ", " + position : null;
			return block switch
			{
				{ Route: { } route } => References(route).Select(reference => $"LayerBlock.Of({reference}{output})"),
				{ Axis: { } axis } => [$"LayerBlock.Input({Source(axis, hasRouteSettings: false)}{output})"],
				{ Button: { } button } => [$"LayerBlock.Input({Source(button)})"],
				_ => throw new NotWrittenException("It names nothing."),
			};
		}

		/// <summary>The routes that the script has in place of one. A zone is a route of its own there.</summary>
		private IEnumerable<string> References(string id) =>
			_Document.RuntimeIds(id).Select(ScriptNames.Literal);

		private string Control(LayerControlDto control) => control switch
		{
			HoldLayerDto hold => $"{(Source(hold.Source) is var button && IsJoined(button) ? $"({button})" : button)}.UseLayer({LayerVariable(hold.Layer)}{(hold.Inverted == true ? ", inverted: true" : null)})",
			CycleLayersDto cycle => $"{Source(cycle.Source)}.CycleLayers({string.Join(", ", cycle.Layers.Select(LayerVariable))})",
			PreviousLayerDto previous => PreviousLayer(previous),
			_ => throw Unknown(control),
		};

		// ---- Text -------------------------------------------------------------------------------

		/// <summary>One part, or a comment in its place.</summary>
		private string?[] Try(Func<string?[]> write, string what)
		{
			try
			{
				return write();
			}
			catch (NotWrittenException exception)
			{
				var note = $"{char.ToUpperInvariant(what[0])}{what[1..]} is not in the script: {exception.Message}";
				_Notes.Add(note);
				return ["//TODO: " + ScriptNames.Comment(note)];
			}
		}

		private static string Lines(IEnumerable<string?[]> parts, int depth = 2)
		{
			var indent = new string('\t', depth);
			var lines = new StringBuilder();
			foreach (var part in parts.SelectMany(static part => part).OfType<string>())
			{
				lines.Append(indent).Append(Indent(part, depth)).Append(part.StartsWith("//", StringComparison.Ordinal) ? "\n" : ",\n");
			}

			return lines.ToString();
		}

		/// <summary>All but the first line. No literal has a line break in it.</summary>
		private static string Indent(string text, int depth = 1) => text.Replace("\n", "\n" + new string('\t', depth));

		private static string? Setting(string name, string? value) => value is null ? null : value.StartsWith('\n') ? $"{name} ={value}" : $"{name} = {value}";
		private static string? Setting(string name, double? value) => value is { } number ? Setting(name, ScriptNames.Number(number)) : null;
		private static string? Setting(string name, bool? value) => value is { } flag ? Setting(name, flag ? "true" : "false") : null;
		private static string? Duration(string name, double? milliseconds) => milliseconds is { } value ? Setting(name, ScriptNames.Duration(value)) : null;
		private static string? Option<T>(string name, T? value) where T : struct, Enum => value is { } option ? Setting(name, $"{typeof(T).Name}.{option}") : null;

		/// <summary>The settings in braces: in one line if they are short.</summary>
		private static string Braces(params IEnumerable<string?> settings)
		{
			const int longest = 100;
			string[] all = [..settings.OfType<string>()];
			var line = string.Join(", ", all);
			return all.Length == 0 ? "" : line.Length <= longest && !line.Contains('\n') ? $" {{ {line} }}" : $"\n{{\n{Lines([all], 1)}}}";
		}

		private static string Create(string type, params IEnumerable<string?> settings) =>
			Braces(settings) is { Length: > 0 } braces ? $"new {type}{braces}" : $"new {type}()";

		private static string List(IEnumerable<string> items)
		{
			string[] all = [..items];
			var line = string.Join(", ", all);
			return line.Length <= 100 && !line.Contains('\n') ? $"[{line}]" : $"\n[\n{Lines([all], 1)}]";
		}

		private static NotWrittenException Unknown(object part) => new(part switch
		{
			IUnsupportedDto unsupported => $"“{unsupported.Description}” could not be read from the script that the profile came from.",
			string name => $"There is no {name.Replace("the ", null)}.",
			_ => $"A script can't say {part.GetType().Name.Replace("Dto", null)} yet.",
		});
	}
}
