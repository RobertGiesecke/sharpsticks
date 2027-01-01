using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The questions before an extension is created or added. The id always comes first.</summary>
public static class ExtensionPages
{
	private const string WhatItMay = $"The code of an extension {WhatCodeMay}";
	private const string WhatCodeMay = "can do everything you can do on this PC, and already runs while it is built.";

	/// <summary>After a sentence that names the extension.</summary>
	private const string WhatThisMay = $"Its code {WhatCodeMay} SharpSticks hasn’t checked it.";

	private const string NuGet = "nuget.org";

	/// <summary>Everything that can be added to the profile.</summary>
	public static PickerPage Add(Workspace work) => new()
	{
		Title = "Search nuget.org and this PC, or type a path to a .cs or .nupkg file",
		Items = [..work.Code!.Extensions.Others.Select(package => OnThisPc(work, package))],
		SearchName = NuGet,
		// A path says much about this PC, so it isn't sent anywhere.
		Search = async typed => IsPath(typed) ? new([]) : await SearchAsync(work, list => list.SearchAsync(typed), typed.Length == 0 ? "No other extensions are on nuget.org." : "Nothing on nuget.org fits."),
		Create = typed => IsPath(typed) ? FromFile(work, typed) :
		[
			new() { Text = NewText(typed), Sub = "code of your own", IsNew = true, Choose = () => New(work, typed) },
			new() { Text = "From a file…", Sub = "a script or a .nupkg file on this PC", IsNew = true, Choose = () => File(work) },
		],
	};

	/// <summary>For a type that nobody here has: the extensions that have it, or could have it.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="type">The type that is missing.</param>
	/// <param name="package">The package that it came from, if the profile says so.</param>
	public static PickerPage Find(Workspace work, string type, string? package) => new()
	{
		Title = $"Which extension has {type}?",
		// What the user types is about the packages, so all of them are there for that.
		Items =
		[
			..work.Code!.Extensions.Others.OrderByDescending(other => Has(other, type))
				.Select(other => OnThisPc(work, other) with { Sub = Has(other, type) ? $"has it, {other.VersionText}" : other.VersionText, OnlyFiltered = !Has(other, type) }),
		],
		SearchName = NuGet,
		//TODO: ask for the type itself, once packages say on nuget.org which types they have, for example in their tags.
		Search = async typed => IsPath(typed) ? new([])
			: typed.Length > 0 ? await SearchAsync(work, list => list.SearchAsync(typed), "Nothing on nuget.org fits.")
			: package is null ? await SearchAsync(work, list => list.SearchAsync(string.Empty), "No extensions are on nuget.org.")
			: await SearchAsync(work, async list => await list.FindOnlineAsync(package) is { } found ? [found] : [], $"{package} is not on nuget.org. Type to search for another one."),
		Create = typed => IsPath(typed) ? FromFile(work, typed) : [new() { Text = "From a file…", Sub = "a script or a .nupkg file on this PC", IsNew = true, Choose = () => File(work) }],
	};

	/// <summary>Whether <see cref="Find"/> can help: nobody here has the type, and it isn't only that its code still has to be built.</summary>
	public static bool CanFind(Workspace work, string? package) =>
		work.Code is { Extensions: { IsUnavailable: false, Rows: { } rows } } && work.Custom?.Status != CustomBuildStatus.Building
		&& (package is null || !rows.Any(row => ProfileIds.Comparer.Equals(row.Id, package)));

	private static bool Has(Extension package, string type) => package.Offers.Any(offer => offer.Type == type);

	private static PickerItem OnThisPc(Workspace work, Extension package) => new()
	{
		Text = package.Id,
		Sub = package.VersionText,
		Category = package.HasSource ? "Your code" : "This PC",
		Group = "On this PC",
		Choose = () => Scope(work, package.Id, isGlobal => AddAndShowAsync(work, package.Id, work.Code!.Extensions.AddAsync(package.Id, isGlobal)), WhereFrom(package)),
	};

