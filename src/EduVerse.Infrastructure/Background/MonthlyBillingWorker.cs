using EduVerse.Application.Finance;
using EduVerse.Infrastructure.MySql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace EduVerse.Infrastructure.Background;

/// <summary>
/// Bills monthly fee plans every hour. It only acts on plans an administrator created, so it is on by default;
/// set <c>BackgroundJobs:MonthlyBillingEnabled</c> to false to turn it off.
/// </summary>
public sealed class MonthlyBillingWorker(IConfiguration configuration,ILogger<MonthlyBillingWorker> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var connectionString=configuration.GetConnectionString("EduVerse");
        if(string.IsNullOrWhiteSpace(connectionString)||
           bool.TryParse(configuration["BackgroundJobs:MonthlyBillingEnabled"],out var enabled)&&!enabled)
        {
            logger.LogInformation("Monthly billing is disabled or has no database connection.");
            return;
        }
        var store=new MySqlFinanceStore(connectionString);
        while(!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var today=FinanceService.Today();
                foreach(var plan in await store.BillablePlansAsync(today,stoppingToken))
                {
                    // One failing plan must not stop the others; it is retried on the next run.
                    try
                    {
                        var bills=await store.BillPlanAsync(plan,today,stoppingToken);
                        if(bills>0)logger.LogInformation("Monthly plan {Plan} raised {Bills} bills.",plan,bills);
                    }
                    catch(MySqlException ex){logger.LogError(ex,"Monthly plan {Plan} could not be billed.",plan);}
                }
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(MySqlException ex){logger.LogError(ex,"Monthly billing run failed.");}
            await Task.Delay(TimeSpan.FromHours(1),stoppingToken);
        }
    }
}
