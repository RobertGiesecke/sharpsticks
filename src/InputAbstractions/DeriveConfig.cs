using System.ComponentModel;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// Lets a profile store this type and its settings. The source generator writes the code that
/// describes, reads and writes them. The type has to be a record that the rest of its assembly can
/// reach, and an <see cref="IAxisModifier"/>, an <see cref="IMacroAction"/>, a computed source, a <see cref="ButtonTarget"/>
/// or an <see cref="OutputTarget{T}"/>.
/// </summary>
/// <param name="name">
/// What profiles call the type, such as <c>ho3dmam.mouseAssist</c>. Written out, so that renaming the
/// class doesn't break saved profiles.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class DeriveConfigAttribute(string name) : Attribute
{
	public string Name { get; } = name;
}

/// <summary>
/// On the class of a computed source with <see cref="DeriveConfigAttribute"/>: it may choose, but it may not press. A profile
/// can switch modes with it, blend, or turn a curve on. It is an error there if a route, a macro or a mode with steps of its
/// own does something because of it, also through states that are made from it. A script with such a setup doesn't start.
/// </summary>
/// <remarks>For data that must not press anything, for example because the rules of a game forbid it.</remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ChoosesOnlyAttribute : Attribute
{
	public ChoosesOnlyAttribute()
	{
	}

	/// <param name="reason">Why, as a whole sentence for the user: "The game doesn't allow its data to press anything."</param>
	public ChoosesOnlyAttribute(string reason)
	{
		Reason = reason;
	}

	public string? Reason { get; }
}

/// <summary>
/// The types with <see cref="DeriveConfigAttribute"/> of a program, for whoever makes a profile of it. A program that
/// only runs needs nothing of them, so what they are is only known with SharpSticks.Profiles.
/// </summary>
public interface ICustomTypes;

/// <summary>
/// On an assembly: its generated class <c>CustomTypes</c> also has what the assemblies it references offer
/// to profiles. That is everything their own <c>CustomTypes</c> has, and the types with
/// <see cref="DeriveConfigAttribute"/> of those that have none. Whoever uses several of them passes on one
/// list. Without this attribute, the class only has the types of its own assembly.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class GenerateExtensionExportAttribute : Attribute;

/// <summary>Written by the source generator. Names the class that has the custom types of an assembly.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ExtensionExportAttribute(Type exportType) : Attribute
{
	public Type ExportType { get; } = exportType;
}

/// <summary>
/// Written by the source generator. One type that the class from <see cref="ExtensionExportAttribute"/>
/// has, also if it only passes it on. As text, because the assembly that asks may not know the type.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ExportedExtensionAttribute(string key, string typeName, string assemblyName) : Attribute
{
	/// <summary>The name from <see cref="DeriveConfigAttribute"/>.</summary>
	public string Key { get; } = key;

	public string TypeName { get; } = typeName;
	public string AssemblyName { get; } = assemblyName;
}

/// <summary>
/// The name of a setting in profiles, exactly as it is stored. Keeps old profiles working after the
/// property was renamed.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ConfigNameAttribute(string name) : Attribute
{
	public string Name { get; } = name;
}

/// <summary>Keeps a property out of profiles. Not for required properties.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ConfigIgnoreAttribute : Attribute;

/// <summary>
/// For settings that most people never need to change. The editor shows them only after a click on "Advanced", which is
/// below the other ones. Nothing else changes: not what a profile stores, and not what the setting does.
/// </summary>
/// <remarks>Goes together with the attributes that say what a value means. A required setting is always shown.</remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AdvancedSettingAttribute : Attribute;

/// <summary>How the editor shows a <see cref="PreviewAttribute"/>.</summary>
public enum PreviewAs
{
	Text,

	/// <summary>A color: a text such as <c>#RRGGBB</c>, or a <see cref="System.Drawing.Color"/>.</summary>
	Color,
}

/// <summary>
/// On a property without a setter: it says how the settings beside it look together, such as the color that three levels make. The editor
/// shows it and never stores it. The property is a <see cref="string"/>, and null shows nothing. A color can also be a
/// <see cref="System.Drawing.Color"/>, which makes no garbage, and shows nothing if it is transparent.
/// </summary>
/// <remarks>It only shows what was chosen. To choose by it, the type also needs a <see cref="ChoiceGridAttribute"/>.</remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class PreviewAttribute(PreviewAs shownAs = PreviewAs.Text) : Attribute
{
	public PreviewAs ShownAs { get; } = shownAs;
}

