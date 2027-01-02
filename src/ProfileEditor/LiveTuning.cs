using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// "Tune while running": while it is switched on, the numbers of a curve or blend go to the running profile as they are changed,
/// so that a curve can be felt in the game before Apply. The edit itself is held back until Apply like every other one.
/// </summary>
public sealed class LiveTuning(HostConnection host)
{
	private readonly record struct Wish(string ProfileId, int Revision, ImmutableDictionary<string, double> Values);

	/// <summary>The newest numbers of each curve that haven't been sent yet. A drag changes them faster than the app answers.</summary>
	private readonly Dictionary<string, Wish> _Waiting = new(StringComparer.Ordinal);
	private bool _IsSending;

	public bool IsOn { get; private set; }

	/// <summary>Why the running profile didn't take the last numbers. Null if it did.</summary>
	public string? Refusal { get; private set; }

	/// <summary>How many times numbers were taken by the running profile.</summary>
	public int Sent { get; private set; }

	public event Action? Changed;

	public void Switch(bool isOn)
	{
		(IsOn, Refusal) = (isOn, null);
		if (!isOn)
		{
			_Waiting.Clear();
		}

		Changed?.Invoke();
	}

	/// <summary>The name that the running profile has for a curve of a route, see <see cref="CurveTunes"/>.</summary>
	/// <param name="routeId">The route.</param>
	/// <param name="shape">Its modifier.</param>
	/// <param name="precision">The precision side of a blend, and not the normal one.</param>
	public static string IdOf(string routeId, DetailsShape shape, bool precision)
	{
		if ((precision ? shape.PrecisionId : shape.NormalId) is { } shared)
		{
			return shared;
		}

		var whole = shape.Blend is not null && shape.BlendId is { } blend ? blend : CurveTunes.OfRoute(routeId);
		return shape.Blend is null ? whole : CurveTunes.Inside(whole, precision ? CurveTunes.Precision : CurveTunes.Normal);
	}

	/// <summary>The same for the blend of a route itself.</summary>
	public static string IdOf(string routeId, DetailsShape shape) => shape.BlendId ?? CurveTunes.OfRoute(routeId);

	/// <summary>Sends the curve as it is now, if this is switched on.</summary>
	/// <param name="profileId">The profile that runs.</param>
	/// <param name="revision">Its state, as the page knows it.</param>
	/// <param name="curveId">From <see cref="IdOf"/>.</param>
	/// <param name="curve">All of its numbers.</param>
	public void Send(string profileId, int revision, string curveId, CurveDto curve)
	{
		var numbers = Curves.ToCurve(curve);
		Send(profileId, revision, curveId, ImmutableDictionary<string, double>.Empty
			.Add("max", numbers.Max).Add("exponent", numbers.Exponent).Add("linearShare", numbers.LinearShare).Add("saturation", numbers.Saturation));
	}

	/// <summary>The same for a smoothing. What the profile doesn't say is sent as what it means, because the running one can have another number there.</summary>
	public void Send(string profileId, int revision, string smoothingId, SmoothingDto smoothing)
	{
		var over = smoothing.OverMs ?? SmoothingFields.Usual.Over.TotalMilliseconds;
		Send(profileId, revision, smoothingId, ImmutableDictionary<string, double>.Empty
			.Add("ignoreSpikesMs", smoothing.IgnoreSpikesMs ?? 0.0).Add("overMs", over).Add("followFastMoves", smoothing.FollowFastMoves ?? 0.0)
			.Add("fallingMs", smoothing.FallingMs ?? over).Add("fullTravelMs", smoothing.FullTravelMs ?? 0.0));
	}

	/// <summary>The same for a curve with points: all of them, because there can be more or fewer than before.</summary>
	public void Send(string profileId, int revision, string curveId, PointCurveDto curve) =>
		Send(profileId, revision, curveId, CurveTunes.ValuesOf(curve).ToImmutableDictionary(StringComparer.Ordinal), isWhole: true);

	/// <summary>The same for the two circles of a round deadzone.</summary>
	public void Send(string profileId, int revision, string deadzoneId, RoundDeadzoneDto deadzone) =>
		Send(profileId, revision, deadzoneId, ImmutableDictionary<string, double>.Empty.Add("inner", AxisModifierFields.InnerOf(deadzone)).Add("outer", AxisModifierFields.OuterOf(deadzone)));

	/// <summary>The same for how far and how fast a trim moves. Its buttons wait for Apply.</summary>
	public void Send(string profileId, int revision, string trimId, TrimDto trim) =>
		Send(profileId, revision, trimId, ImmutableDictionary<string, double>.Empty
			.Add("perPress", AxisModifierFields.PerPressOf(trim)).Add("perSecond", AxisModifierFields.PerSecondOf(trim)).Add("changeMs", AxisModifierFields.ChangeOf(trim)));

	/// <summary>The same for an axis that stays where it is. What moves it waits for Apply.</summary>
	public void Send(string profileId, int revision, string axisId, ComputedSourceDto moved) =>
		Send(profileId, revision, CurveTunes.OfAxis(axisId), ImmutableDictionary<string, double>.Empty
			.Add("start", BuiltInSources.StartOf(moved)).Add("min", MovedAxes.LowestOf(moved)).Add("max", MovedAxes.HighestOf(moved)).Add("perSecond", MovedAxes.SpeedOf(moved)));

