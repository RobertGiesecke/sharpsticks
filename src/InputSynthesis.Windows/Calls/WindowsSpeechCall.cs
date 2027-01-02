using System.Runtime.InteropServices;
using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.InputSynthesis.Windows.Calls;

/// <summary>Says a text with the speech of Windows (SAPI 5). Two that speak at once take turns, Windows sees to that.</summary>
internal sealed unsafe class WindowsSpeechCall(SpeakCall call) : BackgroundCall
{
	// By their places in the headers of Windows.
	private const int SetVoice = 18;
	private const int Speak = 20;
	private const int SetRate = 28;
	private const int SetVolume = 30;
	private const int WaitUntilDone = 32;

	private const uint Async = 1;
	private const uint StopFirst = 2;
	private const uint IsNotXml = 16;
	private const int NotDoneYet = 1;

	/// <summary>At this rate the voice speaks three times as fast, and a third as fast below zero.</summary>
	private const int FastestRate = 10;

	/// <summary>Only while it speaks: how long it goes on after somebody wants it to end.</summary>
	private const uint LookEveryMs = 30;

	private static readonly Guid _VoiceType = new("96749377-3391-11D2-9EE3-00C04F797396");
	private static readonly Guid _VoiceContract = new("6C44DF74-72B9-4992-A1EC-EF996E0422D4");

	/// <summary>What Windows calls the speed.</summary>
	internal static int RateOf(double speed) =>
		speed > 0 ? Math.Clamp((int)Math.Round(FastestRate * Math.Log(speed, 3)), -FastestRate, FastestRate) : 0;

	private const string Missing = "This PC can't speak: Windows has no voice installed.";

	protected override void GetReady()
	{
		if (WindowsVoices.Names().Count == 0)
		{
			throw new InvalidOperationException(Missing);
		}
	}

	protected override void Work(int number)
	{
		using var use = ComObject.Use();
		using var voice = ComObject.Create(_VoiceType, _VoiceContract) ?? throw new InvalidOperationException(Missing);
		if (call.Voice is { Length: > 0 } name)
		{
			using var chosen = WindowsVoices.Find(name);
			if (chosen.Pointer != 0)
			{
				// One that can't be used leaves the usual one.
				((delegate* unmanaged[Stdcall]<nint, nint, int>)voice[SetVoice])(voice.Pointer, chosen.Pointer);
			}
		}

		((delegate* unmanaged[Stdcall]<nint, int, int>)voice[SetRate])(voice.Pointer, RateOf(call.Speed));
		((delegate* unmanaged[Stdcall]<nint, ushort, int>)voice[SetVolume])(voice.Pointer, (ushort)Math.Round(Math.Clamp(call.Volume, 0.0, 1.0) * 100));
		using var turn = SpeechTurns.OfThisProcess.Begin(call);
		fixed (char* text = call.Text)
		{
			if (Say(voice, text, Async | IsNotXml) < 0)
			{
				throw new InvalidOperationException("This PC can't speak: there is no voice, or no device for the sound.");
			}

			while (((delegate* unmanaged[Stdcall]<nint, uint, int>)voice[WaitUntilDone])(voice.Pointer, LookEveryMs) == NotDoneYet)
			{
				if (IsOver(number))
				{
					Say(voice, null, Async | StopFirst);
					return;
				}

				if (turn.IsTooLong)
				{
					Say(voice, null, Async | StopFirst);
					throw new InvalidOperationException(CallLimits.VoiceNotThrough);
				}
			}
		}
	}

	private static int Say(ComObject voice, char* text, uint how) =>
		((delegate* unmanaged[Stdcall]<nint, char*, uint, uint*, int>)voice[Speak])(voice.Pointer, text, how, null);
}

/// <summary>The voices that are installed.</summary>
public static unsafe class WindowsVoices
{
	private const int GetStringValue = 6;
	private const int SetId = 15;
	private const int EnumTokens = 18;
	private const int Next = 3;

	private static readonly Guid _CategoryType = new("A910187F-0C7A-45AC-92CC-59EDAFB77B53");
	private static readonly Guid _CategoryContract = new("2D3D3845-39AF-4850-BBF9-40B49780011D");

	/// <summary>Where Windows keeps them: the older ones, and those that came with Windows 10.</summary>
	private static readonly string[] _Categories =
	[
		@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices",
		@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices",
	];

	/// <summary>Their names, each once. Empty on a PC that can't speak.</summary>
	public static IReadOnlyList<string> Names()
	{
		using var use = ComObject.Use();
		var names = new List<string>();
		Look(name =>
		{
			if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
			{
				names.Add(name);
			}

			return false;
		});
		return names;
	}

	/// <returns>Without a pointer if there is none like that.</returns>
	internal static ComObject Find(string wanted)
	{
		var exact = Look(name => name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
		return exact.Pointer != 0 ? exact : Look(name => name.Contains(wanted, StringComparison.OrdinalIgnoreCase));
	}

	private static ComObject Look(Func<string, bool> isWanted)
	{
		foreach (var id in _Categories)
		{
			if (ComObject.Create(_CategoryType, _CategoryContract) is not { } made)
			{
				continue;
			}

			using var category = made;
			fixed (char* idText = id)
			{
				nint voicesPointer;
				if (((delegate* unmanaged[Stdcall]<nint, char*, int, int>)category[SetId])(category.Pointer, idText, 0) < 0
				    || ((delegate* unmanaged[Stdcall]<nint, char*, char*, nint*, int>)category[EnumTokens])(category.Pointer, null, null, &voicesPointer) < 0
				    || voicesPointer == 0)
				{
					continue;
				}

				using var voices = new ComObject(voicesPointer);
				nint voicePointer;
				while (((delegate* unmanaged[Stdcall]<nint, uint, nint*, uint*, int>)voices[Next])(voices.Pointer, 1, &voicePointer, null) == 0 && voicePointer != 0)
				{
					var voice = new ComObject(voicePointer);
					if (NameOf(voice) is { } name && isWanted(name))
					{
						return voice;
					}

					voice.Dispose();
				}
			}
		}

		return default;
	}

	private static string? NameOf(ComObject voice)
	{
		char* text;
		// Without a name for the value, it is the one that stands for the voice itself.
		if (((delegate* unmanaged[Stdcall]<nint, char*, char**, int>)voice[GetStringValue])(voice.Pointer, null, &text) < 0 || text is null)
		{
			return null;
		}

		var name = new string(text);
		Marshal.FreeCoTaskMem((nint)text);
		return name.Length > 0 ? name : null;
	}
}