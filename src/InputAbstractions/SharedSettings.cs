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

	/// <summary>
	/// Values that count although they are the usual ones, by <c>nameof</c>. Without this, a value that is the usual one says nothing, and what
	/// the mode, the setup or this PC says counts: <c>new TapTimes { Name = "Long", LongestMs = 300, EvenIfUsual = [nameof(TapTimes.LongestMs)] }</c>.
	/// </summary>
	[ConfigIgnore]
	public ImmutableArray<string> EvenIfUsual { get; init; } = [];

	/// <summary>Tells named ones apart where two have the same name, such as in a profile. Null: the name is enough.</summary>
	[ConfigIgnore]
	internal string? Id { get; init; }

	internal string? Key => Id ?? Name;

	internal bool Says(string property) => !EvenIfUsual.IsDefaultOrEmpty && EvenIfUsual.Contains(property);

	/// <summary>The same with other <see cref="EvenIfUsual"/>, <see cref="Id"/> and name, for whoever doesn't know the type.</summary>
	internal abstract SharedSettings As(string? name, string? id, ImmutableArray<string> evenIfUsual);

	/// <summary><see cref="SharedSettings{T}.Over"/> for whoever doesn't know the type.</summary>
	internal abstract SharedSettings OverAny(SharedSettings? below);

	/// <summary>What <see cref="Layer.Defaults{T}(T)"/> keeps of them.</summary>
	internal abstract LayerSettings ForLayer();

	/// <summary>
	/// What the user has set for all profiles in the settings of the app. A script only follows that if it asks for it:
	/// <c>DefaultsOfThisPc = SharedSettings.ReadThisPc()</c>.
	/// </summary>
	/// <param name="path">Another file than that of the app.</param>
	/// <exception cref="InvalidOperationException">The file is there, but can't be read.</exception>
	public static SettingsOfThisPc ReadThisPc(string? path = null) => SettingsFile.Read(path);

	/// <summary>
	/// What counts in a profile of the app in which nobody has set anything. The only difference is the margin of zones and steps, which is 1 % of the travel
	/// there: 0.01 for an axis that is read from 0 to 1, instead of 0.02. <see cref="ReadThisPc"/> has it too.
	/// </summary>
	public static SettingsOfThisPc AsInProfiles { get; } = SettingsOfThisPc.Of([]);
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
public abstract record SharedSettings<T> : SharedSettings where T : SharedSettings<T>, new()
{
	/// <summary>
	/// Each value on its own: this one where it isn't the usual one, or where <see cref="SharedSettings.EvenIfUsual"/> names it, and otherwise
	/// that from below. Of a record without <see cref="DeriveConfigAttribute"/> nobody knows the values, so it counts as a whole.
	/// </summary>
	internal T Over(T below) => SharedSettingForms.Find<T>() is { } form ? form.Over((T)this, below) : (T)this;

	internal sealed override SharedSettings As(string? name, string? id, ImmutableArray<string> evenIfUsual) =>
		(T)this with { Name = name, Id = id, EvenIfUsual = evenIfUsual };

	internal sealed override SharedSettings OverAny(SharedSettings? below) => Over(below as T ?? SharedSettingForms.Usual<T>());

	internal sealed override LayerSettings ForLayer() => new GivenLayerSettings<T>((T)this);
}

/// <summary>
/// The settings that count at one place, from <see cref="IRuntimeContext.Follow{T}"/>. It stays the same object for as long as the runtime runs.
/// </summary>
public sealed class FollowedSettings<T> : IFollowedSettings where T : SharedSettings<T>, new()
{
	private readonly T? _Chosen;

	/// <summary>By the number of the layer. Empty if nothing can change.</summary>
	private T[] _ByLayer = [];

	private int _Layer;

	/// <param name="chosen">The named ones of this place, or null.</param>
	internal FollowedSettings(T? chosen)
	{
		_Chosen = chosen;
		Current = chosen ?? new();
	}

	/// <summary>
	/// The finished record with all values of now. Reading it is reading a field, so do it in each frame. It is another one after the mode or
	/// the settings have changed.
	/// </summary>
	/// <remarks>
	/// What has begun keeps its values: take the record when a press begins, and measure that press by it until it is over. Otherwise a change
	/// of the mode in the middle would cut it short.
	/// </remarks>
	public T Current { get; private set; }

	object IFollowedSettings.Prepare(SettingsLevels levels) => levels.For(_Chosen);

	void IFollowedSettings.Take(object prepared)
	{
		_ByLayer = (T[])prepared;
		Current = _ByLayer[_Layer];
	}

	void IFollowedSettings.Pick(int layer)
	{
		_Layer = layer;
		Current = _ByLayer[layer];
	}
}

/// <summary>A <see cref="FollowedSettings{T}"/> for whoever doesn't know the type.</summary>
internal interface IFollowedSettings
{
	/// <summary>Makes one finished record for each layer. On any thread.</summary>
	object Prepare(SettingsLevels levels);

	/// <summary>Takes what <see cref="Prepare"/> has made. Between two frames.</summary>
	void Take(object prepared);

	void Pick(int layer);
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