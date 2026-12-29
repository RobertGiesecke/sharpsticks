using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// "Tune while running": while it is switched on, the numbers of a curve go to the running profile as they are changed,
/// so that a curve can be felt in the game before Apply. The edit itself is held back until Apply like every other one.
/// </summary>
public sealed class LiveTuning(HostConnection host)
{
	private readonly record struct Wish(string ProfileId, int Revision, CurveDto Curve);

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

	/// <summary>Sends the curve as it is now, if this is switched on.</summary>
	/// <param name="profileId">The profile that runs.</param>
	/// <param name="revision">Its state, as the page knows it.</param>
	/// <param name="curveId">From <see cref="IdOf"/>.</param>
	/// <param name="curve">All of its numbers.</param>
	public void Send(string profileId, int revision, string curveId, CurveDto curve)
	{
		if (!IsOn)
		{
			return;
		}

		_Waiting[curveId] = new(profileId, revision, curve);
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
					var numbers = Curves.ToCurve(wish.Curve);
					await host.AskAsync("curve.tune", json =>
					{
						json.WriteString("profile", wish.ProfileId);
						json.WriteNumber("revision", wish.Revision);
						json.WriteString("curve", curveId);
						json.WriteStartObject("values");
						json.WriteNumber("max", numbers.Max);
						json.WriteNumber("exponent", numbers.Exponent);
						json.WriteNumber("linearShare", numbers.LinearShare);
						json.WriteNumber("saturation", numbers.Saturation);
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
