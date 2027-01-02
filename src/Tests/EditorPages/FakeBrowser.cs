// BL0016: this is the browser, it doesn't call one.
#pragma warning disable BL0016

using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using SharpSticks.App;
using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// The parts of a browser that the editor asks for: elements by their id or a selector, the focus, the storage and the history.
/// It has no layout: every element is at 0, 0 and has no size, only the pane of the pictures knows how much room it has. Checks of places, widths, scrolling and dragging need a real one.
/// </summary>
internal sealed class FakeBrowser : BrowserObject, IJSInProcessRuntime
{
	// What a script of the page has set. Blazor doesn't know of it.
	private readonly Dictionary<ElementPath, Dictionary<string, string>> _Set = [];

	/// <summary>How far the lists are scrolled by a test. What the page itself scrolls is not known here.</summary>
	public Dictionary<ElementPath, double> Scrolled { get; } = [];

	/// <summary>Where a test says that an element is in the window. All others are at 0.</summary>
	public Dictionary<ElementPath, double> Tops { get; } = [];

	/// <summary>How high those elements are that aren't flat.</summary>
	public Dictionary<ElementPath, double> Heights { get; } = [];

	/// <summary>The same for their width.</summary>
	public Dictionary<ElementPath, double> Widths { get; } = [];

	/// <summary>How far from the left edge of the window those are that aren't there.</summary>
	public Dictionary<ElementPath, double> Lefts { get; } = [];

	// What a field shows, and what the page had given it then.
	private readonly Dictionary<ElementPath, (string? Given, string Shown)> _Typed = [];
	private readonly Dictionary<string, string> _Local = [];
	private readonly Dictionary<string, string> _Session = [];
	private readonly PicturesScript _Pictures = new();
	private readonly WindowScript _Window = new();
	private ElementPath? _Focus;

	public PageRenderer Renderer { get; set; } = null!;
	public PageNavigation Navigation { get; } = new();

	/// <summary>The element of the event that is handled right now.</summary>
	public PageElement? EventTarget { get; set; }

	/// <summary>What the pointer is on.</summary>
	public PageElement? Hovered { get; set; }

	/// <summary>The page has kept the browser from handling the last event too.</summary>
	public bool IsPrevented { get; set; }

	/// <summary>The whole text of this field is selected, so that typing replaces it.</summary>
	public ElementPath? Selected { get; set; }

	/// <summary>Events that a script has caused. They are raised after the one that is handled now.</summary>
	public Queue<(ElementPath Path, string Name, EventArgs Args)> Caused { get; } = [];

	/// <summary>The element that gets the events of the pointer until it is let go, wherever it is.</summary>
	public ElementPath? Captured { get; set; }

	/// <summary>Null while the page itself has it, as after the element with the focus is gone.</summary>
	public PageElement? Focused => _Focus is { } path ? Renderer.At(path) : null;

	/// <summary>What is in the storage that stays.</summary>
	public string? Local(string key) => _Local.GetValueOrDefault(key);

	/// <summary>A page is loaded. Only the storage and the history stay.</summary>
	public void Clear()
	{
		_Set.Clear();
		Scrolled.Clear();
		Tops.Clear();
		Heights.Clear();
		Widths.Clear();
		Lefts.Clear();
		_Typed.Clear();
		Caused.Clear();
		(_Focus, Hovered, Selected, EventTarget, IsPrevented) = (null, null, null, null, false);
		AsksBeforeLeaving = false;
	}

	/// <summary>The page has told the browser to ask before it is closed.</summary>
	public bool AsksBeforeLeaving { get; private set; }

	/// <summary>How often the page has loaded itself again.</summary>
	public int Reloads { get; private set; }

	/// <summary>How often the page has asked for the window of the browser for printing.</summary>
	public int Prints { get; private set; }

	public string? Clipboard { get; private set; }

	/// <summary>Adds what Blazor's own tree doesn't have.</summary>
	public void Complete(PageElement body)
	{
		foreach (var element in body.Descendants)
		{
			element.IsFocused = element.Path == _Focus;
			if (_Typed.TryGetValue(element.Path, out var typed))
			{
				if (typed.Given == element["value"])
				{
					element.Set("value", typed.Shown);
				}
				else
				{
					_Typed.Remove(element.Path);
				}
			}

			if (_Set.TryGetValue(element.Path, out var set))
			{
				foreach (var (name, value) in set)
				{
					element.Set(name, value);
				}
			}
		}
	}

