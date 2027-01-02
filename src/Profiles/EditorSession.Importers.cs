using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

// Files of other programs (design of importers, "Two kinds of extensions"). An extension makes a profile of one. From then on it goes the way
// of a script: the page gets its text with script.exported, and sends it with profile.import.
public sealed partial class EditorSession
{
	/// <summary>The code of an answer: the user has to say first that this package may run.</summary>
	public const string NotAllowedCode = "packages.agree";

	/// <summary>A larger one isn't the setup of a program for joysticks.</summary>
	public const int MaxImportBytes = 8 * 1024 * 1024;

	/// <summary>What the last importer gave, with what it asks about. Under the gate of the script.</summary>
	private Imported? _Imported;

	/// <param name="Text">The profile, as the page gets it.</param>
	/// <param name="Type">Of the importer.</param>
	/// <param name="Asked">See <see cref="ProfileImportResult.Devices"/>.</param>
	/// <param name="Connected">What was connected then.</param>
	private sealed record Imported(string Text, string Type, ImmutableArray<AskedDevice> Asked, DeviceList Connected);

	/// <summary>An importer on this PC.</summary>
	/// <param name="Package">How it is built.</param>
	/// <param name="Version">The version of it that <paramref name="Schema"/> is from.</param>
	private sealed record KnownImporter(PackageDto Package, string Version, CustomSchema Schema, bool IsAllowed);

	private string? Importers(string type, JsonElement root, long? id)
	{
		if (!type.StartsWith("importers.", StringComparison.Ordinal))
		{
			return null;
		}

		if (Services.Builds is not { Packages: { } packages } builds)
		{
			return Error(id, ImporterCode.UnavailableCode, "Files of other programs can’t be imported here.");
		}

		return type switch
		{
			"importers.list" => ListImporters(packages, id),
			"importers.search" => SearchImporters(packages, root, id),
			"importers.get" => GetImporter(builds, packages, root, id),
			"importers.run" => RunImporter(builds, packages, root, id),
			_ => null,
		};
	}

	/// <summary>All importers whose package is here: of the user's own code, in a folder, for all profiles, or got from nuget.org before.</summary>
	private IEnumerable<KnownImporter> KnownImporters(IExtensionPackages packages)
	{
		var seen = new HashSet<string>(ProfileIds.Comparer);
		ImmutableArray<CodeSolution> solutions = [..(Services.Custom?.Solutions()).OrEmpty().Where(static solution => !solution.IsOld)];
		var local = packages.Local();
		foreach (var solution in solutions)
		{
			if (seen.Add(solution.Id) && local.FirstOrDefault(package => ProfileIds.Comparer.Equals(package.Id, solution.Id)) is { } newest)
			{
				foreach (var found in Of(new() { Id = solution.Id, Version = newest.Version, Follow = true }, newest.Version, solution.IsTrusted))
				{
					yield return found;
				}
			}
		}

		// The newest of each comes first.
		var others = local.Select(static package => new PackageDto { Id = package.Id, Version = package.Version })
			.Concat(packages.Global.Where(static package => package is { Follow: false }).Select(static package => new PackageDto { Id = package.Id, Version = package.Version }))
			.Concat(Services.Imports?.Importers ?? []);
		foreach (var package in others.Where(package => seen.Add(package.Id)))
		{
			foreach (var found in Of(package, package.Version, packages.IsAllowed(package.Id, package.Version)))
			{
				yield return found;
			}
		}

		IEnumerable<KnownImporter> Of(PackageDto package, string version, bool isAllowed) => packages.OffersOf(package.Id, version).OrEmpty()
			.Where(static schema => schema.Category == CustomCategories.Importer).Select(schema => new KnownImporter(package, version, schema, isAllowed));
	}

	private string ListImporters(IExtensionPackages packages, long? id)
	{
		KnownImporter[] known = [..KnownImporters(packages)];
		return Reply(id, json =>
		{
			json.WriteStartArray("importers");
			foreach (var importer in known)
			{
				Write(json, packages, importer);
			}

			json.WriteEndArray();
			json.WriteBoolean("canSearch", Services.Feed is not null);
		});
	}

