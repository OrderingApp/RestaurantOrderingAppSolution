using System.Net;
using System.Text.Json;
using Application.Core;
using Domain;
using Microsoft.EntityFrameworkCore;

namespace API.Middleware;

/// <summary>
/// The only place that turns exceptions into HTTP responses.
/// Business exceptions keep their message and get a 4xx code; anything else is a 500
/// whose details are shown only in Development.
/// </summary>
public class ExceptionMiddleware(
    RequestDelegate next,
    ILogger<ExceptionMiddleware> logger,
    IHostEnvironment env
)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            var (status, message) = ex switch
            {
                BusinessRuleException => (HttpStatusCode.BadRequest, ex.Message),
                NotFoundException => (HttpStatusCode.NotFound, ex.Message),
                ConflictException => (HttpStatusCode.Conflict, ex.Message),
                DbUpdateConcurrencyException => (
                    HttpStatusCode.Conflict,
                    "The data was changed by another request. Reload and try again."
                ),
                _ => (HttpStatusCode.InternalServerError, "Internal Server Error"),
            };

            if (status == HttpStatusCode.InternalServerError)
                logger.LogError(ex, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);
            else
                logger.LogInformation("{Status} for {Method} {Path}: {Message}", (int)status, context.Request.Method, context.Request.Path, ex.Message);

            if (context.Response.HasStarted)
                throw;

            // No Response.Clear(): it would also drop the CORS headers already set for this request.
            context.Response.ContentType = "application/json";
            context.Response.StatusCode = (int)status;

            var details =
                env.IsDevelopment() && status == HttpStatusCode.InternalServerError
                    ? ex.ToString()
                    : null;

            var response = new AppException(
                (int)status,
                details != null ? ex.Message : message,
                details!
            );

            // Same shape as BaseApiController's failures, plus the status and details.
            await context.Response.WriteAsync(
                JsonSerializer.Serialize(
                    new
                    {
                        errorMessage = response.Message,
                        response.StatusCode,
                        response.Details,
                    },
                    JsonOptions
                )
            );
        }
    }
}
