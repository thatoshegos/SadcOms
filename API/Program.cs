using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using RabbitMQ.Client;
using SadcOms.API;
using SadcOms.API.Data;
using SadcOms.API.Messaging;
using SadcOms.API.Middleware;
using SadcOms.API.Models;
using SadcOms.API.Services;
using SadcOms.API.Validators;
using Serilog;
using Swashbuckle.AspNetCore.Annotations;

//Serilog bootstrap
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
    .WriteTo.File("logs/sadc-oms-.log", rollingInterval: RollingInterval.Day)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "SadcOms.API")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

//Configuration
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");


//Database
builder.Services.AddDbContext<AppDbContext>(opts =>
    opts.UseSqlServer(connectionString, sql =>
    {
        sql.EnableRetryOnFailure(5, TimeSpan.FromSeconds(5), null);
        sql.CommandTimeout(30);
    }));

//Caching
builder.Services.AddMemoryCache();

//RabbitMQ
builder.Services.AddSingleton<IConnectionFactory>(_ =>
{
    var rabbitCfg = builder.Configuration.GetSection("RabbitMQ");
    return new ConnectionFactory
    {
        HostName = rabbitCfg["Host"] ?? "localhost",
        UserName = rabbitCfg["Username"] ?? "sadc",
        Password = rabbitCfg["Password"] ?? "sadc@2024",
        AutomaticRecoveryEnabled = true,
        NetworkRecoveryInterval = TimeSpan.FromSeconds(10)
    };
});
builder.Services.AddScoped<IEventPublisher, RabbitMqPublisher>();

// Background services
builder.Services.AddHostedService<OutboxRelayService>();

//Validators
builder.Services.AddScoped<IValidator<CreateCustomerRequest>, CreateCustomerValidator>();
builder.Services.AddScoped<IValidator<CreateOrderRequest>, CreateOrderValidator>();

//FX provider
builder.Services.AddSingleton<IFxProvider, MockedFxProvider>();

//Controllers + Swagger
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "SADC Order Management System",
        Version = "v1",
        Description = """
            A SADC-regional order management API.
            - Validates ISO 3166-1 alpha-2 country codes and ISO 4217 currency pairings.
            - CMA (Common Monetary Area): ZAR is accepted in ZA, NA, LS, SZ.
            - Order lifecycle: Pending → Paid → Fulfilled | Cancelled.
            - Idempotent mutations: send an `Idempotency-Key` header (UUID).
            - FX conversion to ZAR available via `/api/reports/orders/zar`.
            """
    });
    c.EnableAnnotations();
});

//CORS
builder.Services.AddCors(opts =>
    opts.AddDefaultPolicy(p => p
        .AllowAnyOrigin()
        .AllowAnyMethod()
        .AllowAnyHeader()));

var app = builder.Build();

//Migrate + seed
using (var scope = app.Services.CreateScope())
{
    var dbCtx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    try
    {
        await dbCtx.Database.MigrateAsync();
        await dbCtx.SeedAsync();
        Log.Information("Database ready");
    }
    catch (Exception ex)
    {
        Log.Warning(ex, "Database migration skipped (may not be available yet): {Msg}", ex.Message);
    }
}

//Middleware pipeline 
app.UseSerilogRequestLogging(opts =>
{
    opts.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000}ms";
});

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<IdempotencyMiddleware>();
app.UseCors();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger(c =>
    {
        c.OpenApiVersion = 0;
    }); 
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "SADC OMS v1");
        c.RoutePrefix = string.Empty;   // swagger at root
    });
}

app.MapControllers();
app.MapGet("/health", () => new { Status = "Healthy", Time = DateTime.UtcNow });

app.Run();

// Expose for integration tests
public partial class Program { }
