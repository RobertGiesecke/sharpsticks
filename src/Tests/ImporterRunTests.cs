using System.Text;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Importers in a program of their own. The program is a thread of the test, see <see cref="CustomBuildTestBase"/>.</summary>
public sealed class ImporterRunTests : CustomBuildTestBase
{
	private static readonly PackageDto _Package = new() { Id = "Contoso.Import", Version = "1.0.0" };

	private Task<ProfileImportResult> Import(string file, string content = "", CancellationToken cancellation = default, PackageDto? package = null, Action? began = null) =>
		((ICustomBuilds)_Builds).ImportAsync(package ?? _Package, null, new() { FileName = file, Content = Encoding.UTF8.GetBytes(content) }, began, cancellation);

	private void Allow() => _Builds.Agree([_Package]);

	[Fact]
	public async Task AFile_IsReadInAProgramOfItsOwn_ThatEndsAfterIt()
	{
		Allow();
		InProcessProxy? last = null;
		_StartProxy = () => last = new(static () => CustomTypes.All);
		var hasBegun = false;

		var result = await Import("mine.buttons", "3 = 10", began: () => hasBegun = true).WaitAsync(_Patience);

		var profile = ProfileJson.Parse(Encoding.UTF8.GetString(result.Profile.Span));
		Assert.Equal(("mine", 1, "stick"), (profile.Name, profile.Routes!.Value.Length, Assert.Single(result.Devices).Alias));
		Assert.True(hasBegun);
		Assert.True(last!.IsKilled.IsSet);
		// One told what is in the program.
		Assert.Equal(2, _Proxies);
		Assert.Equal("“nothing” isn’t a line of a button list.", (await Import("mine.buttons", "nothing").WaitAsync(_Patience)).Problem);
		Assert.Equal(3, _Proxies);
	}

	[Fact]
	public async Task WithoutPermission_NothingIsBuilt()
	{
		Assert.Equal(CustomBuildReport.FailedCode, Assert.Single((await Fails(Import("mine.buttons"))).Problems).Code);
		Assert.Empty(_Sdk.Commands);
	}

	[Theory]
	[InlineData("bad.throws", "The extension for Test files failed: It is broken.")]
	[InlineData("bad.other", "Contoso.Import doesn’t read files like “bad.other”.")]
	public async Task WhatGoesWrong_IsSaid(string file, string message)
	{
		Allow();
		Assert.Equal(message, Assert.Single((await Fails(Import(file))).Problems).Message);
	}

	[Fact]
	public async Task OneThatTakesTooLong_IsEnded()
	{
		Allow();
		InProcessProxy? last = null;
		_StartProxy = () => last = new(static () => CustomTypes.All);
		var hasBegun = false;
		var gate = TestImporter.Gate = new();
		var import = Import("bad.slow", began: () => Volatile.Write(ref hasBegun, true));
		// Before that, the program says what it has, which has a time limit too.
		await Until(() => Volatile.Read(ref hasBegun));
		await PassUntilOver(_Answers, import);
		Assert.Equal("The extension for Test files didn’t answer within 120 seconds.", Assert.Single((await Fails(import)).Problems).Message);
		Assert.True(last!.IsKilled.IsSet);
		gate.Set();
	}

	[Fact]
	public async Task ACancelledOne_IsEnded()
	{
		Allow();
		using var cancel = new CancellationTokenSource();
		InProcessProxy? last = null;
		_StartProxy = () => last = new(static () => CustomTypes.All);
		var hasBegun = false;
		var gate = TestImporter.Gate = new();
		var import = Import("bad.slow", cancellation: cancel.Token, began: () => Volatile.Write(ref hasBegun, true));
		await Until(() => Volatile.Read(ref hasBegun));
		cancel.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import.WaitAsync(_Patience));
		Assert.True(last!.IsKilled.IsSet);
		gate.Set();
	}

	/// <summary>Nobody's broken code for all profiles is in its program.</summary>
	[Fact]
	public async Task ItIsBuiltWithoutTheExtensionsOfAllProfiles()
	{
		CreateGlobal();
		_Sdk.OnBuild = static () => throw new InvalidOperationException("It isn't needed.");
		Allow();
		Assert.Null((await Import("mine.buttons", "1 = 1").WaitAsync(_Patience)).Problem);
	}
}

/// <summary>Reads nothing. What it does is in the end of the name.</summary>
[DeriveConfig("test.importer")]
[System.ComponentModel.DisplayName("Test files")]
[ImportsFiles("Test file", ".throws", ".slow")]
public sealed record TestImporter : IProfileImporter
{
	/// <summary>Lets go of a slow one, so that its thread ends. Each test has its own, because a thread of the one before can still come to it.</summary>
	internal static ManualResetEventSlim Gate { get; set; } = new();

	public ProfileImportResult Import(ProfileImportRequest request)
	{
		if (request.FileName.EndsWith(".slow", StringComparison.Ordinal))
		{
			Gate.Wait(Patience.Limit * 4);
		}

		throw new InvalidOperationException("It is broken.");
	}
}
