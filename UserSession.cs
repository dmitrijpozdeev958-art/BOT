csharp
namespace ShiftSchedulerBot.Models;

public enum UserState
{
    Idle,
    AwaitingName,
    AwaitingDate,
    AwaitingZone,
    AwaitingTime,
    AwaitingCancelDate
}

public class UserSession
{
    public UserState State { get; set; } = UserState.Idle;
    public string? FullName { get; set; }
    public DateTime? SelectedDate { get; set; }
    public string? SelectedZone { get; set; }
    public string? TimeRange { get; set; }
}

</html>