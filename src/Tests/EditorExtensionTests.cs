using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The words of the Extensions list, and what restoring a version sends to the app.</summary>
public class EditorExtensionTests
{
	private static readonly Extension _Row = new() { Id = "My.Extensions", HasSource = true, Follows = true, Version = "1.0.0-debug.7", Newest = "1.0.0-debug.7", Status = CustomBuildStatus.Ok };

	[Fact]
	public void The_version_says_whether_it_moves()
	{
		Assert.Equal("follows newest (1.0.0-debug.7)", _Row.VersionText);
		Assert.Equal("pinned 1.0.0-debug.7", (_Row with { Follows = false }).VersionText);
		Assert.Equal("nothing built yet", (_Row with { Version = null, Newest = null }).VersionText);
		Assert.Equal("1.0.0-debug.7, from the version you went back to", (_Row with { IsRestored = true }).VersionText);
	}

	[Fact]
	public void Only_a_package_that_follows_can_be_behind()
	{
		var behind = _Row with { Newest = "1.0.0-debug.8" };
		Assert.False(_Row.HasNewer);
		Assert.True(behind.HasNewer);
		Assert.Equal("1.0.0-debug.8 is built", behind.StateText);
		Assert.False((behind with { Follows = false }).HasNewer);
		Assert.Equal("building…", (behind with { Status = CustomBuildStatus.Building }).StateText);
	}

	[Fact]
	public void The_details_leave_out_what_a_button_says()
	{
		var behind = _Row with { Newest = "1.0.0-debug.8" };
		var remote = new Extension { Id = "Acme.Curves", IsRemote = true, Version = "1.0.0", Update = new("2.0.0", IsRemote: true), Status = CustomBuildStatus.Ok };
		foreach (var row in (Extension[])[behind, remote])
		{
			Assert.NotEmpty(row.StateText);
			Assert.Empty(row.StateDetails);
			foreach (var other in (Extension[])
			         [row with { NeedsPermission = true }, row with { Status = CustomBuildStatus.Building }, row with { Status = CustomBuildStatus.Failed }])
			{
				Assert.NotEmpty(other.StateDetails);
				Assert.Equal(other.StateText, other.StateDetails);
			}
		}

		var changed = _Row with { Script = new(@"C:\Scripts\mouse-assist.cs", ScriptState.Changed) };
		Assert.Equal("script changed", changed.StateDetails);
	}

	[Fact]
	public void The_missing_permission_comes_before_everything_else()
	{
		var row = _Row with { NeedsPermission = true, Status = CustomBuildStatus.Failed, Errors = [new() { Message = "x", Code = "CS0103" }] };
		Assert.Equal("not allowed yet", row.StateText);
		Assert.Equal("1 error", (row with { NeedsPermission = false }).StateText);
	}

	[Fact]
	public void One_that_is_not_used_here_says_so()
	{
		var row = new Extension { Id = "Other.Extensions", IsOther = true, Newest = "2.0.0", NeedsPermission = true };
		Assert.Equal(("2.0.0", "not used here", "you are asked before it runs", "d"), (row.VersionText, row.ScopeText, row.StateText, row.StateTone));
		Assert.Equal("nothing built yet", (row with { Newest = null }).VersionText);
	}

	[Fact]
	public void The_origin_says_who_vouches_for_the_author()
	{
		var remote = new Extension { Id = "Acme.Curves", IsRemote = true, By = "acme", Version = "1.0.0" };
		Assert.Equal("nuget.org, made by acme", remote.OriginDetails);
		Assert.Equal("file, made by acme", (remote with { IsRemote = false }).OriginDetails);
		Assert.Equal("nuget.org", (remote with { By = null }).OriginDetails);
		var behind = remote with { Update = new("2.0.0", IsRemote: true) };
		Assert.Equal(("2.0.0 available", "live"), (behind.StateText, behind.StateTone));
		var tooNew = remote with { Update = behind.Update with { IsTooNew = true } };
		Assert.Equal((null, "2.0.0 needs a newer SharpSticks"), (tooNew.Available, tooNew.StateText));
	}

	[Fact]
	public void A_script_says_that_it_has_changed()
	{
		var row = new Extension { Id = "MouseAssist", Version = "1.0.1", Script = new(@"C:\Scripts\mouse-assist.cs", ScriptState.Same) };
		Assert.Equal(("script", "script mouse-assist.cs", ""), (row.OriginText, row.OriginDetails, row.StateText));
		var changed = row with { Script = row.Script with { State = ScriptState.Changed } };
		Assert.Equal(("script changed", "live"), (changed.StateText, changed.StateTone));
	}

