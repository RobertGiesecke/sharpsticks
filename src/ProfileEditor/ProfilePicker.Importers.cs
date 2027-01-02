using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Forms;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Files of other programs. An extension reads them, see ListedImporter.
public partial class ProfilePicker
{
	/// <summary>The search calls it that too.</summary>
	public const string FromProgramTitle = "Import from another program…";

	/// <summary>A file that the page has to send, as base64 in a request. One with a path can be larger.</summary>
	private const int MaxSentBytes = (EditorSession.MaxRequestBytes - 4096) / 4 * 3;

	/// <summary>A file to read.</summary>
	/// <param name="Name">Its path, if the app reads it itself.</param>
	/// <param name="Content">What the browser has read. Null if <paramref name="Name"/> is a path.</param>
	private sealed record ProgramFile(string Name, byte[]? Content = null)
	{
		public string ShortName => Name[(Name.LastIndexOfAny(['/', '\\']) + 1)..];
	}

	/// <summary>Those on this PC. Null until they were asked for, and where the app can't read files of other programs.</summary>
	private ImmutableArray<ListedImporter>? _Importers;

	private bool _CanSearch;

	/// <summary>Those on nuget.org. Null until it has answered.</summary>
	private ImmutableArray<OfferedImporter>? _Offered;

	private string? _WhyNotOffered;

	/// <summary>The one whose file is chosen, or read.</summary>
	private ListedImporter? _Importer;

	private ProgramFile? _ProgramFile;
	private OfferedImporter? _Wanted;

	/// <summary>A device of the other program's file that only the user knows, and those of this PC that it can be.</summary>
	private sealed record AskedHardware(string Id, string Name, ImmutableArray<(string Id, string Name, string About)> Candidates);

	private ImmutableArray<AskedHardware> _AskedHardware = [];

	private bool HasPrograms => _Importers is not null;

	/// <summary>"Joystick Gremlin", or those of all of them.</summary>
	private string? ProgramNames => _Importers is { IsEmpty: false } importers ? string.Join(", ", importers.Select(static importer => importer.Name).Distinct()) : null;

	private string DropText => ProgramNames is { } names ? $"Drop a profile (JSON), an extension (.nupkg) or a file of {names} here" : "Drop a profile (JSON) or an extension (.nupkg) here";

	private string Accepted => string.Join(',', _Importers.OrEmpty().SelectMany(static importer => importer.Extensions).Prepend(".json").Distinct(StringComparer.OrdinalIgnoreCase));

	private string? ProgramTitle => _Step switch
	{
		Step.Programs => _ProgramFile is { } unknown ? $"Which extension can read “{unknown.ShortName}”?" : "Import a file of another program. An extension reads it.",
		Step.WhichProgram => $"Which program is “{_ProgramFile!.ShortName}” from?",
		Step.AllowImporter => $"To read “{_ProgramFile!.ShortName}”, this runs {(_Importer!.IsOwn ? $"your code in {_Importer.Package}" : $"{_Importer.Package} {_Importer.Version}{(_Importer.By is { Length: > 0 } by ? $" by {by}" : null)}")}. {CustomText.WhatPackagesCan}",
		Step.GetImporter => $"Get {_Wanted!.Package} {_Wanted.Version}{(_Wanted.By is { Length: > 0 } by ? $" by {by}" : null)} from nuget.org? {CustomText.WhatPackagesCan}",
		Step.WhichHardware => $"Which device is “{_AskedHardware[0].Name}”?",
		Step.Where => $"Where should “{_Import!.File}” go?",
		_ => null,
	};

	/// <summary>What the import says while it works.</summary>
	private string WorkingText(bool isReading) => _Importer is { } importer && _ProgramFile is not null
		? isReading ? $"Reading {ScriptName}…" : $"Getting the extension for {importer.Name} ready…"
		: isReading ? $"Reading the setup of {ScriptName}…" : $"Building {ScriptName}…";

