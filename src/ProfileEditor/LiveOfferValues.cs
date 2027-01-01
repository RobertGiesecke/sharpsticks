using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What one entry of an extension says now.</summary>
/// <param name="Why">Why it has no data. Null if nobody has said that.</param>
/// <param name="IsFault">The user has something to change about it.</param>
internal readonly record struct OfferValue(OfferedState State, double Number, string? Why, bool IsFault)
{
	public bool HasData => State != OfferedState.NoData;
}

/// <summary>What everything says that extensions offer, for as long as somebody has asked with <see cref="LiveValues.ShowOffers"/>.</summary>
internal sealed class LiveOfferValues
{
	private sealed class Entries(string type, string package, string? device, int count)
	{
		public OfferValue[] Values { get; } = new OfferValue[count];

		/// <summary>Made once: the values come five times a second.</summary>
		public string[] Keys { get; } = [..Enumerable.Range(0, count).Select(index => KeyOf(type, package, device, index))];

		public string Type => type;
		public string Package => package;
		public string? Device => device;
	}

	private ImmutableArray<LiveOffers> _Layout = [];
	private Entries[] _Types = [];

	/// <summary>Drawn again when <see cref="IsMissing"/> or <see cref="WhyNone"/> is another. No route has such an id.</summary>
	public const string ListKey = "\0offers";

	/// <summary>The packages whose values nobody can send, because what runs hasn't got them.</summary>
	private ImmutableArray<string> _Missing = [];

	private (string? Text, bool IsFault) _WhyNone;

	/// <summary>The packages that the app has answered for.</summary>
	private ImmutableArray<string> _Answered = [];

	/// <summary>An entry that is on or off has changed. Gets its <see cref="ReportedValue.Key"/>. Not raised for the first values, and not for something that is several others at once.</summary>
	public event Action<string>? Changed;

	public static string KeyOf(string type, string package, string? device, int index) => $"\0offer {index}\n{type}\n{ProfileIds.Normalize(package)}\n{device}";

	public OfferValue Of(ReportedValue value)
	{
		foreach (var type in _Types)
		{
			if (type.Type == value.Offer.Schema.Type && ProfileIds.Comparer.Equals(type.Package, value.Offer.Schema.Package) && ProfileIds.Comparer.Equals(type.Device, value.Offer.Device))
			{
				return value.Index < type.Values.Length ? type.Values[value.Index] : default;
			}
		}

		return default;
	}

	/// <summary>The app has said what it will send, and this isn't among it. Nobody would see that from its empty value.</summary>
	public bool IsLeftOut(ReportedValue value) => _Answered.Contains(value.Offer.Schema.Package!, ProfileIds.Comparer)
		&& !_Types.Any(type => type.Type == value.Offer.Schema.Type && ProfileIds.Comparer.Equals(type.Package, value.Offer.Schema.Package) && ProfileIds.Comparer.Equals(type.Device, value.Offer.Device));

	/// <summary>The profile that runs hasn't got the extension yet.</summary>
	public bool IsMissing(string package) => _Missing.Contains(package, ProfileIds.Comparer);

	/// <summary>Why nothing at all has data. Null if something has.</summary>
	public (string Text, bool IsFault)? WhyNone => _WhyNone is ({ } text, var isFault) ? (text, isFault) : null;

	/// <summary>The app has said what it will send.</summary>
	/// <param name="layout">That.</param>
	/// <param name="asked">The packages that the page has asked for.</param>
	/// <param name="changed">Gets the key of each part that is another now.</param>
	public void Take(ImmutableArray<LiveOffers> layout, ImmutableArray<string> asked, Action<string> changed)
	{
		ImmutableArray<string> missing = [..asked.Where(package => !layout.Any(offers => ProfileIds.Comparer.Equals(offers.Package, package)))];
		if (!missing.SequenceEqual(_Missing))
		{
			_Missing = missing;
			changed(ListKey);
		}

		var isSame = layout.SequenceEqual(_Layout);
		if (!isSame || !asked.SequenceEqual(_Answered))
		{
			_Answered = asked;
			changed(ListKey);
		}

		if (isSame)
		{
			return;
		}

		Forget(changed);
		_Layout = layout;
		_Types = [..layout.Select(static offers => new Entries(offers.Type, offers.Package, offers.Device, offers.Count))];
	}

	/// <param name="message">Has all of them.</param>
	/// <param name="changed">Gets the key of each part that is another now.</param>
	public void Read(LiveOffersReader message, Action<string> changed)
	{
		var (hasData, hasText) = (false, false);
		(string? Text, bool IsFault) why = default;
		(Entries Type, int Index)? turned = null;
		foreach (var type in _Types)
		{
			for (var index = 0; index < type.Values.Length && message.MoveNext(); index++)
			{
				var before = type.Values[index];
				var (text, isFault) = message.Text >= 0 ? message.Texts[message.Text] : default;
				var now = new OfferValue(message.State, message.Number, text, isFault);
				hasData |= now.HasData;
				if (!now.HasData && text is not null && !hasText)
				{
					(hasText, why) = (true, (text, isFault));
				}

				if (now == before)
				{
					continue;
				}

				type.Values[index] = now;
				changed(type.Keys[index]);

				// What it is now is the news, and not what it was before.
				if (before.State is OfferedState.Off && now.State is OfferedState.On || before.State is OfferedState.On && now.State is OfferedState.Off && turned is null)
				{
					turned = (type, index);
				}
			}
		}

		SetWhyNone(hasData ? default : why, changed);
		if (turned is var (moved, at))
		{
			Changed?.Invoke(moved.Keys[at]);
		}
	}

	/// <summary>Nobody keeps the values up to date any more.</summary>
	public void Clear(Action<string> changed)
	{
		if (!_Missing.IsEmpty)
		{
			_Missing = [];
			changed(ListKey);
		}

		Forget(changed);
		(_Layout, _Types) = ([], []);
	}

	private void Forget(Action<string> changed)
	{
		foreach (var type in _Types)
		{
			for (var index = 0; index < type.Values.Length; index++)
			{
				if (type.Values[index] != default)
				{
					type.Values[index] = default;
					changed(type.Keys[index]);
				}
			}
		}

		SetWhyNone(default, changed);
	}

	private void SetWhyNone((string?, bool) why, Action<string> changed)
	{
		if (_WhyNone != why)
		{
			_WhyNone = why;
			changed(ListKey);
		}
	}
}
