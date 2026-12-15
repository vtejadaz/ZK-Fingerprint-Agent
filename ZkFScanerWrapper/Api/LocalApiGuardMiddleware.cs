using ZkFScanerWrapper.Application;
using ZkFScanerWrapper.Configuration;

namespace ZkFScanerWrapper.Api
{
    public sealed class LocalApiGuardMiddleware(
     RequestDelegate next,
     OriginPolicy policy,
     ILogger<LocalApiGuardMiddleware> logger)
    {
        private static readonly string[] AllowedMethods = ["GET", "POST", "DELETE"];

        public async Task InvokeAsync(HttpContext ctx)
        {
            try
            {
                if (await GuardAsync(ctx))
                    await next(ctx);
            }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
            {
                // The client went away. Nothing to report.
            }
            catch (Exception ex)
            {
                // Details go to the local log only. The client never sees them.
                logger.LogError(ex, "Unhandled error in local API");
                if (!ctx.Response.HasStarted)
                    await ApiErrors.Error(StatusCodes.Status500InternalServerError, ErrorCode.InternalError)
                        .ExecuteAsync(ctx);
            }
        }

        /// <summary>Returns true if the request may continue to the endpoint.</summary>
        private async Task<bool> GuardAsync(HttpContext ctx)
        {
            var request = ctx.Request;
            var headers = ctx.Response.Headers;

            headers["X-ZkAgent-Version"] = AgentInfo.Version;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Cache-Control"] = "no-store";

            // Host first (DNS rebinding), then Origin (hostile websites).
            // On rejection NO CORS headers are added, so the browser cannot read the answer either.
            if (!policy.IsAllowedHost(request.Host, ctx.Connection.LocalPort) ||
                !policy.IsAllowedOrigin(request.Headers["Origin"]))
            {
                await ApiErrors.Error(StatusCodes.Status403Forbidden, ErrorCode.OriginNotAllowed)
                    .ExecuteAsync(ctx);
                return false;
            }

            // Echo the exact origin, never "*".
            headers["Access-Control-Allow-Origin"] = request.Headers["Origin"].ToString();
            headers["Vary"] = "Origin";
            headers["Access-Control-Expose-Headers"] = "X-ZkAgent-Version";

            // CORS preflight (also carries Chrome's Private Network Access question).
            if (HttpMethods.IsOptions(request.Method) &&
                request.Headers.TryGetValue("Access-Control-Request-Method", out var requested))
            {
                if (!AllowedMethods.Contains(requested.ToString(), StringComparer.Ordinal))
                {
                    await ApiErrors.Error(StatusCodes.Status405MethodNotAllowed, ErrorCode.InvalidRequest)
                        .ExecuteAsync(ctx);
                    return false;
                }

                headers["Access-Control-Allow-Methods"] = "GET, POST, DELETE";
                headers["Access-Control-Allow-Headers"] = "Content-Type, Last-Event-ID";
                headers["Access-Control-Max-Age"] = "600";

                if (string.Equals(request.Headers["Access-Control-Request-Private-Network"],
                        "true", StringComparison.OrdinalIgnoreCase))
                    headers["Access-Control-Allow-Private-Network"] = "true";

                ctx.Response.StatusCode = StatusCodes.Status204NoContent;
                return false;
            }

            return true;
        }
    }
}