	/// <summary>Asks for what is there now: somebody can have saved a file in the other program a moment ago.</summary>
	private async Task LoadImportersAsync()
	{
		try
		{
			var reply = await Host.AskAsync("importers.list");
			_Importers = ListedImporter.ReadAll(reply);
			_CanSearch = reply.GetProperty("canSearch").GetBoolean();
		}
		catch (HostException)
		{
			_Importers = null;
		}

		StateHasChanged();
	}

	private async Task ShowImportAsync()
	{
		await Show(Step.Import);
		(_Importer, _ProgramFile, _Offered, _WhyNotOffered) = (null, null, null, null);
		await LoadImportersAsync();
	}

	/// <param name="file">One that no extension on this PC reads. It is read as soon as there is one that does.</param>
	private async Task ShowProgramsAsync(ProgramFile? file = null)
	{
		await Show(Step.Programs);
		(_Importer, _ProgramFile) = (null, file);
		if (!_CanSearch || _Offered is not null)
		{
			return;
		}

		StateHasChanged();
		try
		{
			_Offered = OfferedImporter.ReadAll(await Host.AskAsync("importers.search"));
			_WhyNotOffered = null;
		}
		catch (HostException exception)
		{
			_WhyNotOffered = exception.Message;
		}

		StateHasChanged();
	}

	/// <summary>Opens the popup at the files of other programs, for other parts of the page.</summary>
	public void ShowPrograms() => _ = InvokeAsync(async () =>
	{
		await ShowImportAsync();
		if (_Step == Step.Import)
		{
			await (HasPrograms ? ShowProgramsAsync() : Task.CompletedTask);
		}
	});

	/// <summary>What the list of programs has left to say.</summary>
	private string? ProgramsNote => _Step != Step.Programs ? null
		: _WhyNotOffered is { } why ? $"nuget.org can’t be asked for more of them: {why}"
		: _CanSearch && _Offered is null ? "Looking on nuget.org for more…"
		: _ProgramFile is not null ? _Offered.OrEmpty().IsEmpty ? $"No extension on this PC can{(_CanSearch ? ", and nuget.org has none that reads files of other programs" : null)}." : null
		: _Importers.OrEmpty().IsEmpty && _Offered.OrEmpty().IsEmpty ? "No extension on this PC reads files of other programs, and nuget.org has none."
		: null;

	private List<Row> ProgramRows()
	{
		switch (_Step)
		{
			case Step.Programs:
				const int most = 8;
				return
				[
					// None of these can read the file that it is about.
					..(_ProgramFile is null ? _Importers.OrEmpty() : []).SelectMany(importer => importer.Found.Take(most).Select(file => FileRow(importer, file))
						.Append(new($"Choose a file of {importer.Name}…", string.Join(", ", importer.Extensions), () => ChooseFileAsync(importer), IsNew: true))),
					.._Offered.OrEmpty().Select(offered => new Row(offered.Here is null ? $"Get {offered.Package}…" : $"Update {offered.Package} to {offered.Version}…", offered.By is { Length: > 0 } by ? $"by {by}, on nuget.org" : "on nuget.org", () =>
					{
						_Wanted = offered;
						return Show(Step.GetImporter);
					}, IsNew: true) { Tip = offered.About }),
					new("Back", string.Empty, ShowImportAsync),
				];
			case Step.WhichProgram:
				return [..ImportersFor(_ProgramFile!.ShortName).Select(importer => new Row(importer.Name, importer.Package, () => TakeFileAsync(importer, _ProgramFile))), new("Cancel", string.Empty, CloseAsync)];
			case Step.AllowImporter:
				return [new("Allow it and import", "needs the .NET SDK", () => ReadFileAsync(allows: true)), new("Cancel", string.Empty, CloseAsync)];
			case Step.GetImporter:
				return [new("Get it and allow it to run", "needs the .NET SDK", GetImporterAsync), new("Back", string.Empty, () => ShowProgramsAsync(_ProgramFile))];
			case Step.WhichHardware:
				return
				[
					.._AskedHardware[0].Candidates.Select(device => new Row(device.Name, device.About, () => ChooseHardwareAsync(device.Id))),
					new("None of these", "assign it later", () => ChooseHardwareAsync(null), IsNew: true),
					new("Cancel", string.Empty, CloseAsync),
				];
			case Step.Where:
				return
				[
					new("A new profile", string.Empty, () => SendAsync(_Import! with { AsNew = true })),
					new($"A branch of {NameOf(Work!)}", "what you have stays as it is", () => SendAsync(_Import! with { Update = Work!.ProfileId, IsBranch = true })),
					new("Cancel", string.Empty, CloseAsync),
				];
			default:
				return [];
		}

		Row FileRow(ListedImporter importer, FoundImport file)
		{
			var name = file.Path[(file.Path.LastIndexOfAny(['/', '\\']) + 1)..];
			return new(name, $"{importer.Name}, {ProfileVersions.When(file.At.LocalDateTime, DateTime.Now)}", () => TakeFileAsync(importer, new(file.Path))) { Tip = file.Path };
		}
	}

