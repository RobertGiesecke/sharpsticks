using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the page does when the app has saved its edits: nothing that the user could notice.</summary>
public sealed class WorkspaceSavingTests
{
	/// <summary>A route of a kind that no version knows, which is an error.</summary>
	private const string Error = """, { "kind": "unsupported", "id": "u", "layer": "main", "description": "x" }""";

	private static Workspace Open(string? json = null) => new("test", 1, ProfileJson.Parse(json ?? Json(ButtonRoute)));

	private static void Rename(Workspace work, string name, string? key = null) => work.Edit(document => document with { Name = name }, key);

	[Fact]
	public void Undo_GoesBackAcrossSavedStates()
	{
		var work = Open();
		var first = work.Document;
		foreach (var name in (string[])["a", "b", "c"])
		{
			Rename(work, name);
			work.MarkSaved(work.Revision + 1, work.Document);
			Assert.Equal(0, work.Pending);
		}

		work.Undo();
		Assert.Equal("b", work.Document.Name);
		Assert.Equal(1, work.Pending);

		// An undone state is an edit like any other, and is saved too.
		work.MarkSaved(work.Revision + 1, work.Document);
		Assert.Equal(0, work.Pending);
		work.Undo();
		work.Undo();
		Assert.Same(first, work.Document);
		work.Redo();
		work.Redo();
		work.Redo();
		Assert.Equal("c", work.Document.Name);
	}

	[Fact]
	public void MarkSaved_DoesNotSplitTheStep()
	{
		var work = Open();
		var first = work.Document;
		Rename(work, "S", "name");
		work.MarkSaved(2, work.Document);
		Rename(work, "Se", "name");
		Assert.Equal(1, work.Pending);
		work.Undo();
		Assert.Same(first, work.Document);
		Assert.False(work.CanUndo);
	}

	[Fact]
	public void MarkSaved_KeepsEditsMadeMeanwhile()
	{
		var work = Open();
		Rename(work, "sent");
		var sent = work.Document;
		Rename(work, "later");
		work.MarkSaved(2, sent);
		Assert.Equal("later", work.Document.Name);
		Assert.Equal(1, work.Pending);
		Assert.Same(sent, work.Applied);
	}

	private static ProfileDocument Read(ProfileDocument document) => document with { Ui = new() { [EditorSession.ImportDoneKey] = true } };

	private static bool IsRead(Workspace work) => work.Document.Ui?.ContainsKey(EditorSession.ImportDoneKey) == true;

	[Fact]
	public void Remember_IsNothingToApplyAndNothingToUndo_ButIsStored()
	{
		var work = Open();
		Assert.False(work.NeedsDraft);

		work.Remember(Read(work.Document));

		Assert.True(IsRead(work));
		Assert.Equal((0, false, true), (work.Pending, work.CanUndo, work.NeedsDraft));

		work.MarkSaved(2, work.Document);
		Assert.Equal((0, false), (work.Pending, work.NeedsDraft));
	}

	[Fact]
	public void Remember_StaysThroughUndo_AndCountsWithNoOtherChange()
	{
		var work = Open();
		Rename(work, "a");
		work.Remember(Read(work.Document));
		Rename(work, "b");
		Assert.Equal(2, work.Pending);

		work.Undo();
		Assert.Equal(1, work.Pending);
		work.Undo();
		Assert.Equal(("Test profile", true, 0), (work.Document.Name, IsRead(work), work.Pending));
		work.Redo();
		Assert.Equal(("a", true, 1), (work.Document.Name, IsRead(work), work.Pending));
	}

	[Fact]
	public void Remember_WhileAnEditIsBeingSaved_LeavesNothingToApply()
	{
		var work = Open();
		Rename(work, "a");
		var sent = work.Document;
		work.Remember(Read(work.Document));
		Rename(work, "b");

		work.MarkSaved(2, sent);
		Assert.Equal((1, true), (work.Pending, work.NeedsDraft));

		work.Undo();
		Assert.Equal(("a", true, 0, true), (work.Document.Name, IsRead(work), work.Pending, work.NeedsDraft));
	}

	[Fact]
	public void Adopt_WithoutANewStoredState_StillKnowsThatMoreIsRemembered()
	{
		var work = Open();
		work.Remember(Read(work.Document));

		work.Adopt(work.Document with { Name = "a" });
		Assert.Equal((1, true), (work.Pending, work.NeedsDraft));

		work.Undo();
		Assert.Equal((0, true), (work.Pending, work.NeedsDraft));
	}

	[Fact]
	public void Remembered_InAnotherWindow_IsNoStepHereEither()
	{
		var work = Open();
		var stored = work.Document;

		work.Adopt(Read(stored), (1, stored));

		Assert.True(IsRead(work));
		Assert.Equal((0, false, true), (work.Pending, work.CanUndo, work.NeedsDraft));
	}

	[Fact]
	public void CanStart_IsAboutTheStoredState()
	{
		var work = Open();
		Assert.True(work.CanStart);
		var broken = ProfileJson.Parse(Json(ButtonRoute + Error));
		work.Edit(_ => broken);
		Assert.True(work.Errors > 0);
		Assert.True(work.CanStart);

		// An imported profile is stored with its errors.
		var imported = Open(Json(ButtonRoute + Error));
		Assert.False(imported.CanStart);
		Rename(imported, "x");
		Assert.False(imported.CanStart);
		imported.Edit(_ => ProfileJson.Parse(Json(ButtonRoute)));
		Assert.True(imported.CanStart);
	}
}
