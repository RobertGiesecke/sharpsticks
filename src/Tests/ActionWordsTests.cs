using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>The search finds an action by any of the words that mean what it does.</summary>
public sealed class ActionWordsTests
{
	private static readonly string[] Titles =
	[
		"Start a new branch from now…", "Delete zone", "Remove picture", "Delete route", "Clear the filter", "Remove the mark for reading back", "Drop the changes", "Add route…",
	];

	/// <summary>The actions that are found by a word that means the same. Those with the typed word itself are found as everything else is.</summary>
	private static string[] Found(string query) => [..Titles.Where(title => ActionWords.Find(title, query) is not null)];

	[Theory]
	[InlineData("remove", new[] { "Delete zone", "Delete route", "Clear the filter", "Drop the changes" })]
	[InlineData("delete", new[] { "Remove picture", "Clear the filter", "Remove the mark for reading back", "Drop the changes" })]
	[InlineData("drop", new[] { "Delete zone", "Remove picture", "Delete route", "Clear the filter", "Remove the mark for reading back" })]
	[InlineData("clear", new[] { "Delete zone", "Remove picture", "Delete route", "Remove the mark for reading back", "Drop the changes" })]
	[InlineData("Remo", new[] { "Delete zone", "Delete route", "Clear the filter", "Drop the changes" })]
	[InlineData("DEL", new[] { "Remove picture", "Clear the filter", "Remove the mark for reading back", "Drop the changes" })]
	public void AWordForTakingAway_FindsWhatTheOtherWordsName(string query, string[] found) => Assert.Equal(found, Found(query));

	[Theory]
	[InlineData("remove zone", "Delete zone")]
	[InlineData("delete pic", "Remove picture")]
	[InlineData("drop route", "Delete route")]
	[InlineData("delete the mark", "Remove the mark for reading back")]
	public void TheOtherTypedWords_StillCount(string query, string found) => Assert.Equal([found], Found(query));

	[Fact]
	public void TheLettersOfTheWordInTheName_AreTheOnesFound()
	{
		Assert.Equal(Enumerable.Range(0, "Delete zone".Length), ActionWords.Find("Delete zone", "remove zone"));
		Assert.Equal(Enumerable.Range(0, "Remove".Length), ActionWords.Find("Remove picture", "del"));
	}

	[Theory]
	[InlineData("tempo", "When the input counts: held longer")]
	[InlineData("double tap", "When the input counts: pressed twice")]
	[InlineData("smart toggle", "When the input counts: switched by a tap, or while held")]
	[InlineData("tempo", "Add what a longer press does…")]
	public void WhatOtherProgramsCallIt_IsFound(string query, string title) => Assert.NotNull(ActionWords.Find(title, query));

	[Theory]
	[InlineData("re")]
	[InlineData("add")]
	[InlineData("route")]
	[InlineData("")]
	public void OtherWords_HaveNone(string query)
	{
		Assert.Empty(ActionWords.Others(query));
		Assert.Empty(Found(query));
	}

	[Fact]
	public void AWord_IsNotItsOwnOther()
	{
		Assert.Equal(["delete", "drop", "clear"], ActionWords.Others("remove"));
		Assert.Null(ActionWords.Find("Remove picture", "remove"));
	}
}
