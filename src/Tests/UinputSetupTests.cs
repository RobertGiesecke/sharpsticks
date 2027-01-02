using SharpSticks.App;
using SharpSticks.LinuxNative;
using SharpSticks.LinuxOutput;

namespace SharpSticks.Tests;

/// <summary><c>sharpsticks setup</c> on a made-up PC. Nothing here is run.</summary>
public sealed class UinputSetupTests
{
	private const string Rule = "KERNEL==\"uinput\", SUBSYSTEM==\"misc\", TAG+=\"uaccess\", OPTIONS+=\"static_node=uinput\"";
	private readonly FakeSetupSystem _System = new();

	private (int ExitCode, string[] Lines) Run(string answer, params string[] arguments)
	{
		using var output = new StringWriter();
		var exitCode = _System.Setup.Run(SetupOptions.Parse(arguments)!, new StringReader(answer), output);
		return (exitCode, output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
	}

	[Theory]
	[InlineData]
	[InlineData("--check")]
	[InlineData("--yes")]
	public void WhereItIsAllowedAlready_NothingIsDone(params string[] arguments)
	{
		_System.IsWritable = true;
		var (exitCode, lines) = Run("y", arguments);
		Assert.Equal(0, exitCode);
		Assert.Equal(["SharpSticks can make virtual sticks on this PC. There is nothing to do."], lines);
		Assert.Empty(_System.Ran);
	}

	[Fact]
	public void Check_OnlyLooks_AndSaysTheWholeCommand()
	{
		var (exitCode, lines) = Run("y", "--check");
		Assert.Equal(1, exitCode);
		Assert.Equal(["SharpSticks can't make virtual sticks yet. Your profiles can't run until it may.", "Set it up: \"/home/me/my apps/sharpsticks\" setup uinput --yes"], lines);
		Assert.Empty(_System.Ran);
	}

	[Theory]
	[InlineData("\n")]
	[InlineData("y\n")]
	[InlineData(" YES \n")]
	[InlineData("", "--yes")]
	public void AfterAYes_ItRunsExactlyWhatItHasShown(string answer, params string[] arguments)
	{
		var (exitCode, lines) = Run(answer, arguments);
		Assert.Equal(0, exitCode);
		Assert.Equal(
		[
			$"sudo tee /etc/udev/rules.d/70-sharpsticks-uinput.rules < {Rule}",
			"sudo modprobe uinput",
			"sudo udevadm control --reload-rules",
			"sudo udevadm trigger --sysname-match=uinput",
			"sudo udevadm settle",
		], _System.Ran);
		Assert.Equal(
		[
			$"  echo '{Rule}' | sudo tee /etc/udev/rules.d/70-sharpsticks-uinput.rules",
			"  sudo modprobe uinput",
			"  sudo udevadm control --reload-rules",
			"  sudo udevadm trigger --sysname-match=uinput",
			"  sudo udevadm settle",
		], lines.Where(static line => line.StartsWith("  ", StringComparison.Ordinal)));
		Assert.EndsWith("SharpSticks can make virtual sticks now.", lines[^1]);
	}

	[Theory]
	[InlineData("n\n")]
	[InlineData("what?\n")]
	// Nobody is there.
	[InlineData("")]
	public void WithoutAYes_NothingIsChanged(string answer)
	{
		var (exitCode, lines) = Run(answer);
		Assert.Equal(1, exitCode);
		Assert.EndsWith("Nothing was changed.", lines[^1]);
		Assert.Empty(_System.Ran);
	}

	[Fact]
	public void TheFileOfAnEarlierVersion_GoesAway()
	{
		_System.Files.Add("/etc/udev/rules.d/99-sharpsticks-uinput.rules");
		Assert.Equal(0, Run("y").ExitCode);
		Assert.Equal("sudo rm -f /etc/udev/rules.d/99-sharpsticks-uinput.rules", _System.Ran[1]);
		Assert.DoesNotContain("/etc/udev/rules.d/99-sharpsticks-uinput.rules", _System.Files);
	}

	[Fact]
	public void WithoutSudo_DoasIsUsed_AndWithoutEither_TheCommandsAreShown()
	{
		_System.Programs.Clear();
		var (exitCode, lines) = Run("y", "--yes");
		Assert.Equal(1, exitCode);
		Assert.Contains("It needs the rights of root, and neither sudo nor doas is here. Run this as root:", lines);
		Assert.Contains("  modprobe uinput", lines);
		Assert.Empty(_System.Ran);

		_System.Programs.Add("doas");
		Assert.Equal(0, Run("y").ExitCode);
		Assert.StartsWith("doas tee ", _System.Ran[0]);
	}

	[Fact]
	public void IfTheFileCantBeWritten_ItStopsThere()
	{
		_System.Failures["tee"] = 1;
		var (exitCode, lines) = Run("y");
		Assert.Equal(1, exitCode);
		Assert.StartsWith("That didn't work: echo 'KERNEL", lines[^1].Split("[Y/n] ")[^1]);
		Assert.Single(_System.Ran);
	}

	[Fact]
	public void WhatOnlySavesARestart_MayFail()
	{
		// The module can be part of the kernel.
		_System.Failures["modprobe"] = 1;
		Assert.Equal(0, Run("y").ExitCode);

		_System.IsWritable = _System.WorksAtOnce = false;
		var (exitCode, lines) = Run("y");
		Assert.Equal(1, exitCode);
		Assert.EndsWith("The rule is there, but SharpSticks still can't make virtual sticks. Restart the PC and look again: \"/home/me/my apps/sharpsticks\" setup uinput --check", lines[^1]);
	}

	[Fact]
	public void Remove_TakesBothFiles_ButAsksFirst()
	{
		Assert.Equal((0, "SharpSticks has set up nothing on this PC."), (Run("", "--remove").ExitCode, Run("", "--remove").Lines[0]));

		_System.Files.UnionWith([UinputSetup.RuleFile, UinputSetup.OldRuleFile]);
		// Enter alone isn't enough to take something away.
		Assert.Equal(1, Run("\n", "--remove").ExitCode);
		Assert.Empty(_System.Ran);

		var (exitCode, lines) = Run("y\n", "--remove");
		Assert.Equal(0, exitCode);
		Assert.Equal($"sudo rm -f {UinputSetup.RuleFile} {UinputSetup.OldRuleFile}", _System.Ran[0]);
		Assert.Equal(["/etc/udev/rules.d"], _System.Files);
		Assert.EndsWith("The rule is removed. SharpSticks may still make virtual sticks until you restart the PC.", lines[^1]);
	}

	[Fact]
	public void StartedWithSudo_ItCantSeeWhatTheUserMayDo()
	{
		(_System.IsRoot, _System.IsElevated, _System.IsWritable) = (true, true, true);
		var (exitCode, lines) = Run("y", "--yes");
		Assert.Equal(1, exitCode);
		Assert.Equal(["Start this without sudo. It asks for your password when it needs it."], lines);
		Assert.Empty(_System.Ran);
	}

	[Fact]
	public void AScriptThatRootHasStarted_NeitherAsksNorNeedsSudo()
	{
		(_System.IsRoot, _System.IsElevated, _System.IsWritable) = (true, true, true);
		_System.Programs.Clear();
		using var output = new StringWriter();
		Assert.Equal(0, _System.Setup.ApplyAsRoot(output));
		Assert.Equal($"tee /etc/udev/rules.d/70-sharpsticks-uinput.rules < {Rule}", _System.Ran[0]);
		Assert.DoesNotContain("sudo", output.ToString());
	}

	[Fact]
	public void WithAWindow_ItIsOneShortScript()
	{
		_System.Programs.Add("pkexec");
		// Almost every PC has it, and the window shows all that is run.
		_System.Files.Add("/sys/class/misc/uinput");
		Assert.True(_System.Setup.HasWindow);
		Assert.Equal(SetupOutcome.Done, _System.Setup.ApplyInWindow());
		Assert.Equal($"pkexec --disable-internal-agent /bin/sh -c echo '{Rule}' > /etc/udev/rules.d/70-sharpsticks-uinput.rules || exit 1; udevadm control -R; udevadm trigger -wy uinput; :",
			Assert.Single(_System.Ran));

		// Nobody is asked for a password without a reason.
		Assert.Equal(SetupOutcome.Done, _System.Setup.ApplyInWindow());
		Assert.Single(_System.Ran);
	}

	[Fact]
	public void WithAWindow_TheRestIsOnlyThereWhereItIsNeeded()
	{
		_System.Files.Clear();
		_System.Files.Add(UinputSetup.OldRuleFile);
		_System.Setup.ApplyInWindow();
		Assert.Equal($"pkexec --disable-internal-agent /bin/sh -c mkdir -p /etc/udev/rules.d; echo '{Rule}' > /etc/udev/rules.d/70-sharpsticks-uinput.rules || exit 1; "
			+ "rm -f /etc/udev/rules.d/99-sharpsticks-uinput.rules; modprobe uinput; udevadm control -R; udevadm trigger -wy uinput; :", Assert.Single(_System.Ran));
	}

	[Theory]
	[InlineData(126, nameof(SetupOutcome.Refused))]
	[InlineData(127, nameof(SetupOutcome.Failed))]
	[InlineData(1, nameof(SetupOutcome.Failed))]
	[InlineData(-1, nameof(SetupOutcome.Failed))]
	public void WithAWindow_ItSaysHowItEnded(int exitCode, string expected)
	{
		Assert.False(_System.Setup.HasWindow);
		_System.Failures["pkexec"] = exitCode;
		Assert.Equal(expected, _System.Setup.ApplyInWindow().ToString());
		Assert.False(_System.IsWritable);
	}

	[Theory]
	[InlineData("--check", "--yes")]
	[InlineData("--check", "--remove")]
	[InlineData("--yes", "--yes")]
	[InlineData("uinput", "uinput")]
	[InlineData("--help")]
	[InlineData("vjoy")]
	public void OtherArguments_MakeNoSense(params string[] arguments) => Assert.Null(SetupOptions.Parse(arguments));

	[Fact]
	public void ThatItIsntAllowed_IsSaidInParts_AndNotInTheWordsOfTheSystem()
	{
		Assert.Equal(new()
		{
			Sentence = "SharpSticks can't make virtual sticks yet.", Explanation = "Your profiles can't run until it may.", Command = "\"/opt/sharpsticks\" setup uinput --yes", NeedsSetup = true,
		}, UinputAccess.Explain(13, "/opt/sharpsticks"));
		// A terminal gets all of it.
		Assert.Equal("SharpSticks can't make virtual sticks yet. Your profiles can't run until it may. Run this once: \"/opt/sharpsticks\" setup uinput --yes", UinputAccess.Explain(13, "/opt/sharpsticks").ToText());
		Assert.Equal("SharpSticks can't make virtual sticks yet. Your profiles can't run until it may. Start SharpSticks or your script once with \"setup uinput\".", UinputAccess.Explain(2, "/opt/my-game").ToText());

		// The setup wouldn't help there, such as with too many open files.
		var other = UinputAccess.Explain(24, "/opt/sharpsticks");
		Assert.Equal(("SharpSticks can't make virtual sticks.", "/dev/uinput can't be opened (errno 24).", false), (other.Sentence, other.Explanation, other.NeedsSetup));
	}

	/// <summary>The program of a profile with own code can be older than the app.</summary>
	[Fact]
	public void TheParts_ReachTheApp_AndAnOlderProcessHasOnlyTheText()
	{
		var obstacle = UinputAccess.Explain(13, "/opt/sharpsticks");
		var message = new RunnerMessage(RunnerStatus.Failed, obstacle.ToText()) { Obstacle = obstacle };
		Assert.Equal(message, RunnerMessage.FromContent(message.ToContent()));
		var older = RunnerMessage.FromContent("""{"status":"Failed","text":"Failed to open /dev/uinput (errno 13)."}"""u8)!;
		Assert.Equal(("Failed to open /dev/uinput (errno 13).", null), (older.Text, older.Obstacle));
	}
}
