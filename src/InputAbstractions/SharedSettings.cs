namespace SharpSticks.InputAbstractions;

/// <summary>Settings that are set once. See <see cref="SharedSettings{T}"/>.</summary>
public abstract record SharedSettings
{
	private protected SharedSettings()
	{
	}

	/// <summary>What the user calls them, such as "Quick". Null for those that only hold the values of a profile, a mode or this PC.</summary>
	[ConfigIgnore]
	public string? Name { get; init; }
}

/// <summary>
/// Settings that are set once, for this PC, a profile, a mode or under a name, and that count in every place that follows them: how long a
/// tap may last, for example. Derive a record from it, and give each value the usual one as its default.
/// </summary>
/// <remarks>
/// <para>
/// A class that uses them has a property of this type that can be null, which is for choosing named ones. It calls
/// <see cref="IRuntimeContext.Follow{T}"/> once while its runtime object is made, and reads <see cref="FollowedSettings{T}.Current"/> in a frame.
/// </para>
/// <para>What can also be set at the single place is a property there with <see cref="InPlaceOfAttribute"/>.</para>
/// <para>No passwords or addresses. Those belong in a <see cref="Connection{TClient}"/>, which never goes into a profile.</para>
/// </remarks>
/// <typeparam name="T">The record itself.</typeparam>
public abstract record SharedSettings<T> : SharedSettings where T : SharedSettings<T>, new();

/// <summary>
/// The settings that count at one place, from <see cref="IRuntimeContext.Follow{T}"/>. It stays the same object for as long as the runtime runs.
/// </summary>
public sealed class FollowedSettings<T> where T : SharedSettings<T>, new()
{
	internal FollowedSettings(T current) => Current = current;

	/// <summary>
	/// The finished record with all values of now. Reading it is reading a field, so do it in each frame. It is another one after the mode or
	/// the settings have changed.
	/// </summary>
	/// <remarks>
	/// What has begun keeps its values: take the record when a press begins, and measure that press by it until it is over. Otherwise a change
	/// of the mode in the middle would cut it short.
	/// </remarks>
	public T Current { get; internal set; }
}

/// <summary>
/// On a setting that can be null, beside a property with shared settings: it counts in place of one of their values, only here. The editor
/// shows the value that counts without it, and where that is from.
/// </summary>
/// <example>
/// <code>
/// public TapTimes? Times { get; init; }
///
/// [Duration, InPlaceOf(nameof(Times), nameof(TapTimes.LongestMs))]
/// public double? WithinMs { get; init; }
/// </code>
/// and in a frame <c>WithinMs ?? times.Current.LongestMs</c>.
/// </example>
/// <param name="settings">The property with the <see cref="SharedSettings{T}"/>, by <c>nameof</c>.</param>
/// <param name="value">The property of those, by <c>nameof</c>. It has the same type, without the <c>?</c>.</param>
[AttributeUsage(AttributeTargets.Property)]
public sealed class InPlaceOfAttribute(string settings, string value) : Attribute
{
	public string Settings { get; } = settings;
	public string Value { get; } = value;
}