	private void Write(Utf8JsonWriter json, IExtensionPackages packages, KnownImporter importer)
	{
		json.WriteStartObject();
		json.WriteString("package", importer.Package.Id);
		json.WriteString("version", importer.Version);
		json.WriteString("type", importer.Schema.Type);
		json.WriteString("name", importer.Schema.Label ?? importer.Schema.Type);
		json.WriteString("about", importer.Schema.Description);
		json.WriteString("by", importer.Package.Follow ? null : packages.AboutOf(importer.Package.Id, importer.Version)?.By);
		json.WriteBoolean("own", importer.Package.Follow);
		json.WriteBoolean("allowed", importer.IsAllowed);
		ImportedFileKind.Write(json, importer.Schema.Files);
		json.WriteStartArray("found");
		foreach (var file in Services.ImportFolders.Find(importer.Schema.Files))
		{
			json.WriteStartObject();
			json.WriteString("path", file.Path);
			json.WriteString("at", file.At);
			json.WriteEndObject();
		}

		json.WriteEndArray();
		json.WriteEndObject();
	}

	/// <summary>Those on nuget.org that aren't here in this version or a newer one.</summary>
	private string SearchImporters(IExtensionPackages packages, JsonElement root, long? id)
	{
		var (feed, text) = (Feed(), Text(root, "text") ?? string.Empty);
		return Later(id, async cancellation =>
		{
			var found = await feed.SearchImportersAsync(text, cancellation).ConfigureAwait(false);
			var known = KnownImporters(packages).ToLookup(static importer => importer.Package.Id, static importer => importer.Version, ProfileIds.Comparer);
			return Reply(id, json =>
			{
				json.WriteStartArray("found");
				foreach (var package in found.Where(package => !known[package.Id].Any(version => !packages.IsNewer(package.Versions[0], version))))
				{
					json.WriteStartObject();
					json.WriteString("package", package.Id);
					json.WriteString("version", package.Versions[0]);
					json.WriteString("by", package.Maker);
					json.WriteString("about", package.About);
					json.WriteString("here", known[package.Id].FirstOrDefault());
					json.WriteEndObject();
				}

				json.WriteEndArray();
			});
		});
	}

	/// <summary>Gets one from nuget.org, which the user has allowed with this request, and remembers it. The answer is as an entry of importers.list.</summary>
	private string GetImporter(ICustomBuilds builds, IExtensionPackages packages, JsonElement root, long? id)
	{
		var package = new PackageDto { Id = PackageId(root), Version = PathOf(root, "version") };
		builds.Agree([package]);
		return Later(id, async cancellation =>
		{
			var schemas = await builds.ImportersAsync(package, cancellation).ConfigureAwait(false);
			if (schemas.IsEmpty)
			{
				throw Refused(ImporterCode.UnavailableCode, $"{package.Id} has nothing that reads files of other programs.");
			}

			Services.Imports?.Add(package);
			return Reply(id, json =>
			{
				json.WriteStartArray("importers");
				foreach (var schema in schemas)
				{
					Write(json, packages, new(package, package.Version, schema, IsAllowed: true));
				}

				json.WriteEndArray();
			});
		});
	}

	/// <summary>
	/// Has an importer read the file at <c>path</c>, or the one called <c>file</c> with its <c>content</c> in base64. Answers at once, and then goes on
	/// as script.import. With <c>allow</c>, the user has agreed to its package.
	/// </summary>
	private string RunImporter(ICustomBuilds builds, IExtensionPackages packages, JsonElement root, long? id)
	{
		var (packageId, type) = (PackageId(root), Text(root, "importer"));
		if (KnownImporters(packages).FirstOrDefault(known => known.Package.Is(packageId) && (type is null || known.Schema.Type == type)) is not { } importer)
		{
			throw Refused(ImporterCode.UnavailableCode, $"{packageId} isn’t on this PC anymore.");
		}

		if (!importer.IsAllowed)
		{
			if (!root.TryGetProperty("allow", out var allow) || allow.ValueKind != JsonValueKind.True)
			{
				throw Refused(NotAllowedCode, $"{packageId} runs code on this PC. Allow it first.");
			}

			builds.Agree([importer.Package with { Version = importer.Package.Follow ? CustomBuildState.SourceVersion : importer.Version }]);
		}

		var path = Text(root, "path");
		byte[]? content = null;
		if (path is null)
		{
			if (!root.TryGetProperty("content", out var sent) || !sent.TryGetBytesFromBase64(out content))
			{
				throw Invalid("importers.run needs a path, or a file and its content.");
			}
		}
		else if (!ImportedFolders.IsOnThisPc(path))
		{
			throw Refused("importer.file", "Type the whole path of a file on this PC.");
		}

		var name = path is null ? PathOf(root, "file") : Path.GetFileName(path);
		if (!importer.Schema.Files.Any(kind => kind.Takes(name)))
		{
			throw Refused("importer.file", $"The extension for {importer.Schema.Label ?? importer.Schema.Type} doesn’t read files like “{name}”.");
		}

		return BeginImport(id, (progress, stop) => ReadAsync(builds, importer, name, path, content, progress, stop));
	}

