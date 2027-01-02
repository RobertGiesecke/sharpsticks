using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// The steps of MacroMore.cs.
public static partial class PickerSteps
{
	public const string NextPress = "Wait for the next press";
	public const string SayText = "Say a text";
	public const string PlaySound = "Play a sound";
	public const string StartProgram = "Start a program";

	private static IEnumerable<PickerItem> Waits(Workspace work, StepsPlace place, Action<Picked<ModeStep>> done)
	{
		yield return Now("Wait the usual time", $"as set in Defaults, now {MacroStepNames.UsualTime(work.Document, work.DefaultsOfThisPc, work.Layer.Id)}", ["as long as a key is held"], new WaitHeldDto(), done);
		foreach (var (id, _) in SharedSettingLevels.NamedOf(work.Document, BuiltInSharedSettings.Find(SharedSettingTypes.Macros)!.Schema))
		{
			yield return Now($"Wait the time of “{SharedSettingLevels.NameOf(work.Document, id)}”", MacroStepNames.UsualTime(work.Document, work.DefaultsOfThisPc, work.Layer.Id, id), ["as long as a key is held"], new WaitHeldDto { Settings = id }, done);
		}

		if (place == StepsPlace.MacroPress)
		{
			yield return Now(NextPress, "the steps after it run with the next press", ["chain", "sequence", "one after the other"], new WaitForPressDto(), done);
			yield return Now("Wait until it is let go", "the steps after it run then", ["release", "while held", "hold"], new WaitForReleaseDto(), done);
		}
	}

	private static IEnumerable<PickerItem> More(Workspace work, StepsPlace place, Action<Picked<ModeStep>> done)
	{
		yield return Other("Move an axis", "to a position, at once or slowly", () => AxisOf(work, null, done));
		if (place != StepsPlace.InSettings)
		{
			yield return Other(PlaySound, "a file that is kept beside your profiles", () => Sound(work, null, done)) with { Words = ["audio", "wav", "mp3"] };
		}

		yield return Other(SayText, "with a voice of this PC", () => Say(null, place, done)) with { Words = ["text to speech", "speech", "speak", "voice"] };
		if (place == StepsPlace.Mode)
		{
			yield return Now("Say the name of the mode", "also after you rename it", ["text to speech", "speech", "speak", "voice"], new SayDto(), done);
		}

		if (place != StepsPlace.InSettings)
		{
			yield return Other(StartProgram, "this PC asks you first", () => Program(work, null, done)) with { Words = ["run", "launch", "open"] };
			yield return Other("Start another profile", "in place of this one", () => Profile(work, null, done)) with { Words = ["switch profile", "load"] };
		}

		yield return Now("Stop this profile", "like Stop in this window", ["end", "quit"], new StopProfileDto(), done);
	}

	/// <summary>The steps of this file, each as an answer that puts it at the end of the steps for the press of a macro.</summary>
	internal static IEnumerable<PickerItem> Offers(Workspace work, string routeId)
	{
		return [..Waits(work, StepsPlace.MacroPress, Add), ..More(work, StepsPlace.MacroPress, Add)];

		void Add(Picked<ModeStep> step) => work.Edit(document => RouteModifier.Replace(step.Apply(document), routeId,
			route => route is MacroRouteDto macro ? macro with { OnPress = [..macro.OnPress.OrEmpty(), ..step.Value.Actions] } : route));
	}

	/// <summary>A step that needs no answer.</summary>
	private static PickerItem Now(string text, string sub, ImmutableArray<string> words, MacroActionDto step, Action<Picked<ModeStep>> done) =>
		new() { Text = text, Sub = sub, Group = Others, Words = words, Choose = () => Finish(done, [step], null) };

	private static PickerPage AxisOf(Workspace work, MoveAxisDto? current, Action<Picked<ModeStep>> done) =>
		PickerControls.Output(work, "Move which axis?", static control => control is AxisTargetDto, picked =>
		{
			var axis = (AxisTargetDto)picked.Value;
			return Position(current, to => Finish(done, [(current ?? new() { Output = axis.Output, Axis = axis.Axis, To = to }) with { Output = axis.Output, Axis = axis.Axis, To = to }], picked.Prepare));
		}) with { InUse = current is null ? null : PickerExpressions.InUse(work.Document, new AxisTargetDto { Output = current.Output, Axis = current.Axis }) };

