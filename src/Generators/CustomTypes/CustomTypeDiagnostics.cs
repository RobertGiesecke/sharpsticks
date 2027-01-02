using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace SharpSticks.Generators.CustomTypes;

internal static class CustomTypeDiagnostics
{
	public static readonly DiagnosticDescriptor NotARecord = Error(20, "A custom type has to be a record",
		"'{0}' needs to be a record that is neither abstract nor generic, with a constructor without parameters");

	public static readonly DiagnosticDescriptor NotSupported = Error(21, "This can't be used in profiles",
		"'{0}' has [DeriveConfig], which works for exactly one of IAxisModifier, IMacroAction, ButtonTarget, OutputTarget<T>, IComputedAxisSource, IComputedValueSource, IComputedButtonSource, IProfileImporter and IProfileCompanion");

	public static readonly DiagnosticDescriptor NotSupportedYet = Error(22, "This can't be used in profiles yet",
		"'{0}' is an {1}, which profiles can't use yet: {2}");

	public static readonly DiagnosticDescriptor NotAccessible = Error(23, "A custom type is not accessible",
		"'{0}' and the types around it have to be public or internal, and not file-local");

	public static readonly DiagnosticDescriptor InvalidName = Error(24, "Invalid name for profiles",
		"'{0}' can't be used as a name in profiles. Start with a letter, and use only letters, digits, '.', '-' and '_'.");

	public static readonly DiagnosticDescriptor DuplicateName = Error(25, "Two custom types have the same name",
		"'{1}' and '{2}' are both called '{0}' in profiles");

	public static readonly DiagnosticDescriptor UnsupportedSetting = Error(26, "A profile can't store this setting",
		"A profile can't store '{0}', because {1}. Change it, or add [ConfigIgnore] if it isn't a setting.");

	public static readonly DiagnosticDescriptor IgnoredRequired = Error(27, "A required property can't be ignored",
		"'{0}' is required, so a profile has to have a value for it. Remove [ConfigIgnore] or 'required'.");

	public static readonly DiagnosticDescriptor WrongAttribute = Error(28, "This attribute doesn't fit the property",
		"[{1}] doesn't work on '{0}': {2}");

	public static readonly DiagnosticDescriptor InvalidRange = Error(29, "Invalid range",
		"The range of '{0}' {1}");

	public static readonly DiagnosticDescriptor DefaultOutOfRange = Error(30, "The default is out of range",
		"The default of '{0}' is {1}, which its own range doesn't allow{2}");

	public static readonly DiagnosticDescriptor UnknownDevice = Error(31, "The button has no device",
		"'{0}' needs the name of a property that is an input or output device, and '{1}' is none");

	public static readonly DiagnosticDescriptor DuplicateSetting = Error(32, "Two settings have the same name",
		"'{0}' is stored as '{1}', and so is another property");

