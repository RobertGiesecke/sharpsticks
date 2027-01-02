using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// A profile as it is stored. Plain data: runtime types are never serialized. Optional values are
/// nullable, so a value the user never set stays out of the file and keeps the library's default.
/// </summary>
public sealed record ProfileDocument
{
	/// <summary>The version of a file, unless it needs a higher one, see <see cref="NewestFormatVersion"/>.</summary>
	public const int CurrentFormatVersion = 1;

	/// <summary>The version of a profile with a zone that has no output, or that belongs to a state.</summary>
	public const int ZoneFormatVersion = 2;

	/// <summary>The version of a profile with several modifiers one after the other, see <see cref="ModifierChainDto"/>.</summary>
	public const int ChainFormatVersion = 3;

	/// <summary>The version of a profile with an output that was written outside the library, see <see cref="CustomButtonTargetDto"/>.</summary>
	public const int OutputFormatVersion = 4;

	/// <summary>The version of a profile with an output that shows values, see <see cref="ValueOutputDto"/>.</summary>
	public const int ValueOutputFormatVersion = 5;

	/// <summary>The version of a profile with something that an app from before would refuse without saying why, such as <see cref="ReadBackOutsideDto"/>.</summary>
	public const int OutsideMarkFormatVersion = 6;

	/// <summary>The version of a profile with a rule that follows an axis, see <see cref="OutputRuleDto.Along"/>.</summary>
	public const int AxisRuleFormatVersion = 7;

	/// <summary>The version of a profile with an expression, see <see cref="ExpressionSourceDto"/>.</summary>
	public const int ExpressionFormatVersion = 8;

	/// <summary>The first one in which a rule of an output can have zones on its axis, see <see cref="OutputRuleDto.Zones"/>.</summary>
	public const int RuleZoneFormatVersion = 9;

	/// <summary>The version of a file where a condition reads something of an extension itself, see <see cref="DirectSources"/>.</summary>
	public const int DirectSourceFormatVersion = 10;

	/// <summary>The version of a file with a range in a condition, see <see cref="RangeSourceDto"/>. It came together with the direct sources.</summary>
	public const int RangeFormatVersion = DirectSourceFormatVersion;

	/// <summary>The version of a file with a zone on a value, or with one that isn't among the states, see <see cref="ComputedSourceDto.IsListed"/>.</summary>
	public const int ValueZoneFormatVersion = 11;

	/// <summary>The version of a file with an axis that is made from a value, see <see cref="BuiltInSources.ValueAxis"/>.</summary>
	public const int ValueAxisFormatVersion = 12;

	/// <summary>The version of a file where something is smoothed, see <see cref="SmoothingDto"/>.</summary>
	public const int SmoothingFormatVersion = 13;

	/// <summary>The version of a file with an axis that is split into two halves, see <see cref="SplitAxisRouteDto"/>.</summary>
	public const int SplitFormatVersion = 14;

	/// <summary>
	/// The version of a file with one of many things that came together: ways to press a button, hats as outputs, curves with points, more steps
	/// of macros, shared settings and so on. <see cref="FormatGaps"/> knows them all.
	/// </summary>
	public const int GapsFormatVersion = 15;

	/// <summary>
	/// A file with a higher version is refused. A profile is written with the lowest version that has everything in it,
	/// so an app from before can still open all the others.
	/// </summary>
	public const int NewestFormatVersion = GapsFormatVersion;

	public required int FormatVersion { get; init; }

	/// <summary>Survives renaming the profile and its file.</summary>
	public required string Id { get; init; }

	public string? Name { get; init; }

	/// <summary>Set when the profile was exported from a script.</summary>
	public OriginDto? Origin { get; init; }

	public ActivationDto? Activation { get; init; }

	/// <summary>Not set: in the main mode.</summary>
	public StartsInDto? StartsIn { get; init; }

	/// <summary>The profile is paused for as long as this is on. It can be an expression.</summary>
	public ButtonSourceDto? PausedWhile { get; init; }

	/// <summary>Extensions that run together with the profile.</summary>
	public ImmutableArray<CompanionDto>? Companions { get; init; }

	/// <summary>NuGet packages with custom types that the profile uses.</summary>
	public ImmutableArray<PackageDto>? Packages { get; init; }

