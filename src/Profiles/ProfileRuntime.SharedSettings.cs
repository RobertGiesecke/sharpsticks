namespace SharpSticks.Profiles;

// Settings that are set once and change while the profile runs.
public sealed partial class ProfileRuntime<TInputDevice, TOutputDevice>
{
	/// <summary>Makes the levels of a profile with other numbers. Null if the profile wasn't built for live tuning.</summary>
	internal Func<LoadedProfile, SettingsChange>? CompileSettings { get; init; }

	/// <summary>As it was built. Only with <see cref="CompileSettings"/>.</summary>
	internal LoadedProfile? Settings { get; init; }

	internal CustomKinds KnownTypes { get; init; } = CustomKinds.Empty;

	/// <summary>With all numbers that were tuned. Guarded by <see cref="_Tuned"/>.</summary>
	private LoadedProfile? _TunedSettings;

	/// <summary>The same as for a curve, see <see cref="SettingTunes"/>. What has begun in the running profile keeps its values.</summary>
	private bool TryTuneSettings(ITunableRuntime tunable, string id, IReadOnlyDictionary<string, double> values)
	{
		if (CompileSettings is not { } compile || Settings is not { } settings)
		{
			return false;
		}

		lock (_Tuned)
		{
			if (SettingTunes.With(_TunedSettings ?? settings, id, values, KnownTypes, out _) is not { } changed)
			{
				return false;
			}

			try
			{
				if (!tunable.TryChange(compile(changed)))
				{
					return false;
				}
			}
			catch (Exception exception) when (exception is ProfileException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException)
			{
				return false;
			}

			_TunedSettings = changed;
			return true;
		}
	}
}
