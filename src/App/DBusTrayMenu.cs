using Tmds.DBus.Protocol;

namespace SharpSticks.App;

/// <summary>The menu of the tray icon as a desktop asks for it (com.canonical.dbusmenu).</summary>
/// <param name="connection">Where the signals go.</param>
/// <param name="menu">What is in it.</param>
/// <param name="say">What went wrong with a line that was chosen.</param>
internal sealed class DBusTrayMenu(DBusConnection connection, TrayMenu menu, Action<string> say) : DBusObject
{
	public const string MenuPath = "/MenuBar";
	public const string Interface = "com.canonical.dbusmenu";

	private const int Root = 0;
	private const int FirstSeparator = 50;
	private const int FirstProfile = 100;

	/// <summary>The menus that open beside a line, each with as many numbers as <see cref="MoreNumbers"/>.</summary>
	private const int FirstMore = 1_000_000;
	private const int MoreNumbers = 1000;

	/// <summary>A line as the desktop sees it.</summary>
	/// <param name="Id">Its number.</param>
	/// <param name="Line">What it is.</param>
	/// <param name="Parent">The line beside which it opens, or <see cref="Root"/>.</param>
	private readonly record struct Item(int Id, TrayLine Line, int Parent = Root)
	{
		// A profile that only has another state is not the same line, and one that only has another object is.
		public bool Equals(Item other) => Id == other.Id && Line.Text == other.Line.Text && Line.IsChecked == other.Line.IsChecked && Line.IsEnabled == other.Line.IsEnabled;
		public override int GetHashCode() => Id;
	}

	private sealed record State(uint Revision, TrayMenu.Shown Shown, ImmutableArray<Item> Items);

	private readonly Lock _Gate = new();
	private State? _State;

	/// <summary>
	/// By path. A profile keeps its number as long as the app runs, so that a click in a menu that was opened before another profile came
	/// still means the same one.
	/// </summary>
	private readonly Dictionary<string, int> _Profiles = new(StringComparer.Ordinal);

	public override string Path => MenuPath;

	protected override ReadOnlyMemory<byte> Description { get; } = """
		<interface name="com.canonical.dbusmenu">
		  <property name="Version" type="u" access="read"/>
		  <property name="TextDirection" type="s" access="read"/>
		  <property name="Status" type="s" access="read"/>
		  <property name="IconThemePath" type="as" access="read"/>
		  <method name="GetLayout">
		    <arg type="i" name="parentId" direction="in"/><arg type="i" name="recursionDepth" direction="in"/><arg type="as" name="propertyNames" direction="in"/>
		    <arg type="u" name="revision" direction="out"/><arg type="(ia{sv}av)" name="layout" direction="out"/>
		  </method>
		  <method name="GetGroupProperties">
		    <arg type="ai" name="ids" direction="in"/><arg type="as" name="propertyNames" direction="in"/><arg type="a(ia{sv})" name="properties" direction="out"/>
		  </method>
		  <method name="GetProperty"><arg type="i" name="id" direction="in"/><arg type="s" name="name" direction="in"/><arg type="v" name="value" direction="out"/></method>
		  <method name="Event">
		    <arg type="i" name="id" direction="in"/><arg type="s" name="eventId" direction="in"/><arg type="v" name="data" direction="in"/><arg type="u" name="timestamp" direction="in"/>
		  </method>
		  <method name="EventGroup"><arg type="a(isvu)" name="events" direction="in"/><arg type="ai" name="idErrors" direction="out"/></method>
		  <method name="AboutToShow"><arg type="i" name="id" direction="in"/><arg type="b" name="needUpdate" direction="out"/></method>
		  <method name="AboutToShowGroup">
		    <arg type="ai" name="ids" direction="in"/><arg type="ai" name="updatesNeeded" direction="out"/><arg type="ai" name="idErrors" direction="out"/>
		  </method>
		  <signal name="ItemsPropertiesUpdated"><arg type="a(ia{sv})" name="updatedProps"/><arg type="a(ias)" name="removedProps"/></signal>
		  <signal name="LayoutUpdated"><arg type="u" name="revision"/><arg type="i" name="parent"/></signal>
		  <signal name="ItemActivationRequested"><arg type="i" name="id"/><arg type="u" name="timestamp"/></signal>
		</interface>
		"""u8.ToArray();

	protected override KeyValuePair<string, VariantValue>[] Properties() =>
	[
		new("Version", 3u),
		new("TextDirection", "ltr"),
		new("Status", "normal"),
		new("IconThemePath", new Array<string>().AsVariantValue()),
	];

