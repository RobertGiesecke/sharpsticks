namespace SharpSticks.Profiles;

internal static class ProfileIds
{
	/// <summary>The runtime compares layer names like this, so all ids follow.</summary>
	public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

	public static bool IsMain(string id) => Comparer.Equals(id, LayerDto.MainId);
	public static string Normalize(string id) => id.ToUpperInvariant();

	public static ImmutableArray<T> OrEmpty<T>(this ImmutableArray<T>? items) => items is { IsDefault: false } some ? some : [];
	public static ImmutableArray<T> OrEmpty<T>(this ImmutableArray<T> items) => items.IsDefault ? [] : items;
}

internal static class ControlNames
{
	/// <summary>An axis name as it is written in a profile, such as <c>slider1</c>.</summary>
	public static bool TryParseAxis(string name, out Axis axis) =>
		Enum.TryParse(name, ignoreCase: true, out axis)
		&& string.Equals(axis.ToStringFast(), name, StringComparison.OrdinalIgnoreCase);

}
