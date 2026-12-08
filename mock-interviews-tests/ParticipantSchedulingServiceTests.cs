using MockInterviews.Services;

namespace MockInterviews.UnitTests;

public sealed class ParticipantSchedulingServiceTests
{
    private readonly ParticipantSchedulingService _service = new(null!);

    [Fact]
    public void ComposeEventDays_groups_timeslots_by_event_id_when_event_instances_differ()
    {
        var date = new DateTime(2030, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var timeslots = new[]
        {
            CreateTimeslot(1, 10, date.AddHours(9), CreateEvent(10, "Day One", date)),
            CreateTimeslot(2, 10, date.AddHours(9).AddMinutes(30), CreateEvent(10, "Day One", date)),
            CreateTimeslot(3, 10, date.AddHours(10), CreateEvent(10, "Day One", date))
        };

        Assert.False(ReferenceEquals(timeslots[0].Event, timeslots[1].Event));
        Assert.False(ReferenceEquals(timeslots[1].Event, timeslots[2].Event));

        var days = _service.ComposeEventDays(timeslots, [1, 3]);

        var day = Assert.Single(days);
        Assert.Equal(10, day.EventId);
        Assert.Equal("Day One", day.Name);
        Assert.Equal(date, day.Date);
        Assert.Collection(
            day.Options,
            option =>
            {
                Assert.Equal(1, option.Id);
                Assert.True(option.Selected);
            },
            option =>
            {
                Assert.Equal(2, option.Id);
                Assert.False(option.Selected);
            },
            option =>
            {
                Assert.Equal(3, option.Id);
                Assert.True(option.Selected);
            });
    }

    private static Event CreateEvent(int id, string name, DateTime date)
        => new()
        {
            Id = id,
            Name = name,
            Date = date,
            IsActive = true
        };

    private static Timeslot CreateTimeslot(int id, int eventId, DateTime time, Event @event)
        => new()
        {
            Id = id,
            EventId = eventId,
            Time = time,
            Event = @event,
            IsActive = true
        };
}
