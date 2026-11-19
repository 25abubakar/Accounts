using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace Accounts.Middleware
{
    public class ExceptionHandlingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionHandlingMiddleware> _logger;

        public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (Exception ex)
            {
                var category = Accounts.Diagnostics.FailureClassifier.FromException(ex);
                Accounts.Diagnostics.RequestTrace.Confirm(context, category);
                _logger.LogError(
                    "Unhandled {ExceptionType} category {Category}.",
                    ex.GetType().Name,
                    category);
                await HandleExceptionAsync(context, ex);
            }
        }

        private static async Task HandleExceptionAsync(HttpContext context, Exception exception)
        {
            context.Response.ContentType = "application/json";
            var tenantContextMissing = ExceptionChain(exception).Any(current =>
                current is InvalidOperationException &&
                (current.Message.Contains("Tenant context is required", StringComparison.OrdinalIgnoreCase) ||
                 current.Message.Contains("No TenantId found in user claims", StringComparison.OrdinalIgnoreCase) ||
                 current.Message.Contains("active tenant staff account", StringComparison.OrdinalIgnoreCase)));

            var status = tenantContextMissing
                ? StatusCodes.Status403Forbidden
                : exception is UnauthorizedAccessException
                    ? StatusCodes.Status401Unauthorized
                    : StatusCodes.Status500InternalServerError;
            context.Response.StatusCode = status;

            var problemDetails = new ProblemDetails
            {
                Status = status,
                Title = tenantContextMissing
                    ? "An active company context is required to access this resource."
                    : status == StatusCodes.Status401Unauthorized
                        ? "Authentication is required to access this resource."
                        : "An error occurred while processing your request.",
                Type = status == StatusCodes.Status403Forbidden
                    ? "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.4"
                    : status == StatusCodes.Status401Unauthorized
                        ? "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.2"
                        : "https://datatracker.ietf.org/doc/html/rfc9110#section-15.6.1"
            };

            var json = JsonSerializer.Serialize(problemDetails);
            await context.Response.WriteAsync(json);
        }

        private static IEnumerable<Exception> ExceptionChain(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException!)
                yield return current;
        }
    }
}
