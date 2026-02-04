csharp
using Microsoft.EntityFrameworkCore;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using System.Text.RegularExpressions;
using ShiftSchedulerBot.Models;
using ShiftSchedulerBot.Services;

class Program
{
    private static ITelegramBotClient? botClient;
    private static DatabaseContext? dbContext;
    private static readonly Dictionary<long, UserSession> Sessions = new();
    private static readonly string[] Zones = { "Самара1", "Самара2", "Самара3", "Самара4", "Самара5", "Самара6" };

    static async Task Main(string[] args)
    {
        dbContext = new DatabaseContext();
        await dbContext.Database.EnsureCreatedAsync();

        var token = Environment.GetEnvironmentVariable("BOT_TOKEN") ?? "YOUR_BOT_TOKEN_HERE";
        botClient = new TelegramBotClient(token);

        using var cts = new CancellationTokenSource();
        
        var receiverOptions = new ReceiverOptions
        {
            AllowedUpdates = Array.Empty<UpdateType>()
        };

        botClient.StartReceiving(
            updateHandler: HandleUpdateAsync,
            pollingErrorHandler: HandleErrorAsync,
            receiverOptions: receiverOptions,
            cancellationToken: cts.Token
        );

        var me = await botClient.GetMeAsync();
        Console.WriteLine($"🤖 Bot {me.FirstName} started. Press Ctrl+C to stop.");

        await Task.Delay(-1);
    }

    private static async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
    {
        if (update.Type == UpdateType.Message && update.Message?.Text != null)
        {
            await HandleMessageAsync(bot, update.Message, ct);
        }
        else if (update.Type == UpdateType.CallbackQuery && update.CallbackQuery != null)
        {
            await HandleCallbackAsync(bot, update.CallbackQuery, ct);
        }
    }

    private static async Task HandleMessageAsync(ITelegramBotClient bot, Message message, CancellationToken ct)
    {
        var chatId = message.Chat.Id;
        var text = message.Text;

        if (text == "/start")
        {
            Sessions[chatId] = new UserSession { State = UserState.AwaitingName };
            await bot.SendTextMessageAsync(chatId, 
                "👋 Добро пожаловать в систему записи на смену!\n\nПожалуйста, введите ваше ФИО:", 
                cancellationToken: ct);
            return;
        }

        if (!Sessions.ContainsKey(chatId))
        {
            await ShowMainMenu(bot, chatId, ct);
            return;
        }

        var session = Sessions[chatId];

        switch (session.State)
        {
            case UserState.AwaitingName:
                session.FullName = text;
                session.State = UserState.AwaitingDate;
                await SendCalendarAsync(bot, chatId, "📅 Выберите дату смены:", ct);
                break;

            case UserState.AwaitingTime:
                if (ValidateTimeRange(text))
                {
                    session.TimeRange = text;
                    await SaveBooking(bot, chatId, session, ct);
                }
                else
                {
                    await bot.SendTextMessageAsync(chatId, 
                        "❌ Неверный формат времени. Используйте формат ЧЧ:ММ-ЧЧ:ММ (например, 8:00-20:00):", 
                        cancellationToken: ct);
                }
                break;

            default:
                await ShowMainMenu(bot, chatId, ct);
                break;
        }
    }

