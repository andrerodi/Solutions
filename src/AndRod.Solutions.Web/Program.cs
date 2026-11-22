using AndRod.Solutions.Application.DependencyInjection;
using AndRod.Solutions.Application.Routes.Running;
using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Domain.DependencyInjection;
using AndRod.Solutions.Infrastructure.DependencyInjection;
using AndRod.Solutions.Infrastructure.Mqtt.DependencyInjection;
using AndRod.Solutions.Infrastructure.OpcUa.DependencyInjection;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Web.Components;
using AndRod.Solutions.Web.Setup;
using AndRod.Solutions.Web.Telemetry;
using Microsoft.EntityFrameworkCore;
using MudBlazor.Services;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddTelemetry();

string connectionString =
    builder.Configuration.GetConnectionString("App")
    ?? throw new InvalidOperationException("Connection string 'App' is missing.");
DataProtectionKeyOptions keyOptions =
    builder.Configuration.GetSection(DataProtectionKeyOptions.SECTION_NAME).Get<DataProtectionKeyOptions>()
    ?? throw new InvalidOperationException($"Configuration section '{DataProtectionKeyOptions.SECTION_NAME}' is missing.");

builder
    .Services.AddBase()
    .AddDomainServices()
    .AddApplicationServices()
    .AddInfrastructure(o => o.UseSqlite(connectionString), keyOptions)
    .AddOpcUaInfrastructure(o => builder.Configuration.GetSection("OpcUa").Bind(o))
    .AddMqttInfrastructure()
    .AddRouteRunner(o => builder.Configuration.GetSection(RouteRunnerOptions.SECTION_NAME).Bind(o));

builder.Services.AddSingleton<ScopedMediator>();

builder.Services.AddMudServices();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

WebApplication app = builder.Build();

// Until the first release ships EF Core migrations, create the schema on startup.
using (IServiceScope scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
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
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();