	private async Task<string> ReadAsync(ICustomBuilds builds, KnownImporter importer, string name, string? path, byte[]? content, Action<string, string?> progress, CancellationToken stop)
	{
		progress(IScriptImporter.Building, null);
		content ??= await FileAsync(path!, name, stop).ConfigureAwait(false);
		var connected = Services.Devices is { } source ? await source.ReadAsync().WaitAsync(stop).ConfigureAwait(false) : new() { System = string.Empty };
		var result = await builds.ImportAsync(importer.Package, importer.Schema.Type, new()
		{
			FileName = name, Content = content, Devices = [..connected.Devices.OrEmpty().Where(static device => !device.VirtualOutput).Select(FactsOf)],
		}, () => progress(IScriptImporter.Exporting, null), stop).ConfigureAwait(false);
		var program = importer.Schema.Label ?? importer.Schema.Type;
		if (result.Problem is { Length: > 0 } problem)
		{
			throw Refused("importer.refused", problem);
		}

		ProfileDocument document;
		try
		{
			document = result.Profile.IsEmpty ? throw Refused("importer.empty", $"The extension for {program} has made nothing of “{name}”.")
				: ProfileJson.Parse(Encoding.UTF8.GetString(result.Profile.Span));
		}
		catch (ProfileException exception) when (exception.Problems is not [{ Code: "importer.empty" }])
		{
			throw Refused("importer.profile", $"The extension for {program} has made a profile that can’t be read: {exception.Reason}");
		}

		// The next import of the same file is compared with this one.
		var origin = document.Origin ?? new();
		document = document with
		{
			Name = string.IsNullOrWhiteSpace(document.Name) ? Path.GetFileNameWithoutExtension(name) : document.Name,
			Origin = origin with { Program = origin.Program ?? program, Script = name, ExportedAt = origin.ExportedAt ?? Services.Clock.GetUtcNow() },
		};
		var text = ProfileJson.Write(document);
		lock (_ScriptGate)
		{
			_Imported = new(text, importer.Schema.Type, result.Devices.OrEmpty(), connected);
		}

		return text;
	}

	private static async Task<byte[]> FileAsync(string path, string name, CancellationToken stop)
	{
		try
		{
			return new FileInfo(path).Length <= MaxImportBytes ? await File.ReadAllBytesAsync(path, stop).ConfigureAwait(false)
				: throw Refused("importer.file", $"“{name}” is too large.");
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Refused("importer.file", $"“{name}” can’t be read: {exception.Message}");
		}
	}

	private static DeviceFacts FactsOf(ConnectedDevice device)
	{
		var isUsb = ProductGuidEncoder.TryDecode(device.ProductGuid ?? Guid.Empty, out var vendor, out var product);
		return new()
		{
			ProductName = device.ProductName,
			Vendor = isUsb ? vendor : null,
			Product = isUsb ? product : null,
			ProductGuid = device.ProductGuid,
			InstanceGuid = device.InstanceGuid,
			Axes = device.Axes.OrEmpty(),
			ButtonCount = device.ButtonCount,
			HatCount = device.HatCount,
			IsConnected = true,
			Path = device.EventPath,
		};
	}

	// ---- Which device is …? ---------------------------------------------------------------------

