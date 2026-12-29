using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;

namespace TradingAgent.Host.Services;

public static class DashboardAuth
{
    public const string CookieName = "agentmark_session";
    public const string HeaderName = "X-Dashboard-Token";

    public static bool IsConfigured(DashboardOptions options) =>
        !string.IsNullOrWhiteSpace(options.AuthToken);

    public static bool ValidateToken(string? provided, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return true;
        if (string.IsNullOrWhiteSpace(provided)) return false;

        var providedBytes = Encoding.UTF8.GetBytes(provided.Trim());
        var expectedBytes = Encoding.UTF8.GetBytes(expected.Trim());
        return providedBytes.Length == expectedBytes.Length
               && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }

    public static bool IsAuthorized(HttpRequest request, DashboardOptions options)
    {
        if (!IsConfigured(options)) return true;

        var authHeader = request.Headers.Authorization.ToString();
        if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var bearer = authHeader["Bearer ".Length..].Trim();
            if (ValidateToken(bearer, options.AuthToken)) return true;
        }

        if (request.Headers.TryGetValue(HeaderName, out var tokenHeader)
            && ValidateToken(tokenHeader.ToString(), options.AuthToken))
        {
            return true;
        }

        if (request.Cookies.TryGetValue(CookieName, out var cookieVal)
            && ValidateToken(cookieVal, options.AuthToken))
        {
            return true;
        }

        // EventSource (SSE) cannot send custom headers, so allow ?token= specifically for streaming.
        if (request.Path.StartsWithSegments("/api/v1/stream")
            && request.Query.TryGetValue("token", out var queryToken)
            && ValidateToken(queryToken.ToString(), options.AuthToken))
        {
            return true;
        }

        return false;
    }

    public static IEndpointFilter RequireAuth(bool writeOnly = false)
    {
        return new DashboardAuthFilter(writeOnly);
    }

    private sealed class DashboardAuthFilter : IEndpointFilter
    {
        private readonly bool _writeOnly;

        public DashboardAuthFilter(bool writeOnly) => _writeOnly = writeOnly;

        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<DashboardOptions>>().Value;
            if (!IsConfigured(options))
            {
                return next(context);
            }

            if (!_writeOnly && !options.RequireAuthForReads && HttpMethods.IsGet(context.HttpContext.Request.Method))
            {
                return next(context);
            }

            if (!IsAuthorized(context.HttpContext.Request, options))
            {
                return ValueTask.FromResult<object?>(Results.Json(
                    new { error = "Unauthorized. Provide a valid dashboard access token.", generatedAtUtc = DateTime.UtcNow },
                    statusCode: StatusCodes.Status401Unauthorized));
            }

            return next(context);
        }
    }
}