	/// <summary>A device file in the same folder: the library that the profile's devices follow.</summary>
	public string? DeviceFile { get; init; }

	/// <summary>
	/// Input devices by alias. Beside <see cref="DeviceFile"/>, an entry for each device that is in the profile, with only
	/// what it has otherwise than the library. Null there, as in profiles from before the library: all devices of the file.
	/// An empty map is no device at all. <see cref="LoadedProfile.Devices"/> are the devices as they are in effect.
	/// </summary>
	public ImmutableSortedDictionary<string, DeviceDto>? Devices { get; init; }

	/// <summary>Only in the editor: <see cref="Devices"/> are those in effect, and this is where they come from. Null in what a file has.</summary>
	[JsonIgnore]
	internal FollowedDevices? Followed { get; init; }

	/// <summary>Output devices by the id that targets refer to.</summary>
	public ImmutableSortedDictionary<string, OutputDto>? Outputs { get; init; }

	/// <summary>Shared modifiers, used through <see cref="CurveReferenceDto"/>.</summary>
	public ImmutableSortedDictionary<string, ModifierDto>? Curves { get; init; }

	/// <summary>Shared settings for the whole profile, one for each type. See <see cref="SharedSettingsDto"/> for what counts first.</summary>
	public ImmutableArray<DefaultSettingsDto>? Defaults { get; init; }

	/// <summary>Shared settings with a name. Whoever uses them has the id.</summary>
	public ImmutableSortedDictionary<string, NamedSettingsDto>? NamedSettings { get; init; }

	/// <summary>
	/// Axes and buttons that are worked out from other inputs, used through <see cref="ComputedAxisSourceDto"/>
	/// and <see cref="ComputedButtonSourceDto"/>.
	/// </summary>
	public ImmutableSortedDictionary<string, ComputedSourceDto>? Computed { get; init; }

	public ImmutableArray<LayerDto>? Layers { get; init; }
	public ImmutableArray<LayerControlDto>? LayerControls { get; init; }
	public ImmutableArray<RouteDto>? Routes { get; init; }

	/// <summary>The lights and other outputs of extensions that show values, each with its rules.</summary>
	public ImmutableArray<ValueOutputDto>? ValueOutputs { get; init; }

	/// <summary>
	/// What the profile sends and also reads again on purpose, so that a circle through it isn't reported.
	/// </summary>
	public ImmutableArray<ReadBackDto>? ReadBack { get; init; }

	/// <summary>Data of the editor. Kept as it is.</summary>
	public JsonObject? Ui { get; init; }
}

/// <summary>
/// A source that reads other inputs: a state from <see cref="BuiltInSources"/>, or one written in C#. Its type
/// says whether it gives an axis or a button. One that nothing uses doesn't run.
/// </summary>
public sealed record ComputedSourceDto : ICustomDto
{
	/// <summary>The <c>kind</c> of a source that uses one.</summary>
	internal const string Kind = "computed";

	/// <summary>Shown in lists.</summary>
	public string? Name { get; init; }

	/// <summary>One of <see cref="BuiltInSources"/>, or the name from <see cref="DeriveConfigAttribute"/>.</summary>
	public required string Type { get; init; }

	/// <inheritdoc cref="CustomModifierDto.Package"/>
	public string? Package { get; init; }

	/// <summary>Only for one that gives a button: it is pressed while the button wouldn't be.</summary>
	public bool? Inverted { get; init; }

	/// <summary>
	/// Only for a zone. False if it only belongs to its axis or value: nobody has asked for it among the states. Such a profile has the
	/// version <see cref="ProfileDocument.ValueZoneFormatVersion"/>.
	/// </summary>
	public bool? IsListed { get; init; }

	/// <summary>Its settings, among them the inputs that it reads. See <see cref="CustomSchema"/>.</summary>
	public required JsonObject Settings { get; init; }

	JsonObject ICustomDto.Values => Settings;
	string ICustomDto.ValuesName => "settings";
}

/// <summary>An extension: a NuGet package, from the user's own code, a file or nuget.org.</summary>
public sealed record PackageDto
{
	/// <summary>The version of an extension of the user that was never built. No package has it.</summary>
	public const string NothingBuilt = "0.0.0-debug";

	public required string Id { get; init; }

