namespace SharpSticks.OutputAbstractions;

/// <summary>A runtime whose curves can be changed while it runs.</summary>
public interface ITunableRuntime
{
	/// <summary>
	/// Gives new numbers to a curve of the running runtime. They are queued and apply at the start of the next
	/// frame, for all routes that use the curve at once. The loop is woken for that. On any thread.
	/// </summary>
	/// <param name="curveId">The <see cref="AxisCurve.Id"/> of a curve, or the id of another tunable modifier.</param>
	/// <param name="parameters">The modifier as it would be configured now. Of its curves inside, only the ids count.</param>
	/// <returns>
	/// False if the runtime wasn't built with <c>EnableLiveTuning</c>, if it has no curve with the id, or if the
	/// change needs the runtime to be built again. Nothing changes then.
	/// </returns>
	bool TryTune(string curveId, IAxisModifier parameters);

	/// <summary>Whether <see cref="TryTune"/> knows the id.</summary>
	bool CanTune(string curveId);

	/// <summary>
	/// Gives other values to everything that follows shared settings. They apply together at the start of the next frame, and what has begun by
	/// then keeps its own. On any thread.
	/// </summary>
	/// <returns>False if the runtime wasn't built with <c>EnableLiveTuning</c> and with <c>Defaults</c>, which can be empty. Nothing changes then.</returns>
	bool TryChange(SettingsChange change);
}

public sealed partial class Runtime<TInputDevice, TOutputDevice> : ITunableRuntime
{
	private readonly CurveTuning? _Tuning;

	public CurveTuning? LiveTuning => _Tuning;

	public bool TryTune(string curveId, IAxisModifier parameters) => _Tuning?.TryTune(curveId, parameters) ?? false;

	public bool CanTune(string curveId) => _Tuning?.Has(curveId) ?? false;

	public bool TryChange(SettingsChange change)
	{
		if (_Tuning is null || _Settings is null)
		{
			return false;
		}

		_Tuning.Queue(_Settings, _Settings.Prepare(change));
		return true;
	}
}
