using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;


// The types that an imported script declares itself (app design, "A modifier that comes with an imported script"). A
// profile can't use a script's code, so they become an extension, or the user's own code.
public sealed partial class EditorSession
{
	/// <summary>What the last script gave, and its own types. Under the gate of the script.</summary>
	private (string Text, ScriptClasses Classes)? _Exported;

	private void Remember(IScriptImporter scripts, string path, string text)
	{
		var classes = scripts.ReadScript(path) is { } source ? ScriptClasses.Read(path, source) : null;
		lock (_ScriptGate)
		{
			_Exported = classes is null ? null : (text, classes);
		}
	}

	/// <summary>
	/// Has the import use the script's own types. If the user has to say how, the answer is a question: <c>classes</c> with
	/// the <c>types</c> and a <c>suggested</c> id. The next request then has <c>code</c>: null to leave the types unknown, or
	/// <c>package</c>, <c>scope</c> and, if the user takes the code over, <c>copy</c>.
	/// </summary>
	/// <returns>The question, or null if there is none.</returns>
	private string? TakeClasses(ref ProfileDocument document, string text, JsonElement root, long? id)
	{
		(string Text, ScriptClasses Classes)? exported;
		lock (_ScriptGate)
		{
			exported = _Exported;
		}

		if (exported is not { Classes: var classes } || exported.Value.Text != text || Services is not { Custom: { } custom, Builds.Packages: { } packages })
		{
			return null;
		}

		// Imported before. The user has answered then.
		var solution = custom.Solutions().FirstOrDefault(solution => solution is { IsOld: false, IsTrusted: true, Script: { } script }
			&& string.Equals(script.Path, classes.Path, StringComparison.OrdinalIgnoreCase));
		var isGlobal = false;
		if (solution is not null)
		{
			if (solution.Script is { State: ScriptState.Changed })
			{
				custom.TakeScript(solution, classes);
			}

			isGlobal = packages.Global.Any(package => package.Is(solution.Id));
		}
		else if (!root.TryGetProperty("code", out var code))
		{
			var name = document.Name;
			return Reply(id, json =>
			{
				json.WriteStartObject("classes");
				json.WriteStartArray("types");
				foreach (var type in classes.Types)
				{
					json.WriteStringValue(type);
				}

				json.WriteEndArray();
				json.WriteString("suggested", custom.Suggest(name));
				json.WriteEndObject();
			});
		}
		else if (code.ValueKind != JsonValueKind.Object)
		{
			return null;
		}
		else
		{
			isGlobal = Text(code, "scope") == GlobalScope;
			solution = custom.CreateFrom(PackageId(code), classes, code.TryGetProperty("copy", out var copy) && copy.ValueKind == JsonValueKind.True);
		}

		// The same in every import: each build has another version, which is nothing that the script has changed.
		var package = new PackageDto { Id = solution.Id, Version = PackageDto.NothingBuilt, Follow = true };
		document = WithPackage(document, package.Id, classes.Types.Contains);
		if (!isGlobal)
		{
			document = document with { Packages = With(document.Packages.OrEmpty(), package) };
		}
		else if (!packages.Global.Any(other => other.Is(package.Id)))
		{
			packages.ChangeGlobal(all => With(all, package));
		}

		TellExtensions();
		return null;
	}

	/// <summary>The extension gets the code that its script has now.</summary>
	private string TakeScriptAgain(ICustomCode custom, JsonElement root, long? id)
	{
		var packageId = PackageId(root);
		var solution = SolutionOf(custom, packageId);
		if (solution is not { IsTrusted: true, Script: { IsCopy: false } script })
		{
			throw Refused("extension.script", $"{packageId} isn’t packed from a script.");
		}

		var classes = Services.Scripts?.ReadScript(script.Path) is { } text ? ScriptClasses.Read(script.Path, text) : null;
		custom.TakeScript(solution, classes ?? throw Refused("extension.script", $"{script.Path} isn’t there anymore, or has no types for profiles."));
		TellExtensions();
		return Reply(id, json => json.WriteString("package", solution.Id));
	}
}
