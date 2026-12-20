using System.Data.Common;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web;

public sealed class PanelAvailability(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IDatabaseProbe database)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint == null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var page = endpoint.Metadata.GetMetadata<PageActionDescriptor>();
        if (page == null)
        {
            await next(context);
            return;
        }

        var result = await database.ProbeAsync(context.RequestAborted);
        bool availableAtStart = result.IsAvailable;
        if (availableAtStart)
        {
            try
            {
                await next(context);
                return;
            }
            catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested
                && ex is DbException or TimeoutException or Microsoft.EntityFrameworkCore.DbUpdateException)
            {
                result = await database.ProbeAsync(context.RequestAborted);
                if (result.IsAvailable) throw;
                context.Response.Clear();
            }
        }

        context.Items[typeof(DatabaseProbeResult)] = result;
        if (availableAtStart)
        {
            // A request interrupted by a database failure must never be replayed.
            context.Items[typeof(PanelAvailability)] = context.User.IsInRole(AccountRules.Admin);
        }
        else
        {
            var ticket = await context.AuthenticateAsync();
            if (ticket.Principal?.IsInRole(AccountRules.Admin) == true)
                context.Items[typeof(PanelAvailability)] = true;
            if (page.ViewEnginePath == "/Logout" || (page.ViewEnginePath == "/Login" && HttpMethods.IsGet(context.Request.Method)))
            {
                await next(context);
                return;
            }
        }
        context.Response.Headers.CacheControl = "no-store";
        var view = new ViewResult { ViewName = "/Pages/_Offline.cshtml", StatusCode = StatusCodes.Status503ServiceUnavailable };
        await view.ExecuteResultAsync(new ActionContext(context, context.GetRouteData(), page));
    }
}
