using System.Collections.Immutable;

namespace SharpSticks.Console;

/// <summary>The companions of a setup in pure code.</summary>
internal static class ConsoleCompanions
{
	/// <exception cref="InvalidOperationException">The setup needs one that can't work.</exception>
	public static RunningCompanions Start(string name, ImmutableArray<IProfileCompanion> companions, ImmutableArray<int> deviceIds,
		ImmutableArray<AvailableInputDevice> connected, TextWriter messages, TimeSpan? patience = null)
	{
		var running = new RunningCompanions();
		try
		{
			running.Follow(
			[
				..companions.Select(static (companion, index) => new WantedCompanion(companion)
				{
					Key = index.ToString(System.Globalization.CultureInfo.InvariantCulture), Name = companion.GetType().Name,
				}),
			], new()
			{
				ProfileName = name,
				Devices = SetupInputs.FactsOf(deviceIds, connected, static id => DeclaredInputDevices.TryGet(id, out var device) ? device.Identity : null),
			}, patience);
			if (running.FindNeededProblem() is { } needed)
			{
				throw new InvalidOperationException($"{needed.Name}: {needed.Text}");
			}

			var problems = new List<PartProblem>();
			running.ReadProblems(problems);
			foreach (var problem in problems)
			{
				messages.WriteLine($"{companions[int.Parse(((CompanionPart)problem.Part).Key, System.Globalization.CultureInfo.InvariantCulture)].GetType().Name}: {problem.Text}");
			}

			return running;
		}
		catch
		{
			running.Dispose();
			throw;
		}
	}
}
