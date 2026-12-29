using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// A profile as it is stored. Plain data: runtime types are never serialized. Optional values are
/// nullable, so a value the user never set stays out of the file and keeps the library's default.
/// </summary>
public sealed record ProfileDocument
{
	/// <summary>The only version this library writes. A file with a higher one is refused.</summary>
	public const int CurrentFormatVersion = 1;

	public required int FormatVersion { get; init; }

	/// <summary>Survives renaming the profile and its file.</summary>
	public required string Id { get; init; }

	public string? Name { get; init; }

	/// <summary>Set when the profile was exported from a script.</summary>
	public OriginDto? Origin { get; init; }

	public ActivationDto? Activation { get; init; }

	/// <summary>NuGet packages with custom types that the profile uses.</summary>
	public ImmutableArray<PackageDto>? Packages { get; init; }

	/// <summary>A device file in the same folder. Replaces <see cref="Devices"/>; never both.</summary>
	public string? DeviceFile { get; init; }

	/// <summary>Input devices by alias.</summary>
	public ImmutableSortedDictionary<string, DeviceDto>? Devices { get; init; }

	/// <summary>Output devices by the id that targets refer to.</summary>
	public ImmutableSortedDictionary<string, OutputDto>? Outputs { get; init; }

	/// <summary>Shared modifiers, used through <see cref="CurveReferenceDto"/>.</summary>
	public ImmutableSortedDictionary<string, ModifierDto>? Curves { get; init; }

	/// <summary>
	/// Axes and buttons that are worked out from other inputs, used through <see cref="ComputedAxisSourceDto"/>
	/// and <see cref="ComputedButtonSourceDto"/>.
	/// </summary>
	public ImmutableSortedDictionary<string, ComputedSourceDto>? Computed { get; init; }

	public ImmutableArray<LayerDto>? Layers { get; init; }
	public ImmutableArray<LayerControlDto>? LayerControls { get; init; }
	public ImmutableArray<RouteDto>? Routes { get; init; }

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

/// <summary>The script a profile was exported from.</summary>
public sealed record OriginDto
{
	/// <summary>The file name only: a path contains the user's name.</summary>
	public string? Script { get; init; }

	public DateTimeOffset? ExportedAt { get; init; }
	public string? Library { get; init; }

	/// <summary>A key of <see cref="DeviceDto.Identities"/>.</summary>
	public string? Os { get; init; }

	public ImmutableArray<OriginNoteDto>? Notes { get; init; }
}

/// <summary>Something about the script that the profile doesn't contain.</summary>
public sealed record OriginNoteDto
{
	public required string Code { get; init; }
	public string? Text { get; init; }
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

/// <summary>Which programs start the profile.</summary>
public sealed record ActivationDto
{
	public ImmutableArray<string>? Programs { get; init; }
	public UnfocusedBehavior? WhenUnfocused { get; init; }
	public bool? RunWhileEditorFocused { get; init; }
}

public sealed record DeviceDto
{
	public string? Name { get; init; }

	/// <summary>How each operating system presents the device, by <c>windows</c> or <c>linux</c>.</summary>
	public ImmutableSortedDictionary<string, DeviceIdentityDto>? Identities { get; init; }

	public ImmutableSortedDictionary<string, DeviceAxisDto>? Axes { get; init; }
	public ImmutableSortedDictionary<string, NamedControlDto>? Buttons { get; init; }
	public ImmutableSortedDictionary<string, NamedControlDto>? Hats { get; init; }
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

	/// <summary>Linux only, for display. Never used to find the device.</summary>
	public string? EventPath { get; init; }

	public DateTimeOffset? LastSeen { get; init; }
}

public sealed record DeviceAxisDto
{
	public string? Name { get; init; }
	public NeutralDto? Neutral { get; init; }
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

public sealed record OutputDto
{
	/// <summary>The vJoy slot, or the number of the uinput device. Starts at 1.</summary>
	public required uint DeviceId { get; init; }

	public string? Name { get; init; }

	/// <summary>The axes the device has. Without a list, only the routed ones are known.</summary>
	public ImmutableArray<Axis>? Axes { get; init; }

	public int? ButtonCount { get; init; }
	public ImmutableSortedDictionary<string, string>? AxisNames { get; init; }
	public ImmutableSortedDictionary<string, string>? ButtonNames { get; init; }
}
