using System.Collections.Immutable;

namespace SharpSticks.LinuxOutput;

/// <summary>What the setup is asked to do.</summary>
internal sealed record SetupOptions
{
	/// <summary>Only look.</summary>
	public bool IsCheck { get; init; }

	/// <summary>Don't ask.</summary>
	public bool IsYes { get; init; }

	/// <summary>Take away what the setup has made.</summary>
	public bool IsRemove { get; init; }

	/// <param name="arguments">What follows after <c>setup</c>.</param>
	/// <returns>Null if that makes no sense.</returns>
	//TODO: the package id of an extension, once extensions can have steps of their own.
	public static SetupOptions? Parse(ReadOnlySpan<string> arguments)
	{
		var (options, isNamed) = (new SetupOptions(), false);
		foreach (var argument in arguments)
		{
			switch (argument)
			{
				case UinputSetup.Name when !isNamed:
					isNamed = true;
					break;
				case "--check" when !options.IsCheck:
					options = options with { IsCheck = true };
					break;
				case "--yes" when !options.IsYes:
					options = options with { IsYes = true };
					break;
				case "--remove" when !options.IsRemove:
					options = options with { IsRemove = true };
					break;
				default:
					return null;
			}
		}

		return options is { IsCheck: true, IsYes: true } or { IsCheck: true, IsRemove: true } ? null : options;
	}
}

/// <summary>How the setup has ended.</summary>
internal enum SetupOutcome
{
	Done,

	/// <summary>Nobody has entered the password.</summary>
	Refused,

	Failed,

	/// <summary>All is in place, but it doesn't work before the next start of the PC.</summary>
	NeedsRestart,
}

/// <summary>
/// Allows the user who is logged in to make virtual devices on Linux, with one rule for udev. Steam and others bring the same rule, and
/// then there is nothing to do. What runs as root is only the fixed text in here.
/// </summary>
/// <param name="system">The PC.</param>
/// <param name="program">The program that runs, to show how to start it again.</param>
internal sealed class UinputSetup(ISetupSystem system, string program)
{
	public const string Name = "uinput";

	private const string RulesFolder = "/etc/udev/rules.d";

	/// <summary>"uaccess" only works in files that sort before 73-seat-late.rules.</summary>
	public const string RuleFile = RulesFolder + "/70-sharpsticks-uinput.rules";

	/// <summary>An earlier version wrote this one. It did nothing there, and it opened the device to a group whose members can read every keyboard.</summary>
	public const string OldRuleFile = RulesFolder + "/99-sharpsticks-uinput.rules";

	/// <summary>"uaccess" gives the device to whoever is logged in at the PC. "static_node" has it there after a restart, without loading the module by hand.</summary>
	public const string Rule = "KERNEL==\"uinput\", SUBSYSTEM==\"misc\", TAG+=\"uaccess\", OPTIONS+=\"static_node=uinput\"";

	public const string Done = "SharpSticks can make virtual sticks now.";

	private const string NothingToDo = "SharpSticks can make virtual sticks on this PC. There is nothing to do.";

	/// <summary>For root, if nobody knows for whom.</summary>
	private const string RuleIsThere = "The rule is there.";

	private const int Success = 0;
	private const int Failure = 1;

	/// <param name="Program">Its name.</param>
	/// <param name="Arguments">None of them has a space or a quote.</param>
	/// <param name="Input">A line that it reads.</param>
	private sealed record Step(string Program, ImmutableArray<string> Arguments, string? Input = null)
	{
		/// <summary>It changes the files. Without it, the others are of no use. Those only save a restart.</summary>
		public bool IsNeeded => Program is "mkdir" or "tee" or "rm";

		/// <param name="rights">The program that gives it the rights of root. Empty if it has them.</param>
		public string ToText(string rights)
		{
			var command = string.Join(' ', (string[])[..rights.Length == 0 ? [] : (string[])[rights], Program, ..Arguments]);
			return Input is null ? command : $"echo '{Input}' | {command}";
		}
	}

	public bool IsReady => system.CanWrite(UinputAccess.DevicePath);

	/// <summary>How to start the setup.</summary>
	public string Command => UinputAccess.CommandOf(program);

