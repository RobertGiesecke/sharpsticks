using System.ComponentModel;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// Lets a profile store this type and its settings. The source generator writes the code that
/// describes, reads and writes them. The type has to be a record that the rest of its assembly can
/// reach, and either an <see cref="IAxisModifier"/> or an <see cref="IMacroAction"/>.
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
/// own does something because of it, also through states that are made from it.
/// </summary>
/// <remarks>For data that must not press anything, for example because the rules of a game forbid it. Scripts aren't checked.</remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ChoosesOnlyAttribute : Attribute;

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
/// more unless <see cref="NumberSettingAttribute.Min"/> says otherwise.
/// </summary>
public sealed class DurationAttribute : NumberSettingAttribute;

/// <summary>
/// An input device: its id on an <see cref="int"/>, or its product name on a <see cref="string"/>.
/// The profile stores the device's alias. See also <see cref="InputDeviceRef"/>.
/// </summary>
public sealed class InputDeviceAttribute : SettingAttribute;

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

/// <summary>An input device as a setting of a modifier. Can't be mixed up with an output device.</summary>
public readonly record struct InputDeviceRef(int DeviceId);

/// <summary>An output device as a setting of a modifier. Can't be mixed up with an input device.</summary>
public readonly record struct OutputDeviceRef(uint DeviceId);
