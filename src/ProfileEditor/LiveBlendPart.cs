using Microsoft.AspNetCore.Components;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A part of the graph that follows a blended curve as it runs: at the live input and lever while the route
/// is live, at the simulated ones otherwise. Keeps drawing while the blend lets go of what it holds.
/// </summary>
public abstract class LiveBlendPart : LivePart
{
	private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(33);

	/// <summary>Set if the route has changes that are not applied.</summary>
	[Parameter] public LivePreview? Preview { get; set; }

	/// <summary>The blend at the simulated input and lever. The pane moves it.</summary>
	[Parameter] public BlendSimulation? Blend { get; set; }

	/// <summary>
	/// The blend for live values. What the running profile reports says what it holds. Only for a route with changes that
	/// are not applied, the page follows the edited blend itself, and the parts move it with each message.
	/// </summary>
	[Parameter] public BlendSimulation? LiveBlend { get; set; }

	/// <summary>The live control of the lever.</summary>
	[Parameter] public string? LeverKey { get; set; }

	// The running profile reports a route when its values change. A lever can move without that.
	protected override string? AlsoKey => LeverKey ?? AlsoFollow;

	/// <summary>Another live control that the values around it depend on, such as the second input of a merged axis.</summary>
	[CascadingParameter(Name = nameof(AlsoFollow))] public string? AlsoFollow { get; set; }

	/// <summary>Brings the blend that applies up to now.</summary>
	/// <returns>The curve of the live blend, if the route is live and the page can draw it.</returns>
	protected string? Run()
	{
		if (Sample is { IsLive: true } sample)
		{
			if (LiveBlend is not { } live)
			{
				return null;
			}

			if (Preview is null)
			{
				return sample is { Scaled: { } scaled, Modified: { } modified, Blend: { } share } ? live.PathThrough(share, scaled, modified) : null;
			}

			if (Preview.At(sample) is not var (input, lever))
			{
				return null;
			}

			live.Move(input, lever);
			if (live.IsSettling)
			{
				RefreshAfter(Frame);
			}

			return live.Path();
		}

		if (Blend is { IsSettling: true } simulated)
		{
			simulated.Tick();
			RefreshAfter(Frame);
		}

		return null;
	}
}
