using RabbitMQ.Client;
using Serilog;
using SadcOms.Worker.Consumers;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
    .Enrich.FromLogContext()
    .CreateLogger();

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSerilog();

var rabbitCfg = builder.Configuration.GetSection("RabbitMQ");
builder.Services.AddSingleton<IConnectionFactory>(_ => new ConnectionFactory
{
    HostName = rabbitCfg["Host"] ?? "localhost",
    UserName = rabbitCfg["Username"] ?? "sadc",
    Password = rabbitCfg["Password"] ?? "sadc@2026",
    AutomaticRecoveryEnabled = true,
    NetworkRecoveryInterval = TimeSpan.FromSeconds(10)
});

builder.Services.AddHostedService<OrderCreatedConsumer>();

var host = builder.Build();
host.Run();