/// <summary>
/// On a type with settings, or on a struct that is one: the editor shows a grid with a tile for each combination of the named properties,
/// to choose from. A tile is what is set now, with these properties changed. So the others keep their values, and only have their own fields.
/// </summary>
/// <remarks>
/// Each of the properties is an enum, a <see cref="bool"/>, or a number with a range or <see cref="ChooseFromAttribute"/>. The more there
/// are, the smaller the tiles, down to one pixel. A text needs room, so there can be at most 8 tiles with one from left to right, and 11
/// from top to bottom.
/// <para>
/// A new value starts with the default that is written at each property. Where there is none, it starts with the lowest value of a range,
/// the first one of a set or an enum, or false. So give a property such as the brightness a default, or the grid starts all black.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class ChoiceGridAttribute : Attribute
{
	/// <summary>The properties from left to right, by <c>nameof</c>. The last one changes with each tile.</summary>
	public string[] Across { get; init; } = [];

	/// <summary>The properties from top to bottom, by <c>nameof</c>. The last one changes with each tile.</summary>
	public string[] Down { get; init; } = [];

	/// <summary>The property with <see cref="PreviewAttribute"/> that a tile shows. Null: the names of what it sets.</summary>
	public string? Show { get; init; }
}

/// <summary>
/// On a static property that is a value of an <see cref="OutputTarget{T}"/>: what "Hold to test" in the editor shows at the device while
/// the output has no rule. It belongs into the type of the value, or into the output itself, which also works for an enum or a number.
/// </summary>
/// <remarks>
/// Take one that can't be overlooked, such as a white light. Without it, the output can only be tested with a rule. It is read once, when
/// the extension is loaded.
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class TestValueAttribute : Attribute;

/// <summary>
/// On a setting of an <see cref="OutputTarget{T}"/> that is a T itself: what the device shows while no rule counts. For a device that
/// keeps what it was told last and doesn't decide by itself. The editor then has it below the rules, as "Otherwise".
/// </summary>
/// <remarks>Only the editor needs this. Your <see cref="IOutputSink{T}.Release"/> has to show the value.</remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ShownWithoutRuleAttribute : Attribute;

/// <summary>
/// On a part of the values of an <see cref="OutputTarget{T}"/>: it can go from one value to another along an axis, such as the brightness of
/// a light. A rule can then have a value for each end of the axis. For a T that is a number or an enum itself, it belongs on the output.
/// </summary>
/// <remarks>
/// For numbers, and for enums whose members are in order, such as Off, Low, Medium and Full. Each part goes by itself. It is rounded to the
/// Step of its range, to one of <see cref="ChooseFromAttribute"/>, or to a member. What doesn't have this, such as whether a light blinks, is
/// the same along the whole axis.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class, Inherited = false)]
public sealed class FollowsAxisAttribute : Attribute;

/// <summary>
/// On a setting that is an enum: the editor offers each of its values as an entry of its own, such as "Shift 1" and "Shift 2", instead of
/// one entry for the type. What is picked gets that name, and has the value. Only one setting of a type can have it.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class OfferEachValueAttribute : Attribute;

/// <summary>
/// On a static property of the type that is a list of <see cref="OfferedEntry{T}"/>: what the editor offers by name, besides the type
/// itself. For a list that is longer than an enum, or sets more than one setting.
/// </summary>
/// <remarks>It is read once, when the extension is loaded, also if no profile runs. So it can't depend on anything outside.</remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class OfferedEntriesAttribute : Attribute;

/// <summary>
/// On a static method of the type that takes a <see cref="DeviceDescription"/> and returns a list of <see cref="OfferedEntry{T}"/>: what
/// the editor offers for this one device, besides the list with <see cref="OfferedEntriesAttribute"/>. The type needs a setting with
/// <see cref="InputDeviceAttribute"/> that is required. Leave it empty: the editor fills in the device.
/// </summary>
/// <remarks>
/// With <see cref="InputDeviceAttribute.Vendor"/>, it is only asked about the devices that will do, and about all without. It is asked again
/// when the profile knows something else of the device, also if no profile runs and if the device isn't connected. So answer from the
/// description alone, and open no device. If it throws, the editor shows the message with the device. Return nothing for a device
/// that the type can't do anything with: if it offers nothing else, the editor then doesn't list it there.
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class OfferedForAttribute : Attribute;

/// <summary>What a profile knows of a device, whether it is connected or not. See <see cref="OfferedForAttribute"/>.</summary>
public sealed record DeviceDescription
{
	/// <summary>What the device calls itself, and not the name that the user gave it.</summary>
	public required string ProductName { get; init; }

	/// <summary>The USB number of the maker. Null if nobody knows.</summary>
	public int? Vendor { get; init; }

