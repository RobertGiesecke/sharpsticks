using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

public sealed class NoticesTests
{
	private readonly ManualTimers _Time = new();

	private static string[] Texts(Notices notices) => [..notices.Items.Select(static notice => notice.Text)];

	[Fact]
	public void Notices_stack_with_the_newest_last()
	{
		using var notices = new Notices(_Time);
		notices.Show(NoticeKind.Bad, "One");
		notices.Show(NoticeKind.Done, "Two");

		Assert.Equal(["One", "Two"], Texts(notices));
	}

	[Fact]
	public void Only_a_done_notice_goes_away_by_itself()
	{
		using var notices = new Notices(_Time);
		var changes = 0;
		notices.Show(NoticeKind.Bad, "Lost");
		notices.Show(NoticeKind.Ask, "Which one?");
		notices.Show(NoticeKind.Done, "Back");
		notices.Changed += () => changes++;

		_Time.Pass(Notices.Stay - FromMilliseconds(1));
		Assert.Equal(3, notices.Items.Count);

		_Time.Pass(FromMilliseconds(1));
		Assert.Equal(["Lost", "Which one?"], Texts(notices));
		Assert.Equal(1, changes);

		_Time.Pass(FromHours(1));
		Assert.Equal(2, notices.Items.Count);
	}

	[Fact]
	public void What_is_not_so_anymore_goes_and_what_has_happened_stays()
	{
		using var notices = new Notices(_Time);
		var (isSo, changes) = (true, 0);
		notices.Show(NoticeKind.Bad, "Something has happened");
		notices.Show(NoticeKind.Ask, "It is so").IsStillTrue = () => isSo;
		notices.Changed += () => changes++;
		notices.DropOutdated();
		Assert.Equal((2, 0), (notices.Items.Count, changes));

		isSo = false;
		notices.DropOutdated();
		Assert.Equal(["Something has happened"], Texts(notices));
		Assert.Equal(1, changes);
	}

	[Fact]
	public void The_time_starts_again_when_both_the_pointer_and_the_focus_have_left()
	{
		using var notices = new Notices(_Time);
		var notice = notices.Show(NoticeKind.Done, "Undone");
		notices.Hold(notice);
		notices.Hold(notice, NoticeHold.Focus);
		notices.Release(notice);
		_Time.Pass(2.0 * Notices.Stay);
		Assert.Single(notices.Items);

		notices.Release(notice, NoticeHold.Focus);
		_Time.Pass(Notices.Stay - FromMilliseconds(1));
		Assert.Single(notices.Items);
		_Time.Pass(FromMilliseconds(1));
		Assert.Empty(notices.Items);
	}

	[Fact]
	public void A_newer_notice_about_the_same_thing_takes_the_place_of_the_older_one()
	{
		using var notices = new Notices(_Time);
		notices.Show(NoticeKind.Bad, "Left stick disconnected.", "device/leftStick");
		notices.Show(NoticeKind.Bad, "Pedals disconnected.", "device/pedals");
		notices.Show(NoticeKind.Done, "Left stick reconnected.", "device/leftStick");

		Assert.Equal(["Pedals disconnected.", "Left stick reconnected."], Texts(notices));
	}

	[Fact]
	public void The_one_that_takes_its_place_is_held_as_the_older_one_was()
	{
		using var notices = new Notices(_Time);
		var first = notices.Show(NoticeKind.Done, "First", "x");
		notices.Hold(first, NoticeHold.Focus);

		var second = notices.Show(NoticeKind.Done, "Second", "x");
		Assert.Equal(first.Key, second.Key);
		_Time.Pass(2.0 * Notices.Stay);
		Assert.Equal(["Second"], Texts(notices));

		notices.Release(second, NoticeHold.Focus);
		_Time.Pass(Notices.Stay);
		Assert.Empty(notices.Items);
	}

	[Fact]
	public void A_replaced_done_notice_takes_its_timer_along()
	{
		using var notices = new Notices(_Time);
		notices.Show(NoticeKind.Done, "First", "x");
		_Time.Pass(Notices.Stay - FromSeconds(1));
		notices.Show(NoticeKind.Done, "Second", "x");

		_Time.Pass(FromSeconds(2));
		Assert.Equal(["Second"], Texts(notices));

		_Time.Pass(Notices.Stay);
		Assert.Empty(notices.Items);
	}

	[Fact]
	public void Dismiss_removes_one_or_all_about_a_thing()
	{
		using var notices = new Notices(_Time);
		var first = notices.Show(NoticeKind.Bad, "One");
		notices.Show(NoticeKind.Bad, "Two", "x");
		notices.Show(NoticeKind.Bad, "Three");

		notices.Dismiss(first);
		notices.Dismiss("x");
		notices.Dismiss("nothing");

		Assert.Equal(["Three"], Texts(notices));
	}

	[Fact]
	public void A_held_notice_stays_until_it_is_released_and_its_time_has_passed_again()
	{
		using var notices = new Notices(_Time);
		var notice = notices.Show(NoticeKind.Done, "Back");

		_Time.Pass(FromSeconds(7));
		notices.Hold(notice);
		_Time.Pass(FromSeconds(60));
		Assert.Single(notices.Items);

		notices.Release(notice);
		_Time.Pass(Notices.Stay - FromSeconds(1));
		Assert.Single(notices.Items);

		_Time.Pass(FromSeconds(1));
		Assert.Empty(notices.Items);
	}

	[Fact]
	public void Disposing_stops_every_timer()
	{
		var notices = new Notices(_Time);
		notices.Show(NoticeKind.Done, "One");
		notices.Show(NoticeKind.Done, "Two");

		notices.Dispose();

		Assert.Equal(0, _Time.Waiting);
	}
}
