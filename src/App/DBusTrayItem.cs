using Tmds.DBus.Protocol;

namespace SharpSticks.App;

/// <summary>What the desktop asks about the icon itself.</summary>
/// <param name="icon">The pictures, the smallest first.</param>
/// <param name="tip">What it says under the pointer.</param>
/// <param name="activate">Somebody has used the icon in a way that isn't for the menu.</param>
internal sealed class DBusTrayItem(ImmutableArray<IconImage> icon, Func<string> tip, Action activate) : DBusObject
{
	public const string Interface = "org.kde.StatusNotifierItem";

	public override string Path => "/StatusNotifierItem";

	public IconImage? Largest => icon.IsDefaultOrEmpty ? null : icon[^1];

	private readonly VariantValue _Pixels = new Array<Struct<int, int, Array<byte>>>(
		icon.Select(static image => Struct.Create(image.Size, image.Size, new Array<byte>(ToArgb(image.Rgba))))).AsVariantValue();

	private static readonly VariantValue _NoPixels = new Array<Struct<int, int, Array<byte>>>().AsVariantValue();

	protected override ReadOnlyMemory<byte> Description { get; } = """
		<interface name="org.kde.StatusNotifierItem">
		  <property name="Category" type="s" access="read"/>
		  <property name="Id" type="s" access="read"/>
		  <property name="Title" type="s" access="read"/>
		  <property name="Status" type="s" access="read"/>
		  <property name="WindowId" type="i" access="read"/>
		  <property name="IconName" type="s" access="read"/>
		  <property name="IconPixmap" type="a(iiay)" access="read"/>
		  <property name="OverlayIconName" type="s" access="read"/>
		  <property name="OverlayIconPixmap" type="a(iiay)" access="read"/>
		  <property name="AttentionIconName" type="s" access="read"/>
		  <property name="AttentionIconPixmap" type="a(iiay)" access="read"/>
		  <property name="AttentionMovieName" type="s" access="read"/>
		  <property name="ToolTip" type="(sa(iiay)ss)" access="read"/>
		  <property name="ItemIsMenu" type="b" access="read"/>
		  <property name="Menu" type="o" access="read"/>
		  <method name="ContextMenu"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
		  <method name="Activate"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
		  <method name="SecondaryActivate"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
		  <method name="Scroll"><arg name="delta" type="i" direction="in"/><arg name="orientation" type="s" direction="in"/></method>
		  <signal name="NewTitle"/>
		  <signal name="NewIcon"/>
		  <signal name="NewAttentionIcon"/>
		  <signal name="NewOverlayIcon"/>
		  <signal name="NewToolTip"/>
		  <signal name="NewStatus"><arg name="status" type="s"/></signal>
		</interface>
		"""u8.ToArray();

	/// <summary>The specification has the alpha first, and no zero-based offsets: a whole number for each pixel, the highest byte first.</summary>
	internal static byte[] ToArgb(ReadOnlySpan<byte> rgba)
	{
		var argb = new byte[rgba.Length];
		for (var index = 0; index < rgba.Length; index += 4)
		{
			(argb[index], argb[index + 1], argb[index + 2], argb[index + 3]) = (rgba[index + 3], rgba[index], rgba[index + 1], rgba[index + 2]);
		}

		return argb;
	}

	protected override KeyValuePair<string, VariantValue>[] Properties() =>
	[
		new("Category", "ApplicationStatus"),
		new("Id", "sharpsticks"),
		new("Title", "SharpSticks"),
		new("Status", "Active"),
		new("WindowId", 0),
		// The name of an icon in the theme. Without one, the pixels count.
		new("IconName", string.Empty),
		new("IconPixmap", _Pixels),
		new("OverlayIconName", string.Empty),
		new("OverlayIconPixmap", _NoPixels),
		new("AttentionIconName", string.Empty),
		new("AttentionIconPixmap", _NoPixels),
		new("AttentionMovieName", string.Empty),
		new("ToolTip", Struct.Create(string.Empty, new Array<Struct<int, int, Array<byte>>>(), tip(), string.Empty).AsVariantValue()),
		// As on Windows: either button of the mouse opens the menu.
		new("ItemIsMenu", true),
		new("Menu", new ObjectPath(DBusTrayMenu.MenuPath)),
	];

	protected override void Call(MethodContext context)
	{
		switch (context.Request.InterfaceAsString, context.Request.MemberAsString)
		{
			case (Interface or null, "Activate" or "SecondaryActivate"):
				Done(context);
				activate();
				break;
			case (Interface or null, "ContextMenu" or "Scroll"):
				Done(context);
				break;
			default:
				context.ReplyUnknownMethodError();
				break;
		}
	}
}
