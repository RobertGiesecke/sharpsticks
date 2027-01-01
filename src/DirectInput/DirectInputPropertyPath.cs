namespace SharpSticks.DirectInput;

/// <summary>What DirectInput calls DIPROPGUIDANDPATH.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DirectInputPropertyPath
{
	public const int MaxLength = 260;

	public DirectInputPropertyHeader Header;
	public Guid Class;
	public fixed char Path[MaxLength];
}
