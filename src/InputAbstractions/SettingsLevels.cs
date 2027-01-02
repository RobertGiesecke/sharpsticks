namespace SharpSticks.InputAbstractions;

/// <summary>What the levels of shared settings are made from.</summary>
internal readonly record struct SettingsInput
{
	/// <summary>What the whole setup says, at most one of each type.</summary>
	public required ImmutableArray<SharedSettings> Defaults { get; init; }

	public required SettingsOfThisPc? ThisPc { get; init; }

	/// <summary>In the order of their numbers.</summary>
	public required ImmutableArray<Layer> Layers { get; init; }

	/// <summary>By layer: the main layer first, the layer itself last.</summary>
	public required ImmutableArray<ImmutableArray<int>> Ancestries { get; init; }

	/// <summary>Named ones with other values than those that were chosen when the runtime was built.</summary>
	public ImmutableArray<SharedSettings> Named { get; init; }
}

/// <summary>Other shared settings for a setup that runs, see <c>ITunableRuntime.TryChange</c>.</summary>
public sealed record SettingsChange
{
	/// <summary>As in the options of the setup.</summary>
	public ImmutableArray<SharedSettings> Defaults { get; init; } = [];

	/// <summary>As in the options of the setup.</summary>
	public SettingsOfThisPc? DefaultsOfThisPc { get; init; }

	/// <summary>Only what <see cref="Layer.Defaults{T}(T)"/> has said about each of them counts. They are found by their names.</summary>
	public ImmutableArray<Layer> Layers { get; init; } = [];

	/// <summary>Named ones with their new values, for all places that have chosen one with the name.</summary>
	public ImmutableArray<SharedSettings> Named { get; init; } = [];
}

/// <summary>
/// The shared settings of one runtime. Abstract, because a setup without any should have none of the code: only what sets a default makes one,
/// see <see cref="SettingsLevels.Start"/>.
/// </summary>
public abstract class SettingsSource : ITunableModifier
{
	private protected SettingsSource()
	{
	}

	/// <summary>A change only comes through <see cref="Prepare(SettingsChange)"/>.</summary>
	object? ITunableModifier.Prepare(IAxisModifier parameters) => null;

	/// <summary>From now on, <paramref name="followed"/> has the values that count. While the runtime is built, or on its thread.</summary>
	internal abstract void Add(IFollowedSettings followed);

	/// <summary>Another layer is active. On the runtime's thread, without an allocation.</summary>
	internal abstract void Pick(int layer);

	/// <returns>What <see cref="Take"/> gets. On any thread.</returns>
	internal abstract object Prepare(SettingsChange change);

	/// <summary>On the runtime's thread, between two frames, without an allocation.</summary>
	public abstract void Take(object prepared);
}

/// <summary>Puts the values together: the setup over this PC, and each layer over the one that it is based on.</summary>
internal sealed class SettingsLevels : SettingsSource
{
	/// <summary>Only what sets a default refers to this.</summary>
	public static Func<SettingsInput, SettingsSource> Start { get; } = static input => new SettingsLevels(input);

	private sealed record Prepared(SettingsInput Input, IFollowedSettings[] Followed, object[] Values);

	private readonly Dictionary<Type, object> _ByType = [];

	// Only swapped as a whole: one may be added while another thread prepares a change.
	private volatile IFollowedSettings[] _Followed = [];
	private SettingsInput _Input;
	private int _Layer;

	/// <exception cref="InvalidOperationException">There are two of a type.</exception>
	public SettingsLevels(SettingsInput input)
	{
		_Input = input;
		foreach (var twice in input.Defaults.IsDefault ? [] : input.Defaults.GroupBy(static settings => settings.GetType()).Where(static group => group.Count() > 1))
		{
			throw new InvalidOperationException($"Defaults has {twice.Count()} of {twice.Key.Name}. Only one of them could count, so put them together.");
		}
	}

	/// <summary>One finished record for each layer.</summary>
	/// <param name="chosen">The named ones that count first, or null.</param>
	public T[] For<T>(T? chosen) where T : SharedSettings<T>, new()
	{
		var levels = Of<T>();
		if (chosen is null)
		{
			return levels;
		}

		foreach (var changed in _Input.Named.IsDefault ? [] : _Input.Named)
		{
			if (changed is T other && other.Key is { } key && key == chosen.Key)
			{
				chosen = other;
			}
		}

		return [..levels.Select(chosen.Over)];
	}