	/// <summary>Puts a text into a field. It stays there until the page gives the field another one.</summary>
	public void Type(PageElement field, string text)
	{
		_Typed[field.Path] = (_Typed.TryGetValue(field.Path, out var before) ? before.Given : field["value"], text);
		Renderer.Forget();
	}

	/// <summary>What is selected in the field where somebody writes. Null if the caret is at the end of it.</summary>
	public (ElementPath Path, int From, int To)? Range { get; set; }

	/// <summary>What is selected in a field. All of it after "select", and otherwise the caret is at the end, if nobody has moved it.</summary>
	public (int From, int To) RangeIn(PageElement field) => Selected == field.Path ? (0, field.Value.Length)
		: Range is var (path, from, to) && path == field.Path ? (Math.Min(from, field.Value.Length), Math.Min(to, field.Value.Length)) : (field.Value.Length, field.Value.Length);

	/// <summary>The page has got the text of a field, so the field shows what the page has made of it.</summary>
	public void Settle(ElementPath path)
	{
		if (_Typed.TryGetValue(path, out var typed) && typed.Given is not null)
		{
			_Typed.Remove(path);
			Renderer.Forget();
		}
	}

	public void Focus(PageElement? element)	{
		if (element?.Path == _Focus || element?.IsDisabled == true)
		{
			return;
		}

		Selected = null;
		if (Focused is { } before)
		{
			before.IsFocused = false;
			Caused.Enqueue((before.Path, "onblur", new FocusEventArgsOf("blur")));
			Caused.Enqueue((before.Path, "onfocusout", new FocusEventArgsOf("focusout")));
		}

		_Focus = element?.Path;
		if (Focused is { } now)
		{
			// Nothing else of the page is different, so it isn't read again.
			now.IsFocused = true;
		}

		if (element is not null)
		{
			Caused.Enqueue((element.Path, "onfocus", new FocusEventArgsOf("focus")));
			Caused.Enqueue((element.Path, "onfocusin", new FocusEventArgsOf("focusin")));
		}
	}

	private sealed class FocusEventArgsOf : Microsoft.AspNetCore.Components.Web.FocusEventArgs
	{
		public FocusEventArgsOf(string type) => Type = type;
	}

	protected override object? Wrap(object? result) => Wrapped(result);

	private object? Wrapped(object? result) => result switch
	{
		PageElement element => new ElementObject(this, element),
		IEnumerable<PageElement> elements => new ListObject(this, [..elements]),
		_ => result,
	};

