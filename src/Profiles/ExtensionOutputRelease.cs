namespace SharpSticks.Profiles;

/// <summary>
/// Lets go of the outputs of extensions that a profile may have left on, because its process ended without a word. Only a
/// program with the code of the extensions can do that.
/// </summary>
public static class ExtensionOutputRelease
{
	/// <summary>
	/// What <c>Run</c> needs of a profile: also the devices of the library, because an output can be on one of them. Null if it has
	/// no such outputs. One with a step of an extension may have some that only the code knows.
	/// </summary>
	public static ProfileDocument? NeededFor(LoadedProfile profile) =>
		!profile.Document.ValueOutputs.OrEmpty().IsEmpty || CustomOutputUses.IsIn(profile.Document) || CustomOutputUses.Steps(profile.Document).Any(static step => step is CustomActionDto)
			? profile.Document with { DeviceFile = null, Devices = profile.Devices }
			: null;

	/// <summary>Opens each of them, sets it off and closes it.</summary>
	/// <param name="document">From <see cref="NeededFor"/>.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <param name="synthesizer">For outputs that press keys.</param>
	/// <param name="failed">Gets what goes wrong with one of them. The others are released all the same.</param>
	public static void Run(ProfileDocument document, CustomKinds customTypes, IInputSynthesizer? synthesizer, Action<Exception> failed) =>
		Run(LoadedProfile.FromDocument(document), customTypes, synthesizer, failed);

	internal static void Run(LoadedProfile profile, CustomKinds customTypes, IInputSynthesizer? synthesizer, Action<Exception> failed)
	{
		var document = profile.Document;
		var trial = new ProfileCompiler.Trial(profile, customTypes.Runnable);
		var targets = new HashSet<ButtonTarget>();
		foreach (var target in CustomOutputUses.Of(document, customTypes))
		{
			Try(() => targets.Add((ButtonTarget)trial.Create(target)));
		}

		foreach (var step in CustomOutputUses.Steps(document).OfType<CustomActionDto>())
		{
			Try(() => ((IMacroAction)trial.Create(step)).FillTargets(targets));
		}

		var connections = new OpenConnections();
		var context = new Context(synthesizer, connections);
		foreach (var target in targets.Where(static target => target.IsOfExtension))
		{
			Try(() =>
			{
				var sink = target.CreateRuntimeSink(context);
				using (sink as IDisposable)
				{
					sink.SetButtonState(false);
				}
			});
		}

		foreach (var output in document.ValueOutputs.OrEmpty().Where(static output => !output.Rules.OrEmpty().IsEmpty))
		{
			Try(() =>
			{
				var open = ((OutputTarget)trial.Create(output)).WithRules([]).Open(context);
				using (open.Sink as IDisposable)
				{
					open.Release();
				}
			});
		}

		Try(connections.Dispose);

		void Try(Action action)
		{
			try
			{
				action();
			}
			// It is the code of somebody else, and the other outputs don't depend on it.
			catch (Exception exception)
			{
				failed(exception);
			}
		}
	}

	private sealed class Context(IInputSynthesizer? synthesizer, OpenConnections connections) : IButtonSinkContext, IButtonStateSink, IOutputSinkContext
	{
		public IInputSynthesizer? Synthesizer => synthesizer;

		public TClient Open<TClient>(Connection<TClient> connection) where TClient : class, IDisposable => connections.Open(connection);

		/// <summary>The buttons of output devices are released by the app.</summary>
		public IButtonStateSink CreateOutputButtonSink(OutputButtonBinding binding) => this;

		public void SetButtonState(bool pressed)
		{
		}
	}
}