	/// <summary>The same for where an axis is split.</summary>
	/// <param name="shape">The split, which knows where its center is.</param>
	public void Send(string profileId, int revision, string routeId, SplitShape shape) =>
		Send(profileId, revision, CurveTunes.OfRoute(routeId), ImmutableDictionary<string, double>.Empty.Add("splitAt", shape.SplitAt).Add("gap", shape.Gap));

	/// <summary>The name that the running profile has for a modifier at a place in the file, such as <c>routes[0].modifier.steps[1]</c>. Null if it has none there.</summary>
	public static string? IdAt(ProfileDocument document, string path)
	{
		var parts = path.Split('.');
		var (name, from) = parts switch
		{
			["curves", var shared, ..] => (shared, 2),
			[var route, "modifier", ..] when RouteAt(route) is { } id => (CurveTunes.OfRoute(id), 2),
			// A half of a split axis.
			[var route, ModifierSlots.Lower or ModifierSlots.Upper, "modifier", ..] when RouteAt(route) is { } id => (CurveTunes.Inside(CurveTunes.OfRoute(id), parts[1]), 3),
			_ => (null, 0),
		};
		return name is null ? null : parts[from..].Aggregate(name, static (inside, part) => part.StartsWith("steps[", StringComparison.Ordinal) && Number(part) is { } step ? CurveTunes.InsideStep(inside, step) : CurveTunes.Inside(inside, part));

		string? RouteAt(string part) => part.StartsWith("routes[", StringComparison.Ordinal) && Number(part) is { } index && index < document.Routes.OrEmpty().Length ? document.Routes!.Value[index].Id : null;

		static int? Number(string part) => part.IndexOf('[') is >= 0 and var at && int.TryParse(part.AsSpan(at + 1, part.Length - at - 2), out var number) ? number : null;
	}

	/// <summary>Sends the number of a blend that was changed, if this is switched on. Its other ones may wait for Apply.</summary>
	/// <param name="blendId">From <see cref="IdOf(string,DetailsShape)"/>.</param>
	public void Send(string profileId, int revision, string blendId, BlendEdit edit)
	{
		if (edit is { Setting: { } setting, Value: { } value })
		{
			Send(profileId, revision, blendId, ImmutableDictionary<string, double>.Empty.Add(setting, value));
		}
		else if (edit is { LeverCurve: not null, Blend.FactorCurve: CurveDto curve })
		{
			Send(profileId, revision, CurveTunes.Inside(blendId, CurveTunes.FactorCurve), curve);
		}
		else if (IsOn)
		{
			// A choice decides what the running profile is made of.
			Refusal = NeedsApply;
			Changed?.Invoke();
		}
	}

	/// <summary>The same for a value that is set once, see <see cref="SettingTunes"/>.</summary>
	/// <param name="settingsId">Its level and its type.</param>
	/// <param name="value">Null for what is no number. That can't change before Apply.</param>
	public void Send(string profileId, int revision, string settingsId, string setting, double? value)
	{
		if (value is { } number)
		{
			Send(profileId, revision, settingsId, ImmutableDictionary<string, double>.Empty.Add(setting, number));
		}
		else if (IsOn)
		{
			Refusal = NeedsApply;
			Changed?.Invoke();
		}
	}

	private const string NeedsApply = "This change needs Apply. After that, the running profile follows your changes here.";

	/// <param name="isWhole">The values that still wait are all in these, or are gone.</param>
	private void Send(string profileId, int revision, string curveId, ImmutableDictionary<string, double> values, bool isWhole = false)
	{
		if (!IsOn)
		{
			return;
		}

		var waiting = !isWhole && _Waiting.TryGetValue(curveId, out var known) && known.ProfileId == profileId && known.Revision == revision ? known.Values : ImmutableDictionary<string, double>.Empty;
		_Waiting[curveId] = new(profileId, revision, waiting.SetItems(values));
		if (!_IsSending)
		{
			_ = SendAllAsync();
		}
	}

	private async Task SendAllAsync()
	{
		_IsSending = true;
		try
		{
			while (_Waiting.Count > 0)
			{
				var (curveId, wish) = _Waiting.First();
				_Waiting.Remove(curveId);
				try
				{

					await host.AskAsync("curve.tune", json =>
					{
						json.WriteString("profile", wish.ProfileId);
						json.WriteNumber("revision", wish.Revision);
						json.WriteString("curve", curveId);
						json.WriteStartObject("values");
						foreach (var (name, value) in wish.Values)
						{
							json.WriteNumber(name, value);
						}

						json.WriteEndObject();
					});
					(Refusal, Sent) = (null, Sent + 1);
				}
				catch (HostException exception)
				{
					Refusal = exception.Code switch
					{
						// The running profile knows the curve under another name, or not at all.
						"curve.unknown" => "The running profile doesn't have this curve yet. Apply once, then it follows your changes here.",
						"revision.stale" => "The running profile is another state than this page shows. Apply once, then it follows your changes here.",
						"curve.needsApply" => NeedsApply,
						// It says so in the header.
						"profile.stopped" => null,
						_ => exception.Message,
					};
				}

				// Also when it was taken: the switch says how often, for whoever checks the page.
				Changed?.Invoke();
			}
		}
		finally
		{
			_IsSending = false;
		}
	}
}
