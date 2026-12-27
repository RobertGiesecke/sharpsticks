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

	public ImmutableArray<LayerDto>? Layers { get; init; }
	public ImmutableArray<LayerControlDto>? LayerControls { get; init; }
	public ImmutableArray<RouteDto>? Routes { get; init; }

	/// <summary>Data of the editor. Kept as it is.</summary>
	public JsonObject? Ui { get; init; }
}

/// <summary>An extension from NuGet.</summary>
public sealed record PackageDto
{
	public required string Id { get; init; }

	/// <summary>One exact version, never a range.</summary>
	public required string Version { get; init; }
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