    private static async Task HandleCallbackAsync(ITelegramBotClient bot, CallbackQuery callback, CancellationToken ct)
    {
        var chatId = callback.Message!.Chat.Id;
        var data = callback.Data!;

        await bot.AnswerCallbackQueryAsync(callback.Id, cancellationToken: ct);

        if (data == "new_booking")
        {
            Sessions[chatId] = new UserSession { State = UserState.AwaitingName };
            await bot.SendTextMessageAsync(chatId, "✏️ Введите ваше ФИО:", cancellationToken: ct);
            return;
        }

        if (data == "cancel_booking")
        {
            Sessions[chatId] = new UserSession { State = UserState.AwaitingCancelDate };
            await SendCancelCalendarAsync(bot, chatId, ct);
            return;
        }

        if (data == "view_schedule")
        {
            await ShowGeneralSchedule(bot, chatId, ct);
            return;
        }

        if (data.StartsWith("date_") && Sessions.TryGetValue(chatId, out var session))
        {
            var dateStr = data.Replace("date_", "");
            var date = DateTime.Parse(dateStr);

            if (session.State == UserState.AwaitingDate)
            {
                session.SelectedDate = date;
                session.State = UserState.AwaitingZone;
                await SendZoneSelectionAsync(bot, chatId, date, ct);
            }
            else if (session.State == UserState.AwaitingCancelDate)
            {
                await CancelBooking(bot, chatId, date, ct);
            }
        }

        if (data.StartsWith("zone_") && Sessions.TryGetValue(chatId, out var zoneSession) && zoneSession.State == UserState.AwaitingZone)
        {
            zoneSession.SelectedZone = data.Replace("zone_", "");
            zoneSession.State = UserState.AwaitingTime;
            
            var keyboard = new InlineKeyboardMarkup(new[]
            {
                new[] { InlineKeyboardButton.WithCallbackData("❌ Отмена", "cancel_booking") }
            });

            await bot.SendTextMessageAsync(chatId, 
                $"✅ Выбрана зона: {zoneSession.SelectedZone}\n📅 Дата: {zoneSession.SelectedDate:dd.MM.yyyy}\n\n⏰ Введите диапазон работы (например: 8:00-20:00):",
                replyMarkup: keyboard,
                cancellationToken: ct);
        }

        if (data == "main_menu")
        {
            await ShowMainMenu(bot, chatId, ct);
        }
    }

