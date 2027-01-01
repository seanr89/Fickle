using FlagService.Api.Cache;
using FlagService.Api.Data;
using FlagService.Api.Domain;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=fickle;Username=fickle;Password=fickle_dev_password";

builder.Services.AddDbContext<ConfigDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddScoped<SnapshotBuilder>();
builder.Services.AddSingleton<SnapshotCache>();
builder.Services.AddSingleton<ApiKeyCache>();
builder.Services.AddSingleton<ApiKeyUsageFlusher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ApiKeyUsageFlusher>());
builder.Services.AddSingleton<SnapshotInvalidationListener>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SnapshotInvalidationListener>());

var app = builder.Build();

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