	/// <summary>The same without named ones.</summary>
	public T[] Of<T>() where T : SharedSettings<T>, new()
	{
		if (_ByType.TryGetValue(typeof(T), out var made))
		{
			return (T[])made;
		}

		var setup = _Input.ThisPc is null ? SharedSettingForms.Usual<T>() : SettingsOfThisPc.Usual<T>();
		setup = _Input.ThisPc?.Find<T>() is { } stored ? stored.Over(setup) : setup;
		setup = _Input.Defaults.IsDefault ? setup : _Input.Defaults.OfType<T>().FirstOrDefault()?.Over(setup) ?? setup;
		var levels = new T[_Input.Layers.Length];
		// The bases first.
		foreach (var layer in Enumerable.Range(0, levels.Length).OrderBy(layer => _Input.Ancestries[layer].Length))
		{
			var below = _Input.Ancestries[layer] is { Length: > 1 } path ? levels[path[^2]] : setup;
			levels[layer] = _Input.Layers[layer].SettingsFor(typeof(T)) is { } own ? (T)own.Apply(below) : below;
		}

		_ByType.Add(typeof(T), levels);
		return levels;
	}

	internal override void Add(IFollowedSettings followed)
	{
		lock (_ByType)
		{
			followed.Take(followed.Prepare(this));
			followed.Pick(_Layer);
			_Followed = [.._Followed, followed];
		}
	}

	internal override void Pick(int layer)
	{
		_Layer = layer;
		foreach (var followed in _Followed)
		{
			followed.Pick(layer);
		}
	}

	internal override object Prepare(SettingsChange change)
	{
		var input = _Input with
		{
			Defaults = change.Defaults, ThisPc = change.DefaultsOfThisPc, Named = change.Named,
			Layers = [.._Input.Layers.Select(layer => change.Layers.FirstOrDefault(other => LayerReference.LayerNameComparer.Equals(layer, other)) ?? new Layer(layer.Name))],
		};
		var levels = new SettingsLevels(input);
		var followed = _Followed;
		return new Prepared(input, followed, [..followed.Select(one => one.Prepare(levels))]);
	}

	public override void Take(object prepared)
	{
		var (input, followed, values) = (Prepared)prepared;
		for (var index = 0; index < followed.Length; index++)
		{
			followed[index].Take(values[index]);
		}

		// For those that are only added later.
		lock (_ByType)
		{
			_Input = input;
			_ByType.Clear();
		}
	}
}

/// <summary>What a layer says about one type of shared settings.</summary>
internal abstract class LayerSettings
{
	public abstract Type Type { get; }

	/// <summary>The record that was given, if it was one.</summary>
	public virtual SharedSettings? Given => null;

	/// <param name="below">What the layer would have without it.</param>
	public abstract SharedSettings Apply(SharedSettings below);

	/// <summary>The finished records of this type for each layer, for whoever wants to see what one has changed.</summary>
	public abstract ImmutableArray<SharedSettings> AllOf(SettingsInput input);

	/// <summary>Makes the levels of a setup that has one of these.</summary>
	public abstract Func<SettingsInput, SettingsSource> Start { get; }
}

internal sealed class GivenLayerSettings<T>(T given) : LayerSettings where T : SharedSettings<T>, new()
{
	public override Type Type => typeof(T);
	public override SharedSettings Given => given;
	public override Func<SettingsInput, SettingsSource> Start => SettingsLevels.Start;
	public override SharedSettings Apply(SharedSettings below) => given.Over((T)below);
	public override ImmutableArray<SharedSettings> AllOf(SettingsInput input) => [..new SettingsLevels(input).Of<T>()];
}

internal sealed class ChangedLayerSettings<T>(Func<T, T> change) : LayerSettings where T : SharedSettings<T>, new()
{
	public override Type Type => typeof(T);
	public override Func<SettingsInput, SettingsSource> Start => SettingsLevels.Start;
	public override SharedSettings Apply(SharedSettings below) => change((T)below);
	public override ImmutableArray<SharedSettings> AllOf(SettingsInput input) => [..new SettingsLevels(input).Of<T>()];
}