    private static async Task SendCalendarAsync(ITelegramBotClient bot, long chatId, string message, CancellationToken ct)
    {
        var buttons = new List<List<InlineKeyboardButton>>();
        var today = DateTime.Today;
        
        // Header
        buttons.Add(new List<InlineKeyboardButton> 
        { 
            InlineKeyboardButton.WithCallbackData($"{today:MMMM yyyy}", "ignore") 
        });

        // Days of week
        var daysOfWeek = new[] { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" };
        buttons.Add(daysOfWeek.Select(d => InlineKeyboardButton.WithCallbackData(d, "ignore")).ToList());

        // Calendar days
        var firstDay = new DateTime(today.Year, today.Month, 1);
        var lastDay = firstDay.AddMonths(1).AddDays(-1);
        var startOfWeek = firstDay.AddDays(-((int)firstDay.DayOfWeek - 1 + 7) % 7);

        for (int week = 0; week < 6; week++)
        {
            var weekButtons = new List<InlineKeyboardButton>();
            for (int day = 0; day < 7; day++)
            {
                var currentDate = startOfWeek.AddDays(week * 7 + day);
                if (currentDate.Month == today.Month && currentDate >= today)
                {
                    weekButtons.Add(InlineKeyboardButton.WithCallbackData(
                        $"{currentDate.Day}", 
                        $"date_{currentDate:yyyy-MM-dd}"));
                }
                else
                {
                    weekButtons.Add(InlineKeyboardButton.WithCallbackData(" ", "ignore"));
                }
            }
            buttons.Add(weekButtons);
            if (startOfWeek.AddDays((week + 1) * 7) > lastDay) break;
        }

        var keyboard = new InlineKeyboardMarkup(buttons);
        await bot.SendTextMessageAsync(chatId, message, replyMarkup: keyboard, cancellationToken: ct);
    }

    private static async Task SendCancelCalendarAsync(ITelegramBotClient bot, long chatId, CancellationToken ct)
    {
        var userShifts = await dbContext!.Shifts
            .Where(s => s.ChatId == chatId && s.Date >= DateTime.Today)
            .Select(s => s.Date)
            .Distinct()
            .ToListAsync(ct);

        if (!userShifts.Any())
        {
            await bot.SendTextMessageAsync(chatId, 
                "❌ У вас нет активных записей на предстоящие даты.", 
                cancellationToken: ct);
            await ShowMainMenu(bot, chatId, ct);
            return;
        }

        var buttons = new List<List<InlineKeyboardButton>>();
        buttons.Add(new List<InlineKeyboardButton> { InlineKeyboardButton.WithCallbackData("📅 Выберите дату для отмены:", "ignore") });

        foreach (var date in userShifts.OrderBy(d => d))
        {
            buttons.Add(new List<InlineKeyboardButton> 
            { 
                InlineKeyboardButton.WithCallbackData(
                    $"❌ {date:dd.MM.yyyy}", 
                    $"date_{date:yyyy-MM-dd}") 
            });
        }

        buttons.Add(new List<InlineKeyboardButton> 
        { 
            InlineKeyboardButton.WithCallbackData("🔙 Назад", "main_menu") 
        });

        var keyboard = new InlineKeyboardMarkup(buttons);
        await bot.SendTextMessageAsync(chatId, "Выберите запись для отмены:", replyMarkup: keyboard, cancellationToken: ct);
    }

    private static async Task SendZoneSelectionAsync(ITelegramBotClient bot, long chatId, DateTime date, CancellationToken ct)
    {
        var buttons = new List<List<InlineKeyboardButton>>();
        var zoneButtons = new List<InlineKeyboardButton>();

        // Check availability for each zone
        foreach (var zone in Zones)
        {
            var count = await dbContext!.Shifts
                .CountAsync(s => s.Date == date && s.Zone == zone, ct);
            
            var status = count >= 2 ? "❌" : (count == 1 ? "⚠️" : "✅");
            zoneButtons.Add(InlineKeyboardButton.WithCallbackData(
                $"{status} {zone}", 
                $"zone_{zone}"));
            
            if (zoneButtons.Count == 3)
            {
                buttons.Add(new List<InlineKeyboardButton>(zoneButtons));
                zoneButtons.Clear();
            }
        }

        if (zoneButtons.Any())
            buttons.Add(zoneButtons);

        buttons.Add(new List<InlineKeyboardButton> 
        { 
            InlineKeyboardButton.WithCallbackData("🔙 Назад", "main_menu") 
        });

        var keyboard = new InlineKeyboardMarkup(buttons);
        await bot.SendTextMessageAsync(chatId, 
            $"📅 Дата: {date:dd.MM.yyyy}\n🔧 Выберите техническую зону (✅ - свободно, ⚠️ - 1/2, ❌ - занято):", 
            replyMarkup: keyboard, 
            cancellationToken: ct);
    }

    private static async Task SaveBooking(ITelegramBotClient bot, long chatId, UserSession session, CancellationToken ct)
    {
        // Check if zone is still available
        var count = await dbContext!.Shifts
            .CountAsync(s => s.Date == session.SelectedDate && s.Zone == session.SelectedZone, ct);

        if (count >= 2)
        {
            await bot.SendTextMessageAsync(chatId, 
                "❌ Извините, эта зона уже заполнена (максимум 2 записи). Выберите другую зону.", 
                cancellationToken: ct);
            session.State = UserState.AwaitingZone;
            await SendZoneSelectionAsync(bot, chatId, session.SelectedDate!.Value, ct);
            return;
        }

        var shift = new Shift
        {
            ChatId = chatId,
            FullName = session.FullName!,
            Date = session.SelectedDate!.Value,
            Zone = session.SelectedZone!,
            TimeRange = session.TimeRange!,
            CreatedAt = DateTime.Now
        };

        dbContext.Shifts.Add(shift);
        await dbContext.SaveChangesAsync(ct);

        Sessions.Remove(chatId);

        var keyboard = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData("📋 Главное меню", "main_menu") }
        });

        await bot.SendTextMessageAsync(chatId,
            $"✅ Запись успешно создана!\n\n" +
            $"👤 ФИО: {shift.FullName}\n" +
            $"📅 Дата: {shift.Date:dd.MM.yyyy}\n" +
            $"🔧 Зона: {shift.Zone}\n" +
            $"⏰ Время: {shift.TimeRange}",
            replyMarkup: keyboard,
            cancellationToken: ct);
    }

    private static async Task CancelBooking(ITelegramBotClient bot, long chatId, DateTime date, CancellationToken ct)
    {
        var shifts = await dbContext!.Shifts
            .Where(s => s.ChatId == chatId && s.Date == date)
            .ToListAsync(ct);

        if (!shifts.Any())
        {
            await bot.SendTextMessageAsync(chatId, "❌ Запись на эту дату не найдена.", cancellationToken: ct);
            await ShowMainMenu(bot, chatId, ct);
            return;
        }

        dbContext.Shifts.RemoveRange(shifts);
        await dbContext.SaveChangesAsync(ct);
        Sessions.Remove(chatId);

        await bot.SendTextMessageAsync(chatId, 
            $"✅ Запись на {date:dd.MM.yyyy} успешно отменена.", 
            cancellationToken: ct);
        await ShowMainMenu(bot, chatId, ct);
    }

    private static async Task ShowGeneralSchedule(ITelegramBotClient bot, long chatId, CancellationToken ct)
    {
        var futureDates = await dbContext!.Shifts
            .Where(s => s.Date >= DateTime.Today && s.Date <= DateTime.Today.AddDays(14))
            .GroupBy(s => new { s.Date, s.Zone })
            .Select(g => new { g.Key.Date, g.Key.Zone, Count = g.Count() })
            .ToListAsync(ct);

        var dates = Enumerable.Range(0, 14)
            .Select(i => DateTime.Today.AddDays(i))
            .ToList();

        var message = "📊 Общий график на ближайшие 14 дней:\n\n";

        foreach (var date in dates)
        {
            var dateShifts = futureDates.Where(s => s.Date == date).ToList();
            if (dateShifts.Any())
            {
                message += $"📅 {date:dd.MM dddd}:\n";
                foreach (var zone in Zones)
                {
                    var count = dateShifts.FirstOrDefault(s => s.Zone == zone)?.Count ?? 0;
                    var status = count >= 2 ? "🔴" : (count == 1 ? "🟡" : "🟢");
                    message += $"  {status} {zone}: {count}/2\n";
                }
                message += "\n";
            }
        }

        if (!futureDates.Any())
        {
            message = "📭 На ближайшие 14 дней нет записей.";
        }

        var keyboard = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData("🔙 Назад", "main_menu") }
        });

        await bot.SendTextMessageAsync(chatId, message, replyMarkup: keyboard, cancellationToken: ct);
    }

    private static async Task ShowMainMenu(ITelegramBotClient bot, long chatId, CancellationToken ct)
    {
        var keyboard = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData("📝 Записаться на смену", "new_booking") },
            new[] { InlineKeyboardButton.WithCallbackData("❌ Отменить запись", "cancel_booking") },
            new[] { InlineKeyboardButton.WithCallbackData("📊 Общий график", "view_schedule") }
        });

        await bot.SendTextMessageAsync(chatId, 
            "🏭 Система учета рабочих смен\n\nВыберите действие:", 
            replyMarkup: keyboard, 
            cancellationToken: ct);
    }

    private static bool ValidateTimeRange(string time)
    {
        var pattern = @"^([0-1]?[0-9]|2[0-3]):([0-5][0-9])-([0-1]?[0-9]|2[0-3]):([0-5][0-9])$";
        return Regex.IsMatch(time, pattern);
    }

    private static Task HandleErrorAsync(ITelegramBotClient bot, Exception exception, CancellationToken ct)
    {
        Console.WriteLine($"❌ Error: {exception.Message}");
        return Task.CompletedTask;
    }
}

</html>