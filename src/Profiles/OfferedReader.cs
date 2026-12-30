using System.Collections.Frozen;

namespace SharpSticks.Profiles;

/// <summary>What an extension offers by name and what can be read without anything from the user, for the list with the values of now.</summary>
public static class OfferedEntries
{
	/// <summary>Whether the type has entries that <see cref="IsReadable"/>.</summary>
	public static bool HasReadable(CustomSchema schema) =>
		schema.Category == CustomCategories.Source && schema.Entries.OrEmpty().Any(entry => IsReadable(schema, entry));

	/// <summary>False if the user still has to choose something, such as a device. A connection has a default.</summary>
	public static bool IsReadable(CustomSchema schema, CustomEntry entry) => schema.Properties.OrEmpty().All(setting =>
		!setting.Required || setting.Nullable || setting.Value == CustomValueKinds.Connection || entry.Values.ContainsKey(setting.Name));

	internal static bool IsOf(CustomSchema schema, string package) => schema.Package is { } own && ProfileIds.Comparer.Equals(own, package);
}

/// <summary>What the code of an extension has made of one of its entries.</summary>
/// <param name="Source">An <see cref="IComputedAxisSource"/> or an <see cref="IComputedButtonSource"/>. Null if there is none.</param>
/// <param name="WhyNot">Why there is none.</param>
internal readonly record struct OfferedSource(object? Source, string? WhyNot);

/// <summary>All entries of a type, in their order.</summary>
internal sealed record OfferedType(string Type, string Package, ImmutableArray<OfferedSource> Sources);

/// <summary>What one of the entries says at the moment.</summary>
internal enum OfferedState : byte
{
	NoData,
	Off,
	On,

	/// <summary>A number with the unit of the entry, see <see cref="IReportsNumber"/>.</summary>
	Number,

	/// <summary>The value of an axis whose number nobody knows.</summary>
	Share,
}

/// <summary>
/// Reads everything that extensions offer, whether or not the profile uses it. For as long as somebody looks at the list, and
/// not on the thread of the profile. It has runtime objects of its own, which share the connections with those of the profile.
/// </summary>
internal sealed class OfferedReader : IRuntimeContext<JoystickDevice>, IDisposable
{
	private readonly record struct Entry(IRuntimeAxisSource? Axis, IRuntimeButtonSource? Button, IOutsideRuntimeSource? Outside, string? WhyNot);

	private readonly OpenConnections _Connections = new();
	private readonly EventWaitHandle _Changed = new AutoResetEvent(false);
	private readonly OutsideSignal _Signal;
	private readonly InputFrame _Frame = new([], [], [], [], []);
	private readonly ImmutableArray<Entry> _Entries;
	private readonly ImmutableArray<(object Part, IReportsProblem Reporter)> _Reporters;

	// With as many as a byte can count. Whatever comes after that is not said.
	private readonly List<(string Text, bool IsFault)> _Texts = [];

	public OfferedReader(ImmutableArray<OfferedType> types, ITimeSource time)
	{
		(TimeSource, _Signal) = (time, new(_Changed));
		Layout = [..types.Select(static type => new LiveOffers(type.Type, type.Package, type.Sources.Length))];
		_Entries = [..types.SelectMany(static type => type.Sources).Select(Open)];
		_Reporters = _Connections.Reporters;
	}

	/// <summary>What <see cref="Write"/> writes, and in which order.</summary>
	public ImmutableArray<LiveOffers> Layout { get; }

	private Entry Open(OfferedSource source)
	{
		try
		{
			object? made = source.Source switch
			{
				IComputedAxisSource axis => axis.CreateRuntimeSource<JoystickDevice>(this),
				IComputedButtonSource button => button.CreateRuntimeSource<JoystickDevice>(this),
				_ => null,
			};
			return new(made as IRuntimeAxisSource, made as IRuntimeButtonSource, made as IOutsideRuntimeSource, source.WhyNot);
		}
		// It is somebody else's code. One entry that doesn't work must not take the others with it.
		catch (Exception exception)
		{
			return new(null, null, null, exception.Message);
		}
	}

