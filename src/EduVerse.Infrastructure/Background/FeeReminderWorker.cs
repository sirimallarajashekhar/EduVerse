using EduVerse.Application.Finance;
using EduVerse.Infrastructure.MySql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace EduVerse.Infrastructure.Background;

/// <summary>
/// Reminds linked parents and students about unpaid fees. It messages families without anyone pressing a button,
/// so it only runs when <c>BackgroundJobs:FeeRemindersEnabled</c> is true.
/// </summary>
public sealed class FeeReminderWorker(IConfiguration configuration,ILogger<FeeReminderWorker> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var connectionString=configuration.GetConnectionString("EduVerse");
        if(string.IsNullOrWhiteSpace(connectionString)||
           !(bool.TryParse(configuration["BackgroundJobs:FeeRemindersEnabled"],out var enabled)&&enabled))
        {
            logger.LogInformation("Fee reminders are disabled; configure BackgroundJobs:FeeRemindersEnabled to enable.");
            return;
        }
        var store=new MySqlFinanceStore(connectionString);
        while(!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Reminders can also go out by email, so none are sent at night: 9 am to 8 pm in India.
                if(DateTime.UtcNow.AddMinutes(330).Hour is >= 9 and < 20)
                {
                    var sent=await store.SendFeeRemindersAsync(FinanceService.Today(),stoppingToken);
                    if(sent>0)logger.LogInformation("Sent {Count} fee reminders.",sent);
                }
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(MySqlException ex){logger.LogError(ex,"Fee reminder run failed.");}
            await Task.Delay(TimeSpan.FromHours(1),stoppingToken);
        }
    }
}