	/// <summary>Looks at the profiles again, and tells the desktop if the menu is another one now.</summary>
	/// <returns>Whether it is.</returns>
	public bool Update()
	{
		var (state, isNew) = Look();
		if (isNew)
		{
			using var writer = connection.GetMessageWriter();
			writer.WriteSignalHeader(null, Path, Interface, "LayoutUpdated", "ui");
			writer.WriteUInt32(state.Revision);
			writer.WriteInt32(Root);
			connection.TrySendMessage(writer.CreateMessage());
		}

		return isNew;
	}

	private (State State, bool IsNew) Look()
	{
		lock (_Gate)
		{
			var shown = menu.Read();
			var separators = 0;
			var all = ImmutableArray.CreateBuilder<Item>();
			foreach (var line in shown.Lines)
			{
				var id = line switch
				{
					{ Profile: { } profile } => IdOf(profile.Path),
					// The same for the same profile, as with the profiles themselves.
					{ Request: { } request } => FirstMore + IdOf(request.Profile.Path) * MoreNumbers,
					{ Command: TrayCommand.None } => FirstSeparator + separators++,
					_ => (int)line.Command,
				};
				all.Add(new(id, line));
				foreach (var (index, more) in line.More.IsDefault ? [] : line.More.Index())
				{
					all.Add(new(id + 1 + index, more, id));
				}
			}

			var items = all.DrainToImmutable();
			if (_State is { } last && last.Items.SequenceEqual(items))
			{
				// What is behind a line may still be newer, such as the profile that "Stop" means.
				_State = last with { Shown = shown, Items = items };
				return (_State, false);
			}

			_State = new((_State?.Revision ?? 0) + 1, shown, items);
			return (_State, true);
		}
	}

	private int IdOf(string path)
	{
		if (!_Profiles.TryGetValue(path, out var id))
		{
			_Profiles.Add(path, id = FirstProfile + _Profiles.Count);
		}

		return id;
	}

	private State Current
	{
		get
		{
			lock (_Gate)
			{
				return _State ?? Look().State;
			}
		}
	}

	/// <summary>Does what a line of the menu does, also if that isn't shown.</summary>
	public void Run(TrayCommand command)
	{
		var state = Current;
		foreach (var item in state.Items)
		{
			if (item.Line.Command == command)
			{
				Choose(state, item.Line);
				return;
			}
		}
	}

	private void Choose(State state, TrayLine line)
	{
		if (!line.IsEnabled)
		{
			return;
		}

		// The bus waits for nothing that a line does.
		_ = Task.Run(() =>
		{
			try
			{
				menu.Choose(state.Shown, line);
			}
			catch (Exception exception)
			{
				say(exception.Message);
			}

			// Start at login has no event of its own.
			Update();
		});
	}

	protected override void Call(MethodContext context)
	{
		if (context.Request.InterfaceAsString is not (Interface or null))
		{
			context.ReplyUnknownMethodError();
			return;
		}

		var reader = context.Request.GetBodyReader();
		switch (context.Request.MemberAsString)
		{
			case "GetLayout":
				Layout(context, reader.ReadInt32(), reader.ReadInt32());
				break;
			case "GetGroupProperties":
				GroupProperties(context, reader.ReadArrayOfInt32());
				break;
			case "GetProperty":
				Property(context, reader.ReadInt32(), reader.ReadString());
				break;
			case "Event":
				Happened(reader.ReadInt32(), reader.ReadString());
				Done(context);
				break;
			case "EventGroup":
				EventGroup(context, ref reader);
				break;
			case "AboutToShow":
			{
				var isNew = Update();
				using var writer = context.CreateReplyWriter("b");
				writer.WriteBool(isNew);
				context.Reply(writer.CreateMessage());
				break;
			}
			case "AboutToShowGroup":
			{
				var isNew = Update();
				using var writer = context.CreateReplyWriter("aiai");
				writer.WriteArray(isNew ? [Root] : Array.Empty<int>());
				writer.WriteArray(Array.Empty<int>());
				context.Reply(writer.CreateMessage());
				break;
			}
			default:
				context.ReplyUnknownMethodError();
				break;
		}
	}

	/// <returns>False if there is no such line.</returns>
	private bool Happened(int id, string what)
	{
		if (id == Root)
		{
			return true;
		}

		var state = Current;
		foreach (var item in state.Items)
		{
			if (item.Id == id)
			{
				if (what == "clicked")
				{
					Choose(state, item.Line);
				}

				return true;
			}
		}

		return false;
	}