	/// <summary>Writes what everything says now. Makes no garbage as long as the texts stay the same.</summary>
	public void Write(LiveMessageWriter writer, LiveLayout layout)
	{
		_Texts.Clear();
		string? ofConnection = null;
		var isFault = true;
		foreach (var (_, reporter) in _Reporters)
		{
			if (ProblemOf(reporter) is { } problem)
			{
				(ofConnection, isFault) = problem;
				break;
			}
		}

		writer.BeginOffers(layout);
		foreach (var entry in _Entries)
		{
			var (state, number) = Read(entry, out var failure);
			if (state != OfferedState.NoData)
			{
				writer.AddOffer(state, number, 0);
				continue;
			}

			var text = failure is not null ? (failure, true)
				: entry.Outside is { } outside && ProblemOf(outside) is { } own ? own
				: ofConnection is not null ? (ofConnection, isFault) : default((string Text, bool IsFault)?);
			writer.AddOffer(state, 0.0, text is { } said ? NumberOf(said) : 0);
		}

		writer.EndOffers(_Texts);
	}

	private (OfferedState State, double Number) Read(in Entry entry, out string? failure)
	{
		failure = entry.WhyNot;
		try
		{
			if (failure is not null || entry.Outside is { IsAvailable: false } || entry is { Axis: null, Button: null })
			{
				return default;
			}

			if (entry.Button is { } button)
			{
				return (button.IsPressed(_Frame) ? OfferedState.On : OfferedState.Off, 0.0);
			}

			var value = entry.Axis!.GetValue(_Frame);
			var (state, number) = entry.Axis is IReportsNumber { Number: { } reported } ? (OfferedState.Number, reported) : (OfferedState.Share, value);
			return double.IsFinite(number) ? (state, number) : default;
		}
		catch (Exception exception)
		{
			failure = exception.Message;
			return default;
		}
	}

	private static (string Text, bool IsFault)? ProblemOf(IReportsProblem reporter)
	{
		try
		{
			return reporter.Problem is { } text && !string.IsNullOrWhiteSpace(text) ? (text, reporter.IsFault) : null;
		}
		catch (Exception exception)
		{
			return (exception.Message, true);
		}
	}

	/// <returns>From 1 on. 0 if there are too many.</returns>
	private int NumberOf((string Text, bool IsFault) text)
	{
		for (var index = 0; index < _Texts.Count; index++)
		{
			if (_Texts[index].IsFault == text.IsFault && _Texts[index].Text == text.Text)
			{
				return index + 1;
			}
		}

		if (_Texts.Count == byte.MaxValue)
		{
			return 0;
		}

		_Texts.Add(text);
		return _Texts.Count;
	}

	public void Dispose()
	{
		foreach (var entry in _Entries)
		{
			try
			{
				entry.Outside?.Dispose();
			}
			// The others still have to be closed, and nobody can do anything about this one.
			catch (Exception exception)
			{
				Console.Error.WriteLine($"An entry of an extension can't be closed: {exception.Message}");
			}
		}

		try
		{
			_Connections.Dispose();
		}
		catch (Exception exception)
		{
			Console.Error.WriteLine($"A connection of an extension can't be closed: {exception.Message}");
		}

		_Changed.Dispose();
	}

	public ITimeSource TimeSource { get; }
	OutsideSignal IRuntimeContext.OutsideSignal => _Signal;
	TClient IRuntimeContext.Open<TClient>(Connection<TClient> connection) => _Connections.Open(connection);

	FrozenDictionary<int, int> IRuntimeContext.DeviceIndexesById => FrozenDictionary<int, int>.Empty;
	FrozenDictionary<int, JoystickDevice> IRuntimeContext<JoystickDevice>.DevicesById => FrozenDictionary<int, JoystickDevice>.Empty;
	ImmutableArray<JoystickDevice> IRuntimeContext<JoystickDevice>.Devices => [];
	IInputSynthesizer? IRuntimeContext.InputSynthesizer => null;
	OutputButtonStateIndex? IRuntimeContext.TryGetOutputStateIndex(OutputButtonBinding binding) => null;
	AxisSourceSlot IRuntimeContext.RegisterAxisSource(IAxisSource source) => throw OnlyInProfiles();
	ButtonSourceSlot IRuntimeContext.RegisterButtonSource(IButtonSource source) => throw OnlyInProfiles();
	int IRuntimeContext.ResolveLayer(LayerReference layer) => throw OnlyInProfiles();

	void IRuntimeContext.ActivateLayer(int layerId)
	{
	}

	void IRuntimeContext.DeactivateLayer(int layerId)
	{
	}

	void IRuntimeContext.CycleLayers(ReadOnlySpan<int> layerIds)
	{
	}

	private static NotSupportedException OnlyInProfiles() => new("It reads other inputs, so it only has a value in a profile.");
}
