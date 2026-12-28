namespace SharpSticks.Profiles;

/// <summary>An entry of <see cref="ProfileDocument.Computed"/> and the object that was made from it. For live values.</summary>
public sealed record ComputedOrigin
{
	public required string Id { get; init; }

	/// <summary>An <see cref="IComputedAxisSource"/> or <see cref="IComputedButtonSource"/>.</summary>
	public required object Source { get; init; }
}

// Sources that are worked out from other inputs.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		/// <summary>Only those that something uses. The others don't run, and don't need their devices.</summary>
		private readonly Dictionary<string, object> _Computed = [];

		private object Computed(string id)
		{
			if (!_Computed.TryGetValue(id, out var source))
			{
				source = ToCustom(_Document.Computed![id]);
				_Computed.Add(id, source);
			}

			return source;
		}

		private IAxisSource ComputedAxis(ComputedAxisSourceDto dto)
		{
			var source = (IComputedAxisSource)Computed(dto.Source);
			var binding = new ComputedAxisBinding { Source = source, Invert = dto.Invert ?? false, Deadzone = dto.Deadzone ?? 0 };
			return binding is { Invert: false, Deadzone: 0 } ? source : binding;
		}
	}
}
