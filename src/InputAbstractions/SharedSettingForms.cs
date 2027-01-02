using System.Collections.Concurrent;
using System.ComponentModel;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// How the values of shared settings are taken one by one. The source generator adds those with <see cref="DeriveConfigAttribute"/> as soon as
/// their assembly is used. It is only asked while a setup is built.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SharedSettingForms
{
	private static readonly ConcurrentDictionary<Type, object> _All = new();

	// The generator doesn't run on this assembly.
	static SharedSettingForms()
	{
		Add<TapTimes>("tapTimes", null, static (over, below, usual) => over with
		{
			LongestMs = Pick(over, nameof(TapTimes.LongestMs), over.LongestMs, below.LongestMs, usual.LongestMs),
			HeldMs = Pick(over, nameof(TapTimes.HeldMs), over.HeldMs, below.HeldMs, usual.HeldMs),
			SecondPressMs = Pick(over, nameof(TapTimes.SecondPressMs), over.SecondPressMs, below.SecondPressMs, usual.SecondPressMs),
			PulseMs = Pick(over, nameof(TapTimes.PulseMs), over.PulseMs, below.PulseMs, usual.PulseMs),
		}, static (values, usual) => usual with
		{
			LongestMs = values.Number("longestMs", nameof(TapTimes.LongestMs)) ?? usual.LongestMs,
			HeldMs = values.Number("heldMs", nameof(TapTimes.HeldMs)) ?? usual.HeldMs,
			SecondPressMs = values.Number("secondPressMs", nameof(TapTimes.SecondPressMs)) ?? usual.SecondPressMs,
			PulseMs = values.Number("pulseMs", nameof(TapTimes.PulseMs)) ?? usual.PulseMs,
		});
		Add<ZoneSettings>("zoneSettings", null, static (over, below, usual) => over with
		{
			Margin = Pick(over, nameof(ZoneSettings.Margin), over.Margin, below.Margin, usual.Margin),
			ValueMargin = Pick(over, nameof(ZoneSettings.ValueMargin), over.ValueMargin, below.ValueMargin, usual.ValueMargin),
			PulseMs = Pick(over, nameof(ZoneSettings.PulseMs), over.PulseMs, below.PulseMs, usual.PulseMs),
			IsAsInProfiles = over.IsAsInProfiles || below.IsAsInProfiles,
		}, static (values, usual) => usual with
		{
			Margin = values.Number("margin", nameof(ZoneSettings.Margin)) ?? usual.Margin,
			ValueMargin = values.Number("valueMargin", nameof(ZoneSettings.ValueMargin)) ?? usual.ValueMargin,
			PulseMs = values.Number("pulseMs", nameof(ZoneSettings.PulseMs)) ?? usual.PulseMs,
		});
		Add<MacroTimes>("macroTimes", null, static (over, below, usual) => over with
		{
			PauseMs = Pick(over, nameof(MacroTimes.PauseMs), over.PauseMs, below.PauseMs, usual.PauseMs),
			HeldMs = Pick(over, nameof(MacroTimes.HeldMs), over.HeldMs, below.HeldMs, usual.HeldMs),
		}, static (values, usual) => usual with
		{
			PauseMs = values.Number("pauseMs", nameof(MacroTimes.PauseMs)) ?? usual.PauseMs,
			HeldMs = values.Number("heldMs", nameof(MacroTimes.HeldMs)) ?? usual.HeldMs,
		});
	}

	/// <param name="type">What profiles call it.</param>
	/// <param name="package">The package that it is from, or null.</param>
	/// <param name="over">Gets the record that counts first, the one below it and a new one, and takes each value with <see cref="Pick"/>.</param>
	/// <param name="read">Reads what is stored. Gets a new record too, for what isn't there.</param>
	public static void Add<T>(string type, string? package, Func<T, T, T, T> over, Func<SharedSettingValues, T, T> read) where T : SharedSettings<T>, new() =>
		_All[typeof(T)] = new Form<T> { Type = type, Package = package, TakeOver = over, TakeStored = read };

	/// <summary>For the generated code: one value of the two records.</summary>
	public static TValue Pick<TValue>(SharedSettings over, string property, TValue own, TValue below, TValue usual) =>
		over.Says(property) || !EqualityComparer<TValue>.Default.Equals(own, usual) ? own : below;

	internal static Form<T>? Find<T>() where T : SharedSettings<T>, new() => _All.GetValueOrDefault(typeof(T)) as Form<T>;

	internal static T Usual<T>() where T : SharedSettings<T>, new() => Find<T>()?.Usual ?? new();

	internal sealed class Form<T> where T : SharedSettings<T>, new()
	{
		public required string Type { get; init; }
		public required string? Package { get; init; }
		public required Func<T, T, T, T> TakeOver { private get; init; }
		public required Func<SharedSettingValues, T, T> TakeStored { private get; init; }
		public T Usual { get; } = new();

		public T Over(T over, T below) => TakeOver(over, below, Usual);

		public T Read(SharedSettingValues values)
		{
			var read = TakeStored(values, Usual);
			return read with { EvenIfUsual = values.Found };
		}
	}
}

/// <summary>Stored values of shared settings. For the generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class SharedSettingValues
{
	private readonly List<string> _Found = [];

	private protected SharedSettingValues()
	{
	}

	/// <summary>The properties that had a value.</summary>
	internal ImmutableArray<string> Found => [.._Found];

	/// <param name="name">What it is called where it is stored.</param>
	/// <param name="property">The property in C#.</param>
	/// <returns>Null if it isn't there, or is something else.</returns>
	public double? Number(string name, string property) => Note(TryNumber(name), property);

	/// <inheritdoc cref="Number"/>
	public bool? Flag(string name, string property) => Note(TryFlag(name), property);

	/// <inheritdoc cref="Number"/>
	public string? Text(string name, string property)
	{
		if (TryText(name) is not { } text)
		{
			return null;
		}

		_Found.Add(property);
		return text;
	}

	/// <summary>The place of a stored name among those of an enum.</summary>
	/// <inheritdoc cref="Number"/>
	public double? Choice(string name, string property, ReadOnlySpan<string> options)
	{
		var index = TryText(name) is { } text ? options.IndexOf(text) : -1;
		return Note(index < 0 ? null : (double?)index, property);
	}

	protected abstract double? TryNumber(string name);
	protected abstract bool? TryFlag(string name);
	protected abstract string? TryText(string name);

	private TValue? Note<TValue>(TValue? value, string property) where TValue : struct
	{
		if (value is not null)
		{
			_Found.Add(property);
		}

		return value;
	}
}
