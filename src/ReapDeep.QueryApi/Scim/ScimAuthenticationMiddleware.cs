namespace ReapDeep.QueryApi.Scim;

public sealed record ScimRequestContext(ScimRepository.ScimTokenRecord? Token, string Operation);

public sealed class ScimAuthenticationMiddleware(RequestDelegate next, ScimService scim, ILogger<ScimAuthenticationMiddleware> log)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (!ctx.Request.Path.StartsWithSegments("/scim/v2"))
        {
            await next(ctx);
            return;
        }
        var token = (await scim.AuthenticateAsync(ctx.Request, ctx.RequestAborted)).Token;
        var operation = ScimRules.OperationOf(ctx.Request.Method, ctx.Request.Path);
        ScimContext.SetRequest(ctx, new ScimRequestContext(token, operation));
        try
        {
            await next(ctx);
        }
        finally
        {
            log.LogInformation("SCIM {Operation} for organization {OrganizationId} by token {TokenId} finished with {Status}",
                operation, token?.OrganizationId ?? 0, token?.Id ?? 0, ctx.Response.StatusCode);
        }
    }
}