	public static readonly DiagnosticDescriptor LooksLikeDevice = new("STICKS033", "This looks like a device",
		"'{0}' is stored as a plain value, which means another device on another PC. Add [InputDevice] or [OutputDevice].",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor NoProfiles = new("STICKS034", "SharpSticks.Profiles is missing",
		"[DeriveConfig] has no effect, because this project doesn't reference SharpSticks.Profiles",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor NotPublic = Error(35, "A custom type of another assembly is not public",
		"'{0}' in '{1}' isn't public. That assembly has no list of its own custom types, so this one has to be able to use it.");

	public static readonly DiagnosticDescriptor OldLanguageVersion = Error(36, "The C# version is too old for [DeriveConfig]",
		"The code for [DeriveConfig] needs C# 12, but this project is set to {0}. Remove <LangVersion> from the project file, or set it to 12 or later.");

	public static readonly DiagnosticDescriptor ReservedName = Error(37, "This name belongs to SharpSticks",
		"Profiles use the name '{0}' for a state of their own. Put your own prefix before it, such as 'mine.{0}'.");

	public static readonly DiagnosticDescriptor AdvancedRequired = new("STICKS038", "A required setting is always shown",
		"[AdvancedSetting] does nothing on '{0}', because it is required, and the editor always asks for it",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	/// <summary>Only for the library itself, see <see cref="SettingsOfGenerator"/>.</summary>
	public static readonly DiagnosticDescriptor NoCounterpart = Error(39, "A setting of the library has no place in profiles",
		"'{0}' has [AdvancedSetting], but '{1}' has no property for '{2}'. Add one, or give the name it has there with [ConfigName].");

	public static readonly DiagnosticDescriptor InvalidPreview = Error(40, "This can't be a preview",
		"[Preview] doesn't work on '{0}': {1}");

	public static readonly DiagnosticDescriptor InvalidValue = Error(41, "An output can't have this type of value",
		"Profiles can't store what '{0}' shows: {1}");

	public static readonly DiagnosticDescriptor InvalidEntries = Error(42, "This can't offer entries",
		"[{0}] doesn't work on '{1}': {2}");

	public static readonly DiagnosticDescriptor SecretElsewhere = Error(43, "A secret belongs in a connection",
		"'{0}' has [Secret], but it would be stored in the profile, which people pass on. Put it into a record that derives from Connection<TClient>, and give this type a property with that connection.");

	public static readonly DiagnosticDescriptor InvalidGrid = Error(44, "This can't be a grid",
		"[ChoiceGrid] doesn't work on '{0}': {1}");

	public static readonly DiagnosticDescriptor InvalidTestValue = Error(45, "This can't be a test value",
		"[TestValue] doesn't work on '{0}': {1}");

	public static readonly DiagnosticDescriptor HiddenDefault = new("STICKS046", "Only the running program knows this default",
		"The editor can't read the default of '{0}', because {1}. A new value starts with something else there. {2}.",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidRest = Error(47, "This can't be shown without a rule",
		"[ShownWithoutRule] doesn't work on '{0}': {1}");

	public static readonly DiagnosticDescriptor InvalidFollowing = Error(48, "This can't follow an axis",
		"[FollowsAxis] doesn't work on '{0}': {1}");

	public static readonly DiagnosticDescriptor NoVendor = Error(49, "Products without a maker",
		"[InputDevice] on '{0}' has Products, but no Vendor. Each maker numbers its products by itself, so set the Vendor too.");

	public static readonly DiagnosticDescriptor InvalidFiles = Error(50, "An importer has to say which files it reads",
		"[ImportsFiles] on '{0}': {1}");

	public static readonly DiagnosticDescriptor InvalidSwitch = Error(51, "A companion has to say what its switch does",
		"[ProfileSwitch] on '{0}': {1}");

	public static readonly DiagnosticDescriptor InvalidInPlaceOf = Error(52, "This can't count in place of a shared setting",
		"[InPlaceOf] doesn't work on '{0}': {1}");

	public static readonly DiagnosticDescriptor InvalidShared = Error(53, "This can't be in shared settings",
		"'{0}' can't be a shared setting: {1}");

	public static readonly DiagnosticDescriptor NoTag = new("STICKS054", "The package doesn't say for which devices it is",
		"'{0}' is for devices of the maker {1}, but the package has no tag for them, so SharpSticks can't suggest it to people who have one. Add to PackageTags: {2}.",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	private const string Category ="SharpSticks.Generators";

	private static readonly Dictionary<string, DiagnosticDescriptor> ById = new[]
	{
		NotARecord, NotSupported, NotSupportedYet, NotAccessible, InvalidName, DuplicateName, UnsupportedSetting, IgnoredRequired,
		WrongAttribute, InvalidRange, DefaultOutOfRange, UnknownDevice, DuplicateSetting, LooksLikeDevice, NoProfiles, NotPublic,
		ReservedName, AdvancedRequired, NoCounterpart, InvalidPreview, InvalidValue, InvalidEntries, SecretElsewhere, InvalidGrid, InvalidTestValue, HiddenDefault, InvalidRest, InvalidFollowing, NoVendor, InvalidFiles, InvalidSwitch, InvalidInPlaceOf, InvalidShared, NoTag,
	}.ToDictionary(static descriptor => descriptor.Id);

	public static Diagnostic Create(Problem problem) => Diagnostic.Create(ById[problem.Id],
		problem.Location?.ToLocation() ?? Location.None, problem.Arguments.Items.ToArray<object>());

	private static DiagnosticDescriptor Error(int number, string title, string message) =>
		new(Id(number), title, message, Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

	// Numbers below 20 belong to the devices generator.
	private static string Id(int number) => $"STICKS{number:000}";
}
