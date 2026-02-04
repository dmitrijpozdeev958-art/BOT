csharp
using System.ComponentModel.DataAnnotations;

namespace ShiftSchedulerBot.Models;

public class Shift
{
    [Key]
    public int Id { get; set; }
    
    public long ChatId { get; set; }
    
    public string FullName { get; set; } = string.Empty;
    
    public DateTime Date { get; set; }
    
    public string Zone { get; set; } = string.Empty;
    
    public string TimeRange { get; set; } = string.Empty;
    
    public DateTime CreatedAt { get; set; }
}

</html>