	/// <summary>
	/// The one question before an extension goes over to a newer version. It is also the one before the code of that version runs, so
	/// it says all that there is to know about it.
	/// </summary>
	public static PickerPage Update(Workspace work, Extension row, ExtensionUpdate update)
	{
		var isOfOthers = row.IsRemote == update.IsRemote && row.By is { Length: > 0 } before && update.By.Length > 0 && !string.Equals(before, update.By, StringComparison.OrdinalIgnoreCase);
		var other = row.IsRemote != update.IsRemote ? $"{row.Version}, which is in use, is {(row.IsRemote ? "from nuget.org" : "a file on this PC")}. "
			: isOfOthers ? $"{row.Version}, which is in use, is by somebody else: {row.By}. "
			: null;
		var maker = update.IsRemote ? $"{update.Version} is from {(update.By.Length > 0 ? $"{update.By} on nuget.org" : "nuget.org")}." : FileText(update.Version, update.By);
		return new()
		{
			Title = $"Update {row.Id} from {row.Version} to {update.Version}{(row.IsGlobal ? " for all profiles" : null)}?",
			IsFixed = true,
			// Who only presses Enter has not read that it is from somewhere else now.
			StartsOnCancel = other is not null,
			// "Its code" is about the new one, so that comes last.
			Note = $"{other}{maker} {WhatThisMay}",
			Items =
			[
				new()
				{
					Text = "Update",
					Choose = () =>
					{
						// The list says how it went.
						_ = work.Code!.UpdateAsync(row, update);
						return null;
					},
				},
				PickerItem.Cancel,
			],
		};
	}

	private static string? WhereFrom(Extension package) => package.HasSource ? null : FileText($"{package.Id} {package.Newest}", package.By);

	/// <param name="what">The package or its version.</param>
	/// <param name="by">Who has made it, as the package says. Null or empty if it doesn't.</param>
	internal static string FileText(string what, string? by) =>
		by is { Length: > 0 } ? $"{what} is a file on this PC, made by {by}." : $"{what} is a file on this PC. It doesn’t say who made it.";

	private static async Task<PickerFound> SearchAsync(Workspace work, Func<ExtensionList, Task<ImmutableArray<FoundExtension>>> search, string nothing)
	{
		var list = work.Code!.Extensions;
		ImmutableArray<FoundExtension> found;
		try
		{
			found = await search(list);
		}
		catch (HostException exception)
		{
			return new([], exception.Message);
		}
		catch (Exception exception) when (exception is System.Net.WebSockets.WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return new([]);
		}

		return new(
		[
			..found.Select(package => new PickerItem
			{
				Text = package.Id,
				Sub = package.About,
				Category = list.Rows.OrEmpty().Any(row => ProfileIds.Comparer.Equals(row.Id, package.Id)) ? "added" : package.Versions[0],
				Choose = () => ChooseOnline(work, package),
			}),
		], found.IsEmpty ? nothing : null);
	}

	private static PickerPage? ChooseOnline(Workspace work, FoundExtension package)
	{
		var list = work.Code!.Extensions;
		if (list.Rows.OrEmpty().Any(row => ProfileIds.Comparer.Equals(row.Id, package.Id)))
		{
			PaneSelection.Of(work).SelectExtension(package.Id);
			return null;
		}

		return Scope(work, package.Id, isGlobal => AddAndShowAsync(work, package.Id, list.AddAsync(package.Id, isGlobal, package.Versions[0])),
			$"{package.Id} {package.Versions[0]} is from {(package.By.Length > 0 ? $"{package.By} on nuget.org" : "nuget.org")}. Only add it if you trust them.");
	}

	private static bool IsPath(string typed) => typed.AsSpan().ContainsAny('\\', '/', ':');

	private static PickerPage File(Workspace work) => new()
	{
		Title = "Path of the .cs or .nupkg file",
		IsText = true,
		Hint = @"Type or paste the whole path, such as C:\Downloads\Contoso.Smooth.1.2.0.nupkg or C:\Scripts\smooth.cs. A .nupkg file can also be dropped anywhere on this page.",
		Create = typed => FromFile(work, typed),
		TakePackage = file => SentAsync(work, file),
	};

	/// <summary>
	/// The questions about a package file that the page has sent. If the list misses this package, it is for that. Nothing is
	/// taken before the user has read what its code may do.
	/// </summary>
	/// <param name="work">The profile.</param>
	/// <param name="file">See <see cref="PackageSender"/>.</param>
	public static async Task<PickerAnswer> SentAsync(Workspace work, ChosenPackage file)
	{
		if (work.Code?.Extensions is not { IsUnavailable: false } list)
		{
			return new("Extensions can’t be changed from here.");
		}

		try
		{
			var found = await list.CheckFileAsync(null, file);
			if (found.Problem is not null)
			{
				return new(found.Problem);
			}

			if (list.Rows.OrEmpty().FirstOrDefault(row => row.Missing is not null && ProfileIds.Comparer.Equals(row.Id, found.Id)) is not { } missing)
			{
				return new(null, Scope(work, found.Id, isGlobal => AddFileAsync(work, file, isGlobal), $"This is {found.Id} {found.Version}."));
			}

			var check = await list.CheckFileAsync(missing, file);
			return check.Problem is not null ? new(check.Problem) : new(null, UseFor(work, missing, file, check) with { Note = WhatItMay });
		}
		catch (HostException exception)
		{
			return new(exception.Message);
		}
	}

	/// <summary>The file of a package that the list names and nobody has. Somebody may have got it together with the profile.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="row">The package that is missing.</param>
	public static PickerPage FileOf(Workspace work, Extension row)
	{
		var list = work.Code!.Extensions;
		(string Typed, ExtensionFileCheck File)? read = null;
		return new()
		{
			Title = $"Path of the .nupkg file of {row.Id}",
			Note = WhatItMay,
			IsText = true,
			Hint = $@"Type or paste the whole path, such as C:\Downloads\{row.Id}.{row.Version}.nupkg.",
			Check = async typed =>
			{
				var file = await list.CheckFileAsync(row, Typed(typed));
				read = (typed, file);
				return file.Problem;
			},
			Create = typed => read is not var (known, file) || known != typed ? [] :
			[
				new() { Text = $"Add {NameIn(typed)}", IsNew = true, Choose = () => Next(Typed(typed), file) },
			],
			TakePackage = async file =>
			{
				var check = await list.CheckFileAsync(row, file);
				return check.Problem is not null ? new(check.Problem) : new(null, Next(file, check));
			},
		};

		// The user has read what its code may do on this page already.
		PickerPage? Next(ChosenPackage file, ExtensionFileCheck check) => check.IsListed ? Take(work, row, file, check.Version) : UseFor(work, row, file, check);
	}

	/// <summary>Asks whether a file is to be used for a package that is missing.</summary>
	private static PickerPage UseFor(Workspace work, Extension row, ChosenPackage file, ExtensionFileCheck check)
	{
		var names = row.IsGlobal ? "the list for all profiles" : "the profile";
		return new()
		{
			Title = check.IsListed ? $"This is {row.Id} {check.Version}, which is missing here." : $"This is {row.Id} {check.Version}, {names} names {row.Version}.",
			IsFixed = true,
			Items =
			[
				new() { Text = $"Use {check.Version}", Choose = () => Take(work, row, file, check.Version) },
				PickerItem.Cancel,
			],
		};
	}

	private static PickerPage? Take(Workspace work, Extension row, ChosenPackage file, string version)
	{
		// The list says how it went.
		_ = AddAndShowAsync(work, row.Id, work.Code!.Extensions.TakeFileAsync(row, file, version));
		return null;
	}

	private static ChosenPackage Typed(string typed) => new(Unquoted(typed), IsSent: false);

	/// <summary>The Explorer copies a path with quotes.</summary>
	private static string Unquoted(string typed) => typed.Trim('"');

	private static string NameIn(string typed)
	{
		var path = Unquoted(typed);
		return path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
	}

	private static ImmutableArray<PickerItem> FromFile(Workspace work, string typed)
	{
		var path = Unquoted(typed);
		var name = NameIn(typed);
		if (path != name && name.Length > 3 && name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
		{
			return [new() { Text = $"Make a package from {name}", Sub = "for scripts without a main program", IsNew = true, Choose = () => FromScript(work, path, name) }];
		}

		return path == name || !name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) ? [] :
		[
			new()
			{
				Text = $"Add {name}", IsNew = true,
				Choose = () => Scope(work, name, isGlobal => AddFileAsync(work, Typed(typed), isGlobal)),
			},
		];
	}

