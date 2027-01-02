namespace SharpSticks.InputSynthesis;

/// <summary>Why a profile can't run, in parts: a narrow place shows only the first one, and nobody has to cut a text apart.</summary>
public sealed record RunObstacle
{
	/// <summary>What is wrong, as one short sentence. Without paths and numbers of the system.</summary>
	public required string Sentence { get; init; }

	/// <summary>What it means, and what there is to do about it.</summary>
	public string? Explanation { get; init; }

	/// <summary>Helps if it is run once in a terminal.</summary>
	public string? Command { get; init; }

	/// <summary>The setup of SharpSticks on this PC is missing, which its editor offers too.</summary>
	public bool NeedsSetup { get; init; }

	/// <summary>All of it as one text, for a terminal.</summary>
	public string ToText() =>
		string.Join(' ', new[] { Sentence, Explanation, Command is null ? null : $"Run this once: {Command}" }.Where(static part => part is not null));
}

/// <summary>A device can't be made or opened, and it is known what to say about that.</summary>
public sealed class RunObstacleException(RunObstacle obstacle) : InvalidOperationException(obstacle.ToText())
{
	public RunObstacle Obstacle => obstacle;
}
