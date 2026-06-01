using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SadcOms.API.Data;
using SadcOms.API.Models.Entities;

namespace SadcOms.API.Middleware;

/// <summary>
/// Idempotency middleware: intercepts requests with an Idempotency-Key header.
/// On first request: processes normally and caches the response.
/// On duplicate request with same key: returns the cached response immediately.
/// Keys expire after 24 hours. Only applies to POST/PUT methods.
/// </summary>
public class IdempotencyMiddleware(RequestDelegate next, ILogger<IdempotencyMiddleware> logger)
{
    private const string IdempotencyHeader = "Idempotency-Key";

    public async Task InvokeAsync(HttpContext context)
    {
        if (!ShouldApply(context))
        {
            await next(context);
            return;
        }

        var key = context.Request.Headers[IdempotencyHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(key))
        {
            await next(context);
            return;
        }

        var db = context.RequestServices.GetRequiredService<AppDbContext>();

        // Check for existing record
        var existing = await db.IdempotencyRecords.FindAsync(key);
        if (existing != null)
        {
            logger.LogInformation("Idempotency hit for key {Key}, returning cached response", key);
            context.Response.StatusCode = existing.StatusCode;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(existing.Response);
            return;
        }

        // Capture the response
        var originalBody = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        await next(context);

        buffer.Seek(0, SeekOrigin.Begin);
        var responseBody = await new StreamReader(buffer).ReadToEndAsync();

        // Persist the idempotency record
        try
        {
            db.IdempotencyRecords.Add(new IdempotencyRecord
            {
                Key = key,
                Response = responseBody,
                StatusCode = context.Response.StatusCode,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to persist idempotency record for key {Key}", key);
        }

        buffer.Seek(0, SeekOrigin.Begin);
        await buffer.CopyToAsync(originalBody);
        context.Response.Body = originalBody;
    }

    private static bool ShouldApply(HttpContext context) =>
        context.Request.Method is "POST" or "PUT" &&
        context.Request.Path.StartsWithSegments("/api");
}

/// <summary>
/// Correlation ID middleware: ensures every request has a correlation ID
/// for distributed tracing. Checks X-Correlation-ID header; generates one if absent.
/// </summary>
public class CorrelationIdMiddleware(RequestDelegate next)
{
    private const string CorrelationHeader = "X-Correlation-ID";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[CorrelationHeader].FirstOrDefault()
            ?? Guid.NewGuid().ToString("N");

        context.Items["CorrelationId"] = correlationId;
        context.Response.Headers[CorrelationHeader] = correlationId;

        using (Serilog.Context.LogContext.PushProperty("CorrelationId", correlationId))
        {
            await next(context);
        }
    }
}
