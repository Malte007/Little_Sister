using LittleSister.Api;
using LittleSister.Api.Endpoints;
using LittleSister.Infrastructure;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Logging;

var builder = WebApplication.CreateBuilder(args);

// Protokoll zusätzlich im Speicher halten (Seite „Protokoll“) und Debug zur Laufzeit umschaltbar machen
builder.AddLittleSisterLogging();

builder.Services.AddLittleSisterInfrastructure(builder.Configuration);
builder.Services.AddLittleSisterApi(builder.Configuration);

var app = builder.Build();

// Datenbank migrieren und Rollen anlegen, bevor Anfragen angenommen werden
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<DatabaseMigrator>().MigrateAsync();

    // Gespeicherten Debug-Schalter anwenden; vor der Einrichtung gibt es noch keine Einstellungen
    var settings = await scope.ServiceProvider.GetRequiredService<LittleSisterDbContext>()
        .SystemSettings.FindAsync(SystemSettings.SingletonId);
    if (settings is not null)
        app.Services.GetRequiredService<LogLevelSwitch>().Set(settings.DebugLogging);
}

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

// Weboberfläche (gebautes SvelteKit) aus wwwroot ausliefern
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseWebSockets();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).ExcludeFromDescription();

var api = app.MapGroup("/api");
api.MapSetupEndpoints();
api.MapAuthEndpoints();
api.MapUserEndpoints();
api.MapSystemEndpoints();
api.MapLogEndpoints();
api.MapCameraEndpoints();
api.MapOnvifEndpoints();
api.MapStorageEndpoints();
api.MapLiveEndpoints();
api.MapRecordingEndpoints();
api.MapAiEndpoints();
api.MapLayoutEndpoints();
api.MapMailEndpoints();

// Unbekannte API-Pfade liefern 404 statt der Oberfläche
api.MapFallback(() => Results.NotFound());

// Alle anderen Pfade gehören zur Single-Page-App
app.MapFallbackToFile("index.html");

app.Run();

/// <summary>Sichtbar für die Integrationstests (WebApplicationFactory).</summary>
public partial class Program;