	private static ImmutableArray<Step> Reload =>
	[
		new("udevadm", ["control", "--reload-rules"]),
		new("udevadm", ["trigger", "--sysname-match=uinput"]),
		new("udevadm", ["settle"]),
	];

	private ImmutableArray<Step> Install =>
	[
		..system.Exists(RulesFolder) ? [] : (Step[])[new("mkdir", ["-p", RulesFolder])],
		new("tee", [RuleFile], Rule),
		..system.Exists(OldRuleFile) ? (Step[])[new("rm", ["-f", OldRuleFile])] : [],
		new("modprobe", ["uinput"]),
		..Reload,
	];

	/// <summary>sudo or doas, whichever is there. Empty for root, who needs none. Null if there is none.</summary>
	private string? Rights => system.IsRoot ? string.Empty : new[] { "sudo", "doas" }.FirstOrDefault(name => system.Find(name) is not null);

	/// <returns>The exit code: 0 if everything is there or was done, 1 if something is still missing.</returns>
	public int Run(SetupOptions options, TextReader input, TextWriter output)
	{
		if (options.IsRemove)
		{
			if (system.IsElevated)
			{
				output.WriteLine("Start this without sudo. It asks for your password when it needs it.");
				return Failure;
			}

			return Remove(options.IsYes, input, output);
		}

		if (system.IsRoot)
		{
			return RunAsRoot(options.IsCheck, output);
		}

		if (IsReady)
		{
			output.WriteLine(NothingToDo);
			return Success;
		}

		output.WriteLine(UinputAccess.Missing);
		if (options.IsCheck)
		{
			output.WriteLine($"Set it up: {Command}");
			return Failure;
		}

		return Offer(options.IsYes, input, output);
	}

	/// <summary>Root may always write, so all that is said here is about the user who has started this with sudo. That was the yes, too.</summary>
	private int RunAsRoot(bool isCheck, TextWriter output)
	{
		var userCan = system.CanUserWrite(UinputAccess.DevicePath);
		if (userCan == true)
		{
			output.WriteLine(NothingToDo);
			return Success;
		}

		if (!isCheck)
		{
			return ApplyAsRoot(output) == SetupOutcome.Done ? Success : Failure;
		}

		if (userCan is null && system.Exists(RuleFile))
		{
			output.WriteLine(RuleIsThere);
			return Success;
		}

		// Another rule can be there, such as the one of Steam.
		output.WriteLine(userCan is null ? "Root can't see whether you may make virtual sticks. Look again without root:" : UinputAccess.Missing);
		output.WriteLine(userCan is null ? $"\"{program}\" {UinputAccess.Arguments} --check" : $"Set it up: {Command}");
		return Failure;
	}

	/// <summary>Shows what it would do, and does it after a yes.</summary>
	/// <param name="isYes">Nobody is asked.</param>
	/// <returns>As <see cref="Run"/>.</returns>
	public int Offer(bool isYes, TextReader input, TextWriter output)
	{
		var steps = Install;
		if (!MayRun(steps, "Set it up now? It adds one rule to this PC and needs your password. [Y/n] ", isYes, input, output))
		{
			return Failure;
		}

		return Apply(steps, output) == SetupOutcome.Done ? Success : Failure;
	}

	/// <summary>Without a question: whoever has started this as root wants it.</summary>
	public SetupOutcome ApplyAsRoot(TextWriter output)
	{
		var steps = Install;
		Show(steps, string.Empty, output);
		return Apply(steps, output);
	}

	private const string WindowProgram = "pkexec";

	/// <summary>Whether the system can ask for the password in a window of its own.</summary>
	public bool HasWindow => system.Find(WindowProgram) is not null;

	/// <summary>
	/// For the editor, where the click was the yes. The system asks once for the password, so all steps are one script. This program
	/// itself never runs as root: its file belongs to the user, and whoever changes that would get the rights of root.
	/// </summary>
	public SetupOutcome ApplyInWindow()
	{
		if (IsReady)
		{
			return SetupOutcome.Done;
		}

		// Without the option, it would ask in the terminal that the app was perhaps started from.
		return system.Run(WindowProgram, ["--disable-internal-agent", "/bin/sh", "-c", WindowScript], null) switch
		{
			// The window was closed.
			126 => SetupOutcome.Refused,
			_ when IsReady => SetupOutcome.Done,
			0 => SetupOutcome.NeedsRestart,
			_ => SetupOutcome.Failed,
		};
	}

	/// <summary>
	/// The same as <see cref="Install"/>, but as short as it can be: the system shows all of it in the window for the password. Most PCs
	/// need only the rule and the two calls that make it work at once. If one of those fails, a restart does it.
	/// </summary>
	private string WindowScript =>
		(system.Exists(RulesFolder) ? string.Empty : $"mkdir -p {RulesFolder}; ")
		+ $"echo '{Rule}' > {RuleFile} || exit 1; "
		+ (system.Exists(OldRuleFile) ? $"rm -f {OldRuleFile}; " : string.Empty)
		+ (system.Exists(LoadedModule) ? string.Empty : "modprobe uinput; ")
		+ "udevadm control -R; udevadm trigger -wy uinput; :";

	/// <summary>It is there while the kernel has the module, loaded or built in.</summary>
	private const string LoadedModule = "/sys/class/misc/uinput";

	private SetupOutcome Apply(ImmutableArray<Step> steps, TextWriter output)
	{
		if (!Do(steps, output))
		{
			return SetupOutcome.Failed;
		}

		var can = system.IsRoot ? system.CanUserWrite(UinputAccess.DevicePath) : IsReady;
		if (can != false)
		{
			output.WriteLine(can is null ? RuleIsThere : Done);
			return SetupOutcome.Done;
		}

		output.WriteLine($"The rule is there, but SharpSticks still can't make virtual sticks. Restart the PC and look again: \"{program}\" {UinputAccess.Arguments} --check");
		return SetupOutcome.NeedsRestart;
	}

	private int Remove(bool isYes, TextReader input, TextWriter output)
	{
		string[] files = [..new[] { RuleFile, OldRuleFile }.Where(system.Exists)];
		if (files.Length == 0)
		{
			output.WriteLine("SharpSticks has set up nothing on this PC.");
			return Success;
		}

		ImmutableArray<Step> steps = [new("rm", ["-f", ..files]), ..Reload];
		if (!MayRun(steps, "Remove it now? This needs your password. [y/N] ", isYes, input, output, isYesMeant: false) || !Do(steps, output))
		{
			return Failure;
		}

		output.WriteLine("The rule is removed. SharpSticks may still make virtual sticks until you restart the PC.");
		return Success;
	}

	private void Show(ImmutableArray<Step> steps, string rights, TextWriter output)
	{
		output.WriteLine();
		foreach (var step in steps)
		{
			output.WriteLine($"  {step.ToText(rights)}");
		}

		output.WriteLine();
	}

	/// <param name="isYesMeant">What Enter alone means.</param>
	private bool MayRun(ImmutableArray<Step> steps, string question, bool isYes, TextReader input, TextWriter output, bool isYesMeant = true)
	{
		if (Rights is not { } rights)
		{
			output.WriteLine("It needs the rights of root, and neither sudo nor doas is here. Run this as root:");
			Show(steps, string.Empty, output);
			return false;
		}

		output.WriteLine("This is what it runs:");
		Show(steps, rights, output);
		if (isYes)
		{
			return true;
		}

		output.Write(question);
		output.Flush();
		// Without a line, nobody was there to answer.
		if (input.ReadLine()?.Trim() is { } answer
		    && (answer.Length == 0 ? isYesMeant : answer.Equals("y", StringComparison.OrdinalIgnoreCase) || answer.Equals("yes", StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}

		output.WriteLine("Nothing was changed.");
		return false;
	}

	/// <returns>False if a needed step fails. The ones after it are left out then.</returns>
	private bool Do(ImmutableArray<Step> steps, TextWriter output)
	{
		var rights = Rights!;
		foreach (var step in steps)
		{
			var input = step.Input is null ? null : step.Input + "\n";
			var exitCode = rights.Length == 0 ? system.Run(step.Program, step.Arguments, input) : system.Run(rights, [step.Program, ..step.Arguments], input);
			if (exitCode != 0 && step.IsNeeded)
			{
				output.WriteLine($"That didn't work: {step.ToText(rights)}");
				return false;
			}
		}

		return true;
	}
}
