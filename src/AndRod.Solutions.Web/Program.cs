using AndRod.Solutions.Application.DependencyInjection;
using AndRod.Solutions.Application.Health;
using AndRod.Solutions.Application.Routes.Running;
using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Domain.DependencyInjection;
using AndRod.Solutions.Infrastructure.DependencyInjection;
using AndRod.Solutions.Infrastructure.Mqtt.DependencyInjection;
using AndRod.Solutions.Infrastructure.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.DependencyInjection;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.S7Plus.DependencyInjection;
using AndRod.Solutions.Infrastructure.SystemUsage;
using AndRod.Solutions.Web.Components;
using AndRod.Solutions.Web.Health;
using AndRod.Solutions.Web.Setup;
using AndRod.Solutions.Web.Telemetry;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MudBlazor.Services;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddTelemetry();

string connectionString = builder.Configuration.GetConnectionString("App")
    ?? throw new InvalidOperationException("Connection string 'App' is missing.");
DataProtectionKeyOptions keyOptions = builder
    .Configuration.GetSection(DataProtectionKeyOptions.SECTION_NAME)
    .Get<DataProtectionKeyOptions>()
    ?? throw new InvalidOperationException(
        $"Configuration section '{DataProtectionKeyOptions.SECTION_NAME}' is missing."
    );

builder
    .Services.AddBase()
    .AddDomainServices()
    .AddApplicationServices()
    .AddInfrastructure(o => o.UseSqlite(connectionString), keyOptions)
    .AddOpcUaInfrastructure(
        o => builder.Configuration.GetSection(OpcUaConnectorOptions.SECTION_NAME).Bind(o),
        o => builder.Configuration.GetSection(OpcUaConnectorOptions.SECTION_NAME).Bind(o)
    )
    .AddS7PlusInfrastructure()
    .AddMqttInfrastructure()
    .AddRouteRunner(o => builder.Configuration.GetSection(RouteRunnerOptions.SECTION_NAME).Bind(o))
    .AddPartnerHealthMonitor(o => builder.Configuration.GetSection(PartnerHealthOptions.SECTION_NAME).Bind(o))
    .AddFlowStatistics()
    .AddSystemUsage(o =>
    {
        builder.Configuration.GetSection(SystemUsageOptions.SECTION_NAME).Bind(o);
        o.DatabasePath ??= SqliteDatabasePath(connectionString);
    });

builder.Services.AddHealthChecks().AddCheck<PartnersHealthCheck>(PartnersHealthCheck.NAME);

builder.Services.AddSingleton<ScopedMediator>();

builder.Services.AddMudServices();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

WebApplication app = builder.Build();

// Creates the database or brings it up to date by applying the pending EF Core migrations.
using (IServiceScope scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();

// Reports the latest partner checks; polling it does not connect to the partners.
app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = HealthResponseWriter.WriteAsync });
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();

// The database file of a SQLite connection string; null for an in-memory database.
static string? SqliteDatabasePath(string connectionString)
{
    SqliteConnectionStringBuilder sqlite = new(connectionString);
    return sqlite.Mode == SqliteOpenMode.Memory || sqlite.DataSource is "" or ":memory:" ? null : sqlite.DataSource;
}
