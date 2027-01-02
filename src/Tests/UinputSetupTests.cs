using System.Globalization;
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
		Assert.Equal(["SharpSticks can't make virtual sticks yet. Your profiles can't run until that is allowed.", "Set it up: \"/home/me/my apps/sharpsticks\" setup uinput --yes"], lines);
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

	[Theory]
	[InlineData]
	[InlineData("uinput")]
	[InlineData("uinput", "--yes")]
	public void StartedWithSudo_ItNeitherAsksNorNeedsSudoAgain(params string[] arguments)
	{
		(_System.IsRoot, _System.IsElevated) = (true, true);
		var (exitCode, lines) = Run("n", arguments);
		Assert.Equal(0, exitCode);
		Assert.Equal(
		[
			$"tee /etc/udev/rules.d/70-sharpsticks-uinput.rules < {Rule}",
			"modprobe uinput",
			"udevadm control --reload-rules",
			"udevadm trigger --sysname-match=uinput",
			"udevadm settle",
		], _System.Ran);
		Assert.Equal("SharpSticks can make virtual sticks now.", lines[^1]);
		Assert.DoesNotContain(lines, static line => line.Contains("sudo", StringComparison.Ordinal) || line.Contains("[Y/n]", StringComparison.Ordinal));

		// Now the user may.
		Assert.Equal((0, "SharpSticks can make virtual sticks on this PC. There is nothing to do."), (Run("", arguments).ExitCode, Run("", arguments).Lines[0]));
		Assert.Equal(5, _System.Ran.Count);
	}

	/// <summary>Root may always write, so that says nothing.</summary>
	[Fact]
	public void StartedWithSudo_ItSaysWhetherTheUserMay()
	{
		(_System.IsRoot, _System.IsElevated, _System.WorksAtOnce) = (true, true, false);
		Assert.Equal((1, "SharpSticks can't make virtual sticks yet. Your profiles can't run until that is allowed."), (Run("", "--check").ExitCode, Run("", "--check").Lines[0]));
		Assert.Empty(_System.Ran);

		var (exitCode, lines) = Run("");
		Assert.Equal(1, exitCode);
		Assert.StartsWith("The rule is there, but SharpSticks still can't make virtual sticks. Restart the PC", lines[^1]);

		_System.IsWritable = true;
		Assert.Equal((0, "SharpSticks can make virtual sticks on this PC. There is nothing to do."), (Run("", "--check").ExitCode, Run("", "--check").Lines[0]));
	}

	[Fact]
	public void IfNobodyKnowsForWhom_TheRuleIsWritten_AndNoMoreIsSaid()
	{
		(_System.IsRoot, _System.KnowsUser) = (true, false);
		var (exitCode, lines) = Run("", "--check");
		Assert.Equal(1, exitCode);
		Assert.Equal(["Root can't see whether you may make virtual sticks. Look again without root:", "\"/home/me/my apps/sharpsticks\" setup uinput --check"], lines);

		Assert.Equal((0, "The rule is there."), (Run("").ExitCode, Run("").Lines[^1]));
		Assert.Contains(UinputSetup.RuleFile, _System.Files);
		Assert.Equal((0, "The rule is there."), (Run("", "--check").ExitCode, Run("", "--check").Lines[0]));
	}

	[Fact]
	public void Remove_StillRefusesSudo()
	{
		(_System.IsRoot, _System.IsElevated) = (true, true);
		_System.Files.Add(UinputSetup.RuleFile);
		var (exitCode, lines) = Run("y", "--remove", "--yes");
		Assert.Equal(1, exitCode);
		Assert.Equal(["Start this without sudo. It asks for your password when it needs it."], lines);
		Assert.Empty(_System.Ran);
	}

	[Theory]
	[InlineData("SUDO_UID=1000", "1000")]
	[InlineData("PKEXEC_UID=1000", "1000")]
	[InlineData("DOAS_USER=me", "me")]
	[InlineData("", null)]
	// Root itself, and what no system gives.
	[InlineData("SUDO_UID=0", null)]
	[InlineData("DOAS_USER=root", null)]
	[InlineData("SUDO_UID=-1", null)]
	[InlineData("SUDO_UID=+1000", null)]
	[InlineData("SUDO_UID= 1000", null)]
	[InlineData("SUDO_UID=4294967295", null)]
	[InlineData("SUDO_UID=4294968296", null)]
	[InlineData("SUDO_UID=1000;reboot", null)]
	[InlineData("DOAS_USER=me\nroot", null)]
	// One inside the other: it isn't clear who it is.
	[InlineData("SUDO_UID=1000|DOAS_USER=me", null)]
	public void TheUserBehindRoot_IsOnlyTakenIfItIsClear(string variables, string? expected)
	{
		var known = variables.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(static text => text.Split('=', 2)).ToDictionary(static pair => pair[0], static pair => pair[1]);
		var user = UserBehindRoot.Find(known.GetValueOrDefault);
		Assert.Equal(expected, user is null ? null : user.Value.Name ?? user.Value.Id!.Value.ToString(CultureInfo.InvariantCulture));
	}

	/// <summary>An entry of an ACL, as the kernel keeps it.</summary>
	private static byte[] Entry(ushort kind, ushort rights, uint id = uint.MaxValue) => [..BitConverter.GetBytes(kind), ..BitConverter.GetBytes(rights), ..BitConverter.GetBytes(id)];

	[Fact]
	public void TheRightsOfAUser_AreThoseThatTheKernelGives()
	{
		const uint me = 1000;
		const uint input = 104;
		// As on a new Mint: crw------- root root.
		var bare = new DeviceRights { Owner = 0, Group = 0, Mode = 0x180 };
		Assert.False(bare.MayWrite(me, [me]));
		Assert.True((bare with { Owner = me }).MayWrite(me, [me]));

		// A group, and all others.
		var ofGroup = bare with { Group = input, Mode = 0x1B0 };
		Assert.True(ofGroup.MayWrite(me, [me, input]));
		Assert.False(ofGroup.MayWrite(me, [me]));
		Assert.True((bare with { Mode = 0x1B6 }).MayWrite(me, [me]));
		// Whoever is in the group doesn't get what the others have.
		Assert.False((ofGroup with { Mode = 0x186 }).MayWrite(me, [input]));

		// What "uaccess" makes of it: user::rw-, user:1000:rw-, group::---, mask::rw-, other::---
		byte[] acl = [2, 0, 0, 0, ..Entry(1, 6), ..Entry(2, 6, me), ..Entry(4, 0), ..Entry(0x10, 6), ..Entry(0x20, 0)];
		var withUser = bare with { Mode = 0x1B0, Acl = acl };
		Assert.True(withUser.MayWrite(me, [me]));
		Assert.False(withUser.MayWrite(1001, [1001]));
		// With a list, the digit of the group is only the mask, not what the group may.
		Assert.False(withUser.MayWrite(1001, [0]));
		Assert.False((withUser with { Mode = 0x1A0 }).MayWrite(me, [me]));

		byte[] groups = [2, 0, 0, 0, ..Entry(1, 6), ..Entry(4, 0), ..Entry(8, 6, input), ..Entry(0x10, 6), ..Entry(0x20, 0)];
		Assert.True((withUser with { Acl = groups }).MayWrite(me, [me, input]));

		// Another version, or cut off.
		Assert.Null((withUser with { Acl = [3, 0, 0, 0] }).MayWrite(me, [me]));
		Assert.Null((withUser with { Acl = acl[..^3] }).MayWrite(me, [me]));
	}

	[Fact]
	public void AScriptThatRootHasStarted_NeitherAsksNorNeedsSudo()
	{
		(_System.IsRoot, _System.IsElevated, _System.IsWritable) = (true, true, true);
		_System.Programs.Clear();
		using var output = new StringWriter();
		Assert.Equal(SetupOutcome.Done, _System.Setup.ApplyAsRoot(output));
		Assert.Equal($"tee /etc/udev/rules.d/70-sharpsticks-uinput.rules < {Rule}", _System.Ran[0]);
		Assert.DoesNotContain("sudo", output.ToString());
	}

	[Theory]
	[InlineData("There is no command “setpu”.", "setpu")]
	[InlineData("There is no command “setpu”.", "setpu", "--yes")]
	[InlineData(null)]
	// Only what follows is wrong, or it isn't a command.
	[InlineData(null, "setup", "--maybe")]
	[InlineData(null, "run")]
	[InlineData(null, "--no-editor", "x")]
	public void AnUnknownCommand_IsNamed(string? expected, params string[] arguments) => Assert.Equal(expected, CommandNames.SayUnknown(arguments));

	[Theory]
	[InlineData(true, true, "SUDO_UID=1000")]
	[InlineData(true, true, "SUDO_UID=1000", "--no-editor")]
	[InlineData(true, true, "SUDO_UID=1000", "run", "a.json")]
	[InlineData(true, true, "SUDO_UID=1000", "editor")]
	[InlineData(true, true, "SUDO_UID=1000", "custom", "--id", "a.b")]
	// It needs root.
	[InlineData(false, true, "SUDO_UID=1000", "setup", "--yes")]
	[InlineData(false, true, "SUDO_UID=1000", "check", "a.json")]
	// Logged in as root.
	[InlineData(false, true, "HOME=/root")]
	[InlineData(false, true, "SUDO_UID=0")]
	// A terminal that somebody has opened with "sudo -u".
	[InlineData(false, false, "SUDO_UID=1000")]
	public void TheApp_DoesNotStartWithSudo(bool isRefused, bool isRoot, string variable, params string[] arguments)
	{
		var (name, value) = (variable.Split('=')[0], variable.Split('=')[1]);
		Assert.Equal(isRefused ? "Start SharpSticks without sudo. Only setup needs it." : null,
			CommandNames.WhyNotAsRoot(arguments, isRoot, asked => asked == name ? value : null));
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
			Sentence = "SharpSticks can't make virtual sticks yet.", Explanation = "Your profiles can't run until that is allowed.", Command = "\"/opt/sharpsticks\" setup uinput --yes", NeedsSetup = true,
		}, UinputAccess.Explain(13, "/opt/sharpsticks"));
		// A terminal gets all of it.
		Assert.Equal("SharpSticks can't make virtual sticks yet. Your profiles can't run until that is allowed. Run this once: \"/opt/sharpsticks\" setup uinput --yes", UinputAccess.Explain(13, "/opt/sharpsticks").ToText());
		Assert.Equal("SharpSticks can't make virtual sticks yet. Your profiles can't run until that is allowed. Start SharpSticks or your script once with \"setup uinput\".", UinputAccess.Explain(2, "/opt/my-game").ToText());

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
