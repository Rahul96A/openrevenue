using Hangfire;
using Hangfire.Dashboard;
using Hangfire.PostgreSql;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Ai;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Contracts;
using OpenRevenue.Application.Features.Integrations;
using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Infrastructure.Jobs;

public sealed class JobsOptions
{
    public const string SectionName = "Jobs";

    /// <summary>Run the Hangfire server and recurring jobs (disabled in tests and build tooling).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Expose the Hangfire dashboard at /hangfire. Only enable where the API port is not public.</summary>
    public bool Dashboard { get; set; }

    /// <summary>Cron (UTC) for 90/60/30-day renewal alerts, auto-renewals and expiries.</summary>
    public string ContractRenewalsCron { get; set; } = "0 7 * * *";

    /// <summary>Cron (UTC) for the billing run: invoices due subscriptions, applies cancellations, marks overdue invoices.</summary>
    public string BillingCron { get; set; } = "0 6 * * *";

    /// <summary>Cron (UTC) for the Collections Agent: rank overdue invoices and draft reminders for approval.</summary>
    public string CollectionsCron { get; set; } = "30 6 * * *";

    /// <summary>Cron (UTC) for renewal &amp; expansion signals (AI account briefs).</summary>
    public string SignalsCron { get; set; } = "0 2 * * *";

    /// <summary>Cron (UTC) for embedding new timeline notes and changed knowledge articles.</summary>
    public string KnowledgeIndexCron { get; set; } = "*/30 * * * *";

    /// <summary>How often Hangfire polls its queue on SQL Server (Azure SQL serverless bills every query as active time).</summary>
    public int SqlServerPollSeconds { get; set; } = 30;
}

/// <summary>Runs an Application request once per tenant, each in its own scope and tenant context.</summary>
public sealed class TenantJobRunner(IServiceScopeFactory scopes, ILogger<TenantJobRunner> logger)
{
    public async Task RunForAllTenantsAsync<TResponse>(string jobName, Func<IRequest<TResponse>> createRequest, CancellationToken ct)
    {
        List<Guid> tenantIds;
        await using (var scope = scopes.CreateAsyncScope())
        {
            tenantIds = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Tenants
                .IgnoreQueryFilters().Where(t => !t.IsDeleted).Select(t => t.Id).ToListAsync(ct);
        }

        foreach (var tenantId in tenantIds)
        {
            await using var scope = scopes.CreateAsyncScope();
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().UseTenant(tenantId);
            var result = await scope.ServiceProvider.GetRequiredService<ISender>().SendAsync(createRequest(), ct);
            logger.LogInformation("Job {Job} finished for tenant {TenantId}: {Result}", jobName, tenantId, result);
        }
    }
}

public sealed class ContractRenewalsJob(TenantJobRunner runner)
{
    public const string Id = "contract-renewals";

    [AutomaticRetry(Attempts = 2)]
    public Task RunAsync(CancellationToken cancellationToken) =>
        runner.RunForAllTenantsAsync(Id, () => new ProcessContractRenewalsCommand(), cancellationToken);
}

public sealed class BillingRunJob(TenantJobRunner runner)
{
    public const string Id = "billing-run";

    [AutomaticRetry(Attempts = 2)]
    public Task RunAsync(CancellationToken cancellationToken) =>
        runner.RunForAllTenantsAsync(Id, () => new RunBillingCommand(), cancellationToken);
}

public sealed class CollectionsJob(TenantJobRunner runner)
{
    public const string Id = "ai-collections";

    [AutomaticRetry(Attempts = 0)] // never retry model calls blindly: spend is capped, drafts wait for approval anyway
    public Task RunAsync(CancellationToken cancellationToken) =>
        runner.RunForAllTenantsAsync(Id, () => new RunCollectionsCommand(), cancellationToken);
}

public sealed class AccountSignalsJob(TenantJobRunner runner)
{
    public const string Id = "ai-account-signals";

    [AutomaticRetry(Attempts = 0)]
    public Task RunAsync(CancellationToken cancellationToken) =>
        runner.RunForAllTenantsAsync(Id, () => new RunRenewalSignalsCommand(), cancellationToken);
}

public sealed class KnowledgeIndexJob(TenantJobRunner runner)
{
    public const string Id = "ai-knowledge-index";

    [AutomaticRetry(Attempts = 0)]
    public Task RunAsync(CancellationToken cancellationToken) =>
        runner.RunForAllTenantsAsync(Id, () => new IndexKnowledgeCommand(), cancellationToken);
}

public sealed class WebhookDeliveryJob(TenantJobRunner runner)
{
    public const string Id = "webhook-delivery";