	/// <summary>
	/// Goes with the newest build of the user's own code. <see cref="Version"/> still names the build in use, and
	/// "Reload extensions" moves it. Without this, the version stays until the user chooses another one.
	/// </summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool Follow { get; init; }

	/// <summary>One exact version, never a range.</summary>
	public required string Version { get; init; }

	/// <summary>
	/// No entry of the profile itself: the package is one for all profiles, and this is the version that a kept state of the
	/// profile ran with. It is used instead of the current one until "Reload extensions" takes this entry out.
	/// </summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool Global { get; init; }

	internal bool Is(string id) => ProfileIds.Comparer.Equals(Id, id);
}

/// <summary>The script that a profile was exported from, or the file of another program that it was imported from.</summary>
public sealed record OriginDto
{
	/// <summary>The other program, as its users call it. Null for a script.</summary>
	public string? Program { get; init; }

	/// <summary>The file name only: a path contains the user's name.</summary>
	public string? Script { get; init; }

	public DateTimeOffset? ExportedAt { get; init; }
	public string? Library { get; init; }

	/// <summary>A key of <see cref="DeviceDto.Identities"/>.</summary>
	public string? Os { get; init; }

	/// <summary>What of it the profile doesn't have.</summary>
	public ImmutableArray<OriginNoteDto>? Notes { get; init; }

	/// <summary>What the profile has, but does differently than the other program.</summary>
	public ImmutableArray<OriginDifferenceDto>? Differences { get; init; }
}

/// <summary>
/// Something about the script or the file that the profile doesn't contain, and that is at no route and no step of it. For those there is
/// <see cref="UnsupportedRouteDto"/> and <see cref="UnsupportedActionDto"/>.
/// </summary>
public sealed record OriginNoteDto
{
	public required string Code { get; init; }

	/// <summary>What it is, for a script. For another program it is the reason, as a sentence.</summary>
	public string? Text { get; init; }

	/// <summary>What the other program calls it. Only there.</summary>
	public string? Name { get; init; }

	/// <summary>The id of the mode that it belongs to. Null: to the whole profile.</summary>
	public string? Layer { get; init; }
}

/// <summary>Input devices shared between profiles.</summary>
public sealed record DeviceFileDocument
{
	public const string DevicesFileKind = "devices";

	public required int FormatVersion { get; init; }
	public required string FileKind { get; init; }
	public ImmutableSortedDictionary<string, DeviceDto>? Devices { get; init; }
	public JsonObject? Ui { get; init; }
}

public enum UnfocusedBehavior
{
	Pause,
	KeepRunning,
}

/// <summary>Which programs start the profile. It belongs to the profile, not to a branch or a version of it.</summary>
public sealed record ActivationDto
{
	/// <summary>
	/// File names. Any of them running is enough. None: the profile only starts by hand. One can have the end of its folder, such as
	/// <c>bin/game.exe</c>, and then only fits there. Such a profile has <see cref="ProfileDocument.GapsFormatVersion"/>.
	/// </summary>
	public ImmutableArray<string>? Programs { get; init; }

	/// <summary>Not set: <see cref="UnfocusedBehavior.Pause"/>.</summary>
	public UnfocusedBehavior? WhenUnfocused { get; init; }

	/// <summary>Not set: true. Editing takes the focus away from the game.</summary>
	public bool? RunWhileEditorFocused { get; init; }

	/// <summary>Whether a program starts the profile.</summary>
	[JsonIgnore]
	public bool HasPrograms => Programs is { IsDefaultOrEmpty: false };

	/// <summary>Whether the profile pauses while none of its programs is in front.</summary>
	[JsonIgnore]
	public bool Pauses => HasPrograms && WhenUnfocused != UnfocusedBehavior.KeepRunning;

	/// <summary>Whether <paramref name="fileName"/> is one of the programs: upper and lower case are equal, and ".exe" may be left out.</summary>
	/// <param name="fileName">With its folder, if that is known. Without it, a program that is only meant in one folder doesn't fit.</param>
	public bool Names(string fileName)
	{
		foreach (var program in Programs.OrEmpty())
		{
			if (ProgramNames.IsMeant(program, fileName))
			{
				return true;
			}
		}

		return false;
	}
}