	/// <summary>The USB numbers of the product. Several if the profile knows the device by more than one, and empty if nobody knows.</summary>
	public ImmutableArray<int> Products { get; init; } = [];

	/// <summary>How many axes it has. Null if nobody knows.</summary>
	public int? AxisCount { get; init; }

	/// <inheritdoc cref="AxisCount"/>
	public int? ButtonCount { get; init; }

	/// <inheritdoc cref="AxisCount"/>
	public int? HatCount { get; init; }
}

/// <summary>Settings of a type that have a name, see <see cref="OfferedEntriesAttribute"/>.</summary>
public sealed record OfferedEntry<T> where T : class
{
	/// <summary>What the editor lists. What is picked is called like this too, until the user gives it another name.</summary>
	public required string Name { get; init; }

	/// <summary>A device can be left empty. The editor then asks for it.</summary>
	public required T Settings { get; init; }

	/// <summary>The heading above it. Null: the name of the type.</summary>
	public string? Group { get; init; }

	public string? Description { get; init; }

	/// <summary>
	/// What it is a value of: "Landing gear" for "Landing gear: going down". The editor's list of everything that the extension
	/// reports has one line for all entries with the same one, with the value of now. Null: a line of its own.
	/// </summary>
	public string? Subject { get; init; }

	/// <summary>The value alone, as that list shows it: "going down". Null: "yes", or "no" while it is off.</summary>
	public string? ValueName { get; init; }

	/// <summary>It stands for several of the other values, such as "down or going down". It can be chosen, but is never shown as the value of now.</summary>
	public bool IsCombination { get; init; }

	/// <summary>Of the number that <see cref="IReportsNumber"/> gives, such as "m/s".</summary>
	public string? Unit { get; init; }
}

/// <summary>Says what the value of a setting means. A setting has at most one of these.</summary>
[AttributeUsage(AttributeTargets.Property)]
public abstract class SettingAttribute : Attribute;

/// <summary>What a number means. Each kind has a range, which these can only narrow.</summary>
public abstract class NumberSettingAttribute : SettingAttribute
{
	// An attribute can't have a nullable value, so NaN stands for "not set".

	/// <summary>The smallest value allowed.</summary>
	public double Min { get; init; } = double.NaN;

	/// <summary>The largest value allowed.</summary>
	public double Max { get; init; } = double.NaN;

	/// <summary>How far one step in the editor goes.</summary>
	public double Step { get; init; } = double.NaN;
}

/// <summary>A share from 0 to 1, on a <see cref="double"/>.</summary>
public sealed class RatioAttribute : NumberSettingAttribute;

/// <summary>A position of an axis from -1 to 1, on a <see cref="double"/>.</summary>
public sealed class AxisPositionAttribute : NumberSettingAttribute
{
	/// <summary>The position is from 0 to 1.</summary>
	public bool Unsigned { get; init; }
}

/// <summary>The exponent of a power curve, above 0, on a <see cref="double"/>.</summary>
public sealed class ExponentAttribute : NumberSettingAttribute;

/// <summary>Something is multiplied by it, so 1 changes nothing. On a <see cref="double"/>.</summary>
public sealed class FactorAttribute : NumberSettingAttribute;

/// <summary>Mouse movement in counts, above 0, on a <see cref="double"/> or <see cref="int"/>.</summary>
public sealed class MouseCountsAttribute : NumberSettingAttribute;

/// <summary>An amount per second, 0 or more, on a <see cref="double"/>.</summary>
public sealed class PerSecondAttribute : NumberSettingAttribute;

/// <summary>
/// Limits a <see cref="TimeSpan"/>, in milliseconds. Not needed without limits. Durations are 0 or
/// more unless <see cref="NumberSettingAttribute.Min"/> says otherwise. On a <see cref="double"/> it says that the number is a time in
/// milliseconds. Let the name of such a property end with Ms.
/// </summary>
public sealed class DurationAttribute : NumberSettingAttribute;

/// <summary>A number of any type that settings can have, from <paramref name="min"/> to <paramref name="max"/>. The editor shows a slider.</summary>
/// <remarks>A new value starts with the default that is written at the property. Without one, it starts with <paramref name="min"/>.</remarks>
public sealed class InRangeAttribute(double min, double max) : SettingAttribute
{
	public double Min { get; } = min;
	public double Max { get; } = max;

	/// <summary>
	/// How far one step in the editor goes. Without it, a <see cref="double"/> has 1001 values in a <see cref="ChoiceGridAttribute"/>, so set
	/// it for another number.
	/// </summary>
	public double Step { get; init; } = double.NaN;
}