	/// <summary>
	/// Gives the devices that the importer asks about the hardware of this PC. Those that only the user knows come back as <c>which</c>, and the
	/// next request has the answers in <c>which</c>, by the id of the device in the file: the instance of one on this PC, or null for none of them.
	/// </summary>
	/// <returns>The question, or null if there is none.</returns>
	private string? AskWhich(ref ProfileDocument document, string text, JsonElement root, long? id)
	{
		Imported? imported;
		lock (_ScriptGate)
		{
			imported = _Imported;
		}

		if (imported is null || imported.Text != text || document.Devices is not { } devices)
		{
			return null;
		}

		ImmutableArray<ConnectedDevice> connected = [..imported.Connected.Devices.OrEmpty().Where(static device => device is { VirtualOutput: false, InstanceGuid: not null })];
		var answers = new Dictionary<string, Guid?>(StringComparer.Ordinal);
		if (root.TryGetProperty("which", out var which) && which.ValueKind == JsonValueKind.Object)
		{
			foreach (var answer in which.EnumerateObject())
			{
				answers[answer.Name] = answer.Value.ValueKind == JsonValueKind.String && answer.Value.TryGetGuid(out var instance) ? instance : null;
			}
		}

		var system = imported.Connected.System;
		var chosen = new Dictionary<string, Guid>(StringComparer.Ordinal);
		var open = new List<(AskedDevice Asked, string Name)>();
		foreach (var asked in imported.Asked.Where(asked => devices.ContainsKey(asked.Alias)).DistinctBy(static asked => asked.Alias))
		{
			var device = devices[asked.Alias];
			var name = device.Name ?? device.Identities?.Values.FirstOrDefault()?.ProductName ?? asked.Alias;
			if (device.Identities?.GetValueOrDefault(system)?.InstanceGuid is { } known && connected.Any(other => other.InstanceGuid == known))
			{
				continue;
			}

			var key = asked.Key ?? name;
			if (answers.TryGetValue(asked.Alias, out var answer))
			{
				if (answer is { } given)
				{
					chosen[key] = given;
					devices = devices.SetItem(asked.Alias, With(device, given));
				}
			}
			else if (Services.Imports?.DeviceOf(imported.Type, key) is { } before)
			{
				// Also if it isn't connected now.
				devices = devices.SetItem(asked.Alias, With(device, before));
			}
			else if (!connected.IsEmpty)
			{
				open.Add((asked, name));
			}
		}

		if (open.Count > 0)
		{
			var taken = devices.Values.Select(device => device.Identities?.GetValueOrDefault(system)?.InstanceGuid).OfType<Guid>().ToHashSet();
			ImmutableArray<ConnectedDevice> free = [..connected.Where(device => !taken.Contains(device.InstanceGuid!.Value))];
			if (!free.IsEmpty)
			{
				return Reply(id, json => WriteWhich(json, open, free));
			}
		}

		if (chosen.Count > 0)
		{
			Services.Imports?.Remember(imported.Type, chosen);
		}

		document = document with { Devices = devices };
		return null;

		DeviceDto With(DeviceDto device, Guid instance)
		{
			var identity = connected.FirstOrDefault(other => other.InstanceGuid == instance) is { } there ? there.ToIdentity(Services.Clock.GetUtcNow())
				: (device.Identities?.GetValueOrDefault(system) ?? new() { ProductName = device.Name ?? string.Empty }) with { InstanceGuid = instance };
			return device with { Identities = (device.Identities ?? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty).SetItem(system, identity) };
		}
	}

	private static void WriteWhich(Utf8JsonWriter json, List<(AskedDevice Asked, string Name)> open, ImmutableArray<ConnectedDevice> free)
	{
		json.WriteStartArray("which");
		foreach (var (asked, name) in open)
		{
			json.WriteStartObject();
			json.WriteString("device", asked.Alias);
			json.WriteString("name", name);
			json.WriteStartArray("candidates");
			// The best guess first, because that one is chosen with Enter.
			foreach (var device in free.OrderByDescending(device => device.InstanceGuid == asked.Suggested))
			{
				json.WriteStartObject();
				json.WriteString("device", device.InstanceGuid!.Value);
				json.WriteString("name", device.ProductName);
				json.WriteNumber("axes", device.Axes.OrEmpty().Length);
				json.WriteNumber("buttons", device.ButtonCount ?? 0);
				json.WriteBoolean("suggested", device.InstanceGuid == asked.Suggested);
				json.WriteEndObject();
			}

			json.WriteEndArray();
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}
}