/// <summary>The rules of <c>ProcessEvents.For</c> for the name of a program.</summary>
public static class ProgramNames
{
	public static bool AreEqual(string one, string other) =>
		Key(one).Equals(Key(other), StringComparison.OrdinalIgnoreCase);

	/// <summary>Whether it says in which folder the program is, as <c>bin/Game.exe</c> does. Then it is another one than <c>Game.exe</c>.</summary>
	public static bool HasFolder(string name) => name.AsSpan().ContainsAny('/', '\\');

	/// <summary>As a person on this system writes it: <c>bin\Game.exe</c> on Windows. A profile has the other sign everywhere.</summary>
	public static string Shown(string name, bool isLinux) => isLinux ? name : name.Replace('/', '\\');

	/// <summary>Whether a program that runs, by its file name or its whole path, is the one that is named.</summary>
	public static bool IsMeant(string name, string running) =>
		new ProcessCondition { ProcessName = Key(name), Kind = ProcessConditionKind.Running }.Matches(running);

	/// <summary>Whether one program can be both: they are equal, or only one of them says more about its folder.</summary>
	public static bool CanBeSame(string one, string other) => IsMeant(one, Key(other)) || IsMeant(other, Key(one));

	/// <summary>A file name, or folders and a file name, and no place on a drive.</summary>
	public static bool IsValid(string name)
	{
		var parts = name.Trim().Split('/', '\\');
		return !name.Contains(':') && parts.All(static part => part.Trim() is not ("" or "." or ".."));
	}

	/// <summary>What two names of the same program have in common.</summary>
	public static string Key(string name)
	{
		var trimmed = name.Trim().Replace('\\', '/');
		return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
	}
}

/// <summary>Where a device of a profile with a library comes from.</summary>
public enum DeviceOrigin
{
	/// <summary>Only from the profile. The library isn't read for it.</summary>
	Profile,
}

/// <summary>
/// An input device. In a profile that follows a library, an entry has only what differs, unless <see cref="From"/> says
/// that all of it is here.
/// </summary>
public sealed record DeviceDto
{
	/// <summary>Null: from the library.</summary>
	public DeviceOrigin? From { get; init; }

	/// <summary>
	/// The profile has nothing to do with it: it isn't listened to, never offered, and nothing is said when it is plugged
	/// in. It needs nothing else, except <see cref="Identities"/> if the library doesn't know the hardware.
	/// </summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool Ignored { get; init; }

	/// <summary>
	/// What the library has and the profile has removed, by its place, such as <c>groups.hat2</c>. In the file it is null at
	/// that place.
	/// </summary>
	[JsonIgnore]
	public ImmutableSortedSet<string>? Removed { get; init; }


	public string? Name { get; init; }

	/// <summary>How each operating system presents the device, by <c>windows</c> or <c>linux</c>.</summary>
	public ImmutableSortedDictionary<string, DeviceIdentityDto>? Identities { get; init; }

	public ImmutableSortedDictionary<string, DeviceAxisDto>? Axes { get; init; }
	public ImmutableSortedDictionary<string, NamedControlDto>? Buttons { get; init; }
	/// <summary>By the number of the hat, from 1.</summary>
	public ImmutableSortedDictionary<string, HatDto>? Hats { get; init; }

	/// <summary>By id. Inputs that are one physical control. An input is in at most one of them.</summary>
	public ImmutableSortedDictionary<string, DeviceGroupDto>? Groups { get; init; }

	public JsonObject? Ui { get; init; }
}

public sealed record DeviceIdentityDto
{
	public required string ProductName { get; init; }
	public string? InstanceName { get; init; }
	public Guid? ProductGuid { get; init; }
	public Guid? InstanceGuid { get; init; }
	public ImmutableArray<Axis>? Axes { get; init; }
	public int? ButtonCount { get; init; }

	/// <summary>How many hat switches it has. Null in a profile from before hats were read: then nobody knows.</summary>
	public int? HatCount { get; init; }

	/// <summary>Linux only, for display. Never used to find the device.</summary>
	public string? EventPath { get; init; }

	public DateTimeOffset? LastSeen { get; init; }
}

public sealed record DeviceAxisDto
{
	public string? Name { get; init; }
	public NeutralDto? Neutral { get; init; }

	/// <summary>How far it really goes. Not set: from end to end.</summary>
	public AxisEndsDto? Ends { get; init; }
}