	protected override object? Call(string name, object?[] args)
	{
		switch (name)
		{
			case "document.getElementById":
				return Renderer.Page.Descendants.FirstOrDefault(element => element.Id == (string)args[0]!);
			case "document.querySelector":
				return Renderer.Page.Find((string)args[0]!);
			case "document.querySelectorAll":
				return Renderer.Page.All((string)args[0]!);
			case "document.hasFocus":
				return true;
			case "document.elementFromPoint":
				return Hovered;
			case "getSelection":
				return null;
			case "localStorage.getItem":
				return _Local.GetValueOrDefault((string)args[0]!);
			case "localStorage.setItem":
				_Local[(string)args[0]!] = (string)args[1]!;
				return null;
			case "sessionStorage.getItem":
				return _Session.GetValueOrDefault((string)args[0]!);
			case "sessionStorage.setItem":
				_Session[(string)args[0]!] = (string)args[1]!;
				return null;
			case "sessionStorage.removeItem":
				_Session.Remove((string)args[0]!);
				return null;
			case "history.replaceState":
				return null;
			case "print":
				Prints++;
				return null;
			case "navigator.clipboard.writeText":
				Clipboard = (string)args[0]!;
				return null;
			case "Blazor._internal.InputFile.init":
				// What the browser calls is Blazor's own. The field behind it is all that a test needs.
				var callbacks = args[0]!.GetType().GetProperty("Value")!.GetValue(args[0])!;
				_FileField = (InputFile)callbacks.GetType().GetField("_callbacks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(callbacks)!;
				return null;
			case "history.go":
				Navigation.Go((int)args[0]!);
				return null;
			case "Blazor._internal.domWrapper.focus":
				var id = ((ElementReference)args[0]!).Id;
				Focus(Renderer.Page.Descendants.FirstOrDefault(element => element.ReferenceId == id)
				      ?? throw new JSException("The element to focus is not in the page."));
				return null;
			case "import":
				return (string)args[0]! switch
				{
					// The pointer is never moved.
					"./pointer.js" => new SilentObject { Results = { ["moved"] = new TaskCompletionSource().Task } },
					"./pictures.js" => _Pictures,
					"./packages.js" => new PackagesScript(Packages),
					"./sounds.js" => Sounds,
					"./focus.js" => _Window,
					var other => throw Unknown(other),
				};
			case "new Event":
				return new EventObject(this, (string)args[0]!);
			case "location.reload":
				Reloads++;
				return null;
			case "sharpsticksTheme":
				return null;
			case "sharpsticksAsksBeforeLeaving":
				AsksBeforeLeaving = (bool)args[0]!;
				return null;
			default:
				throw Unknown(name);
		}
	}

	protected override object? Get(string name) => name switch
	{
		"document.activeElement" => Focused ?? Renderer.Page,
		"window.event" => EventTarget is null ? null : new EventObject(this, string.Empty),
		"history.state" => Navigation.State,
		"screen.height" or "innerHeight" => 900.0,
		"innerWidth" => 1440.0,
		_ => throw Unknown(name),
	};

	private sealed class EventObject(FakeBrowser browser, string type) : BrowserObject
	{
		public string Type { get; } = type;

		protected override object? Wrap(object? result) => browser.Wrapped(result);

		protected override object? Call(string name, object?[] args)
		{
			if (name != "preventDefault")
			{
				throw Unknown(name);
			}

			browser.IsPrevented = true;
			return null;
		}

		protected override object? Get(string name) => name switch
		{
			"target" => browser.EventTarget,
			"pointerType" => "mouse",
			"defaultPrevented" => browser.IsPrevented,
			_ => throw Unknown(name),
		};
	}

	private InputFile? _FileField;

	/// <summary>Another window comes in front of the page's, or that one comes back. It is in front at first.</summary>
	public void Show(bool isInFront) => _Window.Page!.OnFocus(isInFront);

	private sealed class WindowScript : BrowserObject
	{
		public Editor? Page { get; private set; }

		protected override object? Call(string name, object?[] args)
		{
			Page = ((DotNetObjectReference<Editor>)args[0]!).Value;
			return true;
		}
	}

	/// <summary>The user chooses a file in the field for files that was shown last.</summary>
	public Task GiveFileAsync(string name, byte[] content) => _FileField!.OnChange.InvokeAsync(new([new ChosenFile(name, content)]));

	private sealed class ChosenFile(string name, byte[] content) : IBrowserFile
	{
		public string Name => name;
		public DateTimeOffset LastModified => default;
		public long Size => content.Length;
		public string ContentType => string.Empty;

		public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
			content.Length <= maxAllowedSize ? new MemoryStream(content) : throw new IOException("The file is too large.");
	}

	/// <summary>What the page has given the user as files.</summary>
	public List<(string Name, byte[] Content)> Downloads => _Pictures.Downloads;

	/// <summary>What the app would give and take over HTTP.</summary>
	public PictureFiles PictureFiles { set => _Pictures.Files = value; }

	/// <summary>The pictures with a transparent background.</summary>
	public HashSet<string> ClearPictures => _Pictures.Clear;

	/// <summary>What a picture is stored as without its background. Null if that can't be removed.</summary>
	public string? PictureClearsTo { set => _Pictures.ClearsTo = value; }

	/// <inheritdoc cref="PicturesScript.CutsTo"/>
	public (string First, string Second)? PictureCutsTo { set => _Pictures.CutsTo = value; }

	/// <summary>What of all pictures is the device, see DeviceShape.</summary>
	public double[][] DeviceRows { set => _Pictures.DeviceRows = value; }

	/// <summary>How bright all pictures are, see PictureGround.</summary>
	public double[][] Light { set => _Pictures.Light = value; }

	/// <summary>Where the app would keep the package files that the page sends over HTTP.</summary>
	public SentPackages Packages { get; set; } = null!;

	private sealed class PackagesScript(SentPackages packages) : BrowserObject
	{
		protected override object? Call(string name, object?[] args)
		{
			var content = (byte[])args[0]!;
			return new PackageSender.SentReply(packages.SaveAsync(new MemoryStream(content), content.Length).GetAwaiter().GetResult(), null);
		}
	}

	/// <summary>Where the app would keep the sounds that the page sends over HTTP, and what the page has played.</summary>
	public SoundsScript Sounds { get; set; } = null!;

	internal sealed class SoundsScript(SoundFiles sounds) : BrowserObject
	{
		public List<(string Name, double Volume)> Heard { get; } = [];

		protected override object? Call(string name, object?[] args)
		{
			var file = (string)args[0]!;
			switch (name)
			{
				case "bytes":
					return sounds.Find(file) is { } path ? File.ReadAllBytes(path) : null;
				case "store":
					var (stored, refusal) = sounds.Save(file, (byte[])args[1]!);
					return new PackageSender.SentReply(stored, refusal);
				case "hear":
					Heard.Add((file, (double)args[1]!));
					return null;
				default:
					throw new ArgumentException($"The script has no {name}.");
			}
		}
	}

	/// <summary>How often the page has asked for the file of a picture.</summary>
	public int PicturesAsked => _Pictures.Asked;

	/// <summary>The script has uploaded a picture that was chosen, dropped or pasted.</summary>
	public void GivePicture(string file, bool isChosen) => _Pictures.Give(file, isChosen);

	/// <summary>Somebody has dragged the border of the pictures or of the window.</summary>
	public void ResizePictures(double width, double height) => _Pictures.Resize(width, height);

	/// <summary>The script of the pictures. It says how much room they have, and asks the app for their files.</summary>
	private sealed class PicturesScript : BrowserObject
	{
		private DotNetObjectReference<PicturesPane>? _Pane;

		public PictureFiles Files { get; set; } = null!;
		public List<(string Name, byte[] Content)> Downloads { get; } = [];
		public int Asked { get; private set; }

		/// <summary>The pictures with a transparent background.</summary>
		public HashSet<string> Clear { get; } = [];

		/// <summary>What a picture is stored as without its background. Null if that can't be removed.</summary>
		public string? ClearsTo { get; set; }

		/// <summary>What the two parts of a picture that is cut are stored as. Null if that isn’t possible.</summary>
		public (string First, string Second)? CutsTo { get; set; }

		/// <summary>Where the device is in each row of a picture, see DeviceShape. Empty if nobody can tell.</summary>
		public double[][] DeviceRows { get; set; } = [];
		public double[][] Light { get; set; } = [];

		public void Give(string file, bool isChosen)
		{
			using var result = JsonDocument.Parse($$"""{ "file": "{{file}}", "width": 800, "height": 600, "chosen": {{(isChosen ? "true" : "false")}} }""");
			_Pane!.Value.OnPicture(result.RootElement.Clone());
		}

		public void Resize(double width, double height) => _Pane!.Value.OnSize(width, height);

		protected override object? Call(string name, object?[] args)
		{
			switch (name)
			{
				case "watch":
					_Pane = (DotNetObjectReference<PicturesPane>)args[2]!;
					return this;
				case "measure":
					_Pane!.Value.OnSize(740.0, 420.0);
					return null;
				case "show":
					Asked++;
					return Files.Find((string)args[0]!) is null ? null : $"blob:{args[0]}";
				case "isClear":
					return Clear.Contains((string)args[0]!);
				case "clear":
					var cleared = ClearsTo is { } file ? $$"""{ "file": "{{file}}", "width": 800, "height": 600 }""" : """{ "message": "It isn’t of one color." }""";
					using (var result = JsonDocument.Parse(cleared))
					{
						return result.RootElement.Clone();
					}

				case "placesOf":
					// The device is in the middle, from a tenth of the width downwards.
					using (var tops = JsonDocument.Parse($$"""{ "tops": [{{string.Join(',', Enumerable.Range(0, 100).Select(static column => column is >= 40 and < 60 ? "0.1" : "-1"))}}], "base": { "x": 0.45, "y": 0.7, "radius": 0.08 }, "rows": {{JsonSerializer.Serialize(DeviceRows)}}, "light": {{JsonSerializer.Serialize(Light)}} }"""))
					{
						return tops.RootElement.Clone();
					}

				case "cutAt":
					using (var place = JsonDocument.Parse("""{ "at": 0.4, "isAcross": false }"""))
					{
						return place.RootElement.Clone();
					}

				case "cut":
					// A straight line from top to bottom is all that it can do.
					var at = ((double[])args[1]!)[0];
					var parts = CutsTo is var (one, other) ? $$"""{ "parts": [{{Part(one, 0.0, at)}}, {{Part(other, at, 1.0)}}] }""" : """{ "message": "It isn’t here." }""";
					using (var result = JsonDocument.Parse(parts))
					{
						return result.RootElement.Clone();
					}

					static string Part(string file, double left, double right) =>
						FormattableString.Invariant($$"""{ "file": "{{file}}", "width": {{(int)Math.Round((right - left) * 800.0)}}, "height": 600, "left": {{left}}, "top": 0, "across": {{right - left}}, "down": 1 }""");

				case "bytes":
					return Files.Find((string)args[0]!) is { } path ? File.ReadAllBytes(path) : null;
				case "store":
					return Files.Save((byte[])args[0]!).Name;
				case "download":
					Downloads.Add(((string)args[0]!, (byte[])args[1]!));
					return null;
				default:
					return null;
			}
		}
	}

	private sealed class ListObject(FakeBrowser browser, IReadOnlyList<PageElement> elements) : BrowserObject
	{
		protected override object? Wrap(object? result) => browser.Wrapped(result);

		protected override object? Call(string name, object?[] args) =>
			name == "item" ? elements.ElementAtOrDefault((int)args[0]!) : throw Unknown(name);

		protected override object? Get(string name) => name == "length" ? elements.Count : throw Unknown(name);
	}

	private sealed class ElementObject(FakeBrowser browser, PageElement element) : BrowserObject
	{
		protected override object? Wrap(object? result) => browser.Wrapped(result);

		// The object goes on when the page changes, so it shows the element as it is now.
		private PageElement Now => browser.Renderer.At(element.Path) ?? element;

		protected override object? Call(string name, object?[] args)
		{
			switch (name)
			{
				case "focus":
					browser.Focus(Now);
					return null;
				case "setSelectionRange":
					browser.Selected = null;
					browser.Range = (element.Path, (int)args[0]!, (int)args[1]!);
					return null;
				case "select":
					browser.Selected = element.Path;
					return null;
				case "click":
					if (Now is not { IsDisabled: false } now)
					{
						return null;
					}

					browser.Caused.Enqueue((element.Path, "onclick", new Microsoft.AspNetCore.Components.Web.MouseEventArgs { Type = "click" }));
					if (now["type"] is "checkbox" or "radio")
					{
						browser.Caused.Enqueue((element.Path, "onchange", new ChangeEventArgs { Value = !now.IsChecked }));
					}

					return null;
				case "dispatchEvent":
					browser.Caused.Enqueue((element.Path, $"on{((EventObject)args[0]!).Type}", new ChangeEventArgs { Value = Now.Value }));
					browser.Settle(element.Path);
					return true;
				case "matches":
					return Now.Matches((string)args[0]!);
				case "closest":
					return Now.Closest((string)args[0]!);
				case "querySelector":
					return Now.Find((string)args[0]!);
				case "querySelectorAll" or "getElementsByTagName":
					return Now.All((string)args[0]!);
				case "isSameNode":
					return args[0] is ElementObject other && other.Is(element);
				case "getAttribute":
					return Now[(string)args[0]!];
				case "setAttribute":
					if (!browser._Set.TryGetValue(element.Path, out var set))
					{
						browser._Set[element.Path] = set = [];
					}

					set[(string)args[0]!] = (string)args[1]!;
					browser.Renderer.Forget();
					return null;
				case "removeAttribute":
					browser._Set.GetValueOrDefault(element.Path)?.Remove((string)args[0]!);
					browser.Renderer.Forget();
					return null;
				case "checkVisibility":
					return Now.Closest("[hidden]") is null;
				case "getBoundingClientRect":
					var top = browser.Tops.GetValueOrDefault(element.Path);
					var height = browser.Heights.GetValueOrDefault(element.Path);
					var width = browser.Widths.GetValueOrDefault(element.Path);
					var left = browser.Lefts.GetValueOrDefault(element.Path);
					return new { left, top, right = left + width, bottom = top + height, width, height, x = left, y = top };
				case "setPointerCapture":
					browser.Captured = element.Path;
					return null;
				case "scrollIntoView" or "scrollBy":
					return null;
				default:
					throw Unknown(name);
			}
		}

		private bool Is(PageElement other) => element.Path == other.Path;

		protected override object? Get(string name) => name switch
		{
			"id" => Now.Id ?? string.Empty,
			"tagName" => Now.Tag.ToUpperInvariant(),
			"type" => Now["type"] ?? "text",
			"href" => Now["href"],
			"disabled" => Now.IsDisabled,
			"checked" => Now.IsChecked,
			"selected" => Now is var option && option.Closest("select")?.Value == option.Value,
			"isConnected" => browser.Renderer.At(element.Path) is not null,
			"textContent" => Now.RawText,
			"text" => Now.Text,
			"value" => Now.Value,
			"selectionStart" => browser.RangeIn(Now).From,
			"selectionEnd" => browser.RangeIn(Now).To,
			"options" => Now.All("option"),
			"parentElement" => Now.Parent,
			"lastElementChild" => Now.Children.LastOrDefault(),
			"labels" => Now.Closest("label") is { } label ? (IEnumerable<PageElement>)[label] : [],
			"style" => new SilentObject(),
			"scrollTop" => browser.Scrolled.GetValueOrDefault(element.Path),
			"scrollLeft" or "scrollWidth" or "scrollHeight" or "clientWidth" or "clientHeight" or "offsetTop" or "offsetHeight" => 0.0,
			_ => throw Unknown(name),
		};

		protected override void Set(string name, object? value)
		{
			if (name == "value")
			{
				browser.Type(Now, (string)value!);
			}
			else if (name == "indeterminate")
			{
				Call(value is true ? "setAttribute" : "removeAttribute", ["data-mixed", "true"]);
			}
			else if (name is not ("scrollTop" or "scrollLeft"))
			{
				throw Unknown(name);
			}
		}
	}
}

/// <summary>The address and the history of the browser.</summary>
internal sealed class PageNavigation : NavigationManager
{
	private readonly List<(string Uri, string? State)> _Entries = [];
	private int _At;