	private void EventGroup(MethodContext context, ref Reader reader)
	{
		var unknown = new List<int>();
		var end = reader.ReadArrayStart(DBusType.Struct);
		while (reader.HasNext(end))
		{
			reader.AlignStruct();
			var (id, what) = (reader.ReadInt32(), reader.ReadString());
			reader.ReadVariantValue();
			reader.ReadUInt32();
			if (!Happened(id, what))
			{
				unknown.Add(id);
			}
		}

		using var writer = context.CreateReplyWriter("ai");
		writer.WriteArray(unknown.ToArray());
		context.Reply(writer.CreateMessage());
	}

	private void Layout(MethodContext context, int parent, int depth)
	{
		var state = Current;
		var only = parent == Root ? null : Find(state, parent);
		if (parent != Root && only is null)
		{
			NoLine(context, parent);
			return;
		}

		// Without "using", because what is in one can't be handed on by reference.
		var writer = context.CreateReplyWriter("u(ia{sv}av)");
		try
		{
			writer.WriteUInt32(state.Revision);
			writer.WriteStructureStart();
			writer.WriteInt32(parent);
			writer.WriteDictionary(only is { } line ? PropertiesOf(line) : [new("children-display", "submenu")]);
			WriteLines(ref writer, state, parent, depth);
			context.Reply(writer.CreateMessage());
		}
		finally
		{
			writer.Dispose();
		}
	}

	/// <param name="writer">Is at the list.</param>
	/// <param name="state">What is shown.</param>
	/// <param name="parent">The lines of this one.</param>
	/// <param name="depth">How many levels are asked for. Negative for all.</param>
	private static void WriteLines(ref MessageWriter writer, State state, int parent, int depth)
	{
		var children = writer.WriteArrayStart(DBusType.Variant);
		if (depth != 0)
		{
			foreach (var item in state.Items)
			{
				if (item.Parent == parent)
				{
					writer.WriteSignature("(ia{sv}av)"u8);
					writer.WriteStructureStart();
					writer.WriteInt32(item.Id);
					writer.WriteDictionary(PropertiesOf(item.Line));
					WriteLines(ref writer, state, item.Id, depth - 1);
				}
			}
		}

		writer.WriteArrayEnd(children);
	}

	/// <param name="ids">None means all.</param>
	private void GroupProperties(MethodContext context, int[] ids)
	{
		var state = Current;
		using var writer = context.CreateReplyWriter("a(ia{sv})");
		var lines = writer.WriteArrayStart(DBusType.Struct);
		foreach (var item in state.Items)
		{
			if (ids.Length == 0 || ids.Contains(item.Id))
			{
				writer.WriteStructureStart();
				writer.WriteInt32(item.Id);
				writer.WriteDictionary(PropertiesOf(item.Line));
			}
		}

		writer.WriteArrayEnd(lines);
		context.Reply(writer.CreateMessage());
	}

	private void Property(MethodContext context, int id, string name)
	{
		if (Find(Current, id) is not { } line)
		{
			NoLine(context, id);
			return;
		}

		foreach (var (key, value) in PropertiesOf(line))
		{
			if (key == name)
			{
				using var writer = context.CreateReplyWriter("v");
				writer.WriteVariant(value);
				context.Reply(writer.CreateMessage());
				return;
			}
		}

		context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", $"The line has no {name}.");
	}

	private static TrayLine? Find(State state, int id)
	{
		foreach (var item in state.Items)
		{
			if (item.Id == id)
			{
				return item.Line;
			}
		}

		return null;
	}

	private static void NoLine(MethodContext context, int id) => context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", $"There is no line {id}.");

	private static KeyValuePair<string, VariantValue>[] PropertiesOf(TrayLine line)
	{
		if (line.IsSeparator)
		{
			return [new("type", "separator")];
		}

		KeyValuePair<string, VariantValue>[] text = [new("label", Label(line.Text)), new("enabled", line.IsEnabled)];
		if (!line.More.IsDefaultOrEmpty)
		{
			return [..text, new("children-display", "submenu")];
		}

		return line.IsChecked is { } isChecked ? [..text, new("toggle-type", "checkmark"), new("toggle-state", isChecked ? 1 : 0)] : text;
	}

	/// <summary>Here it is an underscore that marks the letter to press.</summary>
	internal static string Label(string text)
	{
		var label = new System.Text.StringBuilder(text.Length + 4);
		for (var index = 0; index < text.Length; index++)
		{
			var character = text[index];
			if (character == '&' && index + 1 < text.Length && text[index + 1] == '&')
			{
				index++;
				label.Append('&');
			}
			else
			{
				label.Append(character switch { '&' => "_", '_' => "__", _ => character.ToString() });
			}
		}

		return label.ToString();
	}
}