	private ImmutableArray<ListedImporter> ImportersFor(string file) => [.._Importers.OrEmpty().Where(importer => importer.Takes(file))];

	/// <summary>For a path that somebody types.</summary>
	private IEnumerable<Row> PathRows(string path)
	{
		if (ImportersFor(path) is { IsEmpty: false } importers)
		{
			return importers.Select(importer => new Row($"Import “{path}”", $"a file of {importer.Name}", () => TakeFileAsync(importer, new(path)), IsNew: true));
		}

		ProgramFile file = new(path);
		var isWhole = file.ShortName.Length < path.Length && file.ShortName.LastIndexOf('.') is > 0 and var dot && dot < file.ShortName.Length - 1;
		return HasPrograms && isWhole && !IsOurs(path) ? [new($"Import “{path}”", "choose an extension that can read it", () => ShowProgramsAsync(file), IsNew: true)] : [];
	}

	/// <summary>Files that are never for an importer alone: profiles and extensions.</summary>
	private static bool IsOurs(string file) => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || PackageSender.IsPackage(file);

	private Task ChooseFileAsync(ListedImporter importer)
	{
		_Importer = importer;
		return ChooseFileAsync();
	}

	/// <summary>Has an extension read a file, after the user has agreed that it may run.</summary>
	private Task TakeFileAsync(ListedImporter importer, ProgramFile file)
	{
		(_Importer, _ProgramFile) = (importer, file);
		return importer.IsAllowed ? ReadFileAsync(allows: false) : Show(Step.AllowImporter);
	}

	/// <summary>A file that was chosen or dropped, if an extension knows such files. For one that nobody knows, it asks which extension can read it.</summary>
	/// <returns>False if it is for somebody else.</returns>
	private async Task<bool> TakeChosenAsync(IBrowserFile file)
	{
		if (_Importers is null)
		{
			await LoadImportersAsync();
		}

		var importers = ImportersFor(file.Name);
		if (importers.IsEmpty && (!HasPrograms || IsOurs(file.Name)))
		{
			return false;
		}

		byte[]? content = null;
		string? failure = null;
		if (file.Size > MaxSentBytes)
		{
			failure = $"“{file.Name}” is too large to send. Type or paste its path instead.";
		}
		else
		{
			try
			{
				await using var stream = file.OpenReadStream(MaxSentBytes);
				using var bytes = new MemoryStream((int)file.Size);
				await stream.CopyToAsync(bytes);
				content = bytes.ToArray();
			}
			catch (Exception exception) when (exception is IOException or Microsoft.JSInterop.JSException)
			{
				failure = $"“{file.Name}” can’t be read: {exception.Message}";
			}
		}

		// Other programs have files with this ending too, and a profile is one that the app reads itself.
		if (content is not null && (importers.IsEmpty || IsOurs(file.Name)) && Encoding.UTF8.GetString(content).Contains("\"formatVersion\"", StringComparison.Ordinal))
		{
			return false;
		}

		_IsDropping = false;
		_FileRound++;
		if (content is null)
		{
			Fail(failure);
			return true;
		}

		ProgramFile chosen = new(file.Name, content);
		if (importers.IsEmpty)
		{
			await ShowProgramsAsync(chosen);
			return true;
		}

		// The one whose row opened the dialog, or the only one.
		if ((importers.FirstOrDefault(importer => importer == _Importer) ?? (importers.Length == 1 ? importers[0] : null)) is { } reader)
		{
			await TakeFileAsync(reader, chosen);
			return true;
		}

		_ProgramFile = chosen;
		await Show(Step.WhichProgram);
		return true;
	}

	/// <param name="allows">The user has just agreed that it runs.</param>
	private async Task ReadFileAsync(bool allows)
	{
		var (importer, file) = (_Importer!, _ProgramFile!);
		_Script = file.Name;
		await BeginWorkAsync(WorkingText(isReading: false));
		(_IsUpdating, _IsScriptUpdated) = (false, false);
		await (_Begun = Try(async () => await Host.AskAsync("importers.run", json =>
		{
			json.WriteString("package", importer.Package);
			json.WriteString("importer", importer.Type);
			if (allows)
			{
				json.WriteBoolean("allow", true);
			}

			if (file.Content is { } content)
			{
				json.WriteString("file", file.Name);
				json.WriteBase64String("content", content);
			}
			else
			{
				json.WriteString("path", file.Name);
			}
		})));
	}

	/// <summary>Shows what is being done, and the seconds.</summary>
	private async Task BeginWorkAsync(string text)
	{
		await Show(Step.Working);
		(_Working, _Detail, _WorkingSince) = (text, null, Environment.TickCount64);
		_ = TickAsync();
	}

	private async Task GetImporterAsync()
	{
		var (wanted, file) = (_Wanted!, _ProgramFile);
		await BeginWorkAsync($"Getting {wanted.Package} from nuget.org…");
		StateHasChanged();
		try
		{
			var reply = await Host.AskAsync("importers.get", json =>
			{
				json.WriteString("package", wanted.Package);
				json.WriteString("version", wanted.Version);
			});
			_Importers = [.._Importers.OrEmpty().Where(importer => !ProfileIds.Comparer.Equals(importer.Package, wanted.Package)), ..ListedImporter.ReadAll(reply)];
			_Offered = [.._Offered.OrEmpty().Where(offered => offered != wanted)];
			if (_Step != Step.Working)
			{
				// Cancelled.
			}
			else if (file is not null && ImportersFor(file.ShortName) is [var reader, ..])
			{
				await TakeFileAsync(reader, file);
			}
			else
			{
				await ShowProgramsAsync(file);
				_Error = file is null ? null : $"{wanted.Package} doesn’t read files like “{file.ShortName}”.";
			}
		}
		catch (HostException exception)
		{
			if (_Step == Step.Working)
			{
				await ShowProgramsAsync(file);
				_Error = exception.Message;
			}
		}

		StateHasChanged();
	}

	/// <summary>The app stores nothing until it has an answer for each of them. The ones from before are remembered.</summary>
	private Task AskHardwareAsync(JsonElement which)
	{
		_AskedHardware =
		[
			..which.EnumerateArray().Select(static device => new AskedHardware(device.GetProperty("device").GetString()!, device.GetProperty("name").GetString()!,
			[
				..device.GetProperty("candidates").EnumerateArray().Select(static other => (other.GetProperty("device").GetString()!, other.GetProperty("name").GetString()!, About(other))),
			])),
		];
		return Show(Step.WhichHardware);

		static string About(JsonElement device)
		{
			var (axes, buttons) = (device.GetProperty("axes").GetInt32(), device.GetProperty("buttons").GetInt32());
			var has = string.Create(CultureInfo.InvariantCulture, $"{axes} {(axes == 1 ? "axis" : "axes")}, {buttons} {(buttons == 1 ? "button" : "buttons")}");
			return device.GetProperty("suggested").GetBoolean() ? $"probably this one, {has}" : has;
		}
	}

	// One at a time: with this answer the app may know the others.
	private Task ChooseHardwareAsync(string? device) => SendAsync(_Import! with { Hardware = _Import.Hardware.SetItem(_AskedHardware[0].Id, device) });
}
