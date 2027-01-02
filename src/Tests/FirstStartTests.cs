using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>What a start on Linux says about the PC, on a made-up one.</summary>
public sealed class FirstStartTests
{
	private const string NoSticks = "SharpSticks can't make virtual sticks yet. Your profiles can't run until that is allowed.";
	private const string NoSdk = "The .NET 11 SDK isn't installed. Your profiles run without it. You need it for extensions and for your own code.";
	private const string SdkPage = "How to install it: https://learn.microsoft.com/dotnet/core/install/linux";

	private readonly FakeSetupSystem _System = new();

	private FirstStart Of(bool hasSdk) => new(_System, _System.Setup, _ => Task.FromResult(hasSdk));

	private static async Task<string[]> Lines(Func<TextWriter, Task> say)
	{
		await using var output = new StringWriter();
		await say(output);
		return output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
	}

	[Fact]
	public async Task WhenEverythingIsThere_NothingIsSaid()
	{
		_System.IsWritable = true;
		Assert.Empty(await Lines(Of(hasSdk: true).SayAsync));
		Assert.Empty(await Lines(output => Of(hasSdk: true).BeginAsync(TextReader.Null, output)));
	}

	[Theory]
	[InlineData(false, true, new[] { NoSticks, "Set it up: \"/home/me/my apps/sharpsticks\" setup uinput --yes" })]
	[InlineData(true, false, new[] { NoSdk, SdkPage })]
	[InlineData(false, false, new[] { NoSticks, "Set it up: \"/home/me/my apps/sharpsticks\" setup uinput --yes", NoSdk, SdkPage })]
	public async Task ACommand_SaysWhatIsMissing_AndAsksNothing(bool isWritable, bool hasSdk, string[] expected)
	{
		_System.IsWritable = isWritable;
		Assert.Equal(expected, await Lines(Of(hasSdk).SayAsync));
		// The same where the app starts without a terminal: nobody could answer.
		_System.HasTerminal = false;
		Assert.Equal(expected, await Lines(output => Of(hasSdk).BeginAsync(new StringReader("y\n"), output)));
		Assert.Empty(_System.Ran);
	}

	[Fact]
	public async Task AtATerminal_ItIsSetUpAfterAYes()
	{
		var lines = await Lines(output => Of(hasSdk: false).BeginAsync(new StringReader("\n"), output));
		Assert.True(_System.IsWritable);
		Assert.Equal(NoSticks, lines[0]);
		Assert.Equal("Set it up now? It adds one rule to this PC and needs your password. [Y/n] SharpSticks can make virtual sticks now.", lines[^3]);
		Assert.Equal([NoSdk, SdkPage], lines[^2..]);
	}

	[Fact]
	public async Task AfterANo_ItSaysHowToDoItLater()
	{
		var lines = await Lines(output => Of(hasSdk: true).BeginAsync(new StringReader("n\n"), output));
		Assert.Equal("Set it up later: \"/home/me/my apps/sharpsticks\" setup uinput --yes", lines[^1]);
		Assert.Empty(_System.Ran);
	}

	[Theory]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(false, false, "--at-login")]
	[InlineData(false, false, "--no-editor")]
	[InlineData(false, false, "--no-editor", "--at-login")]
	public void WithoutATerminal_TheEditorOpens_ButNotAfterALogin(bool hasTerminal, bool expected, params string[] arguments)
	{
		_System.HasTerminal = hasTerminal;
		Assert.Equal(expected, Of(hasSdk: true).OpensEditor(TrayOptions.FromArguments(arguments)!));
	}

	private sealed class Dotnet(string? path, ScriptProcessResult result) : IScriptProcessRunner
	{
		public string? FindDotnet() => path;

		public Task<ScriptProcessResult> RunAsync(ScriptProcessCommand command, CancellationToken cancellation)
		{
			Assert.Equal(["--list-sdks"], command.Arguments);
			return Task.FromResult(result);
		}
	}

	[Theory]
	[InlineData(true, "10.0.100 [/usr/share/dotnet/sdk]", "11.0.100-rc.1 [/usr/share/dotnet/sdk]")]
	[InlineData(true, "12.0.100 [/usr/share/dotnet/sdk]")]
	[InlineData(false, "10.0.100 [/usr/share/dotnet/sdk]")]
	// Only what runs programs is there.
	[InlineData(false)]
	public async Task OnlyAnSdkThatIsNewEnough_Counts(bool expected, params string[] sdks) =>
		Assert.Equal(expected, await new BuildTools(new Dotnet("/usr/bin/dotnet", new() { Output = [..sdks] })).HasSdkAsync(TestContext.Current.CancellationToken));

	[Fact]
	public async Task WithoutDotnet_ThereIsNoSdk_AndWithoutAnAnswer_NobodyKnows()
	{
		Assert.False(await new BuildTools(new Dotnet(null, new())).HasSdkAsync(TestContext.Current.CancellationToken));
		Assert.True(await new BuildTools(new Dotnet("/usr/bin/dotnet", new() { End = ScriptProcessEnd.TimedOut })).HasSdkAsync(TestContext.Current.CancellationToken));
	}
}