	private static PickerPage FromScript(Workspace work, string path, string name)
	{
		var list = work.Code!.Extensions;
		// One that was packed before keeps its id.
		var known = list.Rows.OrEmpty().Concat(list.Others).FirstOrDefault(row => string.Equals(row.Script?.Path, path, StringComparison.OrdinalIgnoreCase));
		return Id(list, known?.Id ?? ExtensionScript.IdOf(name), $"Package id for {name}", "Use", "The script stays where it is. After you change it, you can pack it again here.",
			id => Scope(work, id, isGlobal => AddAndShowAsync(work, id, list.PackScriptAsync(id, path, isGlobal)), $"{name} is packed now, and that runs its code.", isOwn: true), path);
	}

	private static async Task<bool> AddFileAsync(Workspace work, ChosenPackage file, bool isGlobal)
	{
		var id = await work.Code!.Extensions.AddFileAsync(file, isGlobal);
		if (id is not null)
		{
			PaneSelection.Of(work).SelectExtension(id);
		}

		return id is not null;
	}

	private static string NewText(string typed) => typed.Length > 0 ? $"New extension{PickerControls.Quoted(typed)}…" : "New extension…";

	/// <summary>A new extension: its id, who uses it, and what to open its code with.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="typed">What was typed in the question before, for the id. Empty for a suggestion.</param>
	public static PickerPage New(Workspace work, string typed = "") =>
		New(work, typed, (id, isGlobal) => ProgramFor(work, id, isGlobal));

	/// <param name="next">Gets the id, and whether all profiles can use it.</param>
	private static PickerPage New(Workspace work, string typed, Func<string, bool, PickerPage?> next)
	{
		var list = work.Code!.Extensions;
		return Id(list, typed.Length > 0 ? typed : list.Suggested, "Package id of the new extension", "Create", null, id => AskScope(work, id, isGlobal => next(id, isGlobal)));
	}

	/// <summary>Code from before it was a package gets its id.</summary>
	public static PickerPage Migrate(Workspace work, OldCode old)
	{
		var list = work.Code!.Extensions;
		return Id(list, old.SuggestedId, $"Package id for your code in “{old.Folder}”", "Use",
			"Your own code is a package now, so that each profile can say which version it uses. It needs an id and is built again with it. Esc does it later.",
			id =>
			{
				_ = AddAndShowAsync(work, id, list.MigrateAsync(old, id));
				return null;
			});
	}

	/// <summary>Asks for an id that no other extension has.</summary>
	/// <param name="script">The path of the script that gets it.</param>
	private static PickerPage Id(ExtensionList list, string start, string title, string verb, string? note, Func<string, PickerPage?> done, string? script = null) => new()
	{
		Title = title,
		Note = note,
		IsText = true,
		Start = start,
		Hint = "Such as MyName.Extensions.",
		Check = id => list.CheckAsync(id, script),
		Create = typed => typed.Length == 0 ? [] : [new() { Text = $"{verb} {typed}", IsNew = true, Choose = () => done(typed) }],
	};

	private static PickerPage Scope(Workspace work, string id, Func<bool, Task<bool>> done, string? from = null, bool isOwn = false) => AskScope(work, id, isGlobal =>
	{
		// The list says how it went.
		_ = done(isGlobal);
		return null;
	}, from, isOwn);

	/// <param name="from">Where it comes from, and who has made it.</param>
	/// <param name="isOwn">It is made of a script on this PC, so nobody else could have checked it.</param>
	private static PickerPage AskScope(Workspace work, string id, Func<bool, PickerPage?> done, string? from = null, bool isOwn = false) => new()
	{
		Title = $"Which profiles can use {id}?",
		IsFixed = true,
		Note = from is null ? WhatItMay : $"{from} {(isOwn ? WhatItMay : WhatThisMay)}",
		Items =
		[
			new() { Text = $"Only {work.Document.Name}", Choose = () => done(false) },
			new() { Text = "All profiles", Choose = () => done(true) },
			PickerItem.Cancel,
		],
	};

	private static PickerPage? ProgramFor(Workspace work, string id, bool isGlobal, NewClass? added = null) =>
		Program(work, "Open the new code with", program => _ = AddAndShowAsync(work, id, work.Code!.Extensions.CreateAsync(id, isGlobal, program, added)));

	/// <summary>Asks for the program that opens what is made now.</summary>
	/// <param name="done">Gets null to open it later.</param>
	private static PickerPage? Program(Workspace work, string title, Action<CodeProgram?> done)
	{
		var programs = work.Code!.Programs;
		return programs.IsEmpty ? Done(null) : new()
		{
			Title = title,
			Items =
			[
				..programs.Select(program => new PickerItem { Text = program.Name, Choose = () => Done(program) }),
				new() { Text = "Don’t open it now", Choose = () => Done(null) },
			],
		};

		PickerPage? Done(CodeProgram? program)
		{
			// The list says how it went.
			done(program);
			return null;
		}
	}