/// <summary>A number that can only be one of a few. The editor shows a list.</summary>
/// <remarks>A new value starts with the default that is written at the property. Without one, it starts with the first of them.</remarks>
/// <param name="property">
/// The static property of the same type that has them, by <c>nameof</c>: a <see cref="ReadOnlySpan{T}"/>, an array or any other list of
/// numbers of the same type as the setting. It is read once, when the extension is loaded.
/// </param>
public sealed class ChooseFromAttribute(string property) : SettingAttribute
{
	public string Property { get; } = property;
}

/// <summary>
/// An input device, best on an <see cref="InputDeviceRef"/>, which can tell two of the same kind apart. It can also be the id on an
/// <see cref="int"/> or the product name on a <see cref="string"/>. The profile stores the device's alias.
/// </summary>
public sealed class InputDeviceAttribute : SettingAttribute
{
	/// <summary>
	/// The USB id of the maker, such as <c>0x3344</c>, if only the devices of that one will do. The editor then offers only those, and lists
	/// what the type offers for each of them, with the values of now. 0: any device.
	/// </summary>
	public int Vendor { get; init; }

	/// <summary>
	/// The USB product ids that <see cref="Vendor"/> gave the devices that will do, such as <c>[0x0404]</c>, if not all of that maker will.
	/// Empty: all of them. A device whose number nobody knows is offered too.
	/// </summary>
	public int[] Products { get; init; } = [];
}

/// <summary>
/// An output device: its number on a <see cref="uint"/>, or the id it has under <c>outputs</c> on a
/// <see cref="string"/>. The profile stores that id. See also <see cref="OutputDeviceRef"/>.
/// </summary>
public sealed class OutputDeviceAttribute : SettingAttribute;

/// <summary>The number of a button, on an <see cref="int"/>.</summary>
/// <param name="deviceProperty">The property with the device that has the button, by <c>nameof</c>.</param>
public sealed class ButtonNumberAttribute(string deviceProperty) : SettingAttribute
{
	public string DeviceProperty { get; } = deviceProperty;
}

/// <summary>The name of a layer, on a <see cref="string"/>.</summary>
public sealed class LayerNameAttribute : SettingAttribute;

/// <summary>The file name of a program without a path, on a <see cref="string"/>.</summary>
public sealed class ProcessNameAttribute : SettingAttribute;

/// <summary>Limits which axes can be chosen for a setting that is an axis.</summary>
public sealed class AxisInputAttribute : SettingAttribute
{
	/// <summary>If the axis is one of the mouse, how it has to be read.</summary>
	public MouseAxisMode MouseMode { get; init; }
}

/// <summary>
/// An input device as a setting. Can't be mixed up with an output device. A script gives the device itself: <c>Device = leftStick</c>.
/// </summary>
/// <param name="DeviceId">The number by which the bindings of a profile name the device.</param>
public readonly record struct InputDeviceRef(int DeviceId)
{
	/// <summary>By which the device is found. Null if the number is all that is known, as in a script that declares no devices.</summary>
	public InputDeviceIdentity? Identity
	{
		get => field ?? (DeclaredInputDevices.TryGet(DeviceId, out var device) ? device.Identity : null);
		init;
	}

	/// <summary>What the user calls it, such as "Left stick", or else the name of the product. Two of the same product can have the same name then.</summary>
	public string Name
	{
		get => field ?? Identity?.ProductName ?? $"Input device {DeviceId}";
		init;
	}

	/// <summary>
	/// The path by which the system opens this very device, also among several of its kind, or null while it isn't connected. See
	/// <see cref="ConnectedInputDevices.FindPath(InputDeviceIdentity)"/>: it takes too long for a frame.
	/// </summary>
	public string? FindPath() => Identity is { } identity ? ConnectedInputDevices.FindPath(identity) : null;

	/// <summary>
	/// The paths of all parts of this very device that have an interface class, such as <see cref="ConnectedInputDevices.HidInterface"/>. See
	/// <see cref="ConnectedInputDevices.FindParts"/>.
	/// </summary>
	public ImmutableArray<string> FindParts(Guid interfaceClass) => Identity is { } identity ? ConnectedInputDevices.FindParts(identity, interfaceClass) : [];

	/// <summary>What it is called doesn't count: another name doesn't make it another device.</summary>
	public bool Equals(InputDeviceRef other) => DeviceId == other.DeviceId && Equals(Identity, other.Identity);

	public override int GetHashCode() => DeviceId;

	public static implicit operator InputDeviceRef(DeclaredInputDevice device) => new(device.DeviceId) { Identity = device.Identity };
}

/// <summary>An output device as a setting of a modifier. Can't be mixed up with an input device.</summary>
public readonly record struct OutputDeviceRef(uint DeviceId);
