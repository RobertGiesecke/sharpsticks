namespace SharpSticks.InputAbstractions;

/// <summary>Where a hat switch can be pushed. In steps of 45 degrees, clockwise from up.</summary>
public enum HatDirection
{
	Up,
	UpRight,
	Right,
	DownRight,
	Down,
	DownLeft,
	Left,
	UpLeft,
}

/// <summary>
/// The hat switches of a joystick, at most <see cref="MaxHats"/>. A hat at rest has no direction.
/// </summary>
/// <param name="Bits">Four bits per hat: up, right, down and left, in that order from the lowest. A diagonal has two of them.</param>
public readonly record struct HatStates(ushort Bits)
{
	public const int MaxHats = 4;

	private const int Up = 1;
	private const int Right = 2;
	private const int Down = 4;
	private const int Left = 8;
	private const int All = Up | Right | Down | Left;

	/// <summary>Where the hat is pushed, or null at rest and for a hat that doesn't exist.</summary>
	/// <param name="hatNumber">From 1.</param>
	public HatDirection? this[int hatNumber] => (uint)(hatNumber - 1) < MaxHats
		? ((Bits >> ((hatNumber - 1) * 4)) & All) switch
		{
			Up => HatDirection.Up,
			Up | Right => HatDirection.UpRight,
			Right => HatDirection.Right,
			Down | Right => HatDirection.DownRight,
			Down => HatDirection.Down,
			Down | Left => HatDirection.DownLeft,
			Left => HatDirection.Left,
			Up | Left => HatDirection.UpLeft,
			_ => null,
		}
		: null;

	/// <summary>
	/// Up, right, down and left are also pressed on the two diagonals beside them. A diagonal is pressed only there.
	/// </summary>
	/// <param name="hatNumber">From 1.</param>
	/// <param name="direction">Which direction is asked for.</param>
	public bool IsPressed(int hatNumber, HatDirection direction)
	{
		if ((uint)(hatNumber - 1) >= MaxHats)
		{
			return false;
		}

		var (mask, value) = Test(hatNumber, direction);
		return (Bits & mask) == value;
	}

	/// <summary>The same hats with one of them moved.</summary>
	/// <param name="hatNumber">From 1.</param>
	/// <param name="direction">Null for at rest.</param>
	public HatStates With(int hatNumber, HatDirection? direction)
	{
		if ((uint)(hatNumber - 1) >= MaxHats)
		{
			throw new ArgumentOutOfRangeException(nameof(hatNumber), hatNumber, $"Hats are numbered from 1 to {MaxHats}.");
		}

		var shift = (hatNumber - 1) * 4;
		return new((ushort)((Bits & ~(All << shift)) | (BitsOf(direction) << shift)));
	}

	/// <summary>
	/// A direction is pressed while <see cref="Bits"/> under the mask equal the value. So a runtime decides once what to
	/// compare, and not in every frame.
	/// </summary>
	/// <param name="hatNumber">From 1 to <see cref="MaxHats"/>.</param>
	/// <param name="direction">Which direction is asked for.</param>
	public static (ushort Mask, ushort Value) Test(int hatNumber, HatDirection direction)
	{
		var shift = (hatNumber - 1) * 4;
		var bits = BitsOf(direction);
		// One bit set: a main direction, which its two diagonals press too. Two: a diagonal, and then the other two must be off.
		var mask = int.IsPow2(bits) ? bits : All;
		return ((ushort)(mask << shift), (ushort)(bits << shift));
	}

	/// <summary>The hat, from 1, that a mask from <see cref="Test"/> is for.</summary>
	public static int NumberOf(ushort mask) => System.Numerics.BitOperations.TrailingZeroCount(mask) / 4 + 1;

	/// <summary>
	/// The same hats with one of the two axes of a hat moved, as Linux reports them one at a time: below zero, zero or
	/// above. Up and left are below zero. The other axis stays where it is.
	/// </summary>
	/// <param name="hatNumber">From 1.</param>
	/// <param name="isVertical">The axis between up and down, and else the one between left and right.</param>
	/// <param name="value">Only its sign counts.</param>
	public HatStates WithAxis(int hatNumber, bool isVertical, int value)
	{
		if ((uint)(hatNumber - 1) >= MaxHats)
		{
			throw new ArgumentOutOfRangeException(nameof(hatNumber), hatNumber, $"Hats are numbered from 1 to {MaxHats}.");
		}

		var shift = (hatNumber - 1) * 4;
		var (below, above) = isVertical ? (Up, Down) : (Left, Right);
		var bits = value < 0 ? below : value > 0 ? above : 0;
		return new((ushort)((Bits & ~((below | above) << shift)) | (bits << shift)));
	}

	/// <summary>
	/// From the angle in hundredths of a degree, clockwise from up, as DirectInput reports a hat. A hat with more than eight
	/// positions counts as the nearest of the eight.
	/// </summary>
	/// <param name="pov">At rest the lower 16 bits are all set.</param>
	public static HatDirection? FromAngle(uint pov) => (pov & 0xFFFF) == 0xFFFF
		? null
		: (HatDirection)((pov % 36000 + 2250) / 4500 % 8);

	private static int BitsOf(HatDirection? direction) => direction switch
	{
		HatDirection.Up => Up,
		HatDirection.UpRight => Up | Right,
		HatDirection.Right => Right,
		HatDirection.DownRight => Down | Right,
		HatDirection.Down => Down,
		HatDirection.DownLeft => Down | Left,
		HatDirection.Left => Left,
		HatDirection.UpLeft => Up | Left,
		null => 0,
		_ => throw new ArgumentOutOfRangeException(nameof(direction), direction, null),
	};
}
