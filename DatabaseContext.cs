csharp
using Microsoft.EntityFrameworkCore;
using ShiftSchedulerBot.Models;

namespace ShiftSchedulerBot.Services;

public class DatabaseContext : DbContext
{
    public DbSet<Shift> Shifts { get; set; }

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        options.UseSqlite("Data Source=shifts.db");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Shift>()
            .HasIndex(s => new { s.Date, s.Zone });
        
        modelBuilder.Entity<Shift>()
            .HasIndex(s => s.ChatId);
    }
}

</html>