	public PageNavigation()
	{
		const string address = "http://localhost:1/";
		Initialize(address, $"{address}#token={EditorHost.Token}");
		_Entries.Add((Uri, null));
	}

	/// <summary>Blazor wraps what the page gives to an entry.</summary>
	public JsonElement State => _Entries[_At].State is { } state ? JsonSerializer.SerializeToElement(new { userState = state }) : default;

	protected override void NavigateToCore(string uri, NavigationOptions options)
	{
		if (!options.ReplaceHistoryEntry)
		{
			_Entries.RemoveRange(++_At, _Entries.Count - _At);
			_Entries.Add(default);
		}

		_Entries[_At] = (ToAbsoluteUri(uri).AbsoluteUri, options.HistoryEntryState);
		Uri = _Entries[_At].Uri;
	}

	/// <summary>Somebody opens a link to the page in this tab.</summary>
	public void Open(string link)
	{
		NavigateToCore($"{BaseUri}#token={EditorHost.Token}&{link}", default(NavigationOptions));
		NotifyLocationChanged(isInterceptedLink: false);
	}

	public void Go(int by)
	{
		if (_At + by >= 0 && _At + by < _Entries.Count)
		{
			_At += by;
			Uri = _Entries[_At].Uri;
			NotifyLocationChanged(isInterceptedLink: false);
		}
	}
}