public enum NeutralKind
{
	Center,
	Min,
	Max,
	Value,
}

/// <summary>Where the axis rests when nobody touches it.</summary>
public sealed record NeutralDto
{
	public required NeutralKind Kind { get; init; }

	/// <summary>-1 to 1, only for <see cref="NeutralKind.Value"/>.</summary>
	public double? Value { get; init; }
}

public sealed record NamedControlDto
{
	public string? Name { get; init; }
}

/// <summary>The user's names for a hat switch and for its directions.</summary>
public sealed record HatDto
{
	/// <summary>For the whole hat. A direction without a name of its own is called by this one and where it points.</summary>
	public string? Name { get; init; }

	/// <summary>By direction as a hat source writes it, such as <c>upRight</c>. Only those that have a name of their own.</summary>
	// Decided as vote hats-1: the lists have a row per direction and a diagonal gets one "once used or named", so each can have a name.
	public ImmutableSortedDictionary<string, NamedControlDto>? Directions { get; init; }

	/// <summary>How a direction is written as a key of <see cref="Directions"/>.</summary>
	public static string Key(HatDirection direction) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(direction.ToString());

	public static bool TryParseDirection(string key, out HatDirection direction)
	{
		foreach (var candidate in Enum.GetValues<HatDirection>())
		{
			if (Key(candidate) == key)
			{
				direction = candidate;
				return true;
			}
		}

		direction = default;
		return false;
	}
}

public sealed record OutputDto
{
	/// <summary>The vJoy slot, or the number of the uinput device. Starts at 1.</summary>
	public required uint DeviceId { get; init; }

	public string? Name { get; init; }

	/// <summary>The axes the device has. Without a list, only the routed ones are known.</summary>
	public ImmutableArray<Axis>? Axes { get; init; }

	public int? ButtonCount { get; init; }

	/// <summary>From 0 to <see cref="OutputHatTargetDto.MaxHats"/>. Not set: nobody has said it, and only those in use are known.</summary>
	public int? HatCount { get; init; }

	public ImmutableSortedDictionary<string, string>? AxisNames { get; init; }
	public ImmutableSortedDictionary<string, string>? ButtonNames { get; init; }

	/// <summary>By the number of the hat, from 1.</summary>
	public ImmutableSortedDictionary<string, HatDto>? HatNames { get; init; }

	/// <summary>By axis, from -1 to 1: where it is from the start until a route moves it.</summary>
	public ImmutableSortedDictionary<string, double>? AtStart { get; init; }

	/// <summary>What a virtual device is called before anybody has given it a name. It says nothing of the system, because a profile can go from one to another.</summary>
	/// <param name="deviceId">Its <see cref="DeviceId"/>.</param>
	public static string UsualName(uint deviceId) => $"Virtual stick {deviceId}";

	/// <summary>Its name, or the usual one. Everything that shows an output takes this.</summary>
	[JsonIgnore]
	public string ShownName => string.IsNullOrWhiteSpace(Name) ? UsualName(DeviceId) : Name;

	/// <summary>
	/// By axis: where it stays while the profile is paused. An axis without an entry goes to what its route gives for
	/// a neutral input, so a throttle would drop.
	/// </summary>
	public ImmutableSortedDictionary<string, PausedAxisDto>? WhilePaused { get; init; }

	/// <summary>By axis: how it follows what drives it, whatever that is. An axis without an entry follows at once.</summary>
	public ImmutableSortedDictionary<string, SmoothingDto>? Smoothed { get; init; }

	/// <summary>The smoothing of an axis. Null without one.</summary>
	public SmoothingDto? SmoothingOf(Axis axis)
	{
		foreach (var (name, smoothing) in Smoothed ?? ImmutableSortedDictionary<string, SmoothingDto>.Empty)
		{
			if (ControlNames.TryParseAxis(name, out var known) && known == axis)
			{
				return smoothing;
			}
		}

		return null;
	}
}

/// <summary>What an output axis does while the profile is paused.</summary>
public sealed record PausedAxisDto
{
	public required BlockedAxisBehavior Output { get; init; }

	/// <summary>From -1 to 1, for <see cref="BlockedAxisBehavior.Value"/>.</summary>
	public double? Value { get; init; }
}