	private static PickerPage Position(MoveAxisDto? current, Func<double, PickerPage?> done) => new()
	{
		Title = "Move it where? From -1 to 1, and 0 is the middle",
		IsText = true,
		Hint = "Type a number from -1 to 1, such as 0.5.",
		Start = current is null ? string.Empty : current.To.ToString("0.###", CultureInfo.InvariantCulture),
		Create = typed => double.TryParse(typed.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var to) && to is >= -1.0 and <= 1.0
			? [new() { Text = string.Create(CultureInfo.InvariantCulture, $"Move the axis to {to:0.###}"), IsNew = true, Choose = () => done(to) }]
			: [],
	};

	private static PickerPage Sound(Workspace work, PlaySoundDto? current, Action<Picked<ModeStep>> done)
	{
		return new()
		{
			Title = "Play which sound?",
			Items = [..(work.Calls?.Sounds).OrEmpty().Select(file => new PickerItem { Text = file, Choose = () => Play(file) })],
			InUse = current is null ? null : item => item.Text.Equals(current.File, StringComparison.OrdinalIgnoreCase),
			Hint = "There are no sounds on this PC yet.",
			TakeSound = async (js, args) =>
			{
				var (file, problem) = await SoundSender.SendAsync(js, args);
				if (file is null)
				{
					return new(problem);
				}

				work.Calls?.AddSound(file);
				Play(file);
				return new(null);
			},
		};

		PickerPage? Play(string file) => Finish(done, [(current ?? new() { File = file }) with { File = file }], null);
	}

	private static PickerPage Say(SayDto? current, StepsPlace place, Action<Picked<ModeStep>> done) => new()
	{
		Title = "Say what?",
		IsText = true,
		Hint = "Type what the voice says, such as Landing gear down.",
		Start = current?.Text ?? string.Empty,
		Create = typed => typed.Trim() is { Length: > 0 } text
			? [new() { Text = $"Say “{text}”", IsNew = true, Choose = () => Finish(done, [(current ?? new()) with { Text = text }], null) }]
			: place == StepsPlace.Mode && current is not null
				? [new() { Text = "Say the name of the mode", IsNew = true, Choose = () => Finish(done, [current with { Text = null }], null) }]
				: [],
	};

	private static PickerPage Program(Workspace work, StartProgramDto? current, Action<Picked<ModeStep>> done) => new()
	{
		Title = "Start which program? Its whole path",
		IsText = true,
		Hint = "Type or paste the whole path, such as C:\\Tools\\tool.exe. What comes after it are its arguments.",
		Start = current is null ? string.Empty : MacroStepNames.Command(current),
		Create = typed =>
		{
			if (MacroStepNames.ReadCommand(typed) is not var (program, arguments))
			{
				return [];
			}

			if (ProgramPermission.WhyNot(program) is { } problem)
			{
				return [new() { Text = $"Start {typed.Trim()}", IsNew = true, Refusal = new(problem) { IsSentence = true }, Choose = static () => null }];
			}

			var start = (current ?? new() { Program = program }) with { Program = program, Arguments = arguments };
			return
			[
				new()
				{
					Text = $"Start {MacroStepNames.Command(start)}", IsNew = true,
					Choose = () =>
					{
						Finish(done, [start], null);
						var command = ProgramPermission.Of(work.Document.Id, start);
						return work.Calls?.AnswerTo(command) is ProgramAnswer.Open or ProgramAnswer.Unknown ? ProgramPages.Ask(work, command) : null;
					},
				},
			];
		},
	};

	private static PickerPage Profile(Workspace work, StartProfileDto? current, Action<Picked<ModeStep>> done) => new()
	{
		Title = "Start which profile?",
		Items =
		[
			..ProfileNames.Current.All.Where(profile => !ProfileIds.Comparer.Equals(profile.Id, work.Document.Id))
				.Select(profile => new PickerItem { Text = profile.Name, Choose = () => Finish(done, [new StartProfileDto { Profile = profile.Id }], null) }),
		],
		InUse = current is null ? null : item => item.Text == ProfileNames.Current.Of(current.Profile),
		Hint = "There is no other profile on this PC.",
	};
}