    [AutomaticRetry(Attempts = 0)] // deliveries carry their own retry schedule
    [DisableConcurrentExecution(60)]
    public Task RunAsync(CancellationToken cancellationToken) =>
        runner.RunForAllTenantsAsync(Id, () => new DeliverWebhooksCommand(), cancellationToken);
}

public static class BackgroundJobsSetup
{
    public static IServiceCollection AddBackgroundJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JobsOptions>().Bind(configuration.GetSection(JobsOptions.SectionName));
        services.AddScoped<TenantJobRunner>();
        services.AddScoped<ContractRenewalsJob>();
        services.AddScoped<BillingRunJob>();
        services.AddScoped<CollectionsJob>();
        services.AddScoped<AccountSignalsJob>();
        services.AddScoped<KnowledgeIndexJob>();
        services.AddScoped<WebhookDeliveryJob>();

        var options = configuration.GetSection(JobsOptions.SectionName).Get<JobsOptions>() ?? new JobsOptions();
        if (!options.Enabled || BuildTimeTooling.IsActive)
        {
            return services;
        }

        var provider = DatabaseSetup.GetProvider(configuration);
        var connectionString = DatabaseSetup.GetConnectionString(configuration, provider);
        services.AddHangfire(config =>
        {
            config
                .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                .UseSimpleAssemblyNameTypeSerializer()
                .UseRecommendedSerializerSettings();
            if (provider == DatabaseProvider.SqlServer)
            {
                config.UseSqlServerStorage(connectionString, new SqlServerStorageOptions
                {
                    SchemaName = "hangfire",
                    PrepareSchemaIfNecessary = true,
                    // Poll gently: on Azure SQL serverless every query keeps the database awake (and uses free vCore-seconds).
                    QueuePollInterval = TimeSpan.FromSeconds(options.SqlServerPollSeconds),
                    JobExpirationCheckInterval = TimeSpan.FromHours(1),
                    CountersAggregateInterval = TimeSpan.FromMinutes(15),
                });
            }
            else
            {
                config.UsePostgreSqlStorage(
                    bootstrap => bootstrap.UseNpgsqlConnection(connectionString),
                    new PostgreSqlStorageOptions { SchemaName = "hangfire", PrepareSchemaIfNecessary = true });
            }
        });
        services.AddHangfireServer(server => server.WorkerCount = 2);
        return services;
    }

    /// <summary>Registers recurring jobs. Call after migrations so the database is reachable.</summary>
    public static void ScheduleRecurringJobs(this IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<JobsOptions>>().Value;
        if (!options.Enabled || BuildTimeTooling.IsActive)
        {
            return;
        }

        var recurring = services.GetRequiredService<IRecurringJobManager>();
        recurring.AddOrUpdate<ContractRenewalsJob>(
            ContractRenewalsJob.Id, job => job.RunAsync(CancellationToken.None), options.ContractRenewalsCron);
        recurring.AddOrUpdate<BillingRunJob>(
            BillingRunJob.Id, job => job.RunAsync(CancellationToken.None), options.BillingCron);
        recurring.AddOrUpdate<CollectionsJob>(
            CollectionsJob.Id, job => job.RunAsync(CancellationToken.None), options.CollectionsCron);
        recurring.AddOrUpdate<AccountSignalsJob>(
            AccountSignalsJob.Id, job => job.RunAsync(CancellationToken.None), options.SignalsCron);
        recurring.AddOrUpdate<KnowledgeIndexJob>(
            KnowledgeIndexJob.Id, job => job.RunAsync(CancellationToken.None), options.KnowledgeIndexCron);
        recurring.AddOrUpdate<WebhookDeliveryJob>(
            WebhookDeliveryJob.Id, job => job.RunAsync(CancellationToken.None), Cron.Minutely()); // retries; new events are also enqueued right away
    }

    public static void MapJobsDashboard(this IEndpointRouteBuilder app)
    {
        var options = app.ServiceProvider.GetRequiredService<IOptions<JobsOptions>>().Value;
        if (options is { Enabled: true, Dashboard: true } && !BuildTimeTooling.IsActive)
        {
            app.MapHangfireDashboard("/hangfire", new DashboardOptions
            {
                // The API port is bound to 127.0.0.1 in docker compose; the dashboard is opt-in for local demos only.
                Authorization = [new AllowWhenEnabledFilter()],
                DashboardTitle = "OpenRevenue jobs",
            });
        }
    }

    private sealed class AllowWhenEnabledFilter : IDashboardAuthorizationFilter
    {
        public bool Authorize(DashboardContext context) => true;
    }
}