	[Theory]
	[InlineData("mouse-assist.cs", "MouseAssist")]
	[InlineData("ho3dmam.cs", "Ho3dmam")]
	[InlineData("My setup (2).cs", "MySetup2")]
	[InlineData("…….cs", "")]
	public void A_script_gives_the_id(string file, string id) => Assert.Equal(id, ExtensionScript.IdOf(file));

	[Fact]
	public void The_uses_of_a_type_are_found_in_the_profile()
	{
		const string Ends = """ "source": { "kind": "axis", "device": "stick", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" } """;
		var document = ProfileJson.Parse($$"""
			{ "formatVersion": 1, "id": "p-1", "layers": [ { "id": "main" } ],
			  "curves": { "soft": { "kind": "custom", "type": "my.smooth", "package": "my.extensions", "values": {} } },
			  "routes": [
			    { "kind": "axis", "id": "r1", "layer": "main", {{Ends}}, "modifier": { "kind": "custom", "type": "my.smooth", "values": {} } },
			    { "kind": "axis", "id": "r2", "layer": "main", {{Ends}}, "modifier": { "kind": "custom", "type": "my.smooth", "package": "Else.Extensions", "values": {} } } ] }
			""");
		var row = _Row with { Offers = [Type("my.smooth"), Type("my.other")] };

		var uses = ExtensionUses.Of(document, row);

		Assert.Equal(["curves.soft", "routes[0].modifier"], uses.Select(static use => use.Path).Order(StringComparer.Ordinal));
		Assert.Equal(2, ExtensionUses.Of(document, row, "my.smooth").Length);
		Assert.Empty(ExtensionUses.Of(document, row, "my.other"));

		static CustomSchema Type(string name) => new() { Type = name, Category = CustomCategories.Modifier, Properties = [] };
	}

	[Theory]
	[InlineData("not used")]
	[InlineData("used by 1 route", "routes[3].modifier", "routes[3].onPress[0]")]
	[InlineData("used by 2 routes", "routes[3].modifier", "routes[4].modifier")]
	[InlineData("used in 1 place", "curves.soft.normal", "curves.soft.precision")]
	[InlineData("used in 2 places", "routes[3].modifier", "computed.c1")]
	public void The_uses_are_counted_by_what_they_are_in(string text, params string[] paths) =>
		Assert.Equal(text, ExtensionUses.Text([..paths.Select(static path => new CustomUse(path, "my.smooth", null))]));

	[Fact]
	public void ARefusedRemoval_CountsWhatIsShown_AndSaysWhereElse()
	{
		static ExtensionUse Use(string profile, string branch, params string[] paths) =>
			new() { ProfileId = profile, Name = profile, Branch = branch, BranchName = branch, Paths = [..paths] };
		static string Text(params ExtensionUse[] uses) => ExtensionUses.Refusal("My.Package", [..uses], "a", "main");

		Assert.Equal("My.Package is still used by 1 route.", Text(Use("a", "main", "routes[3].modifier", "routes[3].modifiers[1]")));
		Assert.Equal("My.Package is still used by 2 routes here and by another profile.", Text(Use("b", "main", "routes[0]"), Use("A", "main", "routes[0]", "routes[1]")));
		Assert.Equal("My.Package is still used in 1 place here, by another branch and by 2 other profiles.",
			Text(Use("a", "main", "curves.soft.normal"), Use("a", "try", "routes[0]"), Use("b", "main", "routes[0]"), Use("c", "main", "routes[0]")));
		Assert.Equal("My.Package is still used by another branch.", Text(Use("a", "try", "routes[0]")));
		Assert.Equal("My.Package is still used by another profile.", Text(Use("b", "main", "routes[0]"), Use("b", "try", "routes[0]")));
		Assert.Equal("My.Package is still used by 2 other profiles.", Text(Use("b", "main", "routes[0]"), Use("c", "main", "routes[0]")));

		Assert.Equal("Branch try", ExtensionUses.LinkText(Use("A", "try"), "a", false));
		Assert.Equal("Profile b", ExtensionUses.LinkText(Use("b", "main"), "a", true));
		Assert.Equal("Profile b, branch try", ExtensionUses.LinkText(Use("b", "try"), "a", false));
	}

	[Fact]
	public void A_restored_version_keeps_the_packages_of_all_profiles()
	{
		var version = ProfileJson.Parse("""{ "formatVersion": 1, "id": "p-1", "packages": [ { "id": "Shared.Extensions", "version": "1.0.0-debug.3", "global": true } ] }""");
		var work = new Workspace("p-1", 1, version with { Packages = null });

		work.Edit(_ => version);

		var sent = ProfileJson.Parse(ProfileJson.Write(work.Document)).Packages.OrEmpty();
		Assert.Equal([new() { Id = "Shared.Extensions", Version = "1.0.0-debug.3", Global = true }], sent);
	}
}
