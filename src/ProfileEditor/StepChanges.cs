using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What is another in a list of modifiers that apply one after the other, with the step that it is about.</summary>
public static class StepChanges
{
	/// <summary>A line for each step that was added, removed or changed. A step that only has another number now is no change.</summary>
	/// <param name="before">For the names of what the steps were.</param>
	/// <param name="after">For the names of what they are.</param>
	/// <param name="kinds">For the settings of custom types. Null if they aren't known.</param>
	/// <param name="from">See <see cref="ChangeText.Of"/>.</param>
	/// <returns>Empty if the change is about something else.</returns>
	public static ImmutableArray<ChangedSetting> Of(ProfileDocument before, ProfileDocument after, ProfileChange change, CustomKinds? kinds = null, int from = 2)
	{
		if (!ChangeWords.IsSteps(change.Path) || change.Before is null || change.After is null
		    || JsonNode.Parse(change.Before) is not JsonArray was || JsonNode.Parse(change.After) is not JsonArray now)
		{
			return [];
		}

		var lines = ImmutableArray.CreateBuilder<ChangedSetting>();
		var (old, isOrderOther) = Match(was, now);
		for (var index = 0; index < now.Count; index++)
		{
			if (old[index] is not { } place)
			{
				lines.Add(new($"{Step(index)} added", null, Name(after, now[index])));
			}
			else if (!JsonNode.DeepEquals(was[place], now[index]))
			{
				var path = change.Path.Add(index.ToString(CultureInfo.InvariantCulture));
				var source = path.SetItem(path.Length - 1, place.ToString(CultureInfo.InvariantCulture));
				lines.AddRange(ProfileDiff.Compare(path, was[place], now[index]).SelectMany(inner => Inside(before, after, inner, path.Length, [..source, ..inner.Path[path.Length..]], kinds)).Select(line => line with { Name = Step(index) + line.Name }));
			}
		}

		for (var index = 0; index < was.Count; index++)
		{
			if (!old.Contains(index))
			{
				lines.Add(new($"{Step(index)} removed", null, Name(before, was[index])));
			}
		}

		if (isOrderOther)
		{
			lines.Add(new("Order of the steps changed", null, string.Empty));
		}

		return [..lines.Select(line => line with { Name = ChangeText.InPart(after, before, change.Path, from, line.Name) })];
	}

	/// <summary>The path of a change, or those of all that it changes in the steps of a list. The number of a step, which is the one it has now, follows on "steps".</summary>
	public static IEnumerable<ImmutableArray<string>> Paths(ProfileChange change)
	{
		if (!ChangeWords.IsSteps(change.Path) || change.Before is null || change.After is null
		    || JsonNode.Parse(change.Before) is not JsonArray was || JsonNode.Parse(change.After) is not JsonArray now)
		{
			return [change.Path];
		}

		var (old, _) = Match(was, now);
		return Enumerable.Range(0, now.Count).Where(index => old[index] is { } place && !JsonNode.DeepEquals(was[place], now[index]))
			.SelectMany(index => ProfileDiff.Compare(change.Path.Add(index.ToString(CultureInfo.InvariantCulture)), was[old[index]!.Value], now[index])).SelectMany(Paths);
	}

	/// <summary>The words that the same change has in a modifier that is no step. Another modifier as a whole has none of its own.</summary>
	/// <param name="old">Where it was before. The step can have another number now.</param>
	private static ImmutableArray<ChangedSetting> Inside(ProfileDocument before, ProfileDocument after, ProfileChange change, int depth, ImmutableArray<string> old, CustomKinds? kinds)
	{
		if (ShownChanges.IsHidden(before, after, change, old) || change.Path.Length > depth && ChangeText.IsSame(before, after, change, old, kinds))
		{
			return [];
		}

		if (Of(before, after, change, kinds, depth) is { IsEmpty: false } steps)
		{
			return [..steps.Select(static line => line with { Name = $", {Lower(line.Name)}" })];
		}

		var isWhole = change.Path.Length == depth;
		var (was, now) = isWhole
			? (Name(before, JsonNode.Parse(change.Before!)), Name(after, JsonNode.Parse(change.After!)))
			: (ChangeText.Value(before, old, change.Before, change.After, kinds: kinds), ChangeText.Value(after, change.Path, change.After, change.Before, kinds: kinds));
		var name = isWhole ? string.Empty : $", {Lower(ChangeText.Of(after, before, change, kinds, depth).Setting)}";
		return [was == now ? new(name, null, "changed") : new(name, was, now)];
	}

	/// <summary>
	/// Equal steps belong together, first those in the same order and then those that were moved. What is left between two
	/// steps that stayed belongs together by its place.
	/// </summary>
	/// <returns>For each step where it was, or null for a new one. And whether any was moved.</returns>
	private static (int?[] Old, bool IsOrderOther) Match(JsonArray was, JsonArray now)
	{
		var old = new int?[now.Count];
		var lengths = new int[was.Count + 1, now.Count + 1];
		for (var one = was.Count - 1; one >= 0; one--)
		{
			for (var other = now.Count - 1; other >= 0; other--)
			{
				lengths[one, other] = JsonNode.DeepEquals(was[one], now[other]) ? lengths[one + 1, other + 1] + 1 : Math.Max(lengths[one + 1, other], lengths[one, other + 1]);
			}
		}

		var stayed = new List<(int Was, int Now)>();
		for (var (one, other) = (0, 0); one < was.Count && other < now.Count;)
		{
			if (JsonNode.DeepEquals(was[one], now[other]))
			{
				old[other] = one;
				stayed.Add((one++, other++));
			}
			else if (lengths[one + 1, other] >= lengths[one, other + 1])
			{
				one++;
			}
			else
			{
				other++;
			}
		}

		var isOrderOther = false;
		for (var index = 0; index < now.Count; index++)
		{
			if (old[index] is null && Enumerable.Range(0, was.Count).Where(place => !old.Contains(place) && JsonNode.DeepEquals(was[place], now[index])).Select(static place => (int?)place).FirstOrDefault() is { } moved)
			{
				old[index] = moved;
				isOrderOther = true;
			}
		}

		stayed.Add((was.Count, now.Count));
		var (from, start) = (0, 0);
		foreach (var (to, end) in stayed)
		{
			var left = Enumerable.Range(from, to - from).Where(place => !old.Contains(place)).ToList();
			var changed = Enumerable.Range(start, end - start).Where(index => old[index] is null).ToList();
			for (var index = 0; index < Math.Min(left.Count, changed.Count); index++)
			{
				old[changed[index]] = left[index];
			}

			(from, start) = (to + 1, end + 1);
		}

		return (old, isOrderOther);
	}

	private static string Step(int index) => string.Create(CultureInfo.InvariantCulture, $"Step {index + 1}");

	private static string Name(ProfileDocument document, JsonNode? step) => ChangeWords.Modifier(document, step.Deserialize(ProfileJsonContext.Default.ModifierDto)!);

	private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
}