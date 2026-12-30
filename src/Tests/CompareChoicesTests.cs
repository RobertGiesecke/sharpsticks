using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What the field "Compare with" offers for another branch, or a version of it.</summary>
public sealed class CompareChoicesTests
{
	private static readonly DateTime _Now = new(2026, 12, 29, 15, 0, 0, DateTimeKind.Local);

	private static ListedVersion Version(int hour, string? name = null, bool isAutomatic = false)
	{
		var savedAt = new DateTimeOffset(new DateTime(2026, 12, 29, hour, 5, 0, DateTimeKind.Local));
		return new() { Stored = new() { Version = StoredVersion.NameFor(savedAt), SavedAt = savedAt }, Name = name, IsAutomatic = isAutomatic };
	}

	private static readonly ListedVersion[] _Versions = [Version(14), Version(13, isAutomatic: true), Version(12, "Before gimbal rework")];

	[Fact]
	public void ABranch_StartsWhereItBranchedOff_ThenNow_ThenEveryVersion()
	{
		var choices = CompareChoices.ForBranch(null, "Before gimbal rework", null, _Versions, _Now);

		Assert.Equal(
			["Where it branched off, Before gimbal rework", "Now", "Applied, Today, 14:05", "Automatic, Today, 13:05", "Before gimbal rework, Today, 12:05"],
			choices.Select(static choice => choice.Text));
		Assert.Equal(["", CompareChoices.Now, .._Versions.Select(static version => version.Id)], choices.Select(static choice => choice.Value));
	}

	[Fact]
	public void AVersion_StartsWithTheOneBeforeIt_AndDoesNotHaveItself()
	{
		var choices = CompareChoices.ForBranch(_Versions[1], "Before gimbal rework", _Versions[2], _Versions, _Now);

		Assert.Equal(
			["Previous version, Before gimbal rework", "Where it branched off, Before gimbal rework", "Now", "Applied, Today, 14:05", "Before gimbal rework, Today, 12:05"],
			choices.Select(static choice => choice.Text));
		Assert.Equal(CompareChoices.Previous, choices[0].Value);
	}

	[Fact]
	public void AVersionWithoutAName_SaysWhatItChangedMost()
	{
		var changed = Version(14) with { About = "5 routes in Main" };

		Assert.Equal(("Applied, 5 routes in Main", "Applied, 5 routes in Main, Today, 14:05"), (changed.Title, changed.Label(_Now)));
		Assert.Equal("Automatic, 5 routes in Main", (changed with { IsAutomatic = true }).Title);
		Assert.Equal("Good one", (changed with { Name = "Good one" }).Title);
		Assert.Equal("Start of the branch", (changed with { IsStart = true }).Title);
		Assert.Equal("Applied, 5 routes in Main, Today, 14:05", CompareChoices.ForBranch(null, null, null, [changed], _Now)[^1].Text);
	}

	[Fact]
	public void WhileTheCommonStateIsNotKnown_TheFirstChoiceDoesNotNameIt() =>
		Assert.Equal("Where it branched off", CompareChoices.ForBranch(null, null, null, [], _Now)[0].Text);

	[Fact]
	public void AChoiceThatIsNotOffered_IsWhereTheBranchStarts()
	{
		var choices = CompareChoices.ForBranch(null, null, null, _Versions, _Now);

		Assert.Equal(_Versions[0].Id, CompareChoices.Among(choices, _Versions[0].Id));
		Assert.Equal(CompareChoices.Now, CompareChoices.Among(choices, CompareChoices.Now));
		Assert.Equal(string.Empty, CompareChoices.Among(choices, CompareChoices.Previous));
		Assert.Equal(string.Empty, CompareChoices.Among(choices, "20200101-000000-000"));
	}
}