	/// <summary>Adds one that is on this PC, without a question. The app asks before code runs that isn't allowed yet.</summary>
	public static async Task AddAsync(Workspace work, Extension row, bool isGlobal)
	{
		if (await AddAndShowAsync(work, row.Id, work.Code!.Extensions.AddAsync(row.Id, isGlobal)))
		{
			work.Say(isGlobal ? $"All profiles have {row.Id} now." : $"{work.Document.Name} has {row.Id} now.");
		}
	}

	/// <summary>What was added is selected in the Profile tab. In the other tabs, only the notice says how it went.</summary>
	private static async Task<bool> AddAndShowAsync(Workspace work, string id, Task<bool> adding)
	{
		var isDone = await adding;
		if (isDone)
		{
			PaneSelection.Of(work).SelectExtension(id);
		}
		else if (work.Code!.Extensions.Failure is { } failure)
		{
			work.Say(failure.Text, NoticeKind.Bad);
		}

		return isDone;
	}

	/// <summary>For a new type: in code that the profile has already, or in a new extension.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="what">Such as "modifier".</param>
	/// <param name="category">One of <see cref="CustomCategories"/>.</param>
	public static PickerPage NewType(Workspace work, string what, string category, string? output = null)
	{
		var list = work.Code!.Extensions;
		Extension[] own = [..list.Rows.OrEmpty().Where(static row => row.HasSource && !row.NeedsPermission)];
		return own.Length == 0 ? InNew(string.Empty) : new()
		{
			Title = $"Where does the new {what} go?",
			Items =
			[
				..own.Select(row => new PickerItem
				{
					Text = row.Id, Sub = $"for {row.ScopeText}",
					Choose = () => ClassName(list, what, category, output, row.Id, added => Program(work, $"Open {row.Id} with", program =>
						_ = AddAndShowAsync(work, row.Id, list.AddClassAsync(row.Id, added, program)))),
				}),
			],
			Create = typed => [new() { Text = NewText(typed), IsNew = true, Choose = () => InNew(typed) }],
		};

		PickerPage InNew(string typed) => New(work, typed, (id, isGlobal) => ClassName(list, what, category, output, null, added => ProgramFor(work, id, isGlobal, added)));
	}

	/// <summary>Asks for the name of a new class. The app says at once if it can't be used.</summary>
	/// <param name="id">The package it goes into. Null for one that is still to be created.</param>
	private static PickerPage ClassName(ExtensionList list, string what, string category, string? output, string? id, Func<NewClass, PickerPage?> done)
	{
		(string Kind, string Verb)[] kinds = category == CustomCategories.Source
			? [..output == CustomOutputs.Button ? [] : new[] { ("axisSource", "Create the axis") }, ("buttonSource", output is null ? "Create the button" : "Create")]
			: [(category, "Create")];
		return new()
		{
			Title = $"Name of the new {what}",
			Note = "It starts as an example that works, with a test. You change both.",
			IsText = true,
			Hint = "Such as Soft centre.",
			Check = typed => list.CheckClassAsync(id, kinds.Select(kind => new NewClass(kind.Kind, typed))),
			Create = typed => typed.Length == 0 ? [] :
			[
				..kinds.Select(kind => new PickerItem { Text = $"{kind.Verb} {typed}", IsNew = true, Choose = () => done(new(kind.Kind, typed)) }),
			],
		};
	}

	/// <summary>Asks for the program, if there is a choice. The one that was used last comes first.</summary>
	public static PickerPage? OpenWith(Workspace work, Extension row)
	{
		var code = work.Code!;
		if (code.Programs is [var only])
		{
			return Open(only);
		}

		return new()
		{
			Title = $"Open {row.Id} with",
			Hint = "No program for code was found on this PC.",
			Items = [..code.Programs.Select(program => new PickerItem { Text = program.Name, Choose = () => Open(program) })],
		};

		PickerPage? Open(CodeProgram program)
		{
			_ = code.Extensions.OpenSourceAsync(row, program);
			return null;
		}
	}
}
