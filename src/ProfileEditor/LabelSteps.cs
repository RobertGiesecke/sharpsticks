using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// How the labels of a picture that were put somewhere by hand give way while it becomes smaller: from the size at which it fills the width of its part of
/// the pane, down in small steps. Each step pushes them a little further. So where they are depends on the size alone, and
/// they don't jump while the edge of the pane is dragged. The steps are kept for the next size.
/// </summary>
public sealed class LabelSteps
{
	/// <summary>By how much the pane is lower with each step.</summary>
	internal const double Height = 16.0;

	private (double Width, double Ratio, LabelsShown Shown, DeviceShape? Device) _For;
	private IReadOnlyList<PictureLabel> _Labels = [];

	/// <summary>From the largest picture to smaller ones.</summary>
	internal List<Step> All { get; } = [];

	/// <summary>Forgets what is not about these labels, or about another width.</summary>
	internal void For(double width, double ratio, LabelsShown shown, IReadOnlyList<PictureLabel> labels, DeviceShape? device)
	{
		if (_For != (width, ratio, shown, device) || !_Labels.SequenceEqual(labels, Same.Instance))
		{
			(_For, _Labels) = ((width, ratio, shown, device), labels);
			All.Clear();
		}
	}

	/// <summary>The same places and sizes, whatever the arrays are.</summary>
	private sealed class Same : EqualityComparer<PictureLabel>
	{
		public static Same Instance { get; } = new();

		public override bool Equals(PictureLabel? one, PictureLabel? other) => ReferenceEquals(one, other) || one is not null && other is not null
			&& one with { Others = [], Lines = [], Heads = [] } == other with { Others = [], Lines = [], Heads = [] } && one.Others.SequenceEqual(other.Others) && one.Lines.SequenceEqual(other.Lines) && one.Heads.SequenceEqual(other.Heads);

		public override int GetHashCode(PictureLabel label) => label.Zone.GetHashCode();
	}

	/// <param name="Over">How far beside its place each label is.</param>
	/// <param name="IsLeft">In which column those are that place themselves.</param>
	/// <param name="IsShort">Which have only room for their name.</param>
	/// <param name="IsGone">Which have none.</param>
	internal sealed record Step(ImmutableArray<(double X, double Y)> Over, ImmutableArray<bool> IsLeft, ImmutableArray<bool> IsShort, ImmutableArray<bool> IsGone)
	{
		/// <summary>Which are short because of this size, and not only because they were so a moment ago.</summary>
		public required ImmutableArray<bool> NeedsShort { get; init; }

		/// <summary>The same for <see cref="IsGone"/>.</summary>
		public required ImmutableArray<bool> NeedsGone { get; init; }
	}
}