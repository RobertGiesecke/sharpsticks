using SharpSticks.LinuxNative;
using SharpSticks.LinuxOutput;

namespace SharpSticks.Tests;

/// <summary>A made-up Linux PC on which only root may make virtual devices, and sudo is there.</summary>
internal sealed class FakeSetupSystem : ISetupSystem
{
	public const string Program = "/home/me/my apps/sharpsticks";

	/// <summary>What was run, each as one line.</summary>
	public List<string> Ran { get; } = [];

	public HashSet<string> Files { get; } = ["/etc/udev/rules.d"];
	public HashSet<string> Programs { get; } = ["sudo"];

	/// <summary>The ones that fail, such as "tee", with their exit code.</summary>
	public Dictionary<string, int> Failures { get; } = [];

	public bool IsRoot { get; set; }
	public bool IsElevated { get; set; }
	public bool HasTerminal { get; set; } = true;
	public bool IsWritable { get; set; }

	/// <summary>Whether root can see who has started it, such as with sudo.</summary>
	public bool KnowsUser { get; set; } = true;

	/// <summary>Whether the rule works without a restart.</summary>
	public bool WorksAtOnce { get; set; } = true;

	public UinputSetup Setup => new(this, Program);

	public bool CanWrite(string path) => path == UinputAccess.DevicePath && (IsWritable || IsRoot);
	public bool? CanUserWrite(string path) => KnowsUser ? path == UinputAccess.DevicePath && IsWritable : null;
	public bool Exists(string path) => Files.Contains(path);
	public string? Find(string program) => Programs.Contains(program) ? $"/usr/bin/{program}" : null;

	public int Run(string program, ImmutableArray<string> arguments, string? input)
	{
		Ran.Add(string.Join(' ', [program, ..arguments]) + (input is null ? string.Empty : $" < {input.TrimEnd('\n')}"));
		if (program is "sudo" or "doas")
		{
			(program, arguments) = (arguments[0], arguments[1..]);
		}

		if (Failures.TryGetValue(program, out var exitCode))
		{
			return exitCode;
		}

		if (program == "pkexec")
		{
			// What the one script does, as far as it matters here.
			Files.Add(UinputSetup.RuleFile);
			IsWritable = WorksAtOnce;
		}

		switch (program)
		{
			case "tee":
				Files.Add(arguments[0]);
				break;
			case "rm":
				Files.ExceptWith(arguments);
				break;
			case "udevadm" when arguments[0] == "trigger" && WorksAtOnce && Files.Contains(UinputSetup.RuleFile):
				IsWritable = true;
				break;
		}

		return 0;
	}
}
