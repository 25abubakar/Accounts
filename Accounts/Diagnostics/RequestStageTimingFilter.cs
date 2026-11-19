using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Accounts.Diagnostics;

/// <summary>Times the controller action, including its service and database work.</summary>
public sealed class RequestStageTimingFilter : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var watch = Stopwatch.StartNew();
        await next();
        context.HttpContext.Items[RequestTimingKeys.ActionMilliseconds] = watch.ElapsedMilliseconds;
    }
}
