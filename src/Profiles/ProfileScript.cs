using System.Globalization;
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
	public static ExportedScript Export(LoadedProfile profile, CustomKinds? customTypes = null, string? version = null) =>
		new Writer(profile, customTypes ?? CustomKinds.Empty, version ?? ExportCommand.LibraryVersion).Run();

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

	private sealed partial class Writer(LoadedProfile profile, CustomKinds customTypes, string? version)
	{
		private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

		private readonly ProfileDocument _Document = profile.Document;
		private readonly ScriptNames _Names = new();
		private readonly List<string> _Notes = [];
		private readonly Dictionary<string, string> _Devices = new(ProfileIds.Comparer);
		private readonly Dictionary<string, string> _Outputs = new(ProfileIds.Comparer);
		private readonly Dictionary<string, string> _Layers = new(ProfileIds.Comparer);
		private readonly Dictionary<string, string> _LayerTitles = new(ProfileIds.Comparer);

		/// <summary>The inputs and outputs that something uses, in the order of their first use.</summary>
		private readonly Dictionary<string, string> _Controls = new(StringComparer.Ordinal);

		private readonly StringBuilder _ControlLines = new();

		/// <summary>Curves and computed sources. One that uses another one comes after it.</summary>
		private readonly StringBuilder _Shared = new();

		private readonly Dictionary<string, string?> _SharedNames = new(StringComparer.Ordinal);

		/// <summary>The routes that something refers to. Only they need a name.</summary>
		private readonly HashSet<string> _NamedRoutes = new(
			profile.Document.Routes.OrEmpty().SelectMany(static route => route.Replaces.OrEmpty())
				.Concat(profile.Document.Layers.OrEmpty().SelectMany(static layer => layer.Blocks.OrEmpty()).Select(static block => block.Route).OfType<string>()),
			ProfileIds.Comparer);

		public ExportedScript Run()
		{
			foreach (var (alias, _) in profile.Devices)
			{
				_Devices.Add(alias, _Names.Unique(alias, "device"));
			}

			foreach (var (id, _) in _Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
			{
				_Outputs.Add(id, _Names.Unique(id, "output"));
			}

			NameLayers();

			// From the end to the start, because each part says what the ones before it need.
			var routes = Lines(_Document.LayerControls.OrEmpty().Select(control => Try(() => [Control(control)], $"the button for a mode “{control.Id}”"))
				.Concat(_Document.Routes.OrEmpty().Select(route => Try(() => [..Route(route)], $"the route “{route.Id}”"))));
			var layers = string.Concat(_Document.Layers.OrEmpty().Where(static layer => !ProfileIds.IsMain(layer.Id)).Select(Layer));
			var readBack = Lines(_Document.ReadBack.OrEmpty().Select((entry, index) => Try(() => [ReadBack(entry)], $"entry {index + 1} of what is read again on purpose")));
			var main = _Document.Layers.OrEmpty().FirstOrDefault(static layer => ProfileIds.IsMain(layer.Id)) is { } mainLayer ? MainLayer(mainLayer) : null;
			foreach (var (id, _) in _Document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty)
			{
				// Also those that no route uses, or they would be lost.
				Try(() => [Curve(id)], $"the curve “{id}”");
			}

			var script = new StringBuilder();
			AppendHeader(script);
			AppendDevices(script);
			Section(script, _ControlLines);
			Section(script, _Shared);
			Section(script, layers);
			script.Append("\nBuildAndRunAsConsole(new()\n{\n\tName = ").Append(ScriptNames.Literal(profile.Name)).Append(",\n");
			script.Append(main);
			if (_Layers.Count > 0)
			{
				script.Append("\tLayers = [").AppendJoin(", ", _Document.Layers.OrEmpty().Where(static layer => !ProfileIds.IsMain(layer.Id)).Select(layer => _Layers[layer.Id])).Append("],\n");
			}

			script.Append("\tRoutes =\n\t[\n").Append(routes).Append("\t],\n");
			if (readBack.Length > 0)
			{
				script.Append("\t// Sent and also read again on purpose.\n\tReadBack =\n\t[\n").Append(readBack).Append("\t],\n");
			}

			script.Append("});\n");
			return new() { Text = script.ToString(), Notes = [.._Notes.Distinct()] };
		}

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
			AppendPackage(script, "SharpSticks.Editor", version);
			foreach (var package in _Document.Packages.OrEmpty().Where(static package => !package.Global))
			{
				AppendPackage(script, package.Id, package.Version);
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

		// A line for the build tool, and no C# rule holds in there.
		private void AppendPackage(StringBuilder script, string id, string? packageVersion)
		{
			if (!PackageId.IsMatch(id) || packageVersion is not null && !PackageVersion.IsMatch(packageVersion))
			{
				_Notes.Add($"The package “{id}” {packageVersion} has no valid name or version.");
				return;
			}

			script.Append("#:package ").Append(id).Append('@').Append(packageVersion ?? "*").Append('\n');
		}

		private void AppendDevices(StringBuilder script)
		{
			if (profile.Devices.Count > 0)
			{
				script.Append('\n');
			}

			var number = 0;
			foreach (var (alias, device) in profile.Devices)
			{
				script.Append(CultureInfo.InvariantCulture, $"const int {_Devices[alias]} = {number++};");
				script.Append(device.Name is { } name && !name.Equals(alias, StringComparison.OrdinalIgnoreCase) ? $" // {ScriptNames.Comment(name)}\n" : "\n");
			}

			(string Platform, string Name)[] platforms = [(DeviceMatching.Windows, "Windows"), (DeviceMatching.Linux, "Linux")];
			platforms = [..platforms.Where(platform => profile.Devices.Values.Any(device => device.Identities?.ContainsKey(platform.Platform) == true))];
			if (platforms.Length == 0)
			{
				AppendRegistrations(script, DeviceMatching.Windows, null);
			}
			else if (platforms is [var only])
			{
				script.Append("if (!OperatingSystem.Is").Append(only.Name).Append("())\n{\n\tthrow new PlatformNotSupportedException(\"The devices are only known on ")
					.Append(only.Name).Append(".\");\n}\n\n");
				AppendRegistrations(script, only.Platform, null);
			}

			foreach (var (platform, name) in platforms.Length > 1 ? platforms : [])
			{
				script.Append("if (OperatingSystem.Is").Append(name).Append("())\n{\n");
				AppendRegistrations(script, platform, "\t");
				script.Append("}\n");
			}

			foreach (var (alias, _) in profile.Devices.Where(static device => device.Value.Identities is null or { Count: 0 }))
			{
				_Notes.Add($"“{alias}” is not assigned to a device.");
			}

			if (_Document.Outputs is not { Count: > 0 } outputs)
			{
				return;
			}

			script.Append('\n');
			foreach (var (id, output) in outputs)
			{
				script.Append(CultureInfo.InvariantCulture, $"const uint {_Outputs[id]} = {output.DeviceId};\n");
			}

			foreach (var (id, output) in outputs)
			{
				// On Linux the device is made with these.
				script.Append(CultureInfo.InvariantCulture, $"DeclaredOutputDevices.Register({_Outputs[id]}, {output.ButtonCount ?? 0}, [");
				script.AppendJoin(", ", output.Axes.OrEmpty().Select(static axis => $"Axis.{axis.ToStringFast()}")).Append("]);\n");
			}
		}

		private void AppendRegistrations(StringBuilder script, string platform, string? indent)
		{
			foreach (var (alias, device) in profile.Devices)
			{
				// One that isn't known here is declared too. Its number would go to any other device otherwise.
				var identity = device.Identities?.GetValueOrDefault(platform) ?? new() { ProductName = $"{alias} (not assigned)" };
				script.Append(indent).Append("DeclaredInputDevices.Register(").Append(_Devices[alias]).Append(", ").Append(ScriptNames.Literal(identity.ProductName))
					.Append(", ").Append(Id(identity.ProductGuid)).Append(", ").Append(Id(identity.InstanceGuid)).Append(");\n");
			}

			static string Id(Guid? guid) => guid is { } id && id != Guid.Empty ? $"new(\"{id:D}\")" : "Guid.Empty";
		}

		// ---- Layers -----------------------------------------------------------------------------

		private void NameLayers()
		{
			var titles = new HashSet<string>(ProfileIds.Comparer) { LayerDto.MainId };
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
				_Layers[layer.Id] = _Names.Unique(title, "mode");
			}
		}

		/// <summary>In a route. The definition of a layer can't use it, because layers can name each other in a circle.</summary>
		private string LayerVariable(string id) => ProfileIds.IsMain(id) ? "Layer.Main" : _Layers.GetValueOrDefault(id) ?? throw Unknown($"the mode “{id}”");

		private string LayerTitle(string id) =>
			ScriptNames.Literal(ProfileIds.IsMain(id) ? LayerDto.MainId : _LayerTitles.GetValueOrDefault(id) ?? throw Unknown($"the mode “{id}”"));

		private string Layer(LayerDto layer)
		{
			var start = $"var {_Layers[layer.Id]} = new Layer({LayerTitle(layer.Id)}{(layer.Base is { } parent && !ProfileIds.IsMain(parent) ? ", " + LayerTitle(parent) : null)})";
			var blocks = layer.Blocks.OrEmpty().Select(block => Try(() => [..Block(block)], $"a block of the mode “{layer.Name ?? layer.Id}”")).ToArray();
			var body = Lines(
			[
				[Setting("HideSameSource", layer.HideSameSource == false ? "false" : null)],
				[Setting("HideSameTarget", layer.HideSameTarget == true ? "true" : null)],
				[blocks.Length > 0 ? $"Blocks =\n[\n{Lines(blocks, 1)}]" : null],
				..Actions(layer),
			], 1);
			return start + (body.Length > 0 ? $"\n{{\n{body}}};\n" : ";\n");
		}

		private string? MainLayer(LayerDto layer)
		{
			var body = Lines(Actions(layer), 2);
			return body.Length > 0 ? $"\tMainLayer = new Layer(Layer.Main.Name)\n\t{{\n{body}\t}},\n" : null;
		}

		private IEnumerable<string?[]> Actions(LayerDto layer) =>
		[
			[Setting("OnActivated", ActionList(layer.OnActivated))],
			[Setting("OnDeactivated", ActionList(layer.OnDeactivated))],
		];

		private IEnumerable<string> Block(BlockDto block)
		{
			var output = block.Output switch
			{
				BlockedAxisBehavior.Keep => ", BlockedAxisOutput.Keep",
				BlockedAxisBehavior.Min => ", BlockedAxisOutput.Min",
				BlockedAxisBehavior.Max => ", BlockedAxisOutput.Max",
				BlockedAxisBehavior.Value => $", BlockedAxisOutput.At({ScriptNames.Number(block.Value ?? 0)})",
				_ => null,
			};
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
			_Document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is ZonesRouteDto zones
				? zones.Zones.OrEmpty().Select(static zone => ScriptNames.Literal(zone.Id))
				: [ScriptNames.Literal(id)];

		private string Control(LayerControlDto control) => control switch
		{
			HoldLayerDto hold => $"{Source(hold.Source)}.UseLayer({LayerVariable(hold.Layer)}{(hold.Inverted == true ? ", inverted: true" : null)})",
			CycleLayersDto cycle => $"{Source(cycle.Source)}.CycleLayers({string.Join(", ", cycle.Layers.Select(LayerVariable))})",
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

		private static string? Setting(string name, string? value) => value is null ? null : $"{name} = {value}";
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
			//TODO: hats, once the library has a binding for them.
			_ => $"A script can't say {part.GetType().Name.Replace("Dto", null)} yet.",
		});
	}
}
