namespace SharpSticks.Profiles;

/// <summary>
/// Says which class of the library an entry of a profile has the settings of. The build then writes <c>BuiltInSettings</c>, which
/// says what is <see cref="AdvancedSettingAttribute"/> on the properties of that class. So that is said once, and nothing
/// looks for it while the page or a profile runs.
/// </summary>
/// <remarks>
/// A property of the class and one of the entry belong together by the name in the profile: that of the entry's, with a small
/// first letter. The class says it with [ConfigName] if its own name is another one. A setting that only the profile has, such
/// as a name, can have <see cref="AdvancedSettingAttribute"/> on the entry's property.
/// </remarks>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class SettingsOfAttribute(Type type) : Attribute
{
	public Type Type => type